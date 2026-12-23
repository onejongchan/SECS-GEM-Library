using System.Diagnostics;
using log4net;

namespace SecsGem.Simulation.Scenarios;

/// <summary>
/// 시나리오 한 번 실행. 연결 주인은 실행하는 동안 받은 1차 메시지를 모두 <see cref="Receive"/>로 넘긴다:
/// 시나리오에 회신 단계(짝수 Function 송신)가 있는 W 메시지는 시나리오가 직접 회신하고, 나머지는 바로 기본 회신(defaultReply)으로 보낸다.
/// 받은 메시지는 실행이 끝날 때까지 쌓아 두므로 기다리는 단계보다 먼저 와도 놓치지 않는다.
/// 진행 상황은 <see cref="Updated"/>로 알린다 (백그라운드 스레드).
/// </summary>
public sealed class ScenarioRunner
{
    private const int MaxSteps = 10_000; // 끝나지 않는 반복을 끊는다

    private static readonly ILog Log = LogManager.GetLogger(typeof(ScenarioRunner));

    private readonly HsmsConnection _connection;
    private readonly Scenario _scenario;
    private readonly Func<string, MessagePreset?> _findMessage;
    private readonly Func<PrimaryMessageEventArgs, Task> _defaultReply;
    private readonly object _gate = new(); // 아래 상태는 모두 이 잠금 안에서만 읽고 쓴다
    private readonly List<Inbound> _inbox = new();
    private readonly List<Outbound> _sent = new();
    private readonly Dictionary<string, string> _variables = new();
    private readonly Dictionary<string, SecsMessage> _stepMessages = new();
    private Dictionary<string, MessagePreset> _messages = new();
    private HashSet<(byte Stream, byte Function)> _repliedByScenario = new();
    private TaskCompletionSource _arrived = NewSignal();
    private TaskCompletionSource? _resume;
    private Inbound? _lastTaken;
    private CancellationTokenSource? _stop;
    private bool _active, _finished;
    private volatile bool _stepMode;
    private volatile string _currentStep = "";

    /// <param name="findMessage">송신 단계의 메시지 설정을 이름으로 찾는다 (실행을 시작할 때 한 번 복사해 둔다).</param>
    /// <param name="defaultReply">시나리오가 회신하지 않는 1차 메시지를 처리한다 (W가 없어도 불린다).</param>
    public ScenarioRunner(HsmsConnection connection, Scenario scenario, Func<string, MessagePreset?> findMessage, Func<PrimaryMessageEventArgs, Task> defaultReply)
    {
        _connection = connection;
        _scenario = scenario.Clone(); // 실행 중에 화면에서 고쳐도 이 실행은 그대로
        _findMessage = findMessage;
        _defaultReply = defaultReply;
    }

    public RunRecord Record { get; } = new();

    /// <summary>진행 알림 (백그라운드 스레드).</summary>
    public event Action<RunUpdate>? Updated;

    /// <summary>true면 단계마다 실행하기 전에 멈춘다 (한 단계씩).</summary>
    public bool StepMode
    {
        get => _stepMode;
        set => _stepMode = value;
    }

    public bool IsPaused
    {
        get { lock (_gate) return _resume != null; }
    }

    /// <summary>멈춘 실행을 잇는다. stepMode면 다음 단계 앞에서 다시 멈춘다.</summary>
    public void Resume(bool stepMode)
    {
        _stepMode = stepMode;
        TaskCompletionSource? resume;
        lock (_gate) resume = _resume;
        resume?.TrySetResult();
    }

    /// <summary>실행을 멈춘다. 결과는 Stopped.</summary>
    public void Stop()
    {
        try { _stop?.Cancel(); }
        catch (ObjectDisposedException) { } // 이미 끝났다
    }

    /// <summary>실행 중에 받은 1차 메시지. 연결의 PrimaryMessageReceived에서 그대로 넘긴다.</summary>
    public void Receive(PrimaryMessageEventArgs e)
    {
        var message = e.Message;
        var entry = NewEntry(false, message, "");
        Inbound? inbound = null;
        lock (_gate)
        {
            if (_active)
            {
                bool hold = message.ReplyExpected && _repliedByScenario.Contains((message.Stream, message.Function)) && IsWaitedFor(message);
                entry.Result = hold ? "수신 — 시나리오가 회신" : message.ReplyExpected ? "수신 — 자동 회신" : "수신";
                inbound = new Inbound(e, entry) { Held = hold, Replied = message.ReplyExpected && !hold };
                _inbox.Add(inbound);
                Record.Log.Add(entry);
                Signal();
            }
        }
        if (inbound != null) Publish(new RunUpdate(RunEvent.LogAdded, Entry: entry));
        if (inbound is not { Held: true }) _ = DefaultReplyAsync(e);
    }

    /// <summary>처음부터 끝까지 실행한다. 예외를 던지지 않고 결과를 <see cref="RunRecord"/>에 남긴다.</summary>
    /// <param name="inputs">시나리오의 처음 변수값을 덮어쓸 값.</param>
    public async Task<RunRecord> RunAsync(IEnumerable<Assignment>? inputs = null, CancellationToken cancellationToken = default)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _stop = stop;
        var watch = Stopwatch.StartNew();
        var messages = _scenario.Steps.Where(step => step.Kind == StepKind.Send).Select(step => step.Message).Distinct()
            .Select(_findMessage).OfType<MessagePreset>().Select(preset => preset.Clone()).ToList();
        lock (_gate)
        {
            Record.Scenario = _scenario.Name;
            Record.ScenarioVersion = _scenario.Version;
            Record.Role = _scenario.Role;
            Record.Started = DateTime.Now;
            Record.Outcome = RunOutcome.Running;
            Record.Snapshot = _scenario;
            Record.Messages = messages;
            foreach (var variable in _scenario.Variables.Concat(inputs ?? Enumerable.Empty<Assignment>()))
                if (variable.Variable.Trim().Length > 0) _variables[variable.Variable.Trim()] = variable.Value;
            Record.Inputs = Variables();
            _messages = messages.GroupBy(preset => preset.Name).ToDictionary(group => group.Key, group => group.First());
            _repliedByScenario = messages.Where(preset => preset.Function % 2 == 0 && preset.Function > 0)
                .Select(preset => (preset.Stream, (byte)(preset.Function - 1))).ToHashSet();
            _active = true;
        }
        int executed = 0;
        try
        {
            var step = _scenario.Steps.FirstOrDefault() ?? throw new ScenarioException("단계가 없습니다");
            string? lastElse = null;
            while (true)
            {
                if (++executed > MaxSteps) throw new ScenarioException($"단계를 {MaxSteps}번 넘게 실행했습니다 — 끝나지 않는 반복인지 확인하세요");
                await PauseIfNeededAsync(step, stop.Token).ConfigureAwait(false);
                var result = Begin(step);
                bool ok;
                try { ok = await ExecuteAsync(step, result, stop.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    Finish(result, StepOutcome.Failed, "중지");
                    throw;
                }
                catch (Exception ex) when (ex is FormatException or SecsException or InvalidOperationException or ArgumentException)
                {
                    result.Detail = ex.Message;
                    ok = false;
                }
                if (step.Kind == StepKind.End)
                {
                    bool pass = step.Result == EndResult.Pass;
                    Finish(result, pass ? StepOutcome.Passed : StepOutcome.Failed, result.Detail);
                    Complete(pass ? RunOutcome.Passed : RunOutcome.Failed, pass ? null : lastElse ?? step.Id);
                    break;
                }
                string? next = ok ? step.Next : step.Else;
                Finish(result, ok ? StepOutcome.Passed : next != null ? StepOutcome.Branched : StepOutcome.Failed, result.Detail);
                if (!ok) lastElse = step.Id;
                if (next == null)
                {
                    Complete(ok ? RunOutcome.Passed : RunOutcome.Failed, ok ? null : step.Id);
                    break;
                }
                step = _scenario.Find(next) ?? throw new ScenarioException($"{step.Id}단계 다음 단계 '{next}'가 없습니다");
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            Complete(RunOutcome.Stopped, null, $"{_currentStep}단계에서 중지했습니다");
        }
        catch (ScenarioException ex)
        {
            Complete(RunOutcome.Failed, _currentStep.Length > 0 ? _currentStep : null, ex.Message);
        }
        finally
        {
            await EndAsync(watch.Elapsed).ConfigureAwait(false);
        }
        return Record;
    }

    private Task<bool> ExecuteAsync(ScenarioStep step, StepResult result, CancellationToken ct)
    {
        switch (step.Kind)
        {
            case StepKind.Send: return SendAsync(step, result);
            case StepKind.Wait: return WaitAsync(step, result, ct);
            case StepKind.Delay: return DelayAsync(step, result, ct);
            case StepKind.If:
                bool ok = Judge(step, result, null);
                result.Detail = ok ? "참" : "거짓 — " + Why(result);
                return Task.FromResult(ok);
            case StepKind.SetVariable:
                Assign(step, result, null);
                result.Detail = string.Join(", ", result.Values);
                return Task.FromResult(true);
            default:
                result.Detail = (step.Result == EndResult.Pass ? "PASS" : "FAIL") + (step.Title.Length > 0 ? $" — {step.Title}" : "");
                return Task.FromResult(true);
        }
    }

    private async Task<bool> SendAsync(ScenarioStep step, StepResult result)
    {
        MessagePreset? preset;
        lock (_gate) _messages.TryGetValue(step.Message, out preset);
        if (preset == null)
        {
            result.Detail = step.Message.Length == 0 ? "보낼 메시지 설정을 고르지 않았습니다" : $"메시지 설정 '{step.Message}'이(가) 없습니다";
            return false;
        }
        var message = preset.Build(name => Lookup(name, null));
        result.Message = message.ToString();
        lock (_gate) _stepMessages[step.Id] = message;

        if (message.Function % 2 == 0)
        {
            Inbound? primary;
            lock (_gate) primary = PrimaryToReply(message);
            if (primary == null)
            {
                result.Detail = $"회신할 S{message.Stream}F{(message.Function == 0 ? "y" : message.Function - 1)} W 메시지를 아직 받지 않았습니다";
                return false;
            }
            await primary.Args.ReplyAsync(message).ConfigureAwait(false);
            Append(NewEntry(true, message, "회신 송신", step.Id));
            result.Detail = $"{primary.Args.Message.Name}에 회신";
            return true;
        }

        if (_connection.State != HsmsState.Selected)
        {
            result.Detail = $"연결 안 됨 ({_connection.State}) — {message.Name}을(를) 보내지 못했습니다";
            return false;
        }
        var sending = _connection.SendAsync(message); // W면 회신(T3)까지 이어지는 작업 — 회신은 기다리는 단계가 가져간다
        if (sending.IsFaulted)
        {
            result.Detail = $"송신 실패: {sending.Exception!.InnerException!.Message}";
            return false;
        }
        Append(NewEntry(true, message, "송신", step.Id));
        if (!message.ReplyExpected)
        {
            await sending.ConfigureAwait(false);
            result.Detail = "송신";
            return true;
        }
        var outbound = new Outbound(step.Id, message);
        outbound.Reply = ObserveReplyAsync(outbound, sending);
        _ = outbound.Reply.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted); // 기다리는 단계가 없어도 예외를 관찰한다
        lock (_gate) _sent.Add(outbound);
        result.Detail = $"송신 — S{message.Stream}F{message.Function + 1} 회신을 기다림";
        return true;
    }

    private async Task<bool> WaitAsync(ScenarioStep step, StepResult result, CancellationToken ct)
    {
        if (!ScenarioText.TryParseName(step.Expect, out byte stream, out byte function))
        {
            result.Detail = $"기다릴 메시지 '{step.Expect}'는 S6F11처럼 씁니다";
            return false;
        }
        var limit = step.Timeout > 0 ? TimeSpan.FromSeconds(step.Timeout) : (TimeSpan?)null;
        string name = $"S{stream}F{function}";
        SecsMessage message;
        if (function % 2 == 0)
        {
            Outbound? outbound;
            lock (_gate)
            {
                outbound = _sent.FirstOrDefault(o => !o.Taken && o.Message.Stream == stream && o.Message.Function + 1 == function);
                if (outbound != null) outbound.Taken = true;
            }
            if (outbound == null)
            {
                result.Detail = $"{name}을(를) 기다릴 S{stream}F{function - 1} W 송신이 앞에 없습니다";
                return false;
            }
            try
            {
                message = (limit is { } wait ? await outbound.Reply.WaitAsync(wait, ct).ConfigureAwait(false) : await outbound.Reply.WaitAsync(ct).ConfigureAwait(false))!;
            }
            catch (TimeoutException) when (!outbound.Reply.IsCompleted)
            {
                result.Detail = $"{step.Timeout:0.###}초 동안 {name} 회신 없음";
                return false;
            }
            catch (TimeoutException)
            {
                result.Detail = $"T3 초과 — {name} 회신 없음";
                return false;
            }
            catch (SecsException ex)
            {
                result.Detail = $"{name} 회신을 못 받았습니다: {ex.Message}";
                return false;
            }
            Relabel(outbound.ReplyEntry, step.Id, message.Function == 0 ? "중단(F0) 회신" : "회신 수신");
            if (message.Function == 0)
            {
                result.Message = message.ToString();
                result.Detail = $"{message.Name} — 상대가 트랜잭션을 중단(거절)했습니다";
                return false;
            }
        }
        else
        {
            var inbound = await TakeAsync(m => m.Stream == stream && m.Function == function && Matches(step, m), limit, ct).ConfigureAwait(false);
            if (inbound == null)
            {
                result.Detail = $"{step.Timeout:0.###}초 동안 {name}{(step.Conditions.Count > 0 ? $" ({string.Join(step.Any ? " 또는 " : ", ", step.Conditions)})" : "")} 수신 없음";
                return false;
            }
            message = inbound.Args.Message;
            Relabel(inbound.Entry, step.Id, inbound.Held ? "수신 — 시나리오가 회신" : inbound.Entry.Result);
        }
        result.Message = message.ToString();
        lock (_gate) _stepMessages[step.Id] = message;
        if (!Judge(step, result, message))
        {
            result.Detail = $"{message.Name} 확인 실패 — {Why(result)}";
            return false;
        }
        Assign(step, result, message);
        result.Detail = $"{message.Name} {(function % 2 == 0 ? "회신" : "수신")}"
            + (result.Judgements.Count > 0 ? " — " + string.Join(", ", result.Judgements.Select(j => $"{j.Left} = {j.Actual}")) : "");
        return true;
    }

    private async Task<bool> DelayAsync(ScenarioStep step, StepResult result, CancellationToken ct)
    {
        if (step.Seconds > 0) await Task.Delay(TimeSpan.FromSeconds(step.Seconds), ct).ConfigureAwait(false);
        result.Detail = $"{step.Seconds:0.###}초 지연";
        return true;
    }

    // 조건 판정: Any면 하나만 맞아도, 아니면 모두 맞아야 참
    private bool Judge(ScenarioStep step, StepResult result, SecsMessage? current)
    {
        if (step.Conditions.Count == 0) return true;
        var judgements = step.Conditions.Select(condition => Evaluate(condition, current)).ToList();
        result.Judgements.AddRange(judgements);
        return step.Any ? judgements.Any(j => j.Passed) : judgements.All(j => j.Passed);
    }

    private Judgement Evaluate(Condition condition, SecsMessage? current)
    {
        var judgement = new Judgement { Condition = condition.ToString(), Left = condition.Left, Op = condition.Op, Expected = condition.Right };
        try
        {
            judgement.Actual = ScenarioText.Substitute(condition.Left, name => Lookup(name, current));
            judgement.Expected = ScenarioText.Substitute(condition.Right, name => Lookup(name, current));
            (judgement.Passed, judgement.Note) = ScenarioText.Compare(judgement.Actual, condition.Op, judgement.Expected);
        }
        catch (FormatException ex) { judgement.Note = ex.Message; }
        return judgement;
    }

    // 받은 1차 메시지가 단계의 조건에 맞는가 (값을 못 구하면 안 맞는 것)
    private bool Matches(ScenarioStep step, SecsMessage message)
    {
        if (step.Conditions.Count == 0) return true;
        bool Passed(Condition c)
        {
            try { return ScenarioText.Compare(ScenarioText.Substitute(c.Left, n => Lookup(n, message)), c.Op, ScenarioText.Substitute(c.Right, n => Lookup(n, message))).Passed; }
            catch (FormatException) { return false; }
        }
        return step.Any ? step.Conditions.Any(Passed) : step.Conditions.All(Passed);
    }

    private void Assign(ScenarioStep step, StepResult result, SecsMessage? current)
    {
        foreach (var assignment in step.Set)
        {
            var name = assignment.Variable.Trim();
            if (name.Length == 0) continue;
            var value = ScenarioText.Compute(ScenarioText.Substitute(assignment.Value, n => Lookup(n, current)));
            lock (_gate) _variables[name] = value;
            var assigned = new Assignment { Variable = name, Value = value };
            result.Values.Add(assigned);
            Publish(new RunUpdate(RunEvent.VariableChanged, Variable: assigned));
        }
    }

    // {이름}의 값: 변수, 지금 메시지의 항목 {3.1.2}, 다른 단계 메시지의 항목 {03:3.1.2}
    private string? Lookup(string name, SecsMessage? current)
    {
        lock (_gate)
        {
            int colon = name.IndexOf(':');
            if (colon > 0)
                return _stepMessages.TryGetValue(name[..colon].Trim(), out var stepMessage) && ScenarioText.Find(stepMessage.Item, name[(colon + 1)..].Trim()) is { } item
                    ? ScenarioText.ValueText(item) : null;
            if (ScenarioText.IsPath(name))
                return current != null && ScenarioText.Find(current.Item, name) is { } own ? ScenarioText.ValueText(own) : null;
            return _variables.TryGetValue(name, out var value) ? value : null;
        }
    }

    // 실패한 첫 판정 (예: {KerfWidth} 0.053 <= 0.050, 상한보다 0.003 높음)
    private static string Why(StepResult result) => result.Judgements.FirstOrDefault(j => !j.Passed) is { } j
        ? $"{j.Left} {j.Actual} {ScenarioText.Symbol(j.Op)} {j.Expected}{(j.Note.Length > 0 ? $" ({j.Note})" : "")}"
        : "조건에 맞지 않음";

    private async Task<Inbound?> TakeAsync(Func<SecsMessage, bool> match, TimeSpan? limit, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (limit is { } wait) timeout.CancelAfter(wait);
        while (true)
        {
            Task arrived;
            lock (_gate)
            {
                var hit = _inbox.FirstOrDefault(i => !i.Taken && match(i.Args.Message));
                if (hit != null)
                {
                    hit.Taken = true;
                    _lastTaken = hit;
                    return hit;
                }
                arrived = _arrived.Task;
            }
            try { await arrived.WaitAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        }
    }

    // 회신할 1차 메시지: 방금 기다려 받은 것, 아니면 아직 회신 안 한 것 중 먼저 온 것
    private Inbound? PrimaryToReply(SecsMessage reply)
    {
        bool Fits(Inbound i) => i.Held && !i.Replied && i.Args.Message.Stream == reply.Stream
                                && (reply.Function == 0 || i.Args.Message.Function + 1 == reply.Function);
        var primary = _lastTaken is { } last && Fits(last) ? last : _inbox.FirstOrDefault(i => i.Taken && Fits(i)) ?? _inbox.FirstOrDefault(Fits);
        if (primary != null) primary.Replied = true;
        return primary;
    }

    // 시나리오가 회신할 메시지인가: 그 메시지를 기다리는 단계가 없거나, 있으면 그 조건에 맞을 때만 (다른 CEID의 S6F11 등은 바로 자동 회신)
    private bool IsWaitedFor(SecsMessage message)
    {
        var waits = _scenario.Steps.Where(step => step.Kind == StepKind.Wait && ScenarioText.TryParseName(step.Expect, out var s, out var f)
                                                  && s == message.Stream && f == message.Function).ToList();
        return waits.Count == 0 || waits.Any(step => Matches(step, message));
    }

    private async Task<SecsMessage?> ObserveReplyAsync(Outbound outbound, Task<SecsMessage?> sending)
    {
        try
        {
            var reply = await sending.ConfigureAwait(false);
            outbound.ReplyEntry = NewEntry(false, reply!, reply!.Function == 0 ? "중단(F0) 회신" : "회신 수신");
            Append(outbound.ReplyEntry);
            return reply;
        }
        catch (Exception ex) when (ex is TimeoutException or SecsException)
        {
            var name = $"S{outbound.Message.Stream}F{outbound.Message.Function + 1}";
            outbound.ReplyEntry = new CommEntry { Time = DateTime.Now, StepId = _currentStep, Message = name, Result = ex is TimeoutException ? "T3 초과" : "회신 못 받음", Data = ex.Message };
            Append(outbound.ReplyEntry);
            throw;
        }
    }

    private async Task PauseIfNeededAsync(ScenarioStep step, CancellationToken ct)
    {
        if (!_stepMode && !step.Breakpoint) return;
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate) _resume = resume;
        _currentStep = step.Id;
        Publish(new RunUpdate(RunEvent.Paused, StepId: step.Id));
        try { await resume.Task.WaitAsync(ct).ConfigureAwait(false); }
        finally
        {
            lock (_gate) _resume = null;
        }
        Publish(new RunUpdate(RunEvent.Resumed, StepId: step.Id));
    }

    private StepResult Begin(ScenarioStep step)
    {
        var result = new StepResult { StepId = step.Id, Kind = step.Kind, Outcome = StepOutcome.Running, Started = DateTime.Now };
        _currentStep = step.Id;
        lock (_gate) Record.Steps.Add(result);
        Publish(new RunUpdate(RunEvent.StepStarted, Step: result));
        return result;
    }

    private void Finish(StepResult result, StepOutcome outcome, string detail)
    {
        result.Outcome = outcome;
        result.Detail = detail;
        result.Seconds = (DateTime.Now - result.Started).TotalSeconds;
        Publish(new RunUpdate(RunEvent.StepFinished, Step: result));
    }

    private void Complete(RunOutcome outcome, string? problemStep, string? summary = null)
    {
        lock (_gate)
        {
            Record.Outcome = outcome;
            Record.ProblemStep = outcome == RunOutcome.Failed ? problemStep : null;
            Record.Summary = summary ?? (problemStep != null && Record.Last(problemStep) is { } problem
                ? $"{problemStep} {Label(problemStep)}: {problem.Detail}"
                : outcome == RunOutcome.Passed ? $"PASS — {Record.Steps.Count}단계 실행" : "FAIL");
        }
    }

    private string Label(string stepId) => _scenario.Find(stepId) is { } step
        ? step.Title.Length > 0 ? step.Title : step.Kind switch
        {
            StepKind.Send => step.Message,
            StepKind.Wait => step.Expect,
            StepKind.If => "IF 판정",
            StepKind.Delay => "지연",
            StepKind.SetVariable => "변수 설정",
            _ => "종료",
        }
        : "";

    // 시나리오가 회신하겠다고 잡아 둔 메시지 중 회신 못 한 것은 기본 회신으로 보낸다 (상대가 T3까지 기다리지 않게)
    private async Task EndAsync(TimeSpan elapsed)
    {
        List<Inbound> leftovers;
        lock (_gate)
        {
            _active = false;
            leftovers = _inbox.Where(i => i.Held && !i.Replied).ToList();
            foreach (var inbound in leftovers) inbound.Replied = true;
        }
        foreach (var inbound in leftovers)
        {
            Relabel(inbound.Entry, inbound.Entry.StepId, "수신 — 시나리오 끝, 자동 회신");
            await DefaultReplyAsync(inbound.Args).ConfigureAwait(false);
        }
        lock (_gate)
        {
            Record.Seconds = elapsed.TotalSeconds;
            Record.Variables = Variables();
            _finished = true;
        }
        _stop = null;
    }

    private async Task DefaultReplyAsync(PrimaryMessageEventArgs e)
    {
        try { await _defaultReply(e).ConfigureAwait(false); }
        catch (Exception ex) { Log.Warn($"{e.Message.Name} 기본 회신 실패: {ex.Message}"); }
    }

    private CommEntry NewEntry(bool sent, SecsMessage message, string result, string? stepId = null) => new()
    {
        Time = DateTime.Now,
        StepId = stepId ?? _currentStep,
        Sent = sent,
        Message = message.ReplyExpected ? message.Name + " W" : message.Name,
        Data = ScenarioText.Summary(message),
        Result = result,
        Sml = message.ToString(),
    };

    private void Append(CommEntry entry)
    {
        lock (_gate)
        {
            if (_finished) return; // 끝난 뒤 늦게 온 회신은 저장한 기록을 바꾸지 않는다
            Record.Log.Add(entry);
        }
        Publish(new RunUpdate(RunEvent.LogAdded, Entry: entry));
    }

    private void Relabel(CommEntry? entry, string stepId, string result)
    {
        if (entry == null) return;
        entry.StepId = stepId;
        entry.Result = result;
        Publish(new RunUpdate(RunEvent.LogChanged, Entry: entry));
    }

    private List<Assignment> Variables()
    {
        lock (_gate) return _variables.Select(v => new Assignment { Variable = v.Key, Value = v.Value }).ToList();
    }

    private void Signal()
    {
        var arrived = _arrived;
        _arrived = NewSignal();
        arrived.TrySetResult();
    }

    private void Publish(RunUpdate update)
    {
        try { Updated?.Invoke(update); }
        catch (Exception ex) { Log.Error("Updated handler threw", ex); }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class Inbound
    {
        public Inbound(PrimaryMessageEventArgs args, CommEntry entry)
        {
            Args = args;
            Entry = entry;
        }

        public PrimaryMessageEventArgs Args { get; }

        public CommEntry Entry { get; }

        /// <summary>시나리오가 회신하려고 잡아 둔 메시지.</summary>
        public bool Held { get; init; }

        public bool Replied { get; set; }

        /// <summary>기다리던 단계가 가져갔다.</summary>
        public bool Taken { get; set; }
    }

    private sealed class Outbound
    {
        public Outbound(string stepId, SecsMessage message)
        {
            StepId = stepId;
            Message = message;
        }

        public string StepId { get; }

        public SecsMessage Message { get; }

        public Task<SecsMessage?> Reply { get; set; } = Task.FromResult<SecsMessage?>(null);

        public CommEntry? ReplyEntry { get; set; }

        public bool Taken { get; set; }
    }

    private sealed class ScenarioException : Exception
    {
        public ScenarioException(string message) : base(message) { }
    }
}

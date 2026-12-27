using log4net;
using SecsGem.Simulation.Scenarios;
using static SecsGem.Item;

namespace SecsGem.Simulation.Lots;

/// <summary>호스트가 일부러 틀리게 답해서 장비가 어떻게 하는지 본다. 맞는 메시지 하나에만 쓰고 저절로 풀린다.</summary>
public enum HostFault
{
    None,

    /// <summary>흐름의 이벤트(S6F11)에 회신하지 않는다 (장비의 T3).</summary>
    NoReply,

    /// <summary>S12F3 또는 S12F15에 줄 Map이 없다고 답한다 (빈 L).</summary>
    NoMap,

    /// <summary>S12F5를 GRNT1 1(바쁨)로 거절한다.</summary>
    MapBusy,

    /// <summary>S12F9를 MDACK 1(형식 오류)로 거절한다.</summary>
    MapRejected,

    /// <summary>명령의 {STRIP_COUNT}를 하나 많게 보낸다.</summary>
    WrongStripCount,
}

/// <summary>
/// 장비 구성의 장비마다 하나씩 연결하는 호스트. 연결되면 통신 확립(S1F13), ON-LINE 요청(S1F17), 이벤트 보고 설정(S2F33·S2F35·S2F37)을 하고,
/// 받은 메시지는 <see cref="LotTracker"/>가 Lot별로 따라간다. 앞 단계가 끝난 명령(S2F41)은 저절로 보낸다.
/// 이벤트는 백그라운드 스레드에서 온다. 진행 상태는 <see cref="Read"/>로 읽는다.
/// </summary>
public sealed class LineHost : IAsyncDisposable
{
    // shortcut: 기록이 이만큼 쌓이면 문제없는 Unit 단계는 줄로 남기지 않는다(수는 계속 센다). 모두 남겨야 하면 기록을 파일로 바로 쓰게 바꾼다
    private const int MaxLog = 5000;

    private const string Disconnected = "연결 끊김";

    private static readonly ILog Log = LogManager.GetLogger(typeof(LineHost));

    private readonly object _gate = new();
    private readonly Func<SecsMessage, SecsMessage> _reply;
    private readonly Dictionary<string, Link> _links;
    private readonly MapServer _noMaps = new("", _ => false, _ => null, (_, _) => { }); // Job이 없을 때: 아는 ID가 없다
    private readonly List<LineEntry> _idleLog = new(); // Job이 없을 때 주고받은 메시지
    private readonly List<(LineEntry Entry, string Step, Dictionary<ValueRole, string> Values)> _early = new(); // Job이 없을 때 온, Lot을 시작하는 이벤트
    private LineProfile _line; // 다른 곳에서 고치지 않는 사본. 실행 기록에도 그대로 남는다
    private LotTracker? _tracker;
    private string _recipe = "";
    private CancellationTokenSource _jobStop = new();
    private HostFault _fault;

    /// <param name="line">장비 구성. <see cref="LineProfile.Problems"/>가 비어 있어야 한다. 목록을 읽기만 하면(<see cref="ReadNamesAsync"/>) 표와 단계가 비어 있어도 된다.</param>
    /// <param name="reply">흐름에 없는 1차 메시지(S1F13, S5F1, S10F1 등)의 회신.</param>
    public LineHost(LineProfile line, Func<SecsMessage, SecsMessage> reply)
    {
        _line = ScenarioJson.Clone(line);
        _reply = reply;
        _links = _line.Equipments.ToDictionary(e => e.Name, e => new Link(e));
        foreach (var link in _links.Values)
        {
            link.Connection.PrimaryMessageReceived += (_, e) => OnPrimary(link, e);
            link.Connection.StateChanged += (_, state) => OnStateChanged(link, state);
        }
    }

    /// <summary>모든 Lot이 끝나서 Job이 끝났다.</summary>
    public event Action<JobRecord>? Finished;

    /// <summary>거절되거나 못 보낸 메시지를 다시 보낼 때까지 기다리는 시간.</summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>바뀐 것이 있을 때마다 커진다. 화면은 이 값이 달라졌을 때만 다시 읽는다.</summary>
    public int Version { get; private set; }

    public HostFault Fault
    {
        get { lock (_gate) return _fault; }
        set { lock (_gate) _fault = value; }
    }

    public HsmsConnection Connection(string equipment) => _links[equipment].Connection;

    /// <summary>연결 상태 한 마디. 예: 연결 대기, S1F18 ONLACK 1 (ON-LINE 허용 안 됨), 준비됨</summary>
    public string Status(string equipment)
    {
        lock (_gate) return _links[equipment].Status;
    }

    /// <summary>통신 확립과 ON-LINE 요청까지 끝나서 장비에 물어볼 수 있는가. 이벤트 보고 설정은 아직이거나 거절됐을 수 있다.</summary>
    public bool IsOnline(string equipment)
    {
        lock (_gate) return _links[equipment].Online;
    }

    /// <summary>통신 확립부터 이벤트 보고 설정까지 끝나서 Lot을 돌릴 수 있는가.</summary>
    public bool IsReady(string equipment)
    {
        lock (_gate) return _links[equipment].Ready;
    }

    /// <summary>모든 연결을 시작한다. Passive인데 포트를 열 수 없으면 모두 멈추고 예외가 난다.</summary>
    public async Task ConnectAsync()
    {
        try
        {
            foreach (var link in _links.Values)
            {
                link.Status = "연결 대기";
                link.Connection.Start();
            }
        }
        catch
        {
            await DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Stop();
        await Task.WhenAll(_links.Values.Select(link => link.Connection.StopAsync())).ConfigureAwait(false);
        lock (_gate)
            foreach (var link in _links.Values) link.Status = "끊김";
    }

    /// <summary>
    /// 고친 장비 구성을 연결한 채로 적용한다: 리포트와 이벤트 설정(S2F33·S2F35·S2F37)을 장비에 다시 보내고, 지금부터 새 표로 읽는다.
    /// 돌려주는 값은 장비마다 회신 한 줄. Job이 돌고 있거나 연결 설정이 달라졌으면 <see cref="InvalidOperationException"/>.
    /// </summary>
    public async Task<IReadOnlyList<string>> ApplyAsync(LineProfile line)
    {
        static string LinksOf(LineProfile line) => string.Join("\n", line.Equipments.Select(e => $"{e.Name} {e.NoOnlineRequest} {ScenarioJson.Serialize(e.Link)}"));
        List<Link> links;
        lock (_gate)
        {
            if (_tracker != null) throw new InvalidOperationException("Job이 도는 동안에는 바꿀 수 없습니다");
            if (LinksOf(line) != LinksOf(_line)) throw new InvalidOperationException("장비나 연결 설정이 달라졌습니다. 연결을 끊고 다시 연결하세요");
            _line = ScenarioJson.Clone(line);
            foreach (var link in _links.Values) link.Setting = _line.Find(link.Name)!;
            links = _links.Values.Where(link => link.Ready && !link.Setting.NoReportSetup).ToList();
        }
        var results = new List<string>();
        foreach (var link in links)
        {
            try
            {
                var (_, replies) = await SetUpReportsAsync(link, link.Session.Token).ConfigureAwait(false);
                results.Add($"{link.Name}: {string.Join(", ", replies)}");
            }
            catch (OperationCanceledException) { results.Add($"{link.Name}: {Disconnected}"); }
        }
        return results;
    }

    /// <summary>
    /// 장비가 아는 VID와 이벤트의 목록을 묻는다: S1F11(SV), S1F21(DV), S1F23(이벤트와 딸린 VID). 장비의 설정은 바꾸지 않는다.
    /// 장비가 거절하거나 회신하지 않은 것은 <see cref="NameList.Problems"/>에 적고 나머지를 읽는다.
    /// </summary>
    public async Task<NameList> ReadNamesAsync(string equipment, CancellationToken stop)
    {
        var names = new NameList();
        foreach (byte function in new byte[] { 11, 21, 23 })
            if (await AskNamesAsync(_links[equipment], new(1, function, true, L()), names, stop).ConfigureAwait(false) is { } reply) names.Read(reply);
        return names;
    }

    /// <summary>SV들의 지금 값을 물어서(S1F3) 형식을 알아낸다. 목록에는 형식이 없다. DV는 이벤트와 함께일 때만 값이 있어서 물을 수 없다.</summary>
    public async Task ReadFormatsAsync(string equipment, NameList names, IReadOnlyList<uint> svids, CancellationToken stop)
    {
        if (svids.Count == 0) return; // 빈 목록은 "모든 SV"라는 뜻이다
        var message = new SecsMessage(1, 3, true, L(svids.Select(id => EquipmentSetting.ToId(id, names.IdFormat ?? SecsFormat.U4))));
        if (await AskNamesAsync(_links[equipment], message, names, stop).ConfigureAwait(false) is not { } reply) return;
        if (reply.Item is not { Format: SecsFormat.L } values || values.Count != svids.Count) names.Problems.Add($"{reply.Name}: 값의 수가 물은 것({svids.Count}개)과 다름");
        else
            for (int i = 0; i < svids.Count; i++) names.Formats[svids[i]] = values[i].Format;
    }

    // 목록을 묻는 메시지 하나. 답을 받지 못하면 까닭을 names에 적고 null
    private async Task<SecsMessage?> AskNamesAsync(Link link, SecsMessage message, NameList names, CancellationToken stop)
    {
        var (entry, reply) = await SendAsync(link, message, "목록 읽기", stop).ConfigureAwait(false);
        lock (_gate) Add(entry);
        if (reply?.Function == message.Function + 1) return reply;
        names.Problems.Add($"{message.Name}: {entry.Reply}");
        return null;
    }

    /// <summary>
    /// Job을 시작한다: 지금부터 받는 메시지를 이 Job의 Lot으로 따라간다. 연결되지 않은 장비는 연결될 때까지 기다린다.
    /// 먼저 온 이벤트(예: Magazine ID Read)가 이 Job의 것이면 이어서 따라간다.
    /// </summary>
    public JobRecord Start(Job job)
    {
        lock (_gate)
        {
            if (_tracker != null) throw new InvalidOperationException("Already running");
            _jobStop = new CancellationTokenSource();
            _recipe = job.Recipe.Trim();
            _tracker = new LotTracker(job, _line);
            _tracker.Record.Log.AddRange(_idleLog); // 연결할 때 주고받은 설정 메시지도 기록에 남긴다
            _idleLog.Clear();
            foreach (var (entry, id, values) in _early)
                if (job.Lots.Any(lot => lot.MagazineId == values.GetValueOrDefault(ValueRole.MagazineId) || lot.LotId == values.GetValueOrDefault(ValueRole.LotId)) && _line.Used.FirstOrDefault(s => s.Id == id) is { } step)
                    _tracker.OnEvent(entry, step, values);
            _early.Clear();
            Send(Due());
            Version++;
            return _tracker.Record;
        }
    }

    /// <summary>Job을 그만 따라가고 기록을 돌려준다. Job이 없으면 null. 연결은 그대로 둔다.</summary>
    public JobRecord? Stop()
    {
        lock (_gate)
        {
            if (_tracker is not { } tracker) return null;
            tracker.Finish();
            _tracker = null;
            _jobStop.Cancel();
            Version++;
            return tracker.Record;
        }
    }

    /// <summary>이 Lot의 명령을 직접 보낸다 (장비가 시작을 보고하지 않거나 명령을 거절했을 때). 보낼 것이 없으면 false.</summary>
    public bool Push(string lotId)
    {
        lock (_gate)
        {
            if (_tracker?.Push(lotId) != true) return false;
            Send(Due());
            Version++;
            return true;
        }
    }

    /// <summary>진행 기록(Job이 없으면 null)과 통신 기록을 잠근 채로 읽는다. 짧게 쓰고 밖으로 가지고 나가지 않는다.</summary>
    public void Read(Action<JobRecord?, IReadOnlyList<LineEntry>> read)
    {
        lock (_gate) read(_tracker?.Record, _tracker?.Record.Log ?? _idleLog);
    }

    // ---------- 받은 메시지 ----------

    // async void 이벤트 처리기: 예외가 밖으로 나가면 프로세스가 죽으니 여기서 로그로 남긴다
    private async void OnPrimary(Link link, PrimaryMessageEventArgs e)
    {
        try
        {
            var message = e.Message;
            var entry = new LineEntry { Time = DateTime.Now, Equipment = link.Name, Message = message.Name };
            SecsMessage? reply;
            IReadOnlyList<Func<Task>> commands;
            JobRecord? finished;
            lock (_gate)
            {
                reply = Answer(link, entry, message);
                if (reply != null && message.ReplyExpected) entry.Reply = Describe(reply) + entry.Reply;
                entry.Sml = reply != null && message.ReplyExpected ? $"{message}\n\n{reply}" : message.ToString();
                Add(entry);
                commands = Due();
                finished = _tracker is { IsDone: true } ? Stop() : null;
                // 장비가 말을 걸었다: 거절됐던 ON-LINE 요청을 바로 다시 해 본다. S9는 방금 보낸 것을 거절한 말이라 뺀다 (거절과 재전송이 쉬지 않고 되풀이된다)
                if (!link.Ready && message.Stream != 9 && link.Retry.CurrentCount == 0) link.Retry.Release();
            }
            try
            {
                if (reply != null && message.ReplyExpected) await e.ReplyAsync(reply).ConfigureAwait(false);
            }
            finally { Send(commands); } // 회신을 먼저 보낸다
            if (finished != null) Finished?.Invoke(finished);
        }
        catch (Exception ex) { Log.Error($"{e.Message.Name} 회신 실패: {ex.Message}"); }
    }

    // 회신. 일부러 회신하지 않을 때는 null
    private SecsMessage? Answer(Link link, LineEntry entry, SecsMessage m)
    {
        try
        {
            var body = m.Item ?? L();
            switch (m.Stream, m.Function)
            {
                case (6, 11):
                    if (!OnEvent(link, entry, body) || !Take(HostFault.NoReply)) return _reply(m);
                    entry.Reply = "회신 안 함 (오류 넣기)";
                    return null;
                case (12, 1 or 3 or 5 or 9 or 15):
                    var wrong = WrongReply(m);
                    if (wrong != null) entry.Reply = " (오류 넣기)";
                    if (_tracker != null) return _tracker.OnMap(entry, m, wrong)!;
                    entry.Target = StripMap.MidOf(body);
                    return wrong ?? _noMaps.Answer(m, out _)!;
                case (12, 19):
                    Tell(entry, $"장비의 Map 오류 보고: MAPER {ScenarioText.ValueText(body[0])}");
                    break;
                case (9, _):
                    // 호스트가 보낸 1차 메시지(홀수 Function)의 오류는 보낸 쪽이 실패로 다룬다. 남는 것은 호스트의 회신이 늦었거나 틀렸다는 보고다
                    entry.Data = ReplyCode.DescribeError(m);
                    if (m.Function == 9 || body.Format == SecsFormat.B && body.Count == 10 && body.GetValues<byte>()[3] % 2 == 0) Tell(entry, $"장비의 오류 보고: {entry.Data}");
                    break;
                default:
                    entry.Data = ScenarioText.Summary(m);
                    break;
            }
            return _reply(m);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or OverflowException or FormatException or InvalidCastException)
        {
            Tell(entry, $"본문 형식이 틀림: {ex.Message}");
            return new SecsMessage(m.Stream, 0, false);
        }
    }

    // S6F11 <L DATAID CEID <L <L RPTID <L V...>>...>>. 흐름에 있는 이벤트면 true
    private bool OnEvent(Link link, LineEntry entry, Item body)
    {
        string ceid = ScenarioText.ValueText(body[1]).Trim();
        if (!uint.TryParse(ceid, out uint id) || link.Setting.Event(id) is not { } item)
        {
            entry.Step = $"CEID {ceid}";
            entry.Data = Cut(string.Join(", ", body[2].Items.SelectMany(report => report[1].Items).Select(value => ScenarioText.ValueText(value).Trim())));
            return false;
        }
        var problems = new List<string>();
        var values = link.Setting.Read(item, body[2], problems);
        var step = _line.Find(link.Name, id);
        (entry.Step, entry.OfUnit) = (step?.Title ?? item.Label, step?.Scope == StepScope.Unit);
        entry.Data = string.Join(", ", values.Select(v => $"{v.Variable.Label}={v.Text}"));
        if (step != null)
        {
            var roles = values.Where(v => v.Variable.Role != ValueRole.None).GroupBy(v => v.Variable.Role).ToDictionary(g => g.Key, g => g.First().Variable.Meaning(g.First().Text, _line.GoodCodes));
            if (_tracker != null) _tracker.OnEvent(entry, step, roles);
            else if (_line.Used.SkipLast(1).TakeWhile(s => s.Scope == StepScope.Lot).Contains(step))
            {
                // 같은 것을 다시 읽었으면 마지막 것만 둔다
                _early.RemoveAll(e => e.Step == step.Id && new[] { ValueRole.MagazineId, ValueRole.LotId }.All(role => e.Values.GetValueOrDefault(role) == roles.GetValueOrDefault(role)));
                _early.Add((entry, step.Id, roles));
            }
        }
        foreach (string problem in problems) Tell(entry, problem); // 주인 Lot을 찾은 뒤라 어느 Lot의 문제인지도 남는다
        return step != null;
    }

    private SecsMessage? WrongReply(SecsMessage m) => m.Function switch
    {
        3 or 15 when Take(HostFault.NoMap) => new(12, (byte)(m.Function + 1), false, L()),
        5 when Take(HostFault.MapBusy) => new(12, 6, false, B(1)),
        9 when Take(HostFault.MapRejected) => new(12, 10, false, B(1)),
        _ => null,
    };

    private bool Take(HostFault fault)
    {
        if (_fault != fault) return false;
        _fault = HostFault.None;
        return true;
    }

    // ---------- 명령 ----------

    // 앞 단계가 끝난 명령들. 상태가 바뀔 때마다 부르고(_gate 안에서) 돌려받은 것은 꼭 보낸다
    private IReadOnlyList<Func<Task>> Due()
    {
        if (_tracker is not { } tracker) return Array.Empty<Func<Task>>();
        var stop = _jobStop.Token;
        return tracker.Due(equipment => _links[equipment].Ready).Select<LotCommand, Func<Task>>(command =>
        {
            bool wrong = command.Step.Parameters.Any(p => p.Value.Contains("{STRIP_COUNT}")) && Take(HostFault.WrongStripCount);
            var message = command.Build(_recipe, wrong ? 1 : 0);
            return () => SendAsync(tracker, command, message, stop);
        }).ToArray();
    }

    private static void Send(IReadOnlyList<Func<Task>> commands)
    {
        foreach (var command in commands) _ = Task.Run(command);
    }

    private async Task SendAsync(LotTracker tracker, LotCommand command, SecsMessage message, CancellationToken stop)
    {
        try
        {
            var (entry, reply) = await SendAsync(_links[command.Step.Equipment], message, command.Step.Title, stop).ConfigureAwait(false);
            int hcack = reply is { Stream: 2, Function: 42 } ? Code(reply) : -1;
            bool again = hcack == 2 || entry.Reply == Disconnected; // 2: 지금은 할 수 없음 (앞 Lot이 끝나야 받는 장비가 많다)
            JobRecord? finished;
            lock (_gate)
            {
                stop.ThrowIfCancellationRequested();
                (entry.LotId, entry.Target) = (command.Lot.LotId, command.Target == command.Lot ? "" : command.Target.Id);
                entry.Data = Cut(string.Join(", ", message.Item![1].Items.Select(p => $"{ScenarioText.ValueText(p[0])}={ScenarioText.ValueText(p[1])}")));
                if (hcack is 0 or 4 or 5) tracker.OnAccepted(entry, command); // 5: 이미 그 상태 (예: 등록된 Lot)
                else if (again) tracker.OnBusy(command, $"{command.Step.Title} {entry.Reply}, {RetryDelay.TotalSeconds:0.#}초마다 다시 보냄");
                else tracker.OnRefused(entry, command, $"{command.Step.Title} 실패: {entry.Reply}");
                Add(entry);
                Send(Due());
                finished = tracker.IsDone ? Stop() : null;
            }
            if (finished != null) Finished?.Invoke(finished);
            if (!again) return;
            await Task.Delay(RetryDelay, stop).ConfigureAwait(false);
            lock (_gate)
            {
                stop.ThrowIfCancellationRequested();
                tracker.Retry(command);
                Send(Due());
            }
        }
        catch (OperationCanceledException) { } // Job을 멈췄다
        catch (Exception ex) { Log.Error($"{command.Lot.LotId} {command.Step.Title} 실패", ex); }
    }

    // ---------- 연결 ----------

    private void OnStateChanged(Link link, HsmsState state)
    {
        lock (_gate)
        {
            link.Session.Cancel();
            bool lost = link.Ready;
            link.Online = link.Ready = false;
            link.Status = state switch { HsmsState.NotConnected => "연결 대기", HsmsState.Connected => "Select 대기", _ => "통신 확립 중" };
            _early.RemoveAll(e => e.Entry.Equipment == link.Name); // 다시 켠 장비는 새로 읽는다
            Version++;
            if (lost && _tracker != null)
            {
                var entry = new LineEntry { Time = DateTime.Now, Equipment = link.Name, Step = "연결" };
                Tell(entry, $"{link.Name} 연결 끊김");
                Add(entry);
            }
            if (state != HsmsState.Selected) return;
            var ended = (link.Session = new CancellationTokenSource()).Token;
            _ = Task.Run(() => SetUpAsync(link, ended));
        }
    }

    // 장비가 받아들일 때까지 RetryDelay마다 다시 한다. 장비가 먼저 말을 걸면 바로 다시 한다 (ON-LINE이 되면 이벤트를 보내는 장비가 많다)
    private async Task SetUpAsync(Link link, CancellationToken ended)
    {
        try
        {
            while (!await TrySetUpAsync(link, ended).ConfigureAwait(false)) await link.Retry.WaitAsync(RetryDelay, ended).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { } // 연결이 끊겼다
        catch (Exception ex) { Log.Error($"{link.Name} 연결 설정 실패", ex); }
    }

    private async Task<bool> TrySetUpAsync(Link link, CancellationToken ended)
    {
        if ((await AskAsync(link, new(1, 13, true, L()), "통신 확립", ended).ConfigureAwait(false)).Code != 0) return false;
        if (!link.Setting.NoOnlineRequest && (await AskAsync(link, new(1, 17, true), "ON-LINE 요청", ended).ConfigureAwait(false)).Code is not (0 or 2)) return false; // 2: 이미 ON-LINE
        lock (_gate)
        {
            ended.ThrowIfCancellationRequested();
            link.Online = true;
        }
        if (!link.Setting.NoReportSetup && !(await SetUpReportsAsync(link, ended).ConfigureAwait(false)).Answered) return false;
        lock (_gate)
        {
            ended.ThrowIfCancellationRequested();
            link.Ready = true;
            if (link.Setting.NoReportSetup) link.Status = "준비됨";
            Send(Due());
            Version++;
        }
        return true;
    }

    // S2F33, S2F35, S2F37. 회신이 없으면 거기서 멈춘다. 거절은 설정이 장비와 맞지 않는 것이라 다시 보내도 같다
    private async Task<(bool Answered, IReadOnlyList<string> Replies)> SetUpReportsAsync(Link link, CancellationToken ended)
    {
        const string Step = "이벤트 보고 설정";
        string status = "";
        var replies = new List<string>();
        foreach (var message in link.Setting.ReportSetup())
        {
            var (code, reply) = await AskAsync(link, message, Step, ended).ConfigureAwait(false);
            replies.Add(reply);
            if (code < 0) return (false, replies);
            if (code > 0 && status.Length == 0) status = $"{Step} 거절: {reply}"; // 뒤의 거절은 처음 것 때문일 때가 많다 (없는 VID, 그래서 없는 RPTID)
        }
        lock (_gate)
        {
            ended.ThrowIfCancellationRequested();
            link.Status = status.Length > 0 ? status : "준비됨";
        }
        return (true, replies);
    }

    // 설정 메시지 하나를 보내고 회신 코드를 돌려준다. 회신이 없거나 코드가 없으면 -1
    private async Task<(int Code, string Reply)> AskAsync(Link link, SecsMessage message, string step, CancellationToken ended)
    {
        var (entry, reply) = await SendAsync(link, message, step, ended).ConfigureAwait(false);
        int code = reply?.Function == message.Function + 1 ? Code(reply) : -1;
        lock (_gate)
        {
            ended.ThrowIfCancellationRequested();
            if (code != 0 && (message.Function, code) != (17, 2)) link.Status = $"{step} 거절: {entry.Reply}";
            if (code > 0 && message.Stream == 2) Tell(entry, link.Status);
            Add(entry);
        }
        return (code, entry.Reply);
    }

    // 1차 메시지 하나를 보내고 회신을 기다린다. 못 받으면 null이고 entry.Reply가 그 이유다. 기록에는 부르는 쪽이 넣는다
    private async Task<(LineEntry Entry, SecsMessage? Reply)> SendAsync(Link link, SecsMessage message, string step, CancellationToken stop)
    {
        var entry = new LineEntry { Time = DateTime.Now, Equipment = link.Name, FromHost = true, Message = message.Name, Step = step, Data = ScenarioText.Summary(message) };
        SecsMessage? reply = null;
        try
        {
            reply = await link.Connection.SendAsync(message, stop).ConfigureAwait(false);
            entry.Reply = Describe(reply!);
        }
        catch (TimeoutException) { entry.Reply = "T3 초과"; }
        catch (SecsException ex) { entry.Reply = ex.ErrorReport == null ? Disconnected : ReplyCode.DescribeError(ex.ErrorReport); }
        entry.Sml = reply == null ? message.ToString() : $"{message}\n\n{reply}";
        return (entry, reply);
    }

    // ---------- 기록 (_gate 안에서) ----------

    private void Add(LineEntry entry)
    {
        var log = _tracker?.Record.Log ?? _idleLog;
        Version++;
        if (log.Count >= MaxLog && entry.Problem.Length == 0 && (_tracker == null || entry.OfUnit)) return;
        log.Add(entry);
    }

    private void Tell(LineEntry entry, string problem)
    {
        if (_tracker != null) _tracker.OnProblem(entry, problem);
        else entry.Problem = problem;
    }

    private static string Describe(SecsMessage reply) => reply.Function == 0 ? $"{reply.Name} (중단)"
        : reply is { Stream: 12, Item: { Format: SecsFormat.L, Count: 0 } } ? $"{reply.Name} (Map 없음)"
        : $"{reply.Name} {ReplyCode.Describe(reply)}".TrimEnd();

    private static string Cut(string text) => text.Length > 80 ? text[..79] + "…" : text;

    // 회신 코드(COMMACK, HCACK 등). 없으면 -1
    private static int Code(SecsMessage reply) =>
        ReplyCode.Of(reply.Stream, reply.Function) is { } code && ScenarioText.Find(reply.Item, code.Path) is { } item && byte.TryParse(ScenarioText.ValueText(item), out byte value) ? value : -1;

    private sealed class Link
    {
        public Link(EquipmentSetting setting)
        {
            Name = setting.Name;
            Setting = setting;
            var settings = setting.Link;
            Connection = new HsmsConnection(new HsmsOptions
            {
                Mode = settings.Mode,
                IpAddress = settings.IpAddress.Trim(),
                Port = settings.Port,
                DeviceId = settings.DeviceId,
                T3 = TimeSpan.FromSeconds(settings.T3),
            });
        }

        public string Name { get; }

        /// <summary>리포트와 이벤트 표. 연결한 채로 바꿀 수 있다.</summary>
        public EquipmentSetting Setting { get; set; }

        public HsmsConnection Connection { get; }

        public string Status { get; set; } = "끊김";

        public bool Online { get; set; }

        public bool Ready { get; set; }

        /// <summary>지금 연결. 끊기면 취소된다.</summary>
        public CancellationTokenSource Session { get; set; } = new();

        public SemaphoreSlim Retry { get; } = new(0);
    }
}

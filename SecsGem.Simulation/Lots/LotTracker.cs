using SecsGem.Simulation.Scenarios;

namespace SecsGem.Simulation.Lots;

/// <summary>
/// 호스트가 보는 Job의 진행. 무엇이 어떤 순서로 오는지는 장비 구성의 단계 목록(<see cref="LineProfile.Steps"/>)에서 읽는다.
/// "지금 Lot" 하나를 두지 않고 Lot마다 상태를 따로 두며, 받은 메시지의 ID(<see cref="ValueRole"/>)로 주인 Lot을 찾는다.
/// 그래서 앞 장비가 두 번째 Lot을 다루는 동안 뒤 장비가 첫 번째 Lot을 다뤄도 섞이지 않는다.
/// 순서, ID, 수량이 흐름과 다르면 문제로 남기고 계속 따라간다. 통신은 <see cref="LineHost"/>가 하고, 이 클래스는 잠그지 않으니 한 번에 하나씩 부른다.
/// </summary>
public sealed class LotTracker
{
    private readonly LineProfile _line;
    private readonly List<StepSetting> _steps; // 쓰는 단계 (흐름 순서)
    private readonly int _inner; // Strip, Unit, Tray 단계가 시작하는 자리. 그 앞의 Lot 단계는 장비가 달라도 차례를 지킨다
    private readonly int _start; // 이 자리의 Lot 이벤트부터 Lot이 도는 것으로 본다
    private readonly StepSetting? _closing; // 오면 Lot이 끝나는 단계. 없으면 남은 단계가 없을 때 끝난다
    private readonly StepSetting? _lastStrip, _lastUnit, _trayEnd;
    private readonly StepSetting? _sorting; // Unit을 나눠 담기 시작하는 단계
    private readonly HashSet<StepSetting> _mounts; // Tray를 새로 거는 단계
    private readonly HashSet<string> _readers; // Strip ID를 보고하는 장비
    private readonly Dictionary<StepSetting, StepSetting[]> _before; // 단계마다, 먼저 와야 하는 단계들
    private readonly Dictionary<string, MapServer> _maps;
    private readonly Dictionary<string, LotRecord> _current = new(); // 장비마다 지금 다루는 Lot
    private readonly Dictionary<string, string> _strip = new(); // 장비마다 마지막으로 다룬 Strip
    private readonly List<LotRecord> _opened = new(); // 시작한 Lot (시작한 순서)
    private readonly Dictionary<LotCommand, string> _sent = new(); // 보냈지만 받아들여지지 않은 명령과 그 이유 (회신을 기다리면 빈 글자)
    private readonly HashSet<LotCommand> _refused = new(); // 작업자가 다시 보내라고 할 때까지 멈춘 명령
    private readonly HashSet<LotCommand> _pushed = new(); // 작업자가 앞 단계를 기다리지 않고 보내게 한 명령
    private readonly HashSet<string> _filled = new(); // Unit이 담긴 포켓
    private readonly HashSet<string> _told = new(); // 한 번만 알릴 문제
    private readonly HashSet<LotRecord> _counted = new(); // 수량을 맞춰 본 Lot
    private readonly HashSet<TrayRecord> _untyped = new(); // 무엇을 담는지 아직 모르는 Tray
    private StepSetting? _mapStep; // 지금 다루는 Map 메시지의 단계
    private LineEntry _entry = new(); // 지금 다루는 메시지

    /// <param name="job">실행할 Job. <see cref="Job.Problems"/>가 비어 있어야 한다.</param>
    /// <param name="line">장비 구성. <see cref="LineProfile.Problems"/>가 비어 있어야 한다.</param>
    public LotTracker(Job job, LineProfile line)
    {
        _line = line;
        _steps = line.Used.ToList();
        _inner = _steps.FindIndex(s => s.Scope != StepScope.Lot) is >= 0 and var inner ? inner : _steps.Count;
        _start = _inner < _steps.Count ? _inner - 1 : _steps.FindLastIndex(s => s.Message == StepMessage.Command) + 1;
        _lastStrip = _steps.FindLast(s => s.Scope == StepScope.Strip);
        _lastUnit = _steps.FindLast(s => s.Scope == StepScope.Unit);
        _sorting = _steps.Find(s => s.Scope is StepScope.Unit or StepScope.Tray);
        _closing = _steps[^1] is { Scope: StepScope.Lot } last && (_lastStrip == null || last.Equipment == _lastStrip.Equipment) ? last : null;
        _mounts = Mounts(line).ToHashSet();
        _trayEnd = _steps.FindLast(s => s.Scope == StepScope.Tray && s.Message != StepMessage.Command) is { } tray && !_mounts.Contains(tray) ? tray : null;
        _readers = _steps.Where(s => s.Scope == StepScope.Strip && (s.Message is StepMessage.MapDownload or StepMessage.MapUpload || line.Carries(s, ValueRole.StripId))).Select(s => s.Equipment).ToHashSet();
        _before = _steps.Select((step, at) => (step, before: _steps.Take(at).Where((s, i) => IsBefore(s, i, step)).ToArray())).ToDictionary(x => x.step, x => x.before);
        _maps = line.Equipments.ToDictionary(e => e.Name, _ => new MapServer(line.GoodCodes, mid => Find(mid).Lot != null, Load, Save));
        Record = new JobRecord
        {
            Job = job.Name,
            Started = DateTime.Now,
            Map = job.Map.Trim().Length == 0 ? new StripMap() : StripMap.Parse(job.Map),
            Line = line,
            Lots = job.Lots.Select(lot => new LotRecord
            {
                LotId = lot.LotId,
                MagazineId = lot.MagazineId,
                Strips = lot.StripIds.Select(id => new StripRecord { StripId = id }).ToList(),
            }).ToList(),
        };
    }

    public JobRecord Record { get; }

    /// <summary>모든 Lot이 끝났는가.</summary>
    public bool IsDone => Record.Lots.All(lot => lot.State == LotState.Done);

    /// <summary>
    /// Tray를 새로 걸 때의 단계들: Unit을 담기 전(Unit 단계가 없으면 마지막 Strip 단계 전)에 있는, 수량이 실리지 않는 Tray 이벤트. 나머지 Tray 단계는 마감할 때의 것이다.
    /// </summary>
    public static IEnumerable<StepSetting> Mounts(LineProfile line)
    {
        var steps = line.Steps.Where(s => !s.Off || s.Scope == StepScope.Unit).ToList(); // Unit 보고를 끈 흐름에서도 담는 자리는 같다
        int sorted = steps.FindLastIndex(s => s.Scope == StepScope.Unit) is >= 0 and var unit ? unit : steps.FindLastIndex(s => s.Scope == StepScope.Strip);
        return steps.Take(Math.Max(sorted, 0)).Where(s => s.Scope == StepScope.Tray).TakeWhile(s => s.Message != StepMessage.MapUpload && !line.Carries(s, ValueRole.UnitCount));
    }

    // ---------- 받은 메시지 ----------

    /// <summary>S6F11 하나. 판정과 Tray 구분은 OK나 NG다 (<see cref="VariableSetting.Meaning"/>). 그 뒤에 보낼 명령이 생겼으면 <see cref="Due"/>에 나온다.</summary>
    public void OnEvent(LineEntry entry, StepSetting step, IReadOnlyDictionary<ValueRole, string> values)
    {
        _entry = entry;
        string Value(ValueRole role) => values.GetValueOrDefault(role, "");
        string lotId = Value(ValueRole.LotId), magazineId = Value(ValueRole.MagazineId), stripId = Value(ValueRole.StripId), trayId = Value(ValueRole.TrayId);
        bool ofStrip = step.Scope is StepScope.Strip or StepScope.Unit;
        if (ofStrip) _strip[entry.Equipment] = stripId = stripId.Length > 0 ? stripId : GuessStrip(step);
        var named = Record.Lots.Find(l => l.LotId == lotId);
        var carried = Record.Lots.Find(l => l.MagazineId == magazineId);
        var (stripLot, strip, _) = Find(stripId);
        var (trayLot, _, tray) = Find(trayId);
        // 주인 Lot: Strip, 전부터 있던 Tray, LOT_ID, Magazine ID 순. 아무 ID도 없을 때만 그 장비가 다루던 Lot으로 본다
        var lot = stripLot ?? (_mounts.Contains(step) ? null : trayLot) ?? named ?? carried ?? (lotId.Length + magazineId.Length == 0 ? GuessLot(step) : null);
        entry.LotId = lot?.LotId ?? lotId;
        entry.Target = stripId.Length > 0 ? stripId : trayId.Length > 0 ? trayId : magazineId;
        if (stripId.Length > 0 && strip == null) Tell($"등록하지 않은 {_line.Strip}: {stripId}");
        if (magazineId.Length > 0 && carried == null) Tell($"Job에 없는 {_line.Magazine}: {magazineId}");
        if (lotId.Length > 0 && named == null) Tell($"Job에 없는 Lot: {lotId}");
        else if (named != null && named != lot) Tell($"LOT_ID 불일치: {entry.Target}의 Lot은 {lot!.LotId}, 받은 LOT_ID는 {lotId}");
        else if (carried != null && carried != lot) Tell($"{_line.Magazine} ID 불일치: {magazineId}의 Lot은 {carried.LotId}, 받은 것은 {lot!.LotId}");
        if (lot == null)
        {
            if (lotId.Length + magazineId.Length == 0) Tell("어느 Lot인지 알 수 없음: ID가 없음");
            return;
        }
        if (!_opened.Contains(lot)) _opened.Add(lot);
        switch (step.Scope)
        {
            case StepScope.Lot:
                LotDone(lot, step, Value(ValueRole.OkCount), Value(ValueRole.NgCount));
                break;
            case StepScope.Strip when strip != null:
                StripDone(lot, strip, step, Value(ValueRole.OkCount), Value(ValueRole.NgCount));
                break;
            case StepScope.Unit when strip != null:
                UnitDone(lot, strip, step, tray, trayId, Value(ValueRole.Result), Value(ValueRole.PocketNo));
                break;
            case StepScope.Tray:
                TrayDone(lot, tray, trayId, step, Value(ValueRole.TrayType), Value(ValueRole.UnitCount));
                break;
        }
        Settle(lot);
    }

    /// <summary>Stream 12 하나의 회신. 다루지 않는 Function이면 null. 본문 구조가 틀리면 예외가 난다. instead를 주면 아무것도 바꾸지 않고 그것으로 회신한다.</summary>
    public SecsMessage? OnMap(LineEntry entry, SecsMessage message, SecsMessage? instead = null)
    {
        _entry = entry;
        entry.Target = message.Item is { } body ? StripMap.MidOf(body) : "";
        var (lot, strip, tray) = Find(entry.Target);
        entry.LotId = lot?.LotId ?? "";
        _mapStep = MapStep(entry.Equipment, message.Function is 3 or 15 ? StepMessage.MapDownload : StepMessage.MapUpload, tray != null ? tray : strip);
        entry.Step = _mapStep?.Title ?? "";
        if (instead != null) return instead;
        if (lot == null && _told.Add($"{entry.Equipment} {entry.Target}")) Tell($"등록하지 않은 ID의 Map: {entry.Target}"); // 한 Map에 메시지가 여러 개라 한 번만
        var reply = _maps[entry.Equipment].Answer(message, out string problem);
        if (problem.Length > 0) Tell(problem);
        if (lot == null) return reply;
        if (message.Function == 15 && strip != null && _mapStep != null) StripDone(lot, strip, _mapStep);
        Settle(lot);
        return reply;
    }

    /// <summary>통신에서 알아챈 문제 (예: 장비의 S9 오류 보고).</summary>
    public void OnProblem(LineEntry entry, string text)
    {
        _entry = entry;
        Tell(text);
    }

    // ---------- 보낼 명령 ----------

    /// <summary>
    /// 앞 단계가 끝나서 지금 보낼 명령들. 한 번 내준 명령은 결과(<see cref="OnAccepted"/>, <see cref="OnBusy"/>, <see cref="OnRefused"/>)를 알려 줄 때까지 다시 내주지 않는다.
    /// Strip이 시작하기 전의 명령은 먼저 시작한 Lot부터 한 Lot씩 보낸다: 장비가 Lot을 받은 순서대로 등록되어야 한다.
    /// </summary>
    public IReadOnlyList<LotCommand> Due(Func<string, bool> isReady)
    {
        // 명령으로 시작하는 흐름에서는 어느 Lot이 준비됐는지 장비가 알려 주지 않는다: 앞 Lot이 끝나야 다음 Lot을 시작한다
        if (_steps[0].Message == StepMessage.Command && Record.Lots.Find(l => l.State != LotState.Done) is { } first && !_opened.Contains(first)) _opened.Add(first);
        var due = new List<LotCommand>();
        bool busy = false; // 앞 Lot의 시작 명령이 남았다
        foreach (var lot in _opened.Where(l => l.State != LotState.Done))
        {
            string note = "";
            bool starting = false;
            foreach (var command in Reached(lot).ToList())
            {
                bool lead = _steps.IndexOf(command.Step) < _inner;
                if (_sent.TryGetValue(command, out var said)) starting |= lead && !_refused.Contains(command);
                else if (lead && busy) said = "앞 Lot의 명령 대기";
                else if (!isReady(command.Step.Equipment)) (said, starting) = ($"{command.Step.Equipment} 준비 대기", starting | lead);
                else
                {
                    due.Add(command);
                    (_sent[command], said, starting) = ("", "", starting | lead);
                }
                if (note.Length == 0) note = said;
            }
            busy |= starting;
            lot.Note = note;
            if (lot.State >= LotState.Running) continue;
            var commands = _steps.Take(_inner).Where(s => s.Message == StepMessage.Command).ToList();
            lot.State = starting ? LotState.Registering : commands.Count > 0 && commands.All(lot.Has) ? LotState.Registered : LotState.Waiting;
        }
        return due;
    }

    /// <summary>장비가 명령을 받아들였다.</summary>
    public void OnAccepted(LineEntry entry, LotCommand command)
    {
        _entry = entry;
        _sent.Remove(command);
        command.Target.Steps[command.Step.Id] = entry.Time;
        if (command.Step == _lastStrip) CheckUnits((StripRecord)command.Target);
        if (command.Step == _closing) Close(command.Lot, command.Step);
        Settle(command.Lot);
    }

    /// <summary>장비가 지금은 할 수 없다고 했다. <see cref="Retry"/>를 부르면 <see cref="Due"/>가 다시 내준다.</summary>
    public void OnBusy(LotCommand command, string reason) => _sent[command] = reason;

    public void Retry(LotCommand command) => _sent.Remove(command);

    /// <summary>장비가 명령을 받아들이지 않았다. 앞 이벤트가 다시 오거나 작업자가 <see cref="Push"/>할 때까지 멈춘다.</summary>
    public void OnRefused(LineEntry entry, LotCommand command, string reason)
    {
        OnProblem(entry, reason);
        _sent[command] = reason;
        _refused.Add(command);
    }

    /// <summary>
    /// 작업자가 이 Lot의 명령을 보내게 한다: 거절된 명령이 있으면 다시 보내고, 없으면 다음 Lot 명령을 앞 단계를 기다리지 않고 보낸다. 보낼 것이 없으면 false.
    /// </summary>
    public bool Push(string lotId)
    {
        if (Record.Lots.Find(l => l.LotId == lotId) is not { State: not LotState.Done } lot) return false;
        if (Resend(lot)) return true;
        if (_steps.Find(s => s is { Message: StepMessage.Command, Scope: StepScope.Lot } && !lot.Has(s)) is not { } next) return false;
        var command = new LotCommand(next, lot, lot);
        if (_opened.Contains(lot) && IsReached(command)) return false; // 이미 보냈거나 차례를 기다린다
        lot.Missed.AddRange(_before[next].Where(s => !lot.Has(s)).Select(s => s.Id));
        _pushed.Add(command);
        if (!_opened.Contains(lot)) _opened.Add(lot);
        return true;
    }

    private bool Resend(LotRecord lot)
    {
        var refused = _refused.Where(c => c.Lot == lot).ToList();
        foreach (var command in refused)
        {
            _refused.Remove(command);
            _sent.Remove(command);
        }
        return refused.Count > 0;
    }

    // 보낼 때가 된 명령들 (흐름 순서)
    private IEnumerable<LotCommand> Reached(LotRecord lot) =>
        from step in _steps
        where step.Message == StepMessage.Command
        from target in step.Scope switch { StepScope.Lot => new[] { lot }, StepScope.Strip => lot.Strips, _ => (IEnumerable<StepRecord>)lot.Trays }
        where !target.Has(step)
        let command = new LotCommand(step, lot, target)
        where _pushed.Contains(command) || IsReached(command)
        select command;

    private bool IsReached(LotCommand command)
    {
        var (step, lot, target) = command;
        if (!_before[step].All(s => (s.Scope == StepScope.Lot ? lot : target).Has(s))) return false;
        return step.Scope switch
        {
            // 모든 Strip이 이 장비의 앞 단계를 지났고, 앞 장비에서 첫 Strip이 나왔다
            StepScope.Lot => Behind(lot, step).Count == 0 && (_steps.Take(_steps.IndexOf(step)).LastOrDefault(s => s.Scope == StepScope.Strip) is not { } previous || lot.Strips.Any(s => s.Has(previous))),
            // 앞에 이 Strip의 단계가 없으면 앞 Strip이 끝나야 한다
            StepScope.Strip => _before[step].Any(s => s.Scope == StepScope.Strip) || lot.Strips.TakeWhile(s => s != target).All(s => IsPast(s, step.Equipment)),
            _ => true,
        };
    }

    // ---------- 마무리 ----------

    /// <summary>기록을 마무리한다. 끝나지 않은 Lot이 있으면 중지로, 문제가 하나라도 있으면 FAIL로 끝난다.</summary>
    public void Finish()
    {
        Record.Seconds = (DateTime.Now - Record.Started).TotalSeconds;
        var left = Record.Lots.Where(lot => lot.State != LotState.Done).ToList();
        Record.Outcome = Record.Problems.Count > 0 ? RunOutcome.Failed : left.Count > 0 ? RunOutcome.Stopped : RunOutcome.Passed;
        var first = Record.Problems.FirstOrDefault();
        int strips = Record.Lots.Sum(l => l.Strips.Count), ok = Record.Lots.Sum(l => l.Ok), ng = Record.Lots.Sum(l => l.Ng);
        Record.Summary = string.Join(". ", new[]
        {
            first == null ? "" : $"문제 {Record.Problems.Count}건 ({$"{first.LotId} {first.Target}".Trim()}{(first.LotId.Length + first.Target.Length == 0 ? "" : ": ")}{first.Text})",
            left.Count > 0 ? "끝나지 않은 Lot: " + string.Join(", ", left.Select(lot => $"{lot.LotId} ({Record.Waiting(lot)})"))
                : $"Lot {Record.Lots.Count}개" + (strips == 0 ? "" : $", {_line.Strip} {strips}개") + (ok + ng == 0 ? "" : $", Unit {ok + ng}개 (OK {ok}, NG {ng})"),
        }.Where(t => t.Length > 0));
    }

    // ---------- 단계마다 하는 일 ----------

    private void LotDone(LotRecord lot, StepSetting step, string ok, string ng)
    {
        int at = _steps.IndexOf(step);
        if (lot.Steps.ContainsKey(step.Id))
        {
            if (at >= _inner || !Resend(lot)) Tell($"{step.Name} 중복 수신"); // 거절된 명령이 있으면 다시 하라는 뜻이다 (작업자가 Magazine을 다시 읽혔다)
            return;
        }
        Check(step, lot, lot);
        lot.Steps[step.Id] = _entry.Time;
        if (at >= _start && !_steps.Take(at).Any(s => s.Equipment == step.Equipment && s.Scope != StepScope.Lot)) Enter(lot);
        if (Behind(lot, step) is { Count: > 0 } behind) Tell($"{step.Name} 때 끝나지 않은 {_line.Strip}: {string.Join(", ", behind.Select(s => s.StripId))}");
        int oks = 0, ngs = 0;
        bool reported = int.TryParse(ok, out oks) | int.TryParse(ng, out ngs);
        if (step == _closing) Close(lot, step);
        if (!reported) return;
        if (!lot.IsCounted) (lot.ReportedOk, lot.ReportedNg) = (oks, ngs);
        else if ((step == _closing || lot.Strips.All(IsFinished)) && (ok.Length > 0 && oks != lot.Ok || ng.Length > 0 && ngs != lot.Ng))
            Tell($"Lot 수량 불일치: {step.Title} OK {ok}, NG {ng}, {(lot.Trays.Count > 0 ? _line.Tray : _line.Strip)} 합계 OK {lot.Ok}, NG {lot.Ng}");
    }

    private void Close(LotRecord lot, StepSetting step)
    {
        if (_trayEnd != null && lot.Trays.Where(t => t.Ended == null).Select(t => t.TrayId).ToList() is { Count: > 0 } trays)
            Tell($"{step.Name} 때 마감하지 않은 {_line.Tray}: {string.Join(", ", trays)}");
        if (_trayEnd != null || lot.Trays.Count > 0) CheckQuantity(lot);
        (lot.State, lot.Note) = (LotState.Done, "");
    }

    // 끝을 알리는 Lot 단계가 없으면, 남은 단계가 없을 때 끝난다
    private void Settle(LotRecord lot)
    {
        if (_closing == null && lot.Strips.All(IsFinished) && _steps.Where(s => s.Scope == StepScope.Lot).All(lot.Has)
            && (_trayEnd == null || lot.Trays.All(t => t.Ended != null) && (_mounts.Count > 0 || lot.Ok + lot.Ng >= lot.Handed)))
            (lot.State, lot.Note) = (LotState.Done, "");
    }

    private void StripDone(LotRecord lot, StripRecord strip, StepSetting step, string ok = "", string ng = "")
    {
        Enter(lot);
        if (step.Message == StepMessage.Event && strip.Steps.ContainsKey(step.Id)) // Map은 실패하면 다시 받고 올린다
        {
            Tell($"{step.Name} 중복 수신");
            return;
        }
        Check(step, lot, strip);
        strip.Steps[step.Id] = _entry.Time;
        if (strip.Handed == 0 && step.Equipment == _sorting?.Equipment) strip.Handed = Record.Map.Units; // 앞 장비가 Map을 올리지 않고 넘겼다
        if (int.TryParse(ok, out int oks) | int.TryParse(ng, out int ngs))
        {
            var (counted, countedNg) = (strip.Ok ?? strip.SortedOk, strip.Ng ?? strip.SortedNg);
            if (counted + countedNg == 0) (strip.Ok, strip.Ng) = (oks, ngs);
            else if (ok.Length > 0 && oks != counted || ng.Length > 0 && ngs != countedNg) Tell($"수량 불일치: {step.Title} OK {ok}, NG {ng}, 집계 OK {counted}, NG {countedNg}");
        }
        if (step == _lastStrip) CheckUnits(strip);
    }

    // 넘겨받은 Unit 수와 나눠 담으면서 센 수. Unit 보고는 끌 수 있어서 하나도 안 왔으면 견주지 않는다
    private void CheckUnits(StripRecord strip)
    {
        if (_sorting == null) return;
        int sorted = strip.SortedOk + strip.SortedNg;
        var results = _steps.Skip(_steps.IndexOf(_sorting)).Where(s => strip.Maps.ContainsKey(s.Id)).Select(s => (s.Title, Map: strip.Maps[s.Id])).ToList();
        if (sorted != 0 && sorted != strip.Handed || results.Any(r => r.Map.Units != strip.Handed))
            Tell($"Unit 수 불일치: 인계 {strip.Handed}" + string.Concat(results.Select(r => $", {r.Title} {r.Map.Units}")) + (sorted == 0 ? "" : $", {_lastUnit!.Title} {sorted}"));
        else if (sorted != 0 && results.Count > 0 && results[^1].Map.Good(_line.GoodCodes) != strip.SortedOk)
            Tell($"양품 수 불일치: {results[^1].Title} {results[^1].Map.Good(_line.GoodCodes)}, {_lastUnit!.Title} {strip.SortedOk}");
    }

    private void UnitDone(LotRecord lot, StripRecord strip, StepSetting step, TrayRecord? tray, string trayId, string result, string pocket)
    {
        Check(step, lot, strip);
        if (step != _lastUnit) return; // Unit 하나에 단계가 여럿이면 마지막 단계에서 센다
        if (trayId.Length > 0 && tray == null)
        {
            if (_mounts.Count > 0) Tell($"{_mounts.First().Name} 없이 쓴 {_line.Tray}: {trayId}");
            tray = AddTray(lot, trayId, _mounts);
        }
        if (tray != null) SetType(tray, result); // 구분을 보고하지 않는 장비: 처음 담은 Unit을 따른다
        bool ng = result.Length > 0 ? result == "NG" : tray?.IsNg == true;
        if (ng) strip.SortedNg++;
        else strip.SortedOk++;
        if (tray == null) return;
        tray.Sorted++;
        if (tray.IsNg != ng) Tell($"{(ng ? "NG" : "OK")} Unit을 {(ng ? "OK" : "NG")} {_line.Tray} {trayId}에 담음");
        if (tray.Ended != null) Tell($"마감한 {_line.Tray}에 담음: {trayId}");
        if (Find(trayId).Lot is { } owner && owner != lot) Tell($"{owner.LotId}의 {_line.Tray} {trayId}에 {lot.LotId}의 Unit을 담음");
        if (pocket.Length > 0 && !_filled.Add($"{trayId} {pocket}")) Tell($"이미 찬 포켓에 담음: {trayId}의 {pocket}번");
    }

    private void TrayDone(LotRecord lot, TrayRecord? tray, string trayId, StepSetting step, string type = "", string count = "")
    {
        if (_mounts.Contains(step))
        {
            if (tray != null && (tray.Ended != null || tray.Steps.ContainsKey(step.Id))) Tell($"{(tray.Ended == null ? "이미 쓰고 있는" : "이미 마감한")} {_line.Tray}: {trayId}");
            if (tray is not { Ended: null }) tray = AddTray(lot, trayId);
        }
        else if (tray == null)
        {
            if (_mounts.Count > 0) Tell($"{_mounts.First().Name} 없이 마감한 {_line.Tray}: {trayId}");
            tray = AddTray(lot, trayId, _mounts);
        }
        else if (step.Message == StepMessage.Event && tray.Steps.ContainsKey(step.Id))
        {
            Tell($"{step.Name} 중복 수신");
            return;
        }
        Check(step, lot, tray);
        SetType(tray, type);
        tray.Steps[step.Id] = _entry.Time;
        if (int.TryParse(count, out int reported))
        {
            if ((tray.Map != null || tray.Sorted > 0) && reported != tray.Count)
                Tell($"{_line.Tray} 수량 불일치: {step.Title} {reported}, {(tray.Map != null ? $"{_line.Tray} Map" : _lastUnit!.Title)} {tray.Count}");
            tray.Reported = reported;
        }
        if (step != _trayEnd) return;
        tray.Ended = _entry.Time;
        if (_mounts.Count > 0 && lot.Strips.All(IsFinished) && lot.Trays.All(t => t.Ended != null)) CheckQuantity(lot); // 거는 단계가 없으면 남은 Tray가 있는지 알 수 없다
    }

    // 모든 Strip을 처리했으면: 넘겨받은 수량 = OK Tray + NG Tray
    private void CheckQuantity(LotRecord lot)
    {
        if (lot.Handed == 0 || !_counted.Add(lot)) return; // 0: Strip마다 하는 일이 없는 흐름이라 넘겨받은 수량을 모른다
        int ok = lot.Trays.Where(t => !t.IsNg).Sum(t => t.Count), ng = lot.Trays.Where(t => t.IsNg).Sum(t => t.Count);
        if (lot.Handed == ok + ng) return;
        if (_closing != null) lot.State = LotState.Held;
        Tell($"수량 불일치: 인계 {lot.Handed}, {_line.Tray} 합계 {ok + ng} (OK {ok}, NG {ng})", "");
    }

    // 이 단계 앞에 있어야 하는데 오지 않은 단계를 알린다. 한 번 알린 것은 빠진 것으로 보고 다시 알리지 않는다
    private void Check(StepSetting step, LotRecord lot, StepRecord target)
    {
        if (!_before.TryGetValue(step, out var before)) return; // 쓰지 않는 단계의 Map
        if (target.Missed.Contains(step.Id))
        {
            if (!target.Steps.ContainsKey(step.Id)) Tell($"{step.Name} 늦게 수신: 뒤 단계가 먼저 왔음");
            return;
        }
        StepRecord Owner(StepSetting s) => s.Scope == StepScope.Lot ? lot : target;
        // 명령의 회신(S2F42)과 바로 뒤의 이벤트는 다른 스레드로 와서 순서가 바뀔 수 있다: 회신을 기다리는 명령은 끝난 것으로 본다. 거절이면 그때 알린다
        var missing = before.Where(s => !Owner(s).Has(s) && _sent.GetValueOrDefault(new LotCommand(s, lot, Owner(s))) != "").ToList();
        foreach (var s in missing) Owner(s).Missed.Add(s.Id);
        if (missing.Count > 0) Tell($"{string.Join(", ", missing.Select(s => s.Name))} 없이 {step.Name} 수신");
    }

    // 앞 단계(s)가 step보다 먼저 와야 하는가. 장비들은 서로 기다리지 않으므로, Strip이 시작한 뒤의 Lot 단계는 같은 장비끼리만 차례를 지킨다
    private bool IsBefore(StepSetting s, int at, StepSetting step) => step.Scope == StepScope.Tray || s.Scope == StepScope.Tray ? s.Scope == step.Scope
        : s.Scope == StepScope.Lot ? at < _inner || s.Equipment == step.Equipment || step == _closing
        : s.Scope == StepScope.Strip && step.Scope != StepScope.Lot; // Lot 단계 앞의 Strip 단계는 Behind가 본다

    // 이 Lot 단계 전에 지났어야 하는데 남은 Strip들. 같은 장비의 단계만 본다. Strip마다 하는 일이 없는 장비는 Lot을 한꺼번에 받으므로 앞 장비의 단계를 본다
    private List<StripRecord> Behind(LotRecord lot, StepSetting step)
    {
        bool whole = !_steps.Any(s => s.Equipment == step.Equipment && s.Scope == StepScope.Strip);
        return _steps.Take(_steps.IndexOf(step)).LastOrDefault(s => s.Scope == StepScope.Strip && (whole || s.Equipment == step.Equipment)) is not { } last
            ? new() : lot.Strips.Where(s => !s.Has(last)).ToList();
    }

    // 장비는 한 번에 Lot 하나를 다룬다. 앞 Lot이 남았는데 다음 Lot으로 넘어가면 Strip이 빠지거나 Tray가 섞인다
    private void Enter(LotRecord lot)
    {
        if (lot.State < LotState.Running) lot.State = LotState.Running;
        string equipment = _entry.Equipment;
        if (_current.TryGetValue(equipment, out var before) && before != lot && before.State != LotState.Done && _told.Add($"{equipment} {before.LotId} {lot.LotId}"))
        {
            int first = _steps.FindIndex(s => s.Equipment == equipment && s.Scope != StepScope.Lot);
            var left = before.Strips.Where(strip => !_steps.Any(s => s.Scope == StepScope.Strip && s.Equipment == equipment && strip.Steps.ContainsKey(s.Id))).Select(s => s.StripId).ToList();
            if (first < 0) { } // Strip마다 하는 일이 없으면 다음 Lot이 온 것뿐이다
            else if (left.Count > 0) Tell($"{lot.LotId} 시작, {before.LotId}에 남은 {_line.Strip}: {string.Join(", ", left)}");
            else if (_steps.Skip(first).FirstOrDefault(s => s.Scope == StepScope.Lot && s.Equipment == equipment && s.Message == StepMessage.Event && !before.Has(s)) is { } end) Tell($"{before.LotId}의 {end.Name} 전에 {lot.LotId} 시작");
        }
        _current[equipment] = lot;
    }

    // ---------- Map ----------

    // 이 장비의 Map 단계. 같은 단계가 여럿이면 이 Strip이 아직 지나지 않은 첫 단계다. 쓰지 않는 단계여도 받은 Map은 뒤 장비에 줘야 한다
    private StepSetting? MapStep(string equipment, StepMessage message, StepRecord? target)
    {
        var steps = _line.Steps.Where(s => s.Equipment == equipment && s.Message == message && s.Scope == (target is TrayRecord ? StepScope.Tray : StepScope.Strip)).ToList();
        return steps.Find(s => target?.Steps.ContainsKey(s.Id) != true) ?? steps.LastOrDefault();
    }

    // 이 단계 앞에서 마지막으로 올라온 Map을 준다. 없으면 처음 Map을 주고 계속한다 (빠진 단계로 이미 알렸다)
    private StripMap? Load(string mid)
    {
        if (Find(mid).Strip is not { } strip) return null;
        var before = _mapStep == null ? _line.Steps : _line.Steps.Take(_line.Steps.IndexOf(_mapStep));
        return before.Select(s => strip.Maps.GetValueOrDefault(s.Id)).LastOrDefault(map => map != null) ?? (Record.Map.RowCount > 0 ? Record.Map : null);
    }

    private void Save(string mid, StripMap map)
    {
        var (lot, strip, tray) = Find(mid);
        if (lot == null || _mapStep == null) return; // 흐름에 없는 Map은 받기만 한다
        if (strip != null)
        {
            if (Record.Map.RowCount > 0 && (map.RowCount != Record.Map.RowCount || map.ColumnCount != Record.Map.ColumnCount))
                Tell($"Map 크기 불일치: {map.RowCount} x {map.ColumnCount}, 처음 Map {Record.Map.RowCount} x {Record.Map.ColumnCount}");
            strip.Maps[_mapStep.Id] = map;
            strip.Ok = map.Good(_line.GoodCodes);
            strip.Ng = map.Units - strip.Ok;
            if (_sorting == null || _line.Steps.IndexOf(_mapStep) < _line.Steps.IndexOf(_sorting)) strip.Handed = map.Units;
            StripDone(lot, strip, _mapStep);
        }
        else if (tray != null)
        {
            if (tray.Ended != null) Tell($"마감한 {_line.Tray}의 Map 수신: {mid}");
            tray.Map = map;
            if (tray.Sorted > 0 && map.Units != tray.Sorted) Tell($"{_line.Tray} 수량 불일치: {_line.Tray} Map {map.Units}, {_lastUnit!.Title} {tray.Sorted}");
            TrayDone(lot, tray, mid, _mapStep);
        }
    }

    // ---------- 도우미 ----------

    // ID가 없는 이벤트의 Strip: Strip ID를 읽는 장비면 마지막으로 읽은 것, 아니면 이 단계가 오지 않은 첫 Strip (들어온 순서대로 나간다)
    private string GuessStrip(StepSetting step)
    {
        if (step.Scope == StepScope.Unit || _readers.Contains(step.Equipment)) return _strip.GetValueOrDefault(step.Equipment, "");
        var current = _current.GetValueOrDefault(step.Equipment);
        return Record.Lots.Where(l => l.State != LotState.Done).OrderBy(l => l != current).SelectMany(l => l.Strips).FirstOrDefault(s => !s.Has(step))?.StripId ?? "";
    }

    // 아무 ID도 없는 이벤트의 Lot: 그 장비가 다루던 Lot. 그 Lot이 이미 지난 시작 단계면, 앞 단계까지 온 다음 Lot
    private LotRecord? GuessLot(StepSetting step)
    {
        var current = _current.GetValueOrDefault(step.Equipment);
        var mine = _steps.Where(s => s.Equipment == step.Equipment).ToList();
        if (step.Scope != StepScope.Lot || mine.Any(s => s.Scope != StepScope.Lot) && current is { State: not LotState.Done } && !current.Has(step)) return current;
        var before = mine.TakeWhile(s => s != step).ToList();
        if (before.Any(s => s.Scope != StepScope.Lot)) return current;
        var next = Record.Lots.Where(l => l.State != LotState.Done && !l.Has(step)).ToList();
        return next.Find(l => before.All(s => s.Message == StepMessage.Command || l.Has(s))) ?? next.FirstOrDefault() ?? current;
    }

    private (LotRecord? Lot, StripRecord? Strip, TrayRecord? Tray) Find(string id)
    {
        if (id.Length == 0) return default;
        foreach (var lot in Record.Lots)
        {
            if (lot.Strips.Find(s => s.StripId == id) is { } strip) return (lot, strip, null);
            if (lot.Trays.FindLast(t => t.TrayId == id) is { } tray) return (lot, null, tray);
        }
        return default;
    }

    private bool IsFinished(StripRecord strip) => _lastStrip == null || strip.Steps.ContainsKey(_lastStrip.Id);

    // 이 장비에서 할 일이 끝난 Strip인가
    private bool IsPast(StripRecord strip, string equipment) => strip.Steps.ContainsKey(_steps.Last(s => s.Scope == StepScope.Strip && s.Equipment == equipment).Id);

    private TrayRecord AddTray(LotRecord lot, string id, IEnumerable<StepSetting>? missed = null)
    {
        var tray = new TrayRecord { TrayId = id, Mounted = _entry.Time };
        if (missed != null) tray.Missed.AddRange(missed.Select(s => s.Id));
        lot.Trays.Add(tray);
        _untyped.Add(tray);
        return tray;
    }

    private void SetType(TrayRecord tray, string type)
    {
        if (type.Length > 0 && _untyped.Remove(tray)) tray.IsNg = type == "NG";
    }

    // target: 메시지에 실린 ID 말고 다른 것(Lot 전체는 빈 글자)의 문제일 때
    private void Tell(string text, string? target = null)
    {
        _entry.Problem = _entry.Problem.Length == 0 ? text : $"{_entry.Problem}. {text}";
        Record.Problems.Add(new LineProblem { Time = _entry.Time, LotId = _entry.LotId, Target = target ?? _entry.Target, Step = _entry.Step, Text = text });
    }
}

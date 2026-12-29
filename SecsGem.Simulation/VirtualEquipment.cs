using System.Globalization;
using System.Threading.Channels;
using log4net;

namespace SecsGem.Simulation;

/// <summary>ID와 이름 (화면의 알람·이벤트 목록용).</summary>
public sealed record NamedId(uint Id, string Name)
{
    public override string ToString() => $"{Id}  {Name}";
}

/// <summary>
/// 가상 장비: SEMI E30 GEM 장비의 기본 동작. 시뮬레이터의 장비 역할과 회귀 테스트가 같이 쓴다.
/// 받은 표준 1차 메시지에는 <see cref="HandleAsync"/>로 회신하고, 연결되면 S1F13으로 통신을 확립한 뒤
/// 상태가 바뀔 때 S6F11(이벤트)·S5F1(알람)·S6F1(트레이스)을 스스로 보낸다. 가진 ID와 값은 아래 표가 전부다 (README에도 있다).
/// 상태는 메모리에만 있고, 연결이 끊겨도 남는다.
/// </summary>
public sealed class VirtualEquipment : IDisposable
{
    public const string Mdln = "SIMULATOR";
    public const string SoftRev = "1.0";

    private const byte Idle = 1, Executing = 2, Paused = 3; // SV 3 ProcessState

    private static readonly ILog Log = LogManager.GetLogger(typeof(VirtualEquipment));

    private static readonly VariableDef[] StatusVariables =
    {
        new(1, "Clock", ""), new(2, "ControlState", ""), new(3, "ProcessState", ""), new(4, "PPExecName", ""),
        new(5, "AlarmsEnabled", ""), new(6, "AlarmsSet", ""), new(7, "EventsEnabled", ""),
        new(8, "ChamberTemperature", "degC"), new(9, "ChamberPressure", "Torr"), new(10, "WaferCount", ""),
    };

    private static readonly VariableDef[] DataVariables = { new(100, "PPChangeName", ""), new(101, "PPChangeStatus", ""), new(102, "AlarmID", "") };

    private static readonly ConstantDef[] Constants =
    {
        new(200, "TimeFormat", SecsFormat.U1, 0, 1, 1, ""),
        new(201, "EstablishCommunicationsTimeout", SecsFormat.U2, 1, 120, 10, "s"),
        new(202, "TemperatureSetpoint", SecsFormat.F4, 0, 400, 25, "degC"),
        new(203, "ProcessTime", SecsFormat.U4, 1, 3600, 5, "s"),
    };

    private static readonly EventDef[] EventDefs =
    {
        new(300, "ControlStateRemote"), new(310, "ProcessStarted"), new(311, "ProcessPaused"), new(312, "ProcessResumed"),
        new(313, "ProcessStopped"), new(314, "ProcessAborted"), new(315, "ProcessCompleted"), new(320, "PPSelected"),
        new(321, "ProcessProgramChanged", 100, 101), new(330, "AlarmSet", 102), new(331, "AlarmCleared", 102),
    };

    // ALCD 분류 (E5): 1 = 인명 안전, 4 = 공정 파라미터 오류, 5 = 복구 불가 오류
    private static readonly AlarmDef[] AlarmDefs = { new(1, "Chamber temperature high", 4), new(2, "Vacuum pump failure", 5), new(3, "Door open", 1) };

    // E39 오브젝트 종류와 속성. ObjID·ObjType은 읽기 전용이고, 바꿀 수 있는 속성은 Writable.
    private static readonly Dictionary<string, string[]> ObjectTypes = new()
    {
        ["Carrier"] = new[] { "ObjID", "ObjType", "Capacity", "SubstrateCount", "LocationID", "Usage" },
        ["Substrate"] = new[] { "ObjID", "ObjType", "LotID", "SubstState", "SubstProcState" },
        ["ControlJob"] = new[] { "ObjID", "ObjType", "ProcessOrderMgmt" },
    };

    private static readonly HashSet<string> Writable = new() { "Carrier.Usage", "Substrate.LotID", "ControlJob.ProcessOrderMgmt" };

    private readonly object _gate = new(); // 아래 상태는 모두 이 잠금 안에서만 읽고 쓴다
    private readonly HsmsConnection _connection;
    private readonly Channel<SecsMessage> _outbox = Channel.CreateUnbounded<SecsMessage>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _disposed = new();
    private readonly Dictionary<uint, double> _constants = Constants.ToDictionary(c => c.Id, c => c.Default);
    private readonly HashSet<uint> _alarmsEnabled = AlarmDefs.Select(a => a.Id).ToHashSet();
    private readonly HashSet<uint> _alarmsSet = new();
    private readonly HashSet<uint> _eventsEnabled = EventDefs.Select(e => e.Id).ToHashSet();
    private readonly Dictionary<uint, uint[]> _reports = new();   // RPTID -> VID
    private readonly Dictionary<uint, List<uint>> _links = new(); // CEID -> RPTID
    private readonly Dictionary<uint, CancellationTokenSource> _traces = new(); // TRID
    private readonly Dictionary<string, Item> _programs = new()
    {
        ["PP001"] = Item.A("STEP1 TEMP=25 TIME=60;STEP2 TEMP=30 TIME=120"),
        ["PP002"] = Item.B(0x01, 0x02, 0x03, 0x04),
    };
    private readonly Dictionary<string, Item> _formattedPrograms = new();
    private readonly List<SimObject> _objects = new()
    {
        new("Carrier", "CARRIER-01", new() { ["Capacity"] = Item.U1(25), ["SubstrateCount"] = Item.U1(25), ["LocationID"] = Item.A("LP1"), ["Usage"] = Item.A("PRODUCT") }),
        new("Carrier", "CARRIER-02", new() { ["Capacity"] = Item.U1(25), ["SubstrateCount"] = Item.U1(13), ["LocationID"] = Item.A("LP2"), ["Usage"] = Item.A("DUMMY") }),
        new("Substrate", "W01", new() { ["LotID"] = Item.A("LOT001"), ["SubstState"] = Item.U1(0), ["SubstProcState"] = Item.U1(0) }),
        new("Substrate", "W02", new() { ["LotID"] = Item.A("LOT001"), ["SubstState"] = Item.U1(0), ["SubstProcState"] = Item.U1(0) }),
        new("Substrate", "W03", new() { ["LotID"] = Item.A("LOT001"), ["SubstState"] = Item.U1(0), ["SubstProcState"] = Item.U1(0) }),
    };
    private List<SecsMessage>? _afterReply; // 회신을 만드는 동안 생긴 보고 — 회신을 보낸 뒤에 보낸다
    private CancellationTokenSource? _process;
    private TimeSpan _clockOffset;
    private bool _communicating, _online = true;
    private byte _processState = Idle, _ppChangeStatus;
    private string _ppExecName = "PP001", _ppChangeName = "", _terminal = "";
    private uint _waferCount, _alarmId, _dataId;

    public VirtualEquipment(HsmsConnection connection)
    {
        _connection = connection;
        connection.StateChanged += OnStateChanged;
        _ = SendLoopAsync();
    }

    /// <summary>알람 (화면 목록용).</summary>
    public static IReadOnlyList<NamedId> Alarms { get; } = AlarmDefs.Select(a => new NamedId(a.Id, a.Name)).ToArray();

    /// <summary>수집 이벤트 (화면 목록용).</summary>
    public static IReadOnlyList<NamedId> Events { get; } = EventDefs.Select(e => new NamedId(e.Id, e.Name)).ToArray();

    /// <summary>상태가 바뀌었을 때 (백그라운드 스레드). 화면은 <see cref="Describe"/>로 다시 그린다.</summary>
    public event EventHandler? Changed;

    /// <summary>S1F13·S1F14로 통신이 확립됐는가 (E30 COMMUNICATING).</summary>
    public bool IsCommunicating { get { lock (_gate) return _communicating; } }

    /// <summary>
    /// 받은 1차 메시지에 회신한다. 모르는 메시지면 아무것도 하지 않고 false — 호출한 쪽이 직접 회신한다.
    /// 본문 형식이 틀리면 SxF0. HOST OFF-LINE(S1F15 뒤)이면 S1F13·S1F17 말고는 SxF0.
    /// </summary>
    public async Task<bool> HandleAsync(PrimaryMessageEventArgs e)
    {
        var after = new List<SecsMessage>();
        SecsMessage? reply;
        lock (_gate)
        {
            _afterReply = after;
            try { reply = Reply(e.Message); }
            finally { _afterReply = null; }
        }
        if (reply == null) return false;
        if (e.Message.ReplyExpected) await e.ReplyAsync(reply).ConfigureAwait(false);
        foreach (var message in after) _outbox.Writer.TryWrite(message);
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>모르는 메시지의 거절 (E5): 아는 Stream이면 S9F5, 아니면 S9F3. 본문은 받은 메시지의 헤더.</summary>
    public static SecsMessage Refuse(PrimaryMessageEventArgs e) =>
        new(9, (byte)(e.Message.Stream is 1 or 2 or 5 or 6 or 7 or 10 or 14 ? 5 : 3), false, Item.B(e.Header));

    /// <summary>알람 발생(true)·해제(false). 보고가 켜진 알람이면 S5F1을, 이어서 이벤트 AlarmSet(330)·AlarmCleared(331)를 보낸다.</summary>
    public void SetAlarm(uint alid, bool set)
    {
        if (!AlarmDefs.Any(a => a.Id == alid)) throw new ArgumentOutOfRangeException(nameof(alid), alid, "Unknown ALID");
        lock (_gate)
        {
            if (!(set ? _alarmsSet.Add(alid) : _alarmsSet.Remove(alid))) return; // 이미 그 상태
            _alarmId = alid;
            if (_alarmsEnabled.Contains(alid)) Report(new SecsMessage(5, 1, true, AlarmEntry(alid)));
            else Log.Debug($"알람 {alid} 보고 꺼짐 — S5F1 보내지 않음");
            Raise(set ? 330u : 331u);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>이벤트를 지금 값으로 보고한다 (S6F11). 보고가 꺼진 이벤트면 보내지 않는다.</summary>
    public void TriggerEvent(uint ceid)
    {
        if (!EventDefs.Any(e => e.Id == ceid)) throw new ArgumentOutOfRangeException(nameof(ceid), ceid, "Unknown CEID");
        lock (_gate) Raise(ceid);
    }

    /// <summary>화면에 보여줄 상태 요약 (여러 줄).</summary>
    public string Describe()
    {
        lock (_gate)
        {
            string process = _processState switch { Idle => "IDLE", Executing => "EXECUTING", _ => "PAUSED" };
            return string.Join(Environment.NewLine,
                $"통신 {(_communicating ? "확립" : "확립 전")} · {(_online ? "ONLINE REMOTE" : "HOST OFF-LINE")} · 공정 {process} ({_ppExecName}) · 웨이퍼 {_waferCount}",
                $"발생 중인 알람: {Join(_alarmsSet)} · 트레이스: {Join(_traces.Keys)}",
                $"리포트: {Join(_reports.Select(r => $"{r.Key}=[{string.Join(",", r.Value)}]"))} · 링크: {Join(_links.Where(l => l.Value.Count > 0).Select(l => $"{l.Key}->[{string.Join(",", l.Value)}]"))}",
                $"PP: {Join(_programs.Keys)} · 터미널: {(_terminal == "" ? "-" : _terminal)}");
        }
    }

    public void Dispose()
    {
        _connection.StateChanged -= OnStateChanged;
        _disposed.Cancel(); // 트레이스·공정 타이머·통신 확립 재시도가 멈춘다
        _outbox.Writer.TryComplete();
    }

    // 회신 메시지: null = 모르는 메시지. 본문 형식이 틀리면(아이템 수·포맷·범위) SxF0으로 거절한다.
    internal static SecsMessage? Answer(SecsMessage m, Func<SecsMessage, Item?> respond, ILog log)
    {
        try
        {
            return respond(m) is { } body ? new SecsMessage(m.Stream, (byte)(m.Function + 1), false, body) : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or OverflowException or FormatException or InvalidCastException)
        {
            log.Warn($"{m.Name} 본문 형식이 틀려 S{m.Stream}F0으로 거절: {ex.Message}");
            return new SecsMessage(m.Stream, 0, false);
        }
    }

    private SecsMessage? Reply(SecsMessage m)
    {
        if (_online || m.Name is "S1F13" or "S1F17") return Answer(m, Respond, Log);
        Log.Info($"{m.Name} -> S{m.Stream}F0 (HOST OFF-LINE)");
        return new SecsMessage(m.Stream, 0, false);
    }

    // 회신 본문 (SEMI E5). null = 모르는 메시지. 여러 값을 바꾸는 메시지는 모두 확인한 뒤에 바꾼다.
    private Item? Respond(SecsMessage m)
    {
        var body = m.Item ?? Item.L();
        switch (m.Stream, m.Function)
        {
            case (1, 1): return Item.L(Item.A(Mdln), Item.A(SoftRev));
            case (1, 3): return Item.L(Ids(body, StatusVariables.Select(v => v.Id)).Select(id => StatusVariables.Any(v => v.Id == id) ? Value(id)! : Item.L()));
            case (1, 11): return NameList(body, StatusVariables);
            case (1, 13):
                _communicating = true;
                return Item.L(Item.B(0), Item.L(Item.A(Mdln), Item.A(SoftRev)));
            case (1, 15) or (1, 17): return SetOnline(m.Function == 17);
            case (1, 21): return NameList(body, DataVariables);
            case (1, 23):
                return Item.L(Ids(body, EventDefs.Select(e => e.Id)).Select(id => Array.Find(EventDefs, e => e.Id == id) is { } ce
                    ? Item.L(Item.U4(id), Item.A(ce.Name), Item.L(ce.DataVariables.Select(v => Item.U4(v))))
                    : Item.L(Item.U4(id), Item.A(""), Item.L())));
            case (2, 13): return Item.L(Ids(body, Constants.Select(c => c.Id)).Select(id => _constants.ContainsKey(id) ? ConstantValue(id) : Item.L()));
            case (2, 15): return SetConstants(body);
            case (2, 17): return Item.A(Clock());
            case (2, 23): return InitializeTrace(body);
            case (2, 25): return body;
            case (2, 29):
                return Item.L(Ids(body, Constants.Select(c => c.Id)).Select(id => Array.Find(Constants, c => c.Id == id) is { } ec
                    ? Item.L(Item.U4(id), Item.A(ec.Name), Typed(ec.Format, ec.Min), Typed(ec.Format, ec.Max), Typed(ec.Format, ec.Default), Item.A(ec.Units))
                    : Item.L(Item.U4(id), Item.A(""), Item.A(""), Item.A(""), Item.A(""), Item.A(""))));
            case (2, 31): return SetClock(body.GetString());
            case (2, 33): return DefineReports(body[1]);
            case (2, 35): return LinkReports(body[1]);
            case (2, 37): return EnableEvents(body[0].GetValue<bool>(), body[1]);
            case (2, 41): return HostCommand(body[0].GetString(), body[1]);
            case (2, 49): return HostCommand(body[2].GetString(), body[3]);
            case (5, 3): return EnableAlarms((body[0].GetValue<byte>() & 0x80) != 0, body[1]);
            case (5, 5): return Item.L((body.Count == 0 ? AlarmDefs.Select(a => a.Id) : body.GetValues<uint>()).Select(AlarmEntry));
            case (5, 7): return Item.L(_alarmsEnabled.Order().Select(AlarmEntry));
            case (6, 15):
            {
                uint ceid = body.GetValue<uint>();
                return EventDefs.Any(e => e.Id == ceid) ? EventReport(ceid) : Item.L();
            }
            case (6, 19):
            {
                uint rptid = body.GetValue<uint>();
                return _reports.ContainsKey(rptid) ? ReportValues(rptid) : Item.L();
            }
            case (7, 1):
            {
                string ppid = body[0].GetString(); // PPGNT 0 = 보내도 됨, 1 = 이미 있음, 3 = 잘못된 PPID
                return Item.B(ppid.Length == 0 ? (byte)3 : _programs.ContainsKey(ppid) ? (byte)1 : (byte)0);
            }
            case (7, 3): return StoreProgram(body[0].GetString(), ProgramBody(body[1]));
            case (7, 5):
            {
                string ppid = body.GetString();
                return _programs.TryGetValue(ppid, out var program) ? Item.L(Item.A(ppid), program) : Item.L();
            }
            case (7, 17): return DeletePrograms(body);
            case (7, 19): return Item.L(_programs.Keys.Order(StringComparer.Ordinal).Select(Item.A));
            case (7, 23):
                _formattedPrograms[body[0].GetString()] = body;
                return Item.B(0);
            case (7, 25): return _formattedPrograms.TryGetValue(body.GetString(), out var formatted) ? formatted : Item.L();
            case (10, 3): return Display(body[0].GetValue<byte>(), body[1].GetString());
            case (10, 5): return Display(body[0].GetValue<byte>(), body[1].Items.Select(line => line.GetString()).ToArray());
            case (10, 9): return Display(0, body.GetString());
            case (14, 1): return GetAttributes(body);
            case (14, 3): return SetAttributes(body);
            case (14, 5):
            {
                var errors = new List<Item>();
                var types = IsEquipmentSpec(body.GetString(), errors) ? ObjectTypes.Keys.Select(Item.A) : Enumerable.Empty<Item>();
                return Item.L(Item.L(types), ObjectAck(errors));
            }
            case (14, 7): return GetAttributeNames(body);
            case (14, 9): return CreateObject(body);
            case (14, 11): return DeleteObject(body[0].GetString());
            default: return null;
        }
    }

    // S1F16 OFLACK 0 / S1F18 ONLACK 0 = 수락, 2 = 이미 ONLINE
    private Item SetOnline(bool online)
    {
        if (online == _online) return Item.B(2);
        _online = online;
        Log.Debug(online ? "ONLINE REMOTE" : "HOST OFF-LINE");
        if (online) Raise(300);
        return Item.B(0);
    }

    // S2F16 EAC 0 = 적용, 1 = 없는 ECID, 3 = 범위 밖이거나 형식이 다름. 하나라도 틀리면 아무것도 바꾸지 않는다.
    private Item SetConstants(Item body)
    {
        var changes = new List<(uint Id, double Value)>();
        foreach (var pair in body.Items)
        {
            uint id = pair[0].GetValue<uint>();
            if (Array.Find(Constants, c => c.Id == id) is not { } ec) return Item.B(1);
            if (pair[1].Format is SecsFormat.L or SecsFormat.A or SecsFormat.J or SecsFormat.C2 || pair[1].Count != 1) return Item.B(3);
            double value = pair[1].GetValue<double>();
            if (!(value >= ec.Min && value <= ec.Max) || (ec.Format != SecsFormat.F4 && value != Math.Floor(value))) return Item.B(3);
            changes.Add((id, value));
        }
        foreach (var (id, value) in changes) _constants[id] = value;
        return Item.B(0);
    }

    // S2F32 TIACK 0 = 적용, 1 = 형식 오류. TIME은 YYMMDDhhmmss 또는 YYYYMMDDhhmmsscc
    private Item SetClock(string time)
    {
        if (!DateTime.TryParseExact(time, time.Length == 12 ? "yyMMddHHmmss" : "yyyyMMddHHmmssff", CultureInfo.InvariantCulture, DateTimeStyles.None, out var clock))
            return Item.B(1);
        _clockOffset = clock - DateTime.Now;
        return Item.B(0);
    }

    // S2F24 TIAACK 0 = 시작(TOTSMP 0이면 중지), 3 = 잘못된 주기, 4 = 없는 SVID, 5 = 잘못된 REPGSZ
    private Item InitializeTrace(Item body)
    {
        uint trid = body[0].GetValue<uint>(), total = body[2].GetValue<uint>(), group = body[3].GetValue<uint>();
        var svids = body[4].Items.Select(i => i.GetValue<uint>()).ToArray();
        var period = Period(body[1].GetString());
        if (total > 0)
        {
            if (period == null) return Item.B(3);
            if (svids.Any(id => !StatusVariables.Any(v => v.Id == id))) return Item.B(4);
            if (group == 0 || group > total) return Item.B(5);
        }
        if (_traces.Remove(trid, out var old)) old.Cancel();
        if (total > 0)
        {
            var trace = _traces[trid] = CancellationTokenSource.CreateLinkedTokenSource(_disposed.Token);
            _ = TraceAsync(trid, period!.Value, total, group, svids, trace);
        }
        return Item.B(0);
    }

    // 주기마다 SV를 모아 REPGSZ개마다 S6F1 <L TRID SMPLN STIME <L SV...>>
    private async Task TraceAsync(uint trid, TimeSpan period, uint total, uint group, uint[] svids, CancellationTokenSource trace)
    {
        var values = new List<Item>();
        try
        {
            for (uint sample = 1; sample <= total; sample++)
            {
                await Task.Delay(period, trace.Token).ConfigureAwait(false);
                lock (_gate)
                {
                    values.AddRange(svids.Select(id => Value(id)!));
                    if (sample % group != 0 && sample != total) continue;
                    Report(new SecsMessage(6, 1, true, Item.L(Item.U4(trid), Item.U4(sample), Item.A(Clock()), Item.L(values))));
                    values.Clear();
                }
            }
            lock (_gate) if (_traces.GetValueOrDefault(trid) == trace) _traces.Remove(trid);
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException) { }
        finally { trace.Dispose(); } // 취소는 늘 잠금 안에서 _traces에서 뺀 뒤에 하므로 여기서 버려도 된다
    }

    // DSPER: hhmmss 또는 hhmmsscc (SEMI E5). 0이거나 형식이 틀리면 null
    private static TimeSpan? Period(string dsper)
    {
        if (dsper.Length is not (6 or 8) || !dsper.All(char.IsAsciiDigit)) return null;
        int Part(int index) => int.Parse(dsper.Substring(index * 2, 2), CultureInfo.InvariantCulture);
        var period = new TimeSpan(0, Part(0), Part(1), Part(2), dsper.Length == 8 ? Part(3) * 10 : 0);
        return period > TimeSpan.Zero ? period : null;
    }

    // S2F34 DRACK 0 = 적용, 3 = 이미 있는 RPTID, 4 = 없는 VID. 리포트 목록이 비면 전부, VID 목록이 비면 그 리포트를 지운다.
    private Item DefineReports(Item reports)
    {
        var defs = reports.Items.Select(r => (Id: r[0].GetValue<uint>(), Vids: r[1].Items.Select(v => v.GetValue<uint>()).ToArray())).ToArray();
        if (defs.Any(r => r.Vids.Length > 0 && _reports.ContainsKey(r.Id))) return Item.B(3);
        if (defs.Any(r => r.Vids.Any(vid => Value(vid) == null))) return Item.B(4);
        if (defs.Length == 0)
        {
            _reports.Clear();
            _links.Clear();
        }
        foreach (var (id, vids) in defs)
        {
            if (vids.Length > 0) _reports[id] = vids;
            else if (_reports.Remove(id)) foreach (var linked in _links.Values) linked.Remove(id);
        }
        return Item.B(0);
    }

    // S2F36 LRACK 0 = 적용, 3 = 이미 연결된 CEID, 4 = 없는 CEID, 5 = 없는 RPTID. RPTID 목록이 비면 연결을 끊는다.
    private Item LinkReports(Item links)
    {
        var defs = links.Items.Select(l => (Ceid: l[0].GetValue<uint>(), Rptids: l[1].Items.Select(r => r.GetValue<uint>()).ToList())).ToArray();
        if (defs.Any(l => !EventDefs.Any(e => e.Id == l.Ceid))) return Item.B(4);
        if (defs.Any(l => l.Rptids.Any(r => !_reports.ContainsKey(r)))) return Item.B(5);
        if (defs.Any(l => l.Rptids.Count > 0 && _links.GetValueOrDefault(l.Ceid)?.Count > 0)) return Item.B(3);
        foreach (var (ceid, rptids) in defs) _links[ceid] = rptids;
        return Item.B(0);
    }

    // S2F38 ERACK 0 = 적용, 1 = 없는 CEID. CEID 목록이 비면 전체
    private Item EnableEvents(bool enable, Item ceids)
    {
        var ids = Ids(ceids, EventDefs.Select(e => e.Id)).ToArray();
        if (ids.Any(id => !EventDefs.Any(e => e.Id == id))) return Item.B(1);
        if (enable) _eventsEnabled.UnionWith(ids);
        else _eventsEnabled.ExceptWith(ids);
        return Item.B(0);
    }

    // S2F42·S2F50 <L HCACK <L <L CPNAME CPACK>...>>
    // HCACK 0 = 완료, 1 = 없는 명령, 2 = 지금은 할 수 없음, 3 = 파라미터 오류, 4 = 수락(끝나면 이벤트로 알림), 5 = 이미 그 상태
    private Item HostCommand(string command, Item parameters)
    {
        var bad = new List<Item>();
        int hcack = (command, _processState) switch
        {
            ("START", Idle) => StartProcess(),
            ("PAUSE", Executing) => SetProcess(Paused, 311),
            ("RESUME", Paused) => SetProcess(Executing, 312),
            ("STOP" or "ABORT", Executing or Paused) => StopProcess(command == "STOP" ? 313u : 314u),
            ("START", Executing) or ("PAUSE", Paused) or ("RESUME", Executing) or ("STOP" or "ABORT", Idle) => 5,
            ("PP-SELECT", Idle) => SelectProgram(parameters, bad),
            ("START" or "PAUSE" or "RESUME" or "PP-SELECT", _) => 2,
            _ => 1,
        };
        return Item.L(Item.B((byte)hcack), Item.L(bad));
    }

    // CPACK 1 = 없는 CPNAME, 2 = 없는 PPID, 3 = 값 형식이 틀림
    private int SelectProgram(Item parameters, List<Item> bad)
    {
        string? ppid = null;
        foreach (var parameter in parameters.Items)
        {
            string name = parameter[0].GetString();
            var value = parameter[1];
            int cpack = name != "PPID" ? 1 : value.Format != SecsFormat.A ? 3 : _programs.ContainsKey(value.GetString()) ? 0 : 2;
            if (cpack == 0) ppid = value.GetString();
            else bad.Add(Item.L(Item.A(name), Item.B((byte)cpack)));
        }
        if (bad.Count > 0 || ppid == null) return 3;
        _ppExecName = ppid;
        Raise(320);
        return 0;
    }

    private int StartProcess()
    {
        _processState = Executing;
        _process = CancellationTokenSource.CreateLinkedTokenSource(_disposed.Token);
        _ = RunProcessAsync(_process, TimeSpan.FromSeconds(_constants[203]));
        Raise(310);
        return 4;
    }

    private int SetProcess(byte state, uint ceid)
    {
        _processState = state;
        Raise(ceid);
        return 0;
    }

    private int StopProcess(uint ceid)
    {
        _process?.Cancel();
        _process = null;
        return SetProcess(Idle, ceid);
    }

    // 공정은 EC 203초(PAUSED 동안은 세지 않음) 뒤 끝나고 ProcessCompleted를 보낸다
    private async Task RunProcessAsync(CancellationTokenSource run, TimeSpan left)
    {
        var tick = TimeSpan.FromMilliseconds(100);
        try
        {
            while (left > TimeSpan.Zero)
            {
                await Task.Delay(tick, run.Token).ConfigureAwait(false);
                lock (_gate) if (_processState == Executing) left -= tick;
            }
            lock (_gate)
            {
                if (run.IsCancellationRequested) return; // 막 STOP·ABORT됐다
                _process = null;
                _waferCount++;
                SetProcess(Idle, 315);
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException) { }
        finally { run.Dispose(); } // 취소는 잠금 안에서 _process를 비우기 전에만 하므로 여기서 버려도 된다
    }

    // S5F4 ACKC5 0 = 적용, 1 = 없는 ALID. ALID가 비면(<U4>) 전체
    private Item EnableAlarms(bool enable, Item alid)
    {
        var ids = alid.Count == 0 ? AlarmDefs.Select(a => a.Id).ToArray() : new[] { alid.GetValue<uint>() };
        if (ids.Any(id => !AlarmDefs.Any(a => a.Id == id))) return Item.B(1);
        if (enable) _alarmsEnabled.UnionWith(ids);
        else _alarmsEnabled.ExceptWith(ids);
        return Item.B(0);
    }

    // <L ALCD ALID ALTX>. ALCD = 0x80(발생 중) | 분류
    private Item AlarmEntry(uint alid) => Array.Find(AlarmDefs, a => a.Id == alid) is { } alarm
        ? Item.L(Item.B((byte)(_alarmsSet.Contains(alid) ? 0x80 | alarm.Category : alarm.Category)), Item.U4(alid), Item.A(alarm.Name))
        : Item.L(Item.B(), Item.U4(alid), Item.A(""));

    // PPBODY (SEMI E5): B, A, 정수 배열(I1~I8, U1~U8). 그 밖(L, BOOLEAN, J, F4, F8)은 본문 형식 오류라 S7F0. 가상 호스트도 쓴다.
    internal static Item ProgramBody(Item body) =>
        body.Format is SecsFormat.B or SecsFormat.A or SecsFormat.I1 or SecsFormat.I2 or SecsFormat.I4 or SecsFormat.I8
            or SecsFormat.U1 or SecsFormat.U2 or SecsFormat.U4 or SecsFormat.U8
            ? body
            : throw new FormatException($"PPBODY must be B, A, I or U, not {body.Format}");

    // S7F4 ACKC7 0 = 수락, 1 = 실행 중인 PP라 바꿀 수 없음
    private Item StoreProgram(string ppid, Item program)
    {
        if (ppid == _ppExecName && _processState != Idle) return Item.B(1);
        _ppChangeStatus = _programs.ContainsKey(ppid) ? (byte)2 : (byte)1; // DV 101: 1 = 생성, 2 = 수정, 3 = 삭제
        _ppChangeName = ppid;
        _programs[ppid] = program;
        Raise(321);
        return Item.B(0);
    }

    // S7F18 ACKC7 0 = 삭제, 1 = 실행 중인 PP, 4 = 없는 PPID. 목록이 비면 전부. 하나라도 틀리면 지우지 않는다.
    private Item DeletePrograms(Item ppids)
    {
        var ids = ppids.Count == 0 ? _programs.Keys.ToArray() : ppids.Items.Select(i => i.GetString()).ToArray();
        if (ids.Any(id => !_programs.ContainsKey(id))) return Item.B(4);
        if (_processState != Idle && ids.Contains(_ppExecName)) return Item.B(1);
        foreach (var id in ids)
        {
            _programs.Remove(id);
            _ppChangeName = id;
            _ppChangeStatus = 3;
            Raise(321);
        }
        return Item.B(0);
    }

    // S10F4·F6·F10 ACKC10 0 = 표시함, 2 = 없는 터미널 (TID 0·1만 있다)
    private Item Display(byte tid, params string[] lines)
    {
        if (tid > 1) return Item.B(2);
        _terminal = string.Join(" / ", lines);
        Log.Debug($"터미널 {tid}: {_terminal}");
        return Item.B(0);
    }

    // S14F2 <L <L <L OBJID <L <L ATTRID ATTRDATA>...>>...> <L OBJACK <L <L ERRCODE ERRTEXT>...>>>
    private Item GetAttributes(Item body)
    {
        var errors = new List<Item>();
        var found = new List<Item>();
        if (FindObjects(body, errors) is { } objects)
        {
            var schema = ObjectTypes[body[1].GetString()];
            var filters = new List<(string Name, Item Data, byte Reln)>();
            foreach (var filter in body[3].Items)
            {
                string name = filter[0].GetString();
                byte reln = filter[2].GetValue<byte>();
                if (!schema.Contains(name)) errors.Add(Error(4, $"Unknown attribute {name}"));
                else if (reln > 5) errors.Add(Error(14, $"ATTRRELN {reln} is not supported"));
                else filters.Add((name, filter[1], reln));
            }
            var names = Requested(schema, body[4], errors);
            foreach (var obj in objects.Where(o => filters.All(f => Matches(o.Get(f.Name), f.Data, f.Reln))))
                found.Add(Item.L(Item.A(obj.Id), Item.L(names.Select(name => Item.L(Item.A(name), obj.Get(name))))));
        }
        return Item.L(Item.L(found), ObjectAck(errors));
    }

    // S14F4 (S14F2와 같은 구조). ERRCODE 4 = 모르는 속성, 5 = 읽기 전용, 7 = 값 형식이 다름. 하나라도 틀리면 아무것도 바꾸지 않는다.
    private Item SetAttributes(Item body)
    {
        var errors = new List<Item>();
        var changed = new List<Item>();
        if (FindObjects(body, errors) is { } objects)
        {
            string type = body[1].GetString();
            var changes = body[3].Items.Select(a => (Name: a[0].GetString(), Value: a[1])).ToArray();
            foreach (var (name, value) in changes)
            {
                if (!ObjectTypes[type].Contains(name)) errors.Add(Error(4, $"Unknown attribute {name}"));
                else if (!Writable.Contains($"{type}.{name}")) errors.Add(Error(5, $"{name} is read-only"));
                else if (objects.Any(o => o.Values[name].Format != value.Format)) errors.Add(Error(7, $"Invalid value for {name}"));
            }
            if (errors.Count == 0)
                foreach (var obj in objects)
                {
                    foreach (var (name, value) in changes) obj.Values[name] = value;
                    changed.Add(Item.L(Item.A(obj.Id), Item.L(changes.Select(c => Item.L(Item.A(c.Name), c.Value)))));
                }
        }
        return Item.L(Item.L(changed), ObjectAck(errors));
    }

    // S14F8 <L <L <L OBJTYPE <L ATTRID...>>...> <L OBJACK errors>>. 종류 목록이 비면 전체
    private Item GetAttributeNames(Item body)
    {
        var errors = new List<Item>();
        var result = new List<Item>();
        if (IsEquipmentSpec(body[0].GetString(), errors))
            foreach (string type in body[1].Count == 0 ? ObjectTypes.Keys : body[1].Items.Select(t => t.GetString()))
            {
                if (ObjectTypes.TryGetValue(type, out var names)) result.Add(Item.L(Item.A(type), Item.L(names.Select(Item.A))));
                else errors.Add(Error(2, $"Unknown object type {type}"));
            }
        return Item.L(Item.L(result), ObjectAck(errors));
    }

    // S14F10 <L OBJSPEC <L <L ATTRID ATTRDATA>...> <L OBJACK errors>>. ControlJob만 만들 수 있고 ObjID가 꼭 있어야 한다.
    private Item CreateObject(Item body)
    {
        var errors = new List<Item>();
        string type = body[1].GetString();
        var attributes = body[2].Items.Select(a => (Name: a[0].GetString(), Value: a[1])).ToArray();
        string? id = attributes.FirstOrDefault(a => a.Name == "ObjID").Value?.GetString();
        var values = new Dictionary<string, Item> { ["ProcessOrderMgmt"] = Item.U1(1) };
        if (IsEquipmentSpec(body[0].GetString(), errors))
        {
            if (type != "ControlJob") errors.Add(Error(ObjectTypes.ContainsKey(type) ? 14u : 2u, $"Cannot create {type}"));
            else if (string.IsNullOrEmpty(id)) errors.Add(Error(13, "ObjID is required"));
            else if (_objects.Any(o => o.Type == type && o.Id == id)) errors.Add(Error(11, $"{type} {id} already exists"));
            foreach (var (name, value) in attributes.Where(a => a.Name != "ObjID"))
            {
                if (!values.TryGetValue(name, out var initial)) errors.Add(Error(4, $"Unknown attribute {name}"));
                else if (value.Format != initial.Format) errors.Add(Error(7, $"Invalid value for {name}"));
                else values[name] = value;
            }
        }
        if (errors.Count > 0) return Item.L(Item.A(""), Item.L(), ObjectAck(errors));
        var created = new SimObject(type, id!, values);
        _objects.Add(created);
        return Item.L(Item.A($"{type}:{id}"), Item.L(ObjectTypes[type].Select(name => Item.L(Item.A(name), created.Get(name)))), ObjectAck(errors));
    }

    // S14F12 <L OBJACK errors>. OBJSPEC은 "종류:ID" (예: ControlJob:CJ-001)
    private Item DeleteObject(string spec)
    {
        var errors = new List<Item>();
        int colon = spec.IndexOf(':');
        var obj = colon < 0 ? null : _objects.Find(o => o.Type == spec[..colon] && o.Id == spec[(colon + 1)..]);
        if (obj == null) errors.Add(Error(3, $"Unknown object {spec}"));
        else if (obj.Type != "ControlJob") errors.Add(Error(14, $"Cannot delete {obj.Type}"));
        else _objects.Remove(obj);
        return ObjectAck(errors);
    }

    // body: [0] OBJSPEC, [1] OBJTYPE, [2] OBJID 목록 (비면 그 종류 전부). OBJSPEC·OBJTYPE이 틀리면 null
    private List<SimObject>? FindObjects(Item body, List<Item> errors)
    {
        string type = body[1].GetString();
        if (!IsEquipmentSpec(body[0].GetString(), errors)) return null;
        if (!ObjectTypes.ContainsKey(type))
        {
            errors.Add(Error(2, $"Unknown object type {type}"));
            return null;
        }
        var ofType = _objects.FindAll(o => o.Type == type);
        if (body[2].Count == 0) return ofType;
        var found = new List<SimObject>();
        foreach (string id in body[2].Items.Select(i => i.GetString()))
        {
            if (ofType.Find(o => o.Id == id) is { } obj) found.Add(obj);
            else errors.Add(Error(3, $"Unknown {type} {id}"));
        }
        return found;
    }

    // 이 장비는 OBJSPEC ""(장비 자신) 아래의 오브젝트만 가진다
    private static bool IsEquipmentSpec(string spec, List<Item> errors)
    {
        if (spec.Length == 0) return true;
        errors.Add(Error(1, $"Unknown object specifier {spec}"));
        return false;
    }

    // 요청한 속성 이름 (비면 전부). 모르는 이름은 오류로 알리고 뺀다.
    private static List<string> Requested(string[] schema, Item names, List<Item> errors)
    {
        if (names.Count == 0) return schema.ToList();
        var known = new List<string>();
        foreach (string name in names.Items.Select(n => n.GetString()))
        {
            if (schema.Contains(name)) known.Add(name);
            else errors.Add(Error(4, $"Unknown attribute {name}"));
        }
        return known;
    }

    // ATTRRELN 0 = 같음, 1 = 다름, 2 = 작음, 3 = 작거나 같음, 4 = 큼, 5 = 크거나 같음. 글자는 글자끼리, 숫자는 숫자끼리 비교한다.
    private static bool Matches(Item value, Item data, byte reln)
    {
        int order = value.Format is SecsFormat.A or SecsFormat.J or SecsFormat.C2
            ? string.CompareOrdinal(value.GetString(), data.GetString())
            : value.GetValue<double>().CompareTo(data.GetValue<double>());
        return reln switch { 0 => order == 0, 1 => order != 0, 2 => order < 0, 3 => order <= 0, 4 => order > 0, _ => order >= 0 };
    }

    private static Item Error(uint code, string text) => Item.L(Item.U4(code), Item.A(text));

    // <L OBJACK <L <L ERRCODE ERRTEXT>...>>. OBJACK 0 = 성공, 1 = 오류 있음
    private static Item ObjectAck(List<Item> errors) => Item.L(Item.U1(errors.Count == 0 ? (byte)0 : (byte)1), Item.L(errors));

    // 장비가 먼저 보내는 보고 (S5F1, S6F1, S6F11). GEM은 통신이 확립되고 ONLINE일 때만 보낸다 — 스풀링은 하지 않는다.
    private void Report(SecsMessage message)
    {
        string? blocked = _connection.State != HsmsState.Selected ? "연결 안 됨" : !_communicating ? "통신 확립 전" : !_online ? "HOST OFF-LINE" : null;
        if (blocked != null) Log.Debug($"{message.Name} 보내지 않음 — {blocked}");
        else if (_afterReply != null) _afterReply.Add(message);
        else _outbox.Writer.TryWrite(message);
    }

    private void Raise(uint ceid)
    {
        if (_eventsEnabled.Contains(ceid)) Report(new SecsMessage(6, 11, true, EventReport(ceid)));
        else Log.Debug($"이벤트 {ceid} 보고 꺼짐 — S6F11 보내지 않음");
    }

    // S6F11·S6F16 본문 <L DATAID CEID <L <L RPTID <L V...>>...>>
    private Item EventReport(uint ceid) => Item.L(Item.U4(++_dataId), Item.U4(ceid),
        Item.L(_links.GetValueOrDefault(ceid, new List<uint>()).Select(rptid => Item.L(Item.U4(rptid), ReportValues(rptid)))));

    private Item ReportValues(uint rptid) => Item.L(_reports[rptid].Select(vid => Value(vid)!));

    // SV·DV·EC 값. 모르는 VID면 null
    private Item? Value(uint vid) => vid switch
    {
        1 => Item.A(Clock()),
        2 => Item.U1(_online ? (byte)5 : (byte)3), // E30 CONTROLSTATE 5 = ONLINE REMOTE, 3 = HOST OFF-LINE
        3 => Item.U1(_processState),
        4 => Item.A(_ppExecName),
        5 => Item.L(_alarmsEnabled.Order().Select(id => Item.U4(id))),
        6 => Item.L(_alarmsSet.Order().Select(id => Item.U4(id))),
        7 => Item.L(_eventsEnabled.Order().Select(id => Item.U4(id))),
        8 => Item.F4((float)(_constants[202] + Random.Shared.NextDouble() - 0.5)), // 설정 온도 ± 0.5
        9 => Item.F4(_processState == Idle ? 760f : 0.05f),
        10 => Item.U4(_waferCount),
        100 => Item.A(_ppChangeName),
        101 => Item.U1(_ppChangeStatus),
        102 => Item.U4(_alarmId),
        _ => _constants.ContainsKey(vid) ? ConstantValue(vid) : null,
    };

    private Item ConstantValue(uint ecid) => Typed(Array.Find(Constants, c => c.Id == ecid)!.Format, _constants[ecid]);

    private static Item Typed(SecsFormat format, double value) => format switch
    {
        SecsFormat.U1 => Item.U1((byte)value),
        SecsFormat.U2 => Item.U2((ushort)value),
        SecsFormat.U4 => Item.U4((uint)value),
        _ => Item.F4((float)value),
    };

    // EC 200 TimeFormat: 0 = YYMMDDhhmmss, 1 = YYYYMMDDhhmmsscc
    private string Clock() => (DateTime.Now + _clockOffset).ToString(_constants[200] == 0 ? "yyMMddHHmmss" : "yyyyMMddHHmmssff", CultureInfo.InvariantCulture);

    // 요청한 ID 목록 — 빈 <L>이면 전체
    private static IEnumerable<uint> Ids(Item list, IEnumerable<uint> all) => list.Count == 0 ? all : list.Items.Select(i => i.GetValue<uint>());

    // S1F12·S1F22 <L <L ID NAME UNITS>...>. 모르는 ID는 이름·단위가 빈 문자열
    private static Item NameList(Item body, VariableDef[] variables) => Item.L(Ids(body, variables.Select(v => v.Id)).Select(id =>
        Array.Find(variables, v => v.Id == id) is { } variable
            ? Item.L(Item.U4(id), Item.A(variable.Name), Item.A(variable.Units))
            : Item.L(Item.U4(id), Item.A(""), Item.A(""))));

    private static string Join<T>(IEnumerable<T> values) => values.Any() ? string.Join(", ", values) : "-";

    private void OnStateChanged(object? sender, HsmsState state)
    {
        lock (_gate)
        {
            _communicating = false; // 연결이 바뀌면 통신 확립부터 다시 (E30)
            foreach (var trace in _traces.Values) trace.Cancel();
            _traces.Clear();
        }
        if (state == HsmsState.Selected) _ = EstablishAsync();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // E30 통신 확립: COMMACK 0이 올 때까지 S1F13을 EC 201초마다 다시 보낸다
    private async Task EstablishAsync()
    {
        var request = new SecsMessage(1, 13, true, Item.L(Item.A(Mdln), Item.A(SoftRev)));
        while (_connection.State == HsmsState.Selected && !IsCommunicating && !_disposed.IsCancellationRequested)
        {
            try
            {
                var reply = await _connection.SendAsync(request).ConfigureAwait(false);
                if (reply?.Item?[0].GetValue<byte>() == 0)
                {
                    lock (_gate) _communicating = true;
                    Log.Debug("통신 확립 (S1F14 COMMACK 0)");
                    Changed?.Invoke(this, EventArgs.Empty);
                    return;
                }
                Log.Debug($"S1F13에 {reply?.Name ?? "회신 없음"} — 다시 보낸다");
            }
            catch (Exception ex) { Log.Debug($"S1F13 실패: {ex.Message}"); }
            double retry;
            lock (_gate) retry = _constants[201];
            try { await Task.Delay(TimeSpan.FromSeconds(retry), _disposed.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    // 보고는 하나씩 보내고 회신(T3)까지 기다린다 — 순서가 섞이지 않게
    private async Task SendLoopAsync()
    {
        await foreach (var message in _outbox.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try { await _connection.SendAsync(message).ConfigureAwait(false); }
            catch (Exception ex) { if (!_disposed.IsCancellationRequested) Log.Warn($"{message.Name} 보내기 실패: {ex.Message}"); }
        }
    }

    private sealed record VariableDef(uint Id, string Name, string Units);

    private sealed record ConstantDef(uint Id, string Name, SecsFormat Format, double Min, double Max, double Default, string Units);

    private sealed record EventDef(uint Id, string Name, params uint[] DataVariables);

    private sealed record AlarmDef(uint Id, string Name, byte Category);

    private sealed record SimObject(string Type, string Id, Dictionary<string, Item> Values)
    {
        public Item Get(string attribute) => attribute switch { "ObjID" => Item.A(Id), "ObjType" => Item.A(Type), _ => Values[attribute] };
    }
}

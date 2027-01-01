using System.Diagnostics;
using System.Globalization;
using System.Threading.Channels;
using log4net;
using SecsGem.Simulation.Lots;
using SecsGem.Simulation.Scenarios;

namespace SecsGem.Simulation;

/// <summary>ID와 이름 (화면의 알람·이벤트 목록용).</summary>
public sealed record NamedId(uint Id, string Name)
{
    public override string ToString() => $"{Id}  {Name}";
}

/// <summary>
/// 가상 장비: SEMI E30 GEM 장비의 동작. 무엇을 가졌고 명령에 무엇을 하는지는 <see cref="EquipmentModel"/>에 적힌 대로다.
/// 받은 표준 1차 메시지에는 <see cref="HandleAsync"/>로 회신하고, 연결되면 S1F13으로 통신을 확립한 뒤
/// 상태가 바뀔 때 S6F11(이벤트)·S5F1(알람)·S6F1(트레이스)을 스스로 보낸다.
/// 상태는 메모리에만 있고, 연결이 끊기거나 멈췄다 다시 시작해도 남는다.
/// </summary>
public sealed class VirtualEquipment : IDisposable
{
    private const int MaxSteps = 10000; // 기다리지 않고 이어서 하는 단계 수. 넘으면 잘못 적은 되풀이로 본다

    private static readonly ILog Log = LogManager.GetLogger(typeof(VirtualEquipment));
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(100);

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
    private readonly Channel<Outgoing> _outbox = Channel.CreateUnbounded<Outgoing>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _disposed = new();

    // 모델과, 거기서 찾는 표
    private EquipmentModel _model = new();
    private Dictionary<uint, VariableModel> _variables = new();
    private Dictionary<VariableUse, VariableModel> _uses = new();
    private Dictionary<uint, EventModel> _events = new();
    private Dictionary<uint, AlarmModel> _alarms = new();
    private Dictionary<string, CommandModel> _commands = new();

    private readonly Dictionary<uint, Item> _values = new();   // VID -> 지금 값
    private readonly Dictionary<uint, Item> _previous = new(); // VID -> 바뀌기 전의 값
    private readonly HashSet<uint> _alarmsEnabled = new(), _alarmsSet = new(), _eventsEnabled = new();
    private readonly Dictionary<uint, uint[]> _reports = new();   // RPTID -> VID
    private readonly Dictionary<uint, List<uint>> _links = new(); // CEID -> RPTID
    private readonly HashSet<uint> _ownReports = new(), _ownLinks = new(); // 호스트가 정한 것이 아니라 모델에서 온 RPTID와 CEID
    private readonly Dictionary<string, CancellationTokenSource> _traces = new(); // TRID
    private readonly Dictionary<string, Item> _programs = new(), _formattedPrograms = new();
    private readonly List<SimObject> _objects = new();
    private readonly HashSet<Run> _runs = new(); // 기다리는 중인 명령들
    private Run? _process; // 그중 작업 (시작 명령). 한 번에 하나다
    private bool _paused;
    private List<Outgoing>? _afterReply; // 회신을 만드는 동안 생긴 보고 — 회신을 보낸 뒤에 보낸다
    private TimeSpan _clockOffset;
    private bool _communicating, _remote;
    private ControlState _control;
    private int _attempt; // S1F1을 보낸 차례. 새로 보내면 앞의 회신은 보지 않는다
    private string _recipe = "", _terminal = "";
    private uint _dataId;

    /// <param name="connection">장비 쪽 연결. 멈췄다 다시 시작해도 되고, 받은 메시지는 부르는 쪽이 <see cref="HandleAsync"/>로 준다.</param>
    /// <param name="model">어떤 장비인지. <see cref="EquipmentModel.Problems"/>가 비어 있어야 한다. 없으면 <see cref="EquipmentModel.Simulator"/>.</param>
    public VirtualEquipment(HsmsConnection connection, EquipmentModel? model = null)
    {
        _connection = connection;
        Clear();
        Apply(model ?? EquipmentModel.Simulator(), new EquipmentModel());
        (_control, _remote) = (_model.Start, _model.Start != ControlState.OnlineLocal);
        connection.StateChanged += OnStateChanged;
        _ = SendLoopAsync();
    }

    /// <summary>시뮬레이터 장비의 알람 (화면 목록용).</summary>
    public static IReadOnlyList<NamedId> Alarms { get; } = EquipmentModel.Simulator().Alarms.Select(a => new NamedId(a.Alid, a.Text)).ToArray();

    /// <summary>시뮬레이터 장비의 수집 이벤트 (화면 목록용).</summary>
    public static IReadOnlyList<NamedId> Events { get; } = EquipmentModel.Simulator().Events.Select(e => new NamedId(e.Ceid, e.Name)).ToArray();

    /// <summary>상태가 바뀌었을 때 (백그라운드 스레드일 수 있다). 화면은 <see cref="Describe"/>로 다시 그린다.</summary>
    public event EventHandler? Changed;

    /// <summary>호스트가 단말에 보낸 글 (S10F3, S10F5, S10F9). 백그라운드 스레드에서 온다.</summary>
    public event Action<string>? TerminalMessage;

    /// <summary>S2F41을 대신 처리한다: &lt;L RCMD &lt;L &lt;L CPNAME CPVAL&gt;...&gt;&gt;를 받아 HCACK을 돌려준다. ON-LINE REMOTE이고 아는 명령과 파라미터일 때만 부른다.</summary>
    public Func<Item, byte>? Command { get; set; }

    /// <summary>S1F13·S1F14로 통신이 확립됐는가 (E30 COMMUNICATING).</summary>
    public bool IsCommunicating { get { lock (_gate) return _communicating; } }

    public ControlState Control { get { lock (_gate) return _control; } }

    public bool IsOnline { get { lock (_gate) return IsOnlineState(_control); } }

    /// <summary>조작자의 LOCAL과 REMOTE 전환. OFF-LINE일 때 바꾸면 다음 ON-LINE부터 그렇게 된다.</summary>
    public bool IsRemote
    {
        get { lock (_gate) return _remote; }
        set
        {
            lock (_gate)
            {
                _remote = value;
                if (IsOnlineState(_control)) SetControl(OnlineState);
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private ControlState OnlineState => _remote ? ControlState.OnlineRemote : ControlState.OnlineLocal;

    // 로그에 여러 장비가 섞이므로 앞에 이름을 쓴다
    private string Tag => _model.Name.Length > 0 ? $"[{_model.Name}] " : "";

    // ---------- 호스트 ----------

    /// <summary>
    /// 받은 1차 메시지에 회신한다. 모르는 메시지면 아무것도 하지 않고 false — 호출한 쪽이 직접 회신한다.
    /// 본문 형식이 틀리면 S9F7(또는 SxF0). OFF-LINE이면 S1F13·S1F17 말고는 SxF0.
    /// </summary>
    public async Task<bool> HandleAsync(PrimaryMessageEventArgs e)
    {
        var after = new List<Outgoing>();
        SecsMessage? reply;
        ReplyRule? rule;
        lock (_gate)
        {
            rule = _model.Replies.Find(r => !r.Off && ScenarioText.TryParseName(r.Message, out byte stream, out byte function) && (stream, function) == (e.Message.Stream, e.Message.Function));
            _afterReply = after;
            try { reply = rule == null ? Reply(e.Message, e.Header) : null; }
            finally { _afterReply = null; }
        }
        if (rule != null) return await FollowAsync(rule, e).ConfigureAwait(false);
        if (reply == null) return false;
        try
        {
            if (reply.Stream == 9) await _connection.SendAsync(reply).ConfigureAwait(false);
            else if (e.Message.ReplyExpected) await e.ReplyAsync(reply).ConfigureAwait(false);
        }
        finally { foreach (var message in after) _outbox.Writer.TryWrite(message); }
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>모르는 메시지의 거절 (E5): 아는 Stream이면 S9F5, 아니면 S9F3. 본문은 받은 메시지의 헤더.</summary>
    public static SecsMessage Refuse(PrimaryMessageEventArgs e) =>
        new(9, (byte)(e.Message.Stream is 1 or 2 or 5 or 6 or 7 or 10 or 14 ? 5 : 3), false, Item.B(e.Header));

    // ---------- 조작자 ----------

    /// <summary>ON-LINE으로: S1F1을 보내 S1F2가 오면 된다. 통신이 아직 확립되지 않았으면 확립된 다음에 보낸다.</summary>
    public void GoOnline()
    {
        lock (_gate)
        {
            if (IsOnlineState(_control)) return;
            SetControl(ControlState.AttemptOnline);
            TryOnline();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>EQUIPMENT OFF-LINE으로. 호스트는 되돌릴 수 없다 (S1F18 ONLACK 1).</summary>
    public void GoOffline()
    {
        lock (_gate) SetControl(ControlState.EquipmentOffline);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>명령을 장비에서 직접 한다. LOCAL이나 OFF-LINE이어도 된다. 호스트가 보냈을 때와 같은 HCACK을 돌려준다.</summary>
    public byte Start(string command, IReadOnlyDictionary<string, string>? parameters = null)
    {
        byte hcack;
        lock (_gate) hcack = Execute(command, (parameters ?? new Dictionary<string, string>()).Select(p => (p.Key, Text(p.Value))).ToList(), new());
        Log.Info($"{Tag}장비에서 {command} → {hcack}");
        Changed?.Invoke(this, EventArgs.Empty);
        return hcack;
    }

    /// <summary>알람 발생(true)·해제(false). 보고가 켜진 알람이면 S5F1을, 이어서 알람을 보는 이벤트를 보낸다.</summary>
    public void SetAlarm(uint alid, bool set)
    {
        lock (_gate)
        {
            if (!_alarms.ContainsKey(alid)) throw new ArgumentOutOfRangeException(nameof(alid), alid, "Unknown ALID");
            ChangeAlarm(alid, set);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>이벤트를 지금 값으로 보고한다 (S6F11). 보고가 꺼진 이벤트면 보내지 않는다.</summary>
    public void TriggerEvent(uint ceid)
    {
        lock (_gate)
        {
            if (!_events.ContainsKey(ceid)) throw new ArgumentOutOfRangeException(nameof(ceid), ceid, "Unknown CEID");
            Raise(ceid);
        }
    }

    /// <summary>변수들에 값을 넣고 이벤트를 보고한다. 보고하지 않았거나 회신을 받지 못했으면 null.</summary>
    public async Task<SecsMessage?> ReportAsync(uint ceid, IReadOnlyDictionary<uint, Item> values)
    {
        Outgoing? sent;
        lock (_gate)
        {
            foreach (var (vid, value) in values)
                if (_variables.TryGetValue(vid, out var variable)) SetVariable(variable, value);
            sent = Raise(ceid);
        }
        return sent == null ? null : await sent.Reply.Task.ConfigureAwait(false);
    }

    /// <summary>1차 메시지를 보내고 회신을 받는다. 보내지 못했거나 회신을 받지 못했으면 null이고 까닭은 로그에 있다.</summary>
    public async Task<SecsMessage?> SendAsync(SecsMessage message)
    {
        try { return await _connection.SendAsync(message).ConfigureAwait(false); }
        catch (Exception ex)
        {
            Log.Warn($"{Tag}{message.Name} 보내기 실패: {ex.Message}");
            return null;
        }
    }

    /// <summary>호스트에 글을 보낸다 (S10F1). 지금 보낼 수 없으면 false.</summary>
    public bool SendTerminal(string text)
    {
        lock (_gate) return Report(new SecsMessage(10, 1, true, Item.L(Item.B(0), Text(text)))) != null;
    }

    // ---------- 모델과 지금 상태 ----------

    /// <summary>
    /// 장비를 고친 대로 바꾼다. <see cref="EquipmentModel.Problems"/>가 비어 있어야 한다.
    /// 고치지 않은 것은 지금 값과 호스트가 정한 리포트를 그대로 두고, 새로 넣거나 고친 것만 처음 상태로 한다. 하고 있던 명령은 그대로 끝까지 한다.
    /// </summary>
    public void Load(EquipmentModel model)
    {
        lock (_gate) Apply(model, _model);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>전원을 껐다 켠 것처럼 모두 처음 상태로 한다: 값, 알람, 레시피, 호스트가 정한 리포트, Control State. 연결은 그대로 둔다.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            var model = _model;
            Clear();
            Apply(model, new EquipmentModel());
            _remote = model.Start != ControlState.OnlineLocal;
            SetControl(model.Start);
            TryOnline();
        }
        Log.Info($"{Tag}처음 상태로");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>변수의 지금 값 (글자). 흔들림은 넣지 않는다. 없는 VID면 빈 글자.</summary>
    public string Value(uint vid)
    {
        lock (_gate) return _variables.TryGetValue(vid, out var variable) ? ScenarioText.ValueText(Steady(variable)) : "";
    }

    /// <summary>조작자가 변수의 지금 값을 바꾼다. 바꿀 수 없으면 그 까닭, 바꿨으면 null.</summary>
    public string? SetValue(uint vid, string text)
    {
        lock (_gate)
        {
            if (!_variables.TryGetValue(vid, out var variable)) return $"VID {vid}이(가) 없습니다";
            if (variable.IsComputed) return "장비가 스스로 채우는 값입니다";
            try
            {
                if ((variable.Kind == IdKind.EC ? variable.Accept(variable.ToItem(text)) : variable.ToItem(text)) is not { } value) return $"{variable.Min}~{variable.Max} 밖의 값입니다";
                SetVariable(variable, value);
            }
            catch (FormatException ex) { return ex.Message; }
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return null;
    }

    /// <summary>S2F37로 켜져 있는 이벤트인가.</summary>
    public bool IsEnabled(uint ceid) { lock (_gate) return _eventsEnabled.Contains(ceid); }

    public bool IsAlarmSet(uint alid) { lock (_gate) return _alarmsSet.Contains(alid); }

    /// <summary>S5F3으로 켜져 있는 알람인가.</summary>
    public bool IsAlarmEnabled(uint alid) { lock (_gate) return _alarmsEnabled.Contains(alid); }

    /// <summary>이벤트에 지금 실리는 리포트. 호스트가 S2F33과 S2F35로 바꾼 것이 보인다. 예: 1 [3, 4], 2 [10]</summary>
    public string Reports(uint ceid)
    {
        lock (_gate) return string.Join(", ", _links.GetValueOrDefault(ceid, new List<uint>()).Select(id => $"{id} [{string.Join(", ", _reports[id])}]"));
    }

    /// <summary>지금 장비에 있는 레시피. 호스트가 S7F3으로 보낸 것이 보인다.</summary>
    public IReadOnlyList<string> Programs { get { lock (_gate) return _programs.Keys.Order(StringComparer.Ordinal).ToArray(); } }

    /// <summary>지금 하는 일. 예: START 5/11 (2초 남음), START 3/11 (회신 기다림)</summary>
    public string Progress
    {
        get
        {
            lock (_gate) return string.Join(", ", _runs.Select(run => $"{run.Command.Name} {run.Next}/{run.Command.Steps.Count} ({(run.Asked != null ? "회신 기다림" : run == _process && _paused ? "멈춤" : $"{Math.Ceiling(run.Left.TotalSeconds)}초 남음")})"));
        }
    }

    /// <summary>화면에 보여줄 상태 요약 (여러 줄).</summary>
    public string Describe()
    {
        lock (_gate)
        {
            return string.Join(Environment.NewLine,
                $"통신 {(_communicating ? "확립" : "확립 전")} · {NameOf(_control)} · 공정 {(_process == null ? "IDLE" : _paused ? "PAUSED" : "EXECUTING")} ({Recipe})",
                $"발생 중인 알람: {Join(_alarmsSet)} · 트레이스: {Join(_traces.Keys)}",
                $"리포트: {Join(_reports.Select(r => $"{r.Key}=[{string.Join(",", r.Value)}]"))} · 링크: {Join(_links.Where(l => l.Value.Count > 0).Select(l => $"{l.Key}->[{string.Join(",", l.Value)}]"))}",
                $"PP: {Join(_programs.Keys)} · 터미널: {(_terminal == "" ? "-" : _terminal)}");
        }
    }

    /// <summary>화면에 쓰는 Control State의 이름.</summary>
    public static string NameOf(ControlState state) => state switch
    {
        ControlState.EquipmentOffline => "EQUIPMENT OFF-LINE",
        ControlState.AttemptOnline => "ATTEMPT ON-LINE",
        ControlState.HostOffline => "HOST OFF-LINE",
        ControlState.OnlineLocal => "ONLINE LOCAL",
        _ => "ONLINE REMOTE",
    };

    public void Dispose()
    {
        _connection.StateChanged -= OnStateChanged;
        _disposed.Cancel(); // 통신 확립 재시도와 S1F1이 멈춘다
        lock (_gate) StopAll();
        _outbox.Writer.TryComplete();
    }

    // 회신 메시지: null = 모르는 메시지. 본문 형식이 틀리면(아이템 수·포맷·범위) SxF0으로, 받은 메시지의 헤더(header)를 주면 S9F7로 거절한다.
    internal static SecsMessage? Answer(SecsMessage m, Func<SecsMessage, Item?> respond, ILog log, byte[]? header = null)
    {
        try
        {
            return respond(m) is { } body ? new SecsMessage(m.Stream, (byte)(m.Function + 1), false, body) : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or OverflowException or FormatException or InvalidCastException)
        {
            var refusal = header == null ? new SecsMessage(m.Stream, 0, false) : new SecsMessage(9, 7, false, Item.B(header));
            log.Warn($"{m.Name} 본문 형식이 틀려 {refusal.Name}(으)로 거절: {ex.Message}");
            return refusal;
        }
    }

    // E30: 통신이 확립되기 전에는 S1F13만, OFF-LINE이면 S1F13과 S1F17만 받는다
    private SecsMessage? Reply(SecsMessage m, byte[] header)
    {
        string? closed = m.Name == "S1F13" ? null : !_communicating && !_model.AnswersEarly ? "통신 확립 전" : !IsOnlineState(_control) && m.Name != "S1F17" ? NameOf(_control) : null;
        if (closed == null) return Answer(m, Respond, Log, _model.AbortsBadBody ? null : header);
        Log.Info($"{Tag}{m.Name} -> S{m.Stream}F0 ({closed})");
        return new SecsMessage(m.Stream, 0, false);
    }

    // 정해진 회신을 한다. 회신이 비었으면 답하지 않는다: 호스트의 T3을 본다
    private async Task<bool> FollowAsync(ReplyRule rule, PrimaryMessageEventArgs e)
    {
        Log.Info($"{Tag}{e.Message.Name}: 정해진 회신{(rule.Delay > 0 ? $" ({rule.Delay}초 뒤)" : "")}{(string.IsNullOrWhiteSpace(rule.Reply) ? " 없음" : "")}");
        try { if (rule.Delay > 0) await Task.Delay(TimeSpan.FromSeconds(rule.Delay), _disposed.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return true; }
        if (string.IsNullOrWhiteSpace(rule.Reply)) return true;
        var reply = CommLog.ReadMessage(rule.Reply);
        if (reply.Stream == 9) await _connection.SendAsync(new SecsMessage(9, reply.Function, false, reply.Item ?? Item.B(e.Header))).ConfigureAwait(false);
        else if (e.Message.ReplyExpected) await e.ReplyAsync(new SecsMessage(reply.Stream, reply.Function, false, reply.Item)).ConfigureAwait(false);
        return true;
    }

    // 회신 본문 (SEMI E5). null = 모르는 메시지. 여러 값을 바꾸는 메시지는 모두 확인한 뒤에 바꾼다.
    private Item? Respond(SecsMessage m)
    {
        var body = m.Item ?? Item.L();
        switch (m.Stream, m.Function)
        {
            case (1, 1): return Identity();
            case (1, 3): return Item.L(Asked(body, IdKind.SV).Select(v => v.Variable == null ? Item.L() : Value(v.Variable)));
            case (1, 11): return NameList(body, IdKind.SV);
            case (1, 13):
                SetCommunicating();
                return Item.L(Item.B(0), Identity());
            case (1, 15): return SetOffline();
            case (1, 17): return SetOnline();
            case (1, 21): return NameList(body, IdKind.DV);
            case (1, 23):
                return Item.L((body.Count == 0 ? _events.Keys.Select(Id) : body.Items).Select(id => ToId(id) is { } ceid && _events.TryGetValue(ceid, out var item)
                    ? Item.L(Id(ceid), Text(item.Name), Item.L(VidsOf(item).Select(Id)))
                    : Item.L(id, Item.A(""), Item.L())));
            case (2, 13): return Item.L(Asked(body, IdKind.EC).Select(v => v.Variable == null ? Item.L() : Value(v.Variable)));
            case (2, 15): return SetConstants(body);
            case (2, 17): return Item.A(Clock());
            case (2, 23): return InitializeTrace(body);
            case (2, 25): return body;
            case (2, 29):
                return Item.L(Asked(body, IdKind.EC).Select(v => v.Variable is { } ec
                    ? Item.L(v.Id, Text(ec.Name), Limit(ec, ec.Min), Limit(ec, ec.Max), ec.ToItem(ec.Default.Length > 0 ? ec.Default : ec.Value), Text(ec.Units))
                    : Item.L(v.Id, Item.A(""), Item.A(""), Item.A(""), Item.A(""), Item.A(""))));
            case (2, 31): return SetClock(body.GetString());
            case (2, 33): return DefineReports(body[1]);
            case (2, 35): return LinkReports(body[1]);
            case (2, 37): return EnableEvents(body[0].GetValue<bool>(), body[1]);
            case (2, 41): return HostCommand(body[0], body[1]);
            case (2, 49): return HostCommand(body[2], body[3]);
            case (5, 3): return EnableAlarms((body[0].GetValue<byte>() & 0x80) != 0, body[1]);
            case (5, 5): return Item.L((AlarmIds(body) is { Count: > 0 } alids ? alids : _model.Alarms.Select(a => a.Alid)).Select(AlarmEntry));
            case (5, 7): return Item.L(_alarmsEnabled.Order().Select(AlarmEntry));
            case (6, 15): return _events.ContainsKey(NeedId(body)) ? EventReport(NeedId(body)) : Item.L();
            case (6, 19): return _reports.ContainsKey(NeedId(body)) ? ReportValues(NeedId(body)) : Item.L();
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
        }
        if (!_model.HasObjects) return null;
        switch (m.Stream, m.Function)
        {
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

    private Item Identity() => Item.L(Text(_model.Mdln), Text(_model.SoftRev));

    // S1F16 OFLACK 0 = 수락. OFF-LINE이면 여기까지 오지 않는다
    private Item SetOffline()
    {
        SetControl(ControlState.HostOffline);
        return Item.B(0);
    }

    // S1F18 ONLACK 0 = 수락, 1 = 허용 안 됨 (장비에서 OFF-LINE으로 했다), 2 = 이미 ON-LINE
    private Item SetOnline()
    {
        if (IsOnlineState(_control)) return Item.B(2);
        if (_control != ControlState.HostOffline) return Item.B(1);
        SetControl(OnlineState);
        return Item.B(0);
    }

    // S2F16 EAC 0 = 적용, 1 = 없는 ECID, 3 = 범위 밖이거나 형식이 다름. 하나라도 틀리면 아무것도 바꾸지 않는다.
    private Item SetConstants(Item body)
    {
        var changes = new List<(VariableModel Constant, Item Value)>();
        foreach (var pair in body.Items)
        {
            if (Asked(Item.L(pair[0]), IdKind.EC).First().Variable is not { } ec) return Item.B(1);
            if (ec.Accept(pair[1]) is not { } value || ec.IsNumber && value.Count != _values[ec.Vid].Count) return Item.B(3);
            changes.Add((ec, value));
        }
        foreach (var (ec, value) in changes) SetVariable(ec, value);
        return Item.B(0);
    }

    // S2F32 TIACK 0 = 적용, 1 = 형식 오류. TIME은 YYMMDDhhmmss, YYYYMMDDhhmmsscc나 ISO 8601. PC의 시계는 바꾸지 않는다
    private Item SetClock(string time)
    {
        if (!DateTime.TryParseExact(time, time.Length == 12 ? "yyMMddHHmmss" : "yyyyMMddHHmmssff", CultureInfo.InvariantCulture, DateTimeStyles.None, out var clock))
        {
            if (!time.Contains('T') || !DateTimeOffset.TryParse(time, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var iso)) return Item.B(1);
            clock = iso.LocalDateTime;
        }
        _clockOffset = clock - DateTime.Now;
        return Item.B(0);
    }

    // S2F24 TIAACK 0 = 시작(TOTSMP 0이면 중지), 3 = 잘못된 주기, 4 = 없는 SVID, 5 = 잘못된 REPGSZ
    private Item InitializeTrace(Item body)
    {
        uint total = body[2].GetValue<uint>(), group = body[3].GetValue<uint>();
        string trid = ScenarioText.ValueText(body[0]);
        var variables = Asked(body[4], IdKind.SV).Select(v => v.Variable).ToArray();
        var period = Period(body[1].GetString());
        if (total > 0)
        {
            if (period == null) return Item.B(3);
            if (body[4].Count == 0 || variables.Contains(null)) return Item.B(4);
            if (group == 0 || group > total) return Item.B(5);
        }
        if (_traces.Remove(trid, out var old)) old.Cancel();
        if (total > 0)
        {
            var trace = _traces[trid] = new CancellationTokenSource();
            _ = TraceAsync(body[0], period!.Value, total, group, variables!, trace.Token);
        }
        return Item.B(0);
    }

    // 주기마다 SV를 모아 REPGSZ개마다 S6F1 <L TRID SMPLN STIME <L SV...>>. TRID는 받은 형식 그대로
    private async Task TraceAsync(Item trid, TimeSpan period, uint total, uint group, IReadOnlyList<VariableModel> variables, CancellationToken stop)
    {
        var values = new List<Item>();
        var clock = Stopwatch.StartNew();
        try
        {
            for (uint sample = 1; sample <= total; sample++)
            {
                var left = period * sample - clock.Elapsed; // 늦어진 만큼 당겨서 주기를 지킨다
                await Task.Delay(left > TimeSpan.Zero ? left : TimeSpan.Zero, stop).ConfigureAwait(false);
                lock (_gate)
                {
                    if (stop.IsCancellationRequested) return;
                    values.AddRange(variables.Select(Value));
                    if (sample % group != 0 && sample != total) continue;
                    Report(new SecsMessage(6, 1, true, Item.L(trid, Item.U4(sample), Item.A(Clock()), Item.L(values))));
                    values.Clear();
                    if (sample == total) _traces.Remove(ScenarioText.ValueText(trid));
                }
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException) { }
    }

    // DSPER: hhmmss 또는 hhmmsscc (SEMI E5). 0이거나 형식이 틀리면 null
    private static TimeSpan? Period(string dsper)
    {
        if (dsper.Length is not (6 or 8) || !dsper.All(char.IsAsciiDigit)) return null;
        int Part(int index) => int.Parse(dsper.Substring(index * 2, 2), CultureInfo.InvariantCulture);
        var period = new TimeSpan(0, Part(0), Part(1), Part(2), dsper.Length == 8 ? Part(3) * 10 : 0);
        return period > TimeSpan.Zero ? period : null;
    }

    // S2F34 DRACK 0 = 적용, 3 = 이미 있는 RPTID, 4 = 없는 VID. 리포트 목록이 비면 전부, VID 목록이 비면 그 리포트를 지운다. 모델에서 온 리포트는 호스트가 새로 정할 수 있다.
    private Item DefineReports(Item reports)
    {
        var defs = reports.Items.Select(r => (Id: NeedId(r[0]), Vids: r[1].Items.Select(ToId).ToArray())).ToArray();
        if (defs.Any(r => r.Vids.Length > 0 && _reports.ContainsKey(r.Id) && !_ownReports.Contains(r.Id))) return Item.B(3);
        if (defs.Any(r => r.Vids.Any(vid => vid == null || !_variables.ContainsKey(vid.Value)))) return Item.B(4);
        if (defs.Length == 0)
        {
            _reports.Clear();
            _links.Clear();
            _ownReports.Clear();
            _ownLinks.Clear();
        }
        foreach (var (id, vids) in defs)
        {
            _ownReports.Remove(id);
            if (vids.Length > 0) _reports[id] = vids.Select(vid => vid!.Value).ToArray();
            else if (_reports.Remove(id)) foreach (var linked in _links.Values) linked.Remove(id);
        }
        return Item.B(0);
    }

    // S2F36 LRACK 0 = 적용, 3 = 이미 연결된 CEID, 4 = 없는 CEID, 5 = 없는 RPTID. RPTID 목록이 비면 연결을 끊는다. 모델에서 온 연결은 호스트가 새로 정할 수 있다.
    private Item LinkReports(Item links)
    {
        var defs = links.Items.Select(l => (Ceid: ToId(l[0]), Rptids: l[1].Items.Select(ToId).ToList())).ToArray();
        if (defs.Any(l => l.Ceid == null || !_events.ContainsKey(l.Ceid.Value))) return Item.B(4);
        if (defs.Any(l => l.Rptids.Any(id => id == null || !_reports.ContainsKey(id.Value)))) return Item.B(5);
        if (defs.Any(l => l.Rptids.Count > 0 && _links.GetValueOrDefault(l.Ceid!.Value)?.Count > 0 && !_ownLinks.Contains(l.Ceid.Value))) return Item.B(3);
        foreach (var (ceid, rptids) in defs)
        {
            _links[ceid!.Value] = rptids.Select(id => id!.Value).ToList();
            _ownLinks.Remove(ceid.Value);
        }
        return Item.B(0);
    }

    // S2F38 ERACK 0 = 적용, 1 = 없는 CEID. CEID 목록이 비면 전체
    private Item EnableEvents(bool enable, Item ceids)
    {
        var ids = ceids.Count == 0 ? _events.Keys.Select(id => (uint?)id).ToArray() : ceids.Items.Select(ToId).ToArray();
        if (ids.Any(id => id == null || !_events.ContainsKey(id.Value))) return Item.B(1);
        foreach (var id in ids) Switch(_eventsEnabled, id!.Value, enable);
        return Item.B(0);
    }

    // S2F42·S2F50 <L HCACK <L <L CPNAME CPACK>...>>. 원격 명령은 ON-LINE REMOTE에서만 받는다
    private Item HostCommand(Item rcmd, Item parameters)
    {
        string name = ScenarioText.ValueText(rcmd);
        var values = parameters.Items.Select(p => (Name: ScenarioText.ValueText(p[0]), Value: p[1])).ToList();
        var bad = new List<Item>();
        byte hcack = !_commands.ContainsKey(name) ? (byte)1 : _control != ControlState.OnlineRemote ? (byte)2 : Execute(name, values, bad, Command == null ? null : () => Command(Item.L(rcmd, parameters)));
        Log.Info($"{Tag}원격 명령 {name}{string.Concat(values.Select(p => $" {p.Name}={ScenarioText.ValueText(p.Value)}"))} → HCACK {hcack}");
        return Item.L(Item.B(hcack), Item.L(bad));
    }

    // HCACK 0 = 완료, 1 = 없는 명령, 2 = 지금은 할 수 없음, 3 = 파라미터 오류, 4 = 수락(끝나면 이벤트로 알림), 5 = 이미 그 상태.
    // CPACK 1 = 없는 CPNAME, 2 = 없는 PPID, 3 = 값 형식이 틀림. instead를 주면 단계 대신 그것을 한다
    private byte Execute(string name, IReadOnlyList<(string Name, Item Value)> parameters, List<Item> bad, Func<byte>? instead = null)
    {
        if (!_commands.TryGetValue(name, out var command)) return 1;
        byte? given = byte.TryParse(command.Hcack, out byte number) ? number : null;
        if (given is not (null or 0 or 4)) return given.Value;
        byte refusal = (command.Effect, _process != null, _paused) switch
        {
            (CommandEffect.Start or CommandEffect.Resume, true, false) => 5,
            (CommandEffect.Pause, true, true) => 5,
            (CommandEffect.Stop, false, _) => 5,
            (CommandEffect.Start or CommandEffect.SelectRecipe, true, _) => 2,
            (CommandEffect.Pause or CommandEffect.Resume, false, _) => 2,
            _ => 0,
        };
        if (refusal != 0) return refusal;

        string? ppid = null;
        foreach (var (cpname, value) in parameters)
        {
            bool isRecipe = command.RecipeParam.Length > 0 && cpname == command.RecipeParam;
            int cpack = command.Params.Length > 0 && !command.Names.Contains(cpname) ? 1 : !isRecipe ? 0 : value.Format != SecsFormat.A ? 3 : _programs.ContainsKey(value.GetString()) ? 0 : 2;
            if (cpack != 0) bad.Add(Item.L(Text(cpname), Item.B((byte)cpack)));
            else if (isRecipe) ppid = value.GetString();
        }
        if (bad.Count > 0 || ppid == null && command.Effect == CommandEffect.SelectRecipe) return 3;
        if (instead != null) return instead();

        if (ppid != null) SetRecipe(ppid);
        if (command.Effect is CommandEffect.Pause or CommandEffect.Resume) _paused = command.Effect == CommandEffect.Pause;
        if (command.Effect == CommandEffect.Stop)
        {
            _process!.Stop.Cancel();
            _runs.Remove(_process);
            (_process, _paused) = (null, false);
        }
        var run = new Run(command, parameters.GroupBy(p => p.Name).ToDictionary(g => g.Key, g => ScenarioText.ValueText(g.Last().Value)));
        if (command.Effect == CommandEffect.Start) _process = run;
        bool waits = Advance(run);
        if (waits)
        {
            _runs.Add(run);
            _ = RunAsync(run);
        }
        else if (_process == run) _process = null;
        return given ?? (waits ? (byte)4 : (byte)0);
    }

    // 기다리는 단계가 나올 때까지 한다. 기다려야 하면 run.Left에 시간을, 회신을 기다리면 run.Asked를 넣고 true, 다 했으면 false. 할 수 없는 단계는 로그에 남기고 넘어간다
    private bool Advance(Run run)
    {
        var steps = run.Command.Steps;
        for (int done = 0; run.Next < steps.Count; done++)
        {
            int at = run.Next++;
            var step = steps[at];
            if (done == MaxSteps)
            {
                Log.Warn($"{Tag}{run.Command.Name}: 기다리는 단계 없이 {MaxSteps}단계를 이어서 해서 그만둡니다. 되풀이하는 단계를 확인하세요");
                return false;
            }
            try
            {
                string value = ScenarioText.Compute(ScenarioText.Substitute(step.Value, name => Lookup(run, name))).Trim();
                double Amount() => VariableModel.Number(value) is >= 0 and <= 1000000 and var number ? number : throw new FormatException($"'{value}'은(는) 0 이상의 숫자가 아닙니다");
                switch (step.Action)
                {
                    case EquipmentAction.Wait:
                        run.Left = TimeSpan.FromSeconds(Amount());
                        if (run.Left > TimeSpan.Zero) return true;
                        break;
                    case EquipmentAction.Set:
                        var variable = _variables.GetValueOrDefault(step.Target) ?? throw new FormatException($"VID {step.Target}이(가) 없습니다");
                        SetVariable(variable, variable.ToItem(value));
                        break;
                    case EquipmentAction.Report: Raise(step.Target); break;
                    case EquipmentAction.SetAlarm or EquipmentAction.ClearAlarm: ChangeAlarm(step.Target, step.Action == EquipmentAction.SetAlarm); break;
                    case EquipmentAction.Repeat:
                        if (value.Length == 0 || ++run.Rounds[at] < Amount()) run.Next = (int)step.Target - 1;
                        else run.Rounds[at] = 0; // 바깥 되풀이가 다시 오면 처음부터 센다
                        break;
                    case EquipmentAction.Send:
                        var message = CommLog.ReadMessage(value);
                        run.Reply = null;
                        if (Report(message) is not { } sent) throw new FormatException($"{message.Name}을(를) 지금 보낼 수 없습니다");
                        if (!message.ReplyExpected) break;
                        run.Asked = sent.Reply.Task;
                        return true;
                }
            }
            catch (FormatException ex) { Log.Warn($"{Tag}{run.Command.Name} {at + 1}단계: {ex.Message}"); }
        }
        return false;
    }

    // {LOTID}는 명령의 파라미터, {10}이나 {WaferCount}는 변수의 값, {2.1}은 회신의 항목이고 {8:0.0}은 그 모양의 숫자다. 모르는 이름은 빈 글자다: 호스트가 파라미터를 빼고 보낼 수 있다
    private string Lookup(Run run, string name)
    {
        int colon = name.IndexOf(':');
        string key = colon < 0 ? name : name[..colon].Trim();
        string text = EquipmentModel.IsReplyItem(key) ? ScenarioText.Find(run.Reply?.Item, key) is { } item ? ScenarioText.ValueText(item) : "" : run.Parameters.GetValueOrDefault(key)
            ?? ((uint.TryParse(key, out uint vid) ? _variables.GetValueOrDefault(vid) : _model.Variables.Find(v => v.Name == key)) is { } variable ? ScenarioText.ValueText(Value(variable)) : "");
        return colon >= 0 && ScenarioText.TryNumber(text, out var number) ? number.ToString(name[(colon + 1)..].Trim(), CultureInfo.InvariantCulture) : text;
    }

    // 기다렸다가 다음 단계를 한다. 작업을 멈춘(PAUSE) 동안은 시간이 흐르지 않는다
    private async Task RunAsync(Run run)
    {
        try
        {
            while (true)
            {
                if (run.Asked is { } asked)
                {
                    var reply = await asked.WaitAsync(run.Stop.Token).ConfigureAwait(false);
                    lock (_gate) (run.Asked, run.Reply, run.Left) = (null, reply, TimeSpan.FromMilliseconds(1)); // 멈춤(PAUSE)이면 아래에서 기다린다
                }
                var clock = Stopwatch.StartNew();
                for (var left = run.Left; left > TimeSpan.Zero;)
                {
                    await Task.Delay(left < Tick ? left : Tick, run.Stop.Token).ConfigureAwait(false);
                    lock (_gate)
                    {
                        if (run != _process || !_paused) run.Left -= clock.Elapsed;
                        left = run.Left;
                    }
                    clock.Restart();
                }
                lock (_gate)
                {
                    if (run.Stop.IsCancellationRequested) return; // 막 STOP됐다
                    if (!Advance(run))
                    {
                        if (_process == run) _process = null;
                        break;
                    }
                }
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (OperationCanceledException) { }
        finally { lock (_gate) _runs.Remove(run); }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // S5F4 ACKC5 0 = 적용, 1 = 없는 ALID. ALID가 비면(<U4>) 전체
    private Item EnableAlarms(bool enable, Item alid)
    {
        var ids = AlarmIds(alid) is { Count: > 0 } asked ? asked : _alarms.Keys.ToArray();
        if (ids.Any(id => !_alarms.ContainsKey(id))) return Item.B(1);
        foreach (uint id in ids) Switch(_alarmsEnabled, id, enable);
        return Item.B(0);
    }

    // ALID는 배열 하나(<U4 1 2>)로 오고, L에 하나씩 담아 보내는 호스트도 있다
    private static IReadOnlyList<uint> AlarmIds(Item alids) => alids.Format == SecsFormat.L ? alids.Items.Select(NeedId).ToArray() : alids.Count == 0 ? Array.Empty<uint>() : alids.Format == SecsFormat.A ? new[] { NeedId(alids) } : alids.GetValues<uint>();

    // <L ALCD ALID ALTX>. ALCD = 0x80(발생 중) | 분류
    private Item AlarmEntry(uint alid) => _alarms.TryGetValue(alid, out var alarm)
        ? Item.L(Item.B((byte)(_alarmsSet.Contains(alid) ? 0x80 | alarm.Category : alarm.Category)), Id(alid), Text(alarm.Text))
        : Item.L(Item.B(), Id(alid), Item.A(""));

    // S5F1을 보내고, 이어서 알람을 보는 이벤트를 낸다
    private void ChangeAlarm(uint alid, bool set)
    {
        if (!_alarms.ContainsKey(alid) || !(set ? _alarmsSet.Add(alid) : _alarmsSet.Remove(alid))) return; // 이미 그 상태
        SetUse(VariableUse.AlarmId, $"{alid}");
        if (_alarmsEnabled.Contains(alid)) Report(new SecsMessage(5, 1, true, AlarmEntry(alid)));
        else Log.Debug($"{Tag}ALID {alid} 보고 안 함: S5F3으로 꺼짐");
        foreach (var item in _model.Events) if (item.When == (set ? EventTrigger.AlarmSet : EventTrigger.AlarmCleared) && (item.Of == 0 || item.Of == alid)) Raise(item.Ceid);
    }

    // PPBODY (SEMI E5): B, A, 정수 배열(I1~I8, U1~U8). 그 밖(L, BOOLEAN, J, F4, F8)은 본문 형식 오류라 S7F0. 가상 호스트도 쓴다.
    internal static Item ProgramBody(Item body) =>
        body.Format is SecsFormat.B or SecsFormat.A or SecsFormat.I1 or SecsFormat.I2 or SecsFormat.I4 or SecsFormat.I8
            or SecsFormat.U1 or SecsFormat.U2 or SecsFormat.U4 or SecsFormat.U8
            ? body
            : throw new FormatException($"PPBODY must be B, A, I or U, not {body.Format}");

    // 고른 레시피. PPExecName 변수가 없는 장비도 있다
    private string Recipe => _uses.TryGetValue(VariableUse.PPExecName, out var variable) ? ScenarioText.ValueText(_values[variable.Vid]) : _recipe;

    private void SetRecipe(string ppid)
    {
        _recipe = ppid;
        SetUse(VariableUse.PPExecName, ppid);
    }

    // S7F4 ACKC7 0 = 수락, 1 = 실행 중인 PP라 바꿀 수 없음
    private Item StoreProgram(string ppid, Item program)
    {
        if (_process != null && ppid == Recipe) return Item.B(1);
        bool exists = _programs.ContainsKey(ppid);
        _programs[ppid] = program;
        ProgramChanged(ppid, exists ? 2 : 1);
        return Item.B(0);
    }

    // S7F18 ACKC7 0 = 삭제, 1 = 실행 중인 PP, 4 = 없는 PPID. 목록이 비면 전부. 하나라도 틀리면 지우지 않는다.
    private Item DeletePrograms(Item ppids)
    {
        var ids = ppids.Count == 0 ? _programs.Keys.ToArray() : ppids.Items.Select(i => i.GetString()).ToArray();
        if (ids.Any(id => !_programs.ContainsKey(id))) return Item.B(4);
        if (_process != null && ids.Contains(Recipe)) return Item.B(1);
        foreach (var id in ids)
        {
            _programs.Remove(id);
            ProgramChanged(id, 3);
        }
        return Item.B(0);
    }

    // 1 = 생성, 2 = 수정, 3 = 삭제
    private void ProgramChanged(string ppid, int status)
    {
        SetUse(VariableUse.PPChangeName, ppid);
        SetUse(VariableUse.PPChangeStatus, $"{status}");
        foreach (var item in _model.Events) if (item.When == EventTrigger.RecipeChanged) Raise(item.Ceid);
    }

    // S10F4·F6·F10 ACKC10 0 = 표시함, 2 = 없는 터미널 (TID 0·1만 있다)
    private Item Display(byte tid, params string[] lines)
    {
        if (tid > 1) return Item.B(2);
        _terminal = string.Join(" / ", lines);
        Log.Debug($"{Tag}터미널 {tid}: {_terminal}");
        TerminalMessage?.Invoke(string.Join(Environment.NewLine, lines));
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

    internal static Item Error(uint code, string text) => Item.L(Item.U4(code), Item.A(text));

    // <L OBJACK <L <L ERRCODE ERRTEXT>...>>. OBJACK 0 = 성공, 1 = 오류 있음
    internal static Item ObjectAck(List<Item> errors) => Item.L(Item.U1(errors.Count == 0 ? (byte)0 : (byte)1), Item.L(errors));

    // 장비가 먼저 보내는 보고 (S5F1, S6F1, S6F11, S10F1). GEM은 통신이 확립되고 ON-LINE일 때만 보낸다 — 스풀링은 하지 않는다. 보내지 않으면 null
    private Outgoing? Report(SecsMessage message, bool leaving = false)
    {
        string? blocked = _connection.State != HsmsState.Selected ? "연결 안 됨" : !_communicating ? "통신 확립 전" : !IsOnlineState(_control) && !leaving ? NameOf(_control) : null;
        if (blocked != null)
        {
            Log.Debug($"{Tag}{message.Name} 보내지 않음: {blocked}");
            return null;
        }
        var outgoing = new Outgoing(message);
        if (_afterReply != null) _afterReply.Add(outgoing);
        else _outbox.Writer.TryWrite(outgoing);
        return outgoing;
    }

    private Outgoing? Raise(uint ceid, bool leaving = false)
    {
        if (_eventsEnabled.Contains(ceid)) return Report(new SecsMessage(6, 11, true, EventReport(ceid)), leaving);
        Log.Debug($"{Tag}CEID {ceid} 보고 안 함: S2F37로 꺼짐");
        return null;
    }

    // S6F11·S6F16 본문 <L DATAID CEID <L <L RPTID <L V...>>...>>
    private Item EventReport(uint ceid) => Item.L(Item.U4(++_dataId), Id(ceid),
        Item.L(_links.GetValueOrDefault(ceid, new List<uint>()).Select(rptid => Item.L(Id(rptid), ReportValues(rptid)))));

    private Item ReportValues(uint rptid) => Item.L(_reports[rptid].Select(vid => Value(_variables[vid])));

    // ---------- 변수 ----------

    // 호스트에 보내는 값: 흔들림이 있으면 읽을 때마다 다르다
    private Item Value(VariableModel variable)
    {
        var value = Steady(variable);
        if (variable.Swing <= 0) return value;
        int digits = variable.Format is SecsFormat.F4 or SecsFormat.F8 ? Math.Clamp(1 - (int)Math.Floor(Math.Log10(variable.Swing)), 0, 15) : 0;
        var moved = value.GetValues<double>().Select(number => Math.Round(number + variable.Swing * (2 * Random.Shared.NextDouble() - 1), digits));
        try { return variable.ToItem(string.Join(" ", moved.Select(number => number.ToString("0.###############", CultureInfo.InvariantCulture)))); }
        catch (FormatException) { return value; } // 형식에 들어가지 않는 값(예: U1의 -1)
    }

    private Item Steady(VariableModel variable) => variable.Use switch
    {
        VariableUse.Clock => Item.A(Clock()),
        VariableUse.ControlState => variable.ToItem($"{(byte)_control}"), // E30 CONTROLSTATE
        VariableUse.AlarmsEnabled => Item.L(_alarmsEnabled.Order().Select(Id)),
        VariableUse.AlarmsSet => Item.L(_alarmsSet.Order().Select(Id)),
        VariableUse.EventsEnabled => Item.L(_eventsEnabled.Order().Select(Id)),
        VariableUse.OtherValue when _variables.TryGetValue(variable.Of, out var other) => variable.Convert(Steady(other)) ?? _values[variable.Vid],
        VariableUse.PreviousValue when _previous.TryGetValue(variable.Of, out var before) => variable.Convert(before) ?? _values[variable.Vid],
        _ => _values[variable.Vid],
    };

    // 값을 바꾼다. 바뀌었으면 그 변수를 보는 이벤트를 낸다
    private void SetVariable(VariableModel variable, Item value)
    {
        var old = _values[variable.Vid];
        if (old.Format == value.Format && ScenarioText.ValueText(old) == ScenarioText.ValueText(value)) return;
        _previous[variable.Vid] = old;
        _values[variable.Vid] = value;
        foreach (var item in _model.Events) if (item.When == EventTrigger.ValueChanged && item.Of == variable.Vid) Raise(item.Ceid);
    }

    private void SetUse(VariableUse use, string text)
    {
        if (!_uses.TryGetValue(use, out var variable)) return;
        try { SetVariable(variable, variable.ToItem(text)); }
        catch (FormatException ex) { Log.Warn($"{Tag}VID {variable.Vid}: {ex.Message}"); } // 예: 한글 PPID를 A에
    }

    private double Setting(VariableUse use, double usual) => _uses.TryGetValue(use, out var variable) && VariableModel.Number(ScenarioText.ValueText(_values[variable.Vid])) is { } number ? number : usual;

    // TimeFormat: 0 = YYMMDDhhmmss, 1 = YYYYMMDDhhmmsscc, 2 = ISO 8601
    private string Clock() => (DateTime.Now + _clockOffset).ToString(Setting(VariableUse.TimeFormat, 1) switch { 0 => "yyMMddHHmmss", 2 => "yyyy-MM-dd'T'HH:mm:ss.fffzzz", _ => "yyyyMMddHHmmssff" }, CultureInfo.InvariantCulture);

    // 요청한 변수들. 빈 <L>이면 그 종류 전체, 모르는 ID면 받은 ID와 null
    private IEnumerable<(Item Id, VariableModel? Variable)> Asked(Item list, IdKind kind) => list.Count == 0
        ? _model.Variables.Where(v => v.Kind == kind).Select(v => (Id(v.Vid), (VariableModel?)v))
        : list.Items.Select(id => ToId(id) is { } vid && _variables.TryGetValue(vid, out var variable) && variable.Kind == kind ? (Id(vid), variable) : (id, null));

    // S1F12·S1F22 <L <L ID NAME UNITS>...>. 모르는 ID는 이름·단위가 빈 문자열
    private Item NameList(Item body, IdKind kind) => Item.L(Asked(body, kind).Select(v => Item.L(v.Id, Text(v.Variable?.Name ?? ""), Text(v.Variable?.Units ?? ""))));

    // 이벤트에 딸린 VID (S1F24). 적지 않았으면 처음 리포트의 VID
    private IEnumerable<uint> VidsOf(EventModel item) => item.Vids.Length > 0 ? EquipmentSetting.Ids(item.Vids)
        : EquipmentSetting.Ids(item.Rptids).SelectMany(id => EquipmentSetting.Ids(_model.Reports.Find(r => r.Rptid == id)?.Vids ?? "")).Distinct();

    private static Item Limit(VariableModel constant, string limit) => limit.Length > 0 ? constant.ToItem(limit) : Item.A("");

    private Item Id(uint id) => EquipmentSetting.ToId(id, _model.IdFormat);

    // 받은 ID는 어느 정수 형식이든, 글자로 쓴 번호든 된다. 번호가 아닌 글자면 null
    private static uint? ToId(Item id) => id.Format != SecsFormat.A ? id.GetValue<uint>() : uint.TryParse(id.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out uint number) ? number : null;

    private static uint NeedId(Item id) => ToId(id) ?? throw new FormatException($"'{id.GetString()}' is not an ID number");

    // 이름과 글: 한글이 있으면 C2로 보낸다. A에는 1바이트 글자만 들어간다
    private static Item Text(string text) => text.Any(c => c > '\xFF') ? Item.C2(text) : Item.A(text);

    private static void Switch(HashSet<uint> set, uint id, bool on)
    {
        if (on) set.Add(id);
        else set.Remove(id);
    }

    private static string Join<T>(IEnumerable<T> values) => values.Any() ? string.Join(", ", values) : "-";

    // ---------- 모델 ----------

    // 고치지 않은 것(old와 같은 것)은 지금 상태를 두고, 새로 넣거나 고친 것은 처음 상태로 한다
    private void Apply(EquipmentModel model, EquipmentModel old)
    {
        _model = model;
        _variables = model.Variables.ToDictionary(v => v.Vid);
        _uses = model.Variables.Where(v => v.Use is not (VariableUse.None or VariableUse.OtherValue or VariableUse.PreviousValue)).GroupBy(v => v.Use).ToDictionary(g => g.Key, g => g.First());
        _events = model.Events.ToDictionary(e => e.Ceid);
        _alarms = model.Alarms.ToDictionary(a => a.Alid);
        _commands = model.Commands.ToDictionary(c => c.Name);

        var variables = old.Variables.ToDictionary(v => v.Vid);
        foreach (uint gone in variables.Keys.Where(vid => !_variables.ContainsKey(vid)))
        {
            _values.Remove(gone);
            _previous.Remove(gone);
        }
        foreach (var variable in model.Variables)
        {
            if (variables.TryGetValue(variable.Vid, out var before) && (before.Format, before.Value) == (variable.Format, variable.Value)) continue;
            _values[variable.Vid] = variable.ToItem(variable.Value);
            _previous.Remove(variable.Vid);
        }

        var reports = old.Reports.ToDictionary(r => r.Rptid);
        foreach (uint gone in reports.Keys.Except(model.Reports.Select(r => r.Rptid))) if (_ownReports.Remove(gone)) _reports.Remove(gone);
        foreach (var report in model.Reports)
        {
            if (reports.GetValueOrDefault(report.Rptid)?.Vids == report.Vids) continue;
            _reports[report.Rptid] = EquipmentSetting.Ids(report.Vids).ToArray();
            _ownReports.Add(report.Rptid);
        }

        var events = old.Events.ToDictionary(e => e.Ceid);
        foreach (uint gone in events.Keys.Where(ceid => !_events.ContainsKey(ceid)))
        {
            _eventsEnabled.Remove(gone);
            _links.Remove(gone);
        }
        foreach (var item in model.Events)
        {
            var before = events.GetValueOrDefault(item.Ceid);
            if (before?.Off != item.Off) Switch(_eventsEnabled, item.Ceid, !item.Off);
            if (before?.Rptids == item.Rptids) continue;
            _links[item.Ceid] = EquipmentSetting.Ids(item.Rptids).ToList();
            _ownLinks.Add(item.Ceid);
        }
        // 없어진 VID와 RPTID는 호스트가 정한 리포트에서도 뺀다
        foreach (var (id, vids) in _reports.ToList()) if (!vids.All(_variables.ContainsKey)) _reports[id] = vids.Where(_variables.ContainsKey).ToArray();
        foreach (var linked in _links.Values) linked.RemoveAll(id => !_reports.ContainsKey(id));

        var alarms = old.Alarms.ToDictionary(a => a.Alid);
        _alarmsEnabled.IntersectWith(_alarms.Keys);
        _alarmsSet.IntersectWith(_alarms.Keys);
        foreach (var alarm in model.Alarms) if (alarms.GetValueOrDefault(alarm.Alid)?.Off != alarm.Off) Switch(_alarmsEnabled, alarm.Alid, !alarm.Off);

        var recipes = old.Recipes.ToDictionary(r => r.Ppid);
        foreach (string gone in recipes.Keys.Except(model.Recipes.Select(r => r.Ppid))) _programs.Remove(gone);
        foreach (var recipe in model.Recipes) if (recipes.GetValueOrDefault(recipe.Ppid)?.Body != recipe.Body) _programs[recipe.Ppid] = recipe.ToItem();
    }

    // 전원을 끈 상태
    private void Clear()
    {
        StopAll();
        _values.Clear();
        _previous.Clear();
        _reports.Clear();
        _links.Clear();
        _ownReports.Clear();
        _ownLinks.Clear();
        _eventsEnabled.Clear();
        _alarmsEnabled.Clear();
        _alarmsSet.Clear();
        _programs.Clear();
        _formattedPrograms.Clear();
        (_clockOffset, _recipe, _terminal) = (TimeSpan.Zero, "", "");
        _objects.Clear();
        _objects.AddRange(new SimObject[]
        {
            new("Carrier", "CARRIER-01", new() { ["Capacity"] = Item.U1(25), ["SubstrateCount"] = Item.U1(25), ["LocationID"] = Item.A("LP1"), ["Usage"] = Item.A("PRODUCT") }),
            new("Carrier", "CARRIER-02", new() { ["Capacity"] = Item.U1(25), ["SubstrateCount"] = Item.U1(13), ["LocationID"] = Item.A("LP2"), ["Usage"] = Item.A("DUMMY") }),
            new("Substrate", "W01", new() { ["LotID"] = Item.A("LOT001"), ["SubstState"] = Item.U1(0), ["SubstProcState"] = Item.U1(0) }),
            new("Substrate", "W02", new() { ["LotID"] = Item.A("LOT001"), ["SubstState"] = Item.U1(0), ["SubstProcState"] = Item.U1(0) }),
            new("Substrate", "W03", new() { ["LotID"] = Item.A("LOT001"), ["SubstState"] = Item.U1(0), ["SubstProcState"] = Item.U1(0) }),
        });
    }

    private void StopAll()
    {
        foreach (var run in _runs.ToArray()) run.Stop.Cancel();
        foreach (var trace in _traces.Values.ToArray()) trace.Cancel();
        _runs.Clear();
        _traces.Clear();
        (_process, _paused) = (null, false);
    }

    // ---------- 통신과 Control State ----------

    private static bool IsOnlineState(ControlState state) => state is ControlState.OnlineLocal or ControlState.OnlineRemote;

    // 상태를 바꾸고 그 상태의 이벤트를 낸다. ON-LINE을 떠난다는 이벤트까지는 보낸다 (E30)
    private void SetControl(ControlState next)
    {
        if (next == _control) return;
        Log.Info($"{Tag}{NameOf(_control)} → {NameOf(next)}");
        bool leaving = IsOnlineState(_control);
        uint? vid = _uses.TryGetValue(VariableUse.ControlState, out var variable) ? variable.Vid : null;
        if (vid != null) _previous[vid.Value] = Steady(variable!);
        _control = next;
        var trigger = next switch
        {
            ControlState.EquipmentOffline => EventTrigger.EquipmentOffline,
            ControlState.HostOffline => EventTrigger.HostOffline,
            ControlState.OnlineLocal => EventTrigger.OnlineLocal,
            ControlState.OnlineRemote => EventTrigger.OnlineRemote,
            _ => EventTrigger.None,
        };
        foreach (var item in _model.Events)
            if (trigger != EventTrigger.None && item.When == trigger || item.When == EventTrigger.ValueChanged && item.Of == vid) Raise(item.Ceid, leaving);
    }

    private void OnStateChanged(object? sender, HsmsState state)
    {
        lock (_gate)
        {
            _communicating = false; // 연결이 바뀌면 통신 확립부터 다시 (E30)
            foreach (var trace in _traces.Values.ToArray()) trace.Cancel();
            _traces.Clear();
        }
        if (state == HsmsState.Selected) _ = EstablishAsync();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void SetCommunicating()
    {
        if (_communicating) return;
        _communicating = true;
        Log.Debug($"{Tag}통신 확립");
        TryOnline();
    }

    // E30 통신 확립: COMMACK 0이 올 때까지 S1F13을 다시 보낸다. 그동안 호스트가 S1F13을 보내도 확립된다
    private async Task EstablishAsync()
    {
        while (_connection.State == HsmsState.Selected && !IsCommunicating && !_disposed.IsCancellationRequested)
        {
            Item identity;
            double retry;
            lock (_gate) (identity, retry) = (Identity(), Setting(VariableUse.EstablishCommunicationsTimeout, 10));
            try
            {
                var reply = await _connection.SendAsync(new SecsMessage(1, 13, true, identity)).ConfigureAwait(false);
                if (reply is { Function: 14, Item: { Format: SecsFormat.L, Count: > 0 } body } && ScenarioText.ValueText(body[0]) == "0")
                {
                    lock (_gate) SetCommunicating();
                    Changed?.Invoke(this, EventArgs.Empty);
                    return;
                }
                Log.Debug($"{Tag}S1F13에 {reply?.Name ?? "회신 없음"} — 다시 보낸다");
            }
            catch (Exception ex) { Log.Debug($"{Tag}S1F13 실패: {ex.Message}"); }
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Max(retry, 1)), _disposed.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    // ATTEMPT ON-LINE이고 통신이 확립되어 있으면 S1F1을 보낸다
    private void TryOnline()
    {
        if (_control == ControlState.AttemptOnline && _communicating) _ = AttemptOnlineAsync(++_attempt);
    }

    // E30: S1F2가 오면 ON-LINE, S1F0이거나 답이 없으면 EQUIPMENT OFF-LINE. 끊긴 것이면 그대로 두었다가 다시 확립된 다음에 보낸다
    private async Task AttemptOnlineAsync(int attempt)
    {
        bool accepted = false;
        string problem = "";
        try
        {
            await Task.Delay(Tick, _disposed.Token).ConfigureAwait(false); // 지금 보내는 S1F14보다 뒤에
            var reply = await _connection.SendAsync(new SecsMessage(1, 1, true)).ConfigureAwait(false);
            accepted = reply?.Function == 2;
            problem = $"{reply?.Name}";
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { problem = ex.Message; }
        lock (_gate)
        {
            if (attempt != _attempt || _control != ControlState.AttemptOnline || !accepted && !_communicating) return;
            if (!accepted) Log.Warn($"{Tag}ON-LINE 실패: 호스트가 S1F2로 답하지 않음 ({problem})");
            SetControl(accepted ? OnlineState : ControlState.EquipmentOffline);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // 보고는 하나씩 보내고 회신(T3)까지 기다린다 — 순서가 섞이지 않게
    private async Task SendLoopAsync()
    {
        await foreach (var outgoing in _outbox.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            var message = outgoing.Message;
            SecsMessage? reply = null;
            try
            {
                reply = await _connection.SendAsync(message).ConfigureAwait(false);
                if (reply != null && (reply.Function == 0 || ReplyCode.Of(reply.Stream, reply.Function) is { } code && ScenarioText.Find(reply.Item, code.Path) is { } ack && !code.Accepts.Contains(ScenarioText.ValueText(ack))))
                    Log.Warn($"{Tag}{message.Name} 거절됨: {(reply.Function == 0 ? reply.Name : ReplyCode.Describe(reply))}");
            }
            catch (Exception ex) { if (!_disposed.IsCancellationRequested) Log.Warn($"{Tag}{message.Name} 보내기 실패: {ex.Message}"); }
            outgoing.Reply.TrySetResult(reply);
        }
    }

    // 보낼 메시지와, 그 회신을 기다리는 쪽
    private sealed record Outgoing(SecsMessage Message)
    {
        public TaskCompletionSource<SecsMessage?> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    // 하고 있는 명령
    private sealed class Run
    {
        public Run(CommandModel command, IReadOnlyDictionary<string, string> parameters) => (Command, Parameters, Rounds) = (command, parameters, new int[command.Steps.Count]);

        public CommandModel Command { get; }

        public IReadOnlyDictionary<string, string> Parameters { get; }

        /// <summary>다음에 할 단계 (0부터).</summary>
        public int Next { get; set; }

        /// <summary>되풀이 단계마다 지금까지 돈 횟수.</summary>
        public int[] Rounds { get; }

        /// <summary>더 기다릴 시간.</summary>
        public TimeSpan Left { get; set; }

        /// <summary>기다리는 회신. 받지 못하면 null로 끝난다.</summary>
        public Task<SecsMessage?>? Asked { get; set; }

        /// <summary>마지막으로 보낸 메시지의 회신.</summary>
        public SecsMessage? Reply { get; set; }

        public CancellationTokenSource Stop { get; } = new();
    }

    private sealed record SimObject(string Type, string Id, Dictionary<string, Item> Values)
    {
        public Item Get(string attribute) => attribute switch { "ObjID" => Item.A(Id), "ObjType" => Item.A(Type), _ => Values[attribute] };
    }
}

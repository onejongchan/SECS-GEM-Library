using System.Text.RegularExpressions;

namespace SecsGem.Simulation.Scenarios;

/// <summary>
/// 통신 로그에서 고른 메시지를 같은 순서로 되풀이하는 시나리오. 이쪽(role)이 보낸 것은 보내고 회신을 확인하며, 상대가 보낸 것은 CEID 등이 같은 메시지를 기다린다.
/// 원격 명령의 파라미터(LOTID 등), PPID, S14의 OBJID(Strip ID)는 변수가 되고, 다른 메시지에 같은 값이 있으면 그 변수를 쓴다.
/// 실패했을 때의 갈래와 지연은 만들지 않는다: 하나라도 다르면 그 단계에서 FAIL로 끝난다.
/// </summary>
public sealed class LogScenario
{
    private const int LongEnough = 4;       // 이보다 짧은 글자는 다른 메시지에 우연히 같은 값이 있을 수 있다
    private const double UnknownWait = 60;  // 시각이 없는 로그에서 기다리는 시간(초)

    private readonly IReadOnlyDictionary<string, string> _events;
    private readonly DateTime _day;
    private readonly List<(string Name, string Value, string Variable)> _values = new();
    private readonly Dictionary<string, string> _names = new(); // 메시지 설정의 내용과 이름
    private DateTime? _last; // 앞 메시지의 시각

    /// <param name="writer">로그를 쓴 쪽.</param>
    /// <param name="primaries">고른 1차 메시지. 모두 <see cref="IsUsable"/>이어야 한다.</param>
    /// <param name="answer">Host가 시나리오 없이도 하는 회신. 로그의 회신이 이와 같으면 회신 단계를 만들지 않는다.</param>
    /// <param name="events">CEID의 이름 (모르면 비운다).</param>
    /// <param name="day">날짜가 없는 로그의 날짜.</param>
    public LogScenario(string name, ScenarioRole role, ScenarioRole writer, IReadOnlyCollection<LogMessage> primaries, Func<SecsMessage, SecsMessage> answer,
                       IReadOnlyDictionary<string, string> events, DateTime day)
    {
        (_events, _day) = (events, day.Date);
        Scenario = new Scenario { Name = name, Role = role };
        Record = new RunRecord { Role = role, Outcome = RunOutcome.Logged };

        // 회신도 로그대로 보낼 메시지. 한 SxFy는 모두 시나리오가 회신하거나 모두 자동 회신이어야 한다 (ScenarioRunner). 시각은 늘 지금 시각으로 답한다
        static SecsMessage? Reply(LogMessage m) => m.Reply?.Message is { } reply && reply.Function == m.Message.Function + 1 ? reply : null;
        var answered = primaries.Where(m => !IsOurs(m, role, writer) && Reply(m) is { } reply && m.Message.Name != "S2F17"
            && (role == ScenarioRole.Equipment || reply.ToString() != answer(m.Message).ToString())).Select(m => m.Message.Name).ToHashSet();
        foreach (var m in primaries)
        {
            if (IsOurs(m, role, writer))
            {
                Add(new ScenarioStep { Kind = StepKind.Send, Message = Preset(m.Message) }, m, m.Message, true);
                if (m.Message.ReplyExpected) Add(WaitReply(m), m.Reply, m.Reply?.Message, false);
                continue;
            }
            Add(WaitPrimary(m), m, m.Message, false);
            if (answered.Contains(m.Message.Name) && (Reply(m) ?? (role == ScenarioRole.Host ? answer(m.Message) : null)) is { } ours)
                Add(new ScenarioStep { Kind = StepKind.Send, Message = Preset(ours) }, m.Reply, ours, true);
        }
        Add(new ScenarioStep { Kind = StepKind.End }, null, null, false);
        Record.Seconds = _last is { } end && Record.Started != default ? Math.Max(0, (end - Record.Started).TotalSeconds) : 0;
        Record.Inputs = Record.Variables = Scenario.Variables;
    }

    /// <summary>만든 시나리오. 메시지 설정은 <see cref="Messages"/>의 이름으로 가리킨다.</summary>
    public Scenario Scenario { get; }

    public List<MessagePreset> Messages { get; } = new();

    public MessagePreset? Find(string message) => Messages.Find(m => m.Name == message);

    /// <summary>같은 단계들로 옮긴 로그. 실행 이력에 두면 시험한 결과를 항목마다 로그와 비교할 수 있다. 시나리오의 이름과 사본은 저장할 때 채운다.</summary>
    public RunRecord Record { get; }

    public static bool IsOurs(LogMessage primary, ScenarioRole role, ScenarioRole writer) => primary.IsFromEquipment(writer) == (role == ScenarioRole.Equipment);

    /// <summary>시나리오에 넣을 수 있는가. 본문을 읽지 못했거나 어느 쪽이 보냈는지 모르면 넣을 수 없다.</summary>
    public static bool IsUsable(LogMessage primary, ScenarioRole writer) =>
        primary.Problem.Length == 0 && primary.Reply is not { Problem.Length: > 0 } && primary.IsFromEquipment(writer) != null;

    /// <summary>시나리오에 넣지 않는 편이 나은 까닭 (정상 흐름이 아니거나, 다시 실행할 때 오지 않을 메시지). 없으면 빈 글자.</summary>
    public static string Doubt(LogMessage primary, ScenarioRole role, ScenarioRole writer)
    {
        if (primary.Problem.Length > 0) return primary.Problem;
        if (primary.Reply is { Problem.Length: > 0 } unread) return $"{unread.Message.Name}: {unread.Problem}";
        if (primary.IsFromEquipment(writer) == null) return "보낸 쪽을 모름";
        if (primary.Message.ReplyExpected && primary.Reply == null) return "회신 없음";
        if (primary.Reply?.Message is { } reply)
        {
            if (reply.Function == 0) return $"{reply.Name} (중단)";
            if (reply.Stream == 9) return ReplyCode.DescribeError(reply);
            if (ReplyCode.Of(reply.Stream, reply.Function) is { } code && ScenarioText.Find(reply.Item, code.Path) is { } value && !code.Accepts.Contains(ScenarioText.ValueText(value)))
                return ReplyCode.Describe(reply);
        }
        return (IsOurs(primary, role, writer), primary.Message.Stream, primary.Message.Function) switch
        {
            (false, 1, 1) or (false, 1, 13) or (false, 2, 17) => "연결할 때 오는 메시지",
            (false, 5, 1) => "알람",
            (_, 6, 1) => "트레이스",
            (_, 9, _) => "오류 보고",
            (true, 2, 31) => "시계를 로그의 시각으로 맞춤",
            _ => "",
        };
    }

    /// <summary>무엇에 대한 메시지인지 (예: RCMD START, CEID 315 Lot End, 회신이면 HCACK 0). 그런 항목이 없는 메시지면 빈 글자.</summary>
    public static string Subject(SecsMessage message, IReadOnlyDictionary<string, string> events) =>
        Key(message) is var (name, path) && ScenarioText.Find(message.Item, path) is { } item ? $"{name} {KeyText(message, item, events)}"
        : ReplyCode.Of(message.Stream, message.Function) is { } code && ScenarioText.Find(message.Item, code.Path) is { } ack ? $"{code.Name} {ScenarioText.ValueText(ack)}" : "";

    // 같은 SxFy끼리 가르는 항목의 이름과 경로
    private static (string Name, string Path)? Key(SecsMessage message) => (message.Stream, message.Function) switch
    {
        (2, 21) => ("RCMD", "0"),
        (2, 41) => ("RCMD", "1"),
        (2, 49) => ("RCMD", "3"),
        (5, 1) => ("ALID", "2"),
        (6, 1) => ("TRID", "1"),
        (6, 3) or (6, 11) or (6, 13) => ("CEID", "2"),
        (14, 1) or (14, 3) => ("OBJTYPE", "2"),
        _ => null,
    };

    private static string KeyText(SecsMessage message, Item key, IReadOnlyDictionary<string, string> events)
    {
        var text = ScenarioText.ValueText(key);
        if (message.Stream == 6 && events.TryGetValue(text, out var name)) return $"{text} {name}";
        return IsCleared(message) ? $"{text} 해제" : text;
    }

    // S5F1의 ALCD는 발생이면 맨 위 비트가 1이다
    private static bool IsCleared(SecsMessage message) =>
        message is { Stream: 5, Function: 1 } && ScenarioText.Find(message.Item, "1") is { Format: SecsFormat.B, Count: 1 } code && code.GetValue<byte>() < 0x80;

    private DateTime At(DateTime time) => time.Year > 1 ? time : _day + time.TimeOfDay;

    private void Add(ScenarioStep step, LogMessage? logged, SecsMessage? message, bool sent)
    {
        step.Id = $"{Scenario.Steps.Count + 1:00}";
        if (Scenario.Steps.Count > 0) Scenario.Steps[^1].Next = step.Id;
        Scenario.Steps.Add(step);
        if (message == null && step.Kind != StepKind.End) return; // 로그에 없는 회신
        var before = _last;
        var time = logged?.Time is { } at ? At(at) : before ?? _day;
        _last = time;
        if (Record.Steps.Count == 0) Record.Started = time;
        Record.Steps.Add(new StepResult
        {
            StepId = step.Id, Kind = step.Kind, Outcome = StepOutcome.Passed, Started = time, Seconds = Math.Max(0, (time - (before ?? time)).TotalSeconds),
            Detail = "통신 로그", Message = message?.ToString() ?? "", Code = ReplyCode.Describe(message),
        });
        if (message != null)
            Record.Log.Add(new CommEntry { Time = time, StepId = step.Id, Sent = sent, Message = message.Name + (message.ReplyExpected ? " W" : ""), Data = ScenarioText.Summary(message), Result = "통신 로그", Sml = message.ToString() });
    }

    // 회신: 코드가 있으면 로그와 같은 뜻(수락이면 수락)인지 본다. 시간 제한은 T3
    private static ScenarioStep WaitReply(LogMessage primary)
    {
        var (sent, reply) = (primary.Message, primary.Reply?.Message);
        if (reply?.Stream == 9) return new() { Kind = StepKind.Wait, Expect = reply.Name, Timeout = 10, Title = ReplyCode.DescribeError(reply) };
        var step = new ScenarioStep { Kind = StepKind.Wait, Expect = $"S{sent.Stream}F{sent.Function + 1}" };
        if (reply is not { Function: > 0 } || ReplyCode.Of(reply.Stream, reply.Function) is not { } code || ScenarioText.Find(reply.Item, code.Path) is not { } item) return step;
        if (ScenarioText.ValueText(item) is not { Length: > 0 } value) return step;
        var values = code.Accepts.Contains(value) ? code.Accepts : new[] { value };
        step.Conditions = values.Select(v => new Condition { Left = $"{{{code.Path}}}", Right = v }).ToList();
        step.Any = values.Count > 1;
        step.Title = $"{code.Name} {string.Join(" 또는 ", values)}";
        return step;
    }

    private ScenarioStep WaitPrimary(LogMessage m)
    {
        var step = new ScenarioStep { Kind = StepKind.Wait, Expect = m.Message.Name, Title = Subject(m.Message, _events) };
        // 로그에서 걸린 시간의 두 배에 30초를 더해, 10초 단위로 올린다. 첫 단계면 상대가 시작할 때까지 끝없이 기다린다
        if (Scenario.Steps.Count > 0)
            step.Timeout = m.Time is { } time && _last is { } last ? Math.Ceiling((30 + 2 * Math.Max(0, (At(time) - last).TotalSeconds)) / 10) * 10 : UnknownWait;

        void Require(string path, string value)
        {
            if (value.Trim().Length > 0) step.Conditions.Add(new Condition { Left = $"{{{path}}}", Right = value });
        }
        string key = Key(m.Message)?.Path ?? "";
        if (ScenarioText.Find(m.Message.Item, key) is { } item) Require(key, ScenarioText.ValueText(item));
        if (m.Message is { Stream: 5, Function: 1 } && ScenarioText.Find(m.Message.Item, "1") is { } alarm) Require("1", ScenarioText.ValueText(alarm));
        foreach (var (path, value, name) in Values(m.Message).Where(v => v.Path != key))
        {
            if (Known(name, value) is { } variable) Require(path, $"{{{variable}}}");
            else if (name.Length > 0) step.Set.Add(new Assignment { Variable = NewVariable(name, value), Value = $"{{{path}}}" });
        }
        return step;
    }

    // 보낼 메시지의 설정 이름. 내용이 같으면 하나만 만든다
    private string Preset(SecsMessage message)
    {
        var preset = MessagePreset.From("", message);
        foreach (var (path, value, name) in Values(message))
        {
            var item = path.Split('.').Aggregate(preset.Body!, (at, part) => part == "0" ? at : at.Items[int.Parse(part) - 1]);
            if (Known(name, value) is { } variable) item.Value = $"{{{variable}}}";
            else if (SmlReader.IsXml(value)) // 맵 XML 안의 Strip ID
                item.Value = _values.Where(v => v.Value.Length >= LongEnough).Aggregate(value, (xml, v) => xml.Replace($"\"{v.Value}\"", $"\"{{{v.Variable}}}\""));
            else if (name.Length > 0)
            {
                item.Value = $"{{{NewVariable(name, value)}}}";
                Scenario.Variables.Add(new Assignment { Variable = _values[^1].Variable, Value = value });
            }
            item.Name = name;
        }
        if (Key(message) is var (keyName, keyPath) && int.Parse(keyPath) is > 0 and var place && place <= preset.Body?.Items.Count) preset.Body.Items[place - 1].Name = keyName;

        string content = ScenarioJson.Serialize(preset);
        if (_names.TryGetValue(content, out var known)) return known;
        var title = Key(message) is var (_, path1) && ScenarioText.Find(message.Item, path1) is { } key ? KeyText(message, key, _events) : Subject(message, _events);
        preset.Name = Numbered($"{message.Name} {title}".Trim(), " (", ")", taken => Messages.Exists(m => string.Equals(m.Name, taken, StringComparison.OrdinalIgnoreCase)));
        Messages.Add(preset);
        return _names[content] = preset.Name;
    }

    // 변수로 볼 값: 이름이 있는 값(원격 명령의 파라미터, PPID)과, 그와 같은지 견줄 만큼 긴 글자
    private static IEnumerable<(string Path, string Value, string Name)> Values(SecsMessage message)
    {
        var parameter = (message.Stream, message.Function) switch { (2, 41) => @"^2\.\d+\.2$", (2, 49) => @"^4\.\d+\.2$", _ => null };
        var recipe = (message.Stream, message.Function) switch { (7, 1) or (7, 3) or (7, 6) or (7, 23) or (7, 26) => "1", (7, 5) or (7, 25) => "0", _ => null };
        bool hasObjects = message is { Stream: 14, Function: 1 or 3 };
        foreach (var (path, item) in ScenarioText.Walk(message.Item))
        {
            if (item.Format == SecsFormat.L) continue;
            var name = path == recipe ? "PPID"
                : hasObjects && Regex.IsMatch(path, @"^3\.\d+$") ? "OBJID"
                : parameter != null && Regex.IsMatch(path, parameter) && ScenarioText.Find(message.Item, path[..^1] + "1") is { } label ? ScenarioText.ValueText(label).Trim() : "";
            bool text = item.Format is SecsFormat.A or SecsFormat.J or SecsFormat.C2;
            if (name.Length == 0 && !text) continue;
            var value = ScenarioText.ValueText(item);
            if (name.Length > 0 && value.Length > 0 || value.Trim().Length >= LongEnough) yield return (path, value, name);
        }
    }

    private string? Known(string name, string value) => _values.Find(v => v.Value == value && (v.Name == name || value.Length >= LongEnough)).Variable;

    // 이름이 같은데 값이 다르면 번호를 붙인다 (LOTID, LOTID2)
    private string NewVariable(string name, string value)
    {
        var clean = Regex.Replace(name, @"[{}:=\s]", "");
        if (clean.Length == 0 || ScenarioText.IsPath(clean)) clean = "P" + clean; // {1.2}는 항목 경로다
        var variable = Numbered(clean, "", "", taken => _values.Exists(v => v.Variable == taken));
        _values.Add((name, value, variable));
        return variable;
    }

    private static string Numbered(string name, string before, string after, Func<string, bool> isTaken)
    {
        var free = name;
        for (int i = 2; isTaken(free); i++) free = $"{name}{before}{i}{after}";
        return free;
    }
}

using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace SecsGem.Simulation.Scenarios;

/// <summary>통신 로그에서 읽은 메시지 하나.</summary>
public sealed class LogMessage
{
    internal bool? Sent;        // 로그를 쓴 쪽에서 본 방향 (SEND, RECV)
    internal bool? Equipment;   // 로그에 적힌 보낸 쪽 (EQ>>HOST)

    internal LogMessage(SecsMessage message) => Message = message;

    /// <summary>W를 적지 않는 로그가 있어서, 회신이 있는 메시지면 W가 있는 것으로 본다.</summary>
    public SecsMessage Message { get; internal set; }

    /// <summary>글에서 메시지 이름이 있는 줄 (1부터).</summary>
    public int Line { get; init; }

    /// <summary>날짜가 없는 로그면 0001-01-01의 시각이다. 시각도 없으면 null.</summary>
    public DateTime? Time { get; init; }

    /// <summary>연결 (예: Active 127.0.0.1:5000). 로그에 없으면 빈 글자.</summary>
    public string Connection { get; init; } = "";

    public string SystemBytes { get; init; } = "";

    /// <summary>본문을 읽지 못한 이유. 읽었으면 빈 글자.</summary>
    public string Problem { get; init; } = "";

    /// <summary>1차 메시지의 회신. SxF0이나, 장비가 이 메시지를 거절한 S9일 수도 있다. 로그에 없으면 null.</summary>
    public LogMessage? Reply { get; internal set; }

    /// <summary>보내고 받은 방향이 SEND, RECV처럼 로그를 쓴 쪽에서 본 것인가.</summary>
    public bool IsRelative => Equipment == null && Sent != null;

    /// <summary>장비가 보낸 메시지인가. writer는 로그를 쓴 쪽이다. 정할 수 없으면 null.</summary>
    public bool? IsFromEquipment(ScenarioRole writer) => Equipment ?? (Sent != null ? Sent == (writer == ScenarioRole.Equipment) : CommLog.Sender(Message));
}

/// <summary>
/// 통신 로그 글에서 읽은 메시지. 이 라이브러리의 로그뿐 아니라 SML 본문을 쓰는 다른 도구의 로그도 읽는다.
/// 메시지 이름(S6F11 W, Stream=6 Function=11)과 그 뒤의 본문을 찾고, 같은 줄이나 바로 윗줄에서 시각, 방향, System Bytes, 연결을 찾는다.
/// shortcut: 꺾쇠가 있는 SML만 읽는다, 꺾쇠 없는 목록이나 XML, 바이너리 로그가 필요하면 그 형식의 읽기를 따로 만든다
/// </summary>
public sealed class CommLog
{
    private static readonly TimeSpan ReplyWithin = TimeSpan.FromSeconds(120); // T3의 최댓값 (E37)

    private static readonly Dictionary<(byte, byte), MessageDirection> Directions = MessageCatalog.All.GroupBy(spec => (spec.Message.Stream, spec.Message.Function))
        .ToDictionary(group => group.Key, group => group.Select(spec => spec.Direction).Distinct().Count() == 1 ? group.First().Direction : MessageDirection.Both);

    private readonly Dictionary<string, string> _eventNames = new();

    private CommLog(List<LogMessage> messages)
    {
        var replies = messages.Select(m => m.Reply).OfType<LogMessage>().ToHashSet();
        MessageCount = messages.Count;
        Primaries = messages.Where(m => m.Message.Function % 2 == 1 && !replies.Contains(m)).ToList();
        LoneReplies = messages.Count(m => m.Message.Function % 2 == 0 && !replies.Contains(m));
        // S1F24 <L <L CEID CENAME <L VID...>>...>
        foreach (var item in messages.Where(m => m.Message is { Stream: 1, Function: 24, Item.Format: SecsFormat.L }).SelectMany(m => m.Message.Item!.Items).Where(item => item is { Format: SecsFormat.L, Count: >= 2 }))
            _eventNames[ScenarioText.ValueText(item[0])] = ScenarioText.ValueText(item[1]);
    }

    /// <summary>1차 메시지, 로그에 적힌 순서대로. 회신은 <see cref="LogMessage.Reply"/>에 있다.</summary>
    public IReadOnlyList<LogMessage> Primaries { get; }

    /// <summary>장비가 S1F24로 알려 준 CEID의 이름.</summary>
    public IReadOnlyDictionary<string, string> EventNames => _eventNames;

    /// <summary>회신까지 센 메시지 수.</summary>
    public int MessageCount { get; }

    /// <summary>1차 메시지를 찾지 못한 회신의 수 (로그가 중간부터 시작했거나 늦게 온 회신).</summary>
    public int LoneReplies { get; }

    /// <summary>파일마다 글 하나. 날짜가 있으면 먼저 시작한 파일부터 잇고, 없으면 준 순서대로 잇는다.</summary>
    public static CommLog Read(IEnumerable<string> texts)
    {
        var files = texts.Select(text => new Reader(text).Read()).Where(messages => messages.Count > 0).ToList();
        DateTime Start(List<LogMessage> messages) => messages.Find(m => m.Time != null)?.Time ?? default;
        if (files.All(messages => Start(messages).Year > 1)) files = files.OrderBy(Start).ToList();
        var all = files.SelectMany(messages => messages).ToList();
        Pair(all);
        return new CommLog(all);
    }

    /// <summary>
    /// 사람이 적거나 붙여 넣은 글에서 메시지 하나를 읽는다: SML이거나, 통신 로그에서 복사한 한 토막(시각과 방향이 있는 것). 여러 개면 첫 메시지다.
    /// 못 읽으면 SML로 읽을 때의 <see cref="FormatException"/>.
    /// </summary>
    public static SecsMessage ReadMessage(string text)
    {
        try { return SecsMessage.Parse(text); }
        catch (FormatException)
        {
            // 시각도 방향도 없으면 로그가 아니라 잘못 쓴 SML이다: 틀린 곳을 알린다
            if (new Reader(text).Read().FirstOrDefault() is { Problem: "" } m && (m.Time != null || m.Sent != null || m.Equipment != null)) return m.Message;
            throw;
        }
    }

    /// <summary>로그를 쓴 쪽을 한쪽만 보내는 메시지(S2F41, S6F11 등)의 방향으로 짐작한다. 모르면 null.</summary>
    public static ScenarioRole? GuessWriter(IReadOnlyCollection<LogMessage> primaries)
    {
        int equipment = primaries.Sum(m => Sender(m.Message) is { } side && m.Sent != null ? side == m.Sent ? 1 : -1 : 0);
        if (equipment == 0) // Active로 접속하는 쪽은 보통 호스트다
            equipment = primaries.Sum(m => m.Connection.StartsWith("Passive") ? 1 : m.Connection.StartsWith("Active") ? -1 : 0);
        return equipment == 0 ? null : equipment > 0 ? ScenarioRole.Equipment : ScenarioRole.Host;
    }

    // 메시지만 보고 장비가 보낸 것인지 안다 (한쪽만 보내는 메시지). S1F13에는 장비만 모델 이름을 넣고, 맵(StripMap 등)은 장비가 묻고 올린다
    internal static bool? Sender(SecsMessage message) => (message.Stream, message.Function) switch
    {
        (1, 13) => message.Item?.Count > 0,
        (14, 1 or 3) => ScenarioText.Find(message.Item, "2") is { } type && ScenarioText.ValueText(type).Trim().EndsWith("Map", StringComparison.OrdinalIgnoreCase),
        (9, _) => true,
        var name => Directions.GetValueOrDefault(name, MessageDirection.Both) switch
        {
            MessageDirection.HostToEquipment => false,
            MessageDirection.EquipmentToHost => true,
            _ => null,
        },
    };

    // 회신을 1차 메시지에 붙인다: System Bytes가 있으면 같은 것, 없으면 먼저 보낸 것
    private static void Pair(List<LogMessage> messages)
    {
        var open = new Dictionary<(string, byte, byte), List<LogMessage>>(); // 연결, Stream, Function마다 아직 회신이 없는 1차 메시지
        foreach (var m in messages)
        {
            var (stream, function) = (m.Message.Stream, m.Message.Function);
            if (stream == 9)
            {
                // S9F3, F5, F7의 본문은 거절한 메시지의 헤더 10바이트다. 로그의 System Bytes는 16진수일 수도 10진수일 수도 있다
                if (m.Message.Item is { Format: SecsFormat.B, Count: 10 } item && item.GetValues<byte>() is var header)
                {
                    uint id = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(6));
                    _ = new[] { $"{id:X}", $"{id}", "" }.Any(text => Answer(m, (byte)(header[2] & 0x7F), header[3], text));
                }
            }
            else if (function % 2 == 1)
            {
                var key = (m.Connection, stream, function);
                if (!open.TryGetValue(key, out var list)) open[key] = list = new();
                list.Add(m);
            }
            else if (function > 0) Answer(m, stream, (byte)(function - 1), m.SystemBytes);
            else // SxF0은 어느 Function의 회신인지 System Bytes로 안다
            {
                foreach (var key in open.Keys.Where(key => key.Item1 == m.Connection && key.Item2 == stream).ToList())
                    if (Answer(m, stream, key.Item3, m.SystemBytes)) break;
            }
        }

        bool Answer(LogMessage reply, byte stream, byte function, string systemBytes)
        {
            if (!open.TryGetValue((reply.Connection, stream, function), out var list)) return false;
            bool Fits(LogMessage m) => (m.Sent != reply.Sent || m.Sent == null) && (m.Equipment != reply.Equipment || m.Equipment == null) && !(reply.Time - m.Time > ReplyWithin);
            int at = systemBytes.Length > 0 && list.Exists(m => m.SystemBytes.Length > 0) ? list.FindLastIndex(m => m.SystemBytes == systemBytes && Fits(m)) : list.FindIndex(Fits);
            if (at < 0) return false;
            var primary = list[at];
            list.RemoveAt(at);
            primary.Reply = reply;
            if (!primary.Message.ReplyExpected) primary.Message = new SecsMessage(stream, function, true, primary.Message.Item);
            return true;
        }
    }

    // 로그 글 하나를 읽는다
    private sealed class Reader
    {
        private const string Host = "(?:HOST|H|EAP|MES|CIM|TC|호스트)", Tool = "(?:EQUIPMENT|EQUIP|EQPT?|EQ|E|TOOL|MACHINE|장비|설비)", Right = "(?:-+>|=+>|>+|→)", Left = "(?:<-+|<=+|<+|←)";
        private const string SentWord = @"(?<!\w)(?:SEND|SENT|SND|TX|OUTGOING|(?-i:OUT)|송신)(?!\w)", ReceivedWord = @"(?<!\w)(?:RECV|RECEIVED?|RCVD?|RX|INCOMING|(?-i:IN)|수신)(?!\w)";
        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;

        // 메시지 이름: S6F11 W, 'S6F11'W, S06F11 (W), Stream=6 Function=11
        private static readonly Regex Name = new(@"(?<!\w)S(?<s>\d{1,3})\s?,?\s?F(?<f>\d{1,3})(?<w>['""]?[\s,(\[]{0,3}W)?(?!\w)|(?<!\w)stream\W{0,3}(?<s>\d{1,3})\W{1,6}function\W{0,3}(?<f>\d{1,3})(?!\w)", Options);
        private static readonly Regex BodyStart = new($@"<\s*(?:{string.Join('|', SmlReader.Formats.Keys)})(?=[\s,\[>'""/])", Options);
        private static readonly Regex ItemStart = new(@"\G<\s*(\w+)", Options);

        private static readonly Regex Clock = new(@"(?:(?<y>\d{4}|\d{2})[-/.](?<mo>\d{1,2})[-/.](?<d>\d{1,2})[\sT_-]{1,3})?(?<![\d:.])(?<h>\d{1,2}):(?<mi>\d{2}):(?<s>\d{2})(?:[.,:](?<f>\d{1,7}))?(?!:?\d)"
            + @"|(?<![\w=:.])(?<y>\d{4})(?<mo>\d{2})(?<d>\d{2})[\sT_-]?(?<h>\d{2})(?<mi>\d{2})(?<s>\d{2})[.,]?(?<f>\d{2,3})?(?![\w.])|(?<![\w=:.])(?<h>\d{2})(?<mi>\d{2})(?<s>\d{2})(?<f>\d{3})(?![\w.])", Options);
        // 보낸 쪽이 적힌 방향, 그다음 로그를 쓴 쪽에서 본 방향. 혼자 있는 꺾쇠(> S1F1 W)는 메시지 앞에 있을 때만 방향이다
        private static readonly Regex Between = new($@"(?<!\w)(?:(?<eq>{Tool}\s*{Right}\s*{Host}|{Host}\s*{Left}\s*{Tool})|{Host}\s*{Right}\s*{Tool}|{Tool}\s*{Left}\s*{Host})(?!\w)", Options);
        private static readonly Regex Way = new($@"(?<sent>{SentWord}|-+>|=+>|→|(?<![-=<>\w])>(?=\s*\{{|\s+['""]?S\d))|{ReceivedWord}|<-+|<=+|←|(?<![-=<>\w])<(?=\s*\{{|\s+['""]?S\d)", Options);
        private static readonly Regex Bytes = new(@"(?<!\w)(?:system\s?bytes?|sys\s?bytes?|system|sys|txid|tid|tkx|transaction\s?id)\s*[=:#(\[]\s*(?:0x)?(?<id>[0-9A-F]+)(?!\w)|\[0x(?<id>[0-9A-F]{1,8})\]", Options);
        private static readonly Regex Link = new(@"\[(?<c>(?:Active|Passive) [^\]]+)\]|(?<![\w.])(?<c>\d{1,3}(?:\.\d{1,3}){3}(?::\d{1,5})?)(?![\w.])", Options);
        private static readonly Regex WaitBit = new(@"(?<!\w)(?:w-?\s?bit|w|require_?response|reply_?expected)\s*[=:]\s*(?:1|T|TRUE|ON|YES)(?!\w)", Options);

        // 본문이 없는 메시지와, 메시지를 말하기만 하는 줄을 가린다
        private static readonly Regex NotProse = new($@"\w[\w-]*\s*[=:]\s*[\w.]+|0x[0-9A-F]+|{SentWord}|{ReceivedWord}|{Between}", Options);
        private static readonly Regex Letter = new(@"\p{L}", Options);
        private static readonly Regex Turn = new(@"\G\W{0,3}(?:Primary|Secondary)(?!\w)", Options); // S2F42  Secondary outgoing len=7
        private static readonly Regex Trouble = new(@"fail|error|time-?\s?out|unexpected|illegal|invalid|(?<!\w)(?:not|T3)(?!\w)|실패|오류|초과", Options);

        private static readonly Regex Count = new(@"\G\s*(?:,\s*(?<n>\d+)|,?\s*\[\s*(?<n>\d+)[^\]>]*\])", Options);
        private static readonly Regex ClosedList = new(@"\G\s*,?\s*(?:\[\s*(?<n>\d+)[^\]>]*\]|(?<n>\d+))\s*>", Options); // <L [2]>
        private static readonly Regex TextCount = new(@"\G\s*(?<n>\d+)(?=(?:\s+(?:[A-Z_]\w*\s*)?)?['""])", Options); // <A 3 CEID '102'>
        private static readonly Regex QuoteEnd = new(@"\G.\s*(?:>|['""]|0x[0-9A-F]{1,2}[\s>'""]|/\*)", Options);
        private static readonly Regex SmlText = new(@"\G\s*(?:""|0x)", Options);
        private static readonly Regex Code = new(@"(?<!\w)0x([0-9A-F]{1,2})(?!\w)", Options);
        private static readonly Regex BareHex = new(@"^(?:0[0-9A-F]|[0-9A-F][A-F]|[A-F][0-9])$", Options);        // 0x 없이 쓴 바이트
        private static readonly Regex Comment = new(@"/\*.*?\*/", Options | RegexOptions.Singleline);

        private readonly string _text;
        private int _pos;

        public Reader(string text) => _text = text;

        public List<LogMessage> Read()
        {
            var messages = new List<LogMessage>();
            int done = 0, line = 1, counted = 0; // done: 앞 메시지가 끝난 자리
            for (var name = Name.Match(_text); name.Success;)
            {
                var next = name.NextMatch();
                int end = name.Index + name.Length, lineEnd = LineEnd(end);
                int start = Math.Max(LineStart(name.Index), done);
                int limit = Math.Min(next.Success ? next.Index : _text.Length, LineEnd(LineEnd(lineEnd))); // 본문은 늦어도 두 줄 아래에서 시작한다
                var body = BodyStart.Match(_text, end, Math.Max(0, limit - end));
                if (!byte.TryParse(name.Groups["s"].Value, out byte stream) || stream is 0 or > 127 || !byte.TryParse(name.Groups["f"].Value, out byte function)
                    || !body.Success && IsRepeated(stream, function, next, lineEnd))
                {
                    name = next;
                    continue;
                }

                Item? item = null;
                var problem = "";
                var facts = Read(start, body.Success ? Math.Min(body.Index, lineEnd) : lineEnd);
                if (body.Success)
                {
                    _pos = body.Index;
                    try
                    {
                        item = ReadItem(0);
                        if (BodyStart.Match(_text, _pos) is { Success: true } more && _text.AsSpan(_pos, more.Index - _pos).IsWhiteSpace()) throw new FormatException("SML 본문이 아닙니다");
                    }
                    catch (FormatException ex) { (problem, _pos) = (ex.Message, lineEnd); }
                }
                else if (!IsMessage(name, start, lineEnd, facts))
                {
                    name = next;
                    continue;
                }
                else _pos = lineEnd;

                // 이름만 있는 줄이면 시각과 방향은 윗줄에 있다
                if (!facts.HasWay && start > done && Read(Math.Max(LineStart(start - 1), done), start - 1) is var above && (facts.Time == null || facts.Time == above.Time))
                    facts = above with { Wait = facts.Wait || above.Wait, SystemBytes = facts.SystemBytes.Length > 0 ? facts.SystemBytes : above.SystemBytes };
                for (; counted < name.Index; counted++)
                    if (_text[counted] == '\n') line++;
                messages.Add(new LogMessage(new SecsMessage(stream, function, function % 2 == 1 && (name.Groups["w"].Success || facts.Wait), item))
                {
                    Line = line,
                    Time = facts.Time,
                    Connection = facts.Connection,
                    SystemBytes = facts.SystemBytes,
                    Problem = problem,
                    Sent = facts.Sent,
                    Equipment = facts.Equipment,
                });
                done = _pos;
                name = Name.Match(_text, _pos); // 본문이 없으면 다음 줄부터: 같은 줄에 또 있는 이름은 설명이다 (S1F1 W, reply S1F2)
            }
            return messages;
        }

        private int LineStart(int at) => at == 0 ? 0 : _text.LastIndexOf('\n', at - 1) + 1;

        private int LineEnd(int at) => at < _text.Length && _text.IndexOf('\n', at) is >= 0 and var end ? end + 1 : _text.Length;

        // 같은 줄이나 바로 아랫줄에 같은 이름을 또 쓰는 로그: 본문이 붙은 뒤엣것을 쓴다
        private bool IsRepeated(byte stream, byte function, Match next, int lineEnd) =>
            byte.TryParse(next.Groups["s"].Value, out byte s) && s == stream && byte.TryParse(next.Groups["f"].Value, out byte f) && f == function
            && (next.Index < lineEnd || next.Index < LineEnd(lineEnd) && !Read(lineEnd, LineEnd(lineEnd)).HasWay);

        // 본문이 없으면: 방향 뒤에 있거나, 뒤에 다른 말이 없고 W나 방향이 있거나 혼자 있는 이름만 메시지다
        private bool IsMessage(Match name, int start, int lineEnd, Facts facts)
        {
            if (Trouble.IsMatch(_text.AsSpan(start, lineEnd - start))) return false;
            if (facts.WayAt < name.Index || Turn.IsMatch(_text, name.Index + name.Length)) return true;
            return !Letter.IsMatch(NotProse.Replace(_text[(name.Index + name.Length)..lineEnd], " "))
                && (name.Groups["w"].Success || facts.HasWay || !Letter.IsMatch(Clock.Replace(_text[start..name.Index], "")));
        }

        private sealed record Facts(DateTime? Time, bool? Sent, bool? Equipment, int WayAt, string SystemBytes, string Connection, bool Wait)
        {
            public bool HasWay => WayAt < int.MaxValue;
        }

        private Facts Read(int start, int end)
        {
            var between = Between.Match(_text, start, end - start);
            var way = between.Success ? between : Way.Match(_text, start, end - start);
            return new Facts(Time(Clock.Match(_text, start, end - start)),
                between.Success || !way.Success ? null : way.Groups["sent"].Success, between.Success ? between.Groups["eq"].Success : null, way.Success ? way.Index : int.MaxValue,
                Bytes.Match(_text, start, end - start).Groups["id"].Value.TrimStart('0').ToUpperInvariant(),
                Link.Match(_text, start, end - start).Groups["c"].Value, WaitBit.IsMatch(_text.AsSpan(start, end - start)));
        }

        private static DateTime? Time(Match match)
        {
            if (!match.Success) return null;
            int Part(string name, int missing) => match.Groups[name].Success ? int.Parse(match.Groups[name].Value) : missing;
            try
            {
                int year = Part("y", 1);
                return new DateTime(match.Groups["y"].Length == 2 ? 2000 + year : year, Part("mo", 1), Part("d", 1), Part("h", 0), Part("mi", 0), Part("s", 0)).AddTicks(int.Parse(match.Groups["f"].Value.PadRight(7, '0')));
            }
            catch (Exception ex) when (ex is ArgumentOutOfRangeException or FormatException) { return null; } // 시각이 아닌 숫자 (\d는 전각 숫자도 받는다)
        }

        // 본문의 항목 하나 (_pos는 '<'에 있다)
        private Item ReadItem(int depth)
        {
            var open = ItemStart.Match(_text, _pos);
            if (!SmlReader.Formats.TryGetValue(open.Groups[1].Value, out var format)) throw new FormatException($"모르는 항목 형식 '{open.Groups[1].Value}'");
            _pos += open.Length;
            if (format != SecsFormat.L)
                return format is SecsFormat.A or SecsFormat.J || format == SecsFormat.C2 && _text[Find("\"'>")] != '>' ? Text(format) : Values(format);
            if (depth == 60) throw new FormatException("L이 너무 깊습니다");
            var items = new List<Item>();
            // 개수 뒤에서 바로 닫는 로그: <L [2]>면 그다음 두 항목이 자식이고, 따로 닫지 않는다
            if (ClosedList.Match(_text, _pos) is { Success: true } closed && int.TryParse(closed.Groups["n"].Value, out int count) && count > 0)
            {
                _pos += closed.Length;
                while (items.Count < count) items.Add(NextItem() ? ReadItem(depth + 1) : throw new FormatException("본문이 중간에 끊겼습니다"));
            }
            else while (NextItem()) items.Add(ReadItem(depth + 1));
            return Item.L(items);
        }

        // 목록의 다음 항목으로 간다 (목록이 끝나면 false). '<형식'과 '>'만 보므로 줄마다 붙은 시각, 개수, 항목 이름, 주석은 지나친다
        private bool NextItem()
        {
            int from = _pos;
            for (; ; _pos++)
            {
                _pos = Find("<>/");
                char c = _text[_pos], next = _pos + 1 < _text.Length ? _text[_pos + 1] : '\0';
                if (c == '/')
                {
                    if (next == '*') _pos = Math.Max(_pos, _text.IndexOf("*/", _pos + 2, StringComparison.Ordinal));
                    continue;
                }
                if (c == '<' && next == '/') throw new FormatException("SML 본문이 아닙니다"); // XML
                if (c == '<' ? !ItemStart.IsMatch(_text, _pos) : _text[_pos - 1] is '-' or '=') continue; // 화살표
                if (Name.Match(_text, from, _pos - from).Success) throw new FormatException("본문이 중간에 끊겼습니다");
                if (c == '>') _pos++;
                return c == '<';
            }
        }

        private int Find(string characters)
        {
            int at = _text.IndexOfAny(characters.ToCharArray(), _pos);
            return at >= 0 ? at : throw new FormatException("본문이 중간에 끊겼습니다");
        }

        private int Skip(params Regex[] counts)
        {
            foreach (var pattern in counts)
                if (pattern.Match(_text, _pos) is { Success: true } count)
                {
                    _pos += count.Length;
                    return int.TryParse(count.Groups["n"].Value, out int n) ? n : -1;
                }
            return -1;
        }

        // 따옴표로 묶은 조각들과 그 밖의 0x0D 같은 코드를 잇는다. 따옴표가 없으면 '>' 앞까지가 글자다
        private Item Text(SecsFormat format)
        {
            int count = Skip(Count, TextCount);
            if (SmlText.IsMatch(_text, _pos) && SmlReader.ReadText(_text, format, count, ref _pos) is { } plain) return Of(format, plain, count);
            var text = new StringBuilder();
            for (bool quoted = false; ; quoted = true)
            {
                int at = Find("\"'>");
                var outside = _text[_pos..at];
                if (quoted || _text[at] != '>' || Code.Replace(outside, "").Trim().Length == 0)
                    foreach (Match code in Code.Matches(outside)) text.Append((char)Convert.ToByte(code.Groups[1].Value, 16));
                else text.Append(outside.Trim());
                _pos = at + 1;
                if (_text[at] == '>') break;
                int close = Closing(at, count);
                text.Append(_text, _pos, close - _pos);
                _pos = close + 1;
            }
            return Of(format, text.ToString(), count);
        }

        private static Item Of(SecsFormat format, string text, int count) => format switch
        {
            SecsFormat.C2 => Item.C2(text),
            SecsFormat.J => Item.J(OneByte(text, count)),
            _ => Item.A(OneByte(text, count)),
        };

        // 닫는 따옴표: XML이면 끝난 뒤, 아니면 글자 수만큼 뒤, 아니면 뒤가 '>'나 다음 조각인 첫 따옴표 (글자 안의 따옴표를 그대로 쓰는 로그가 있다)
        private int Closing(int open, int count)
        {
            if (SmlReader.ClosingQuote(_text, open, count) is >= 0 and var end) return end;
            int close = _text.IndexOf(_text[open], open + 1);
            while (close >= 0 && !QuoteEnd.IsMatch(_text, close)) close = _text.IndexOf(_text[open], close + 1);
            if (close < 0 || _text.IndexOf('\n', open, close - open) >= 0 && Name.Match(_text, open, close - open).Success) throw new FormatException("닫는 따옴표가 없습니다");
            return close;
        }

        // A와 J의 한글은 한 바이트씩 담는다. 로그에 적힌 글자 수가 바이트 수와 맞는 쪽으로 (CP949나 UTF-8)
        private static string OneByte(string text, int count)
        {
            if (text.All(c => c <= '\xFF')) return text;
            var korean = CodePagesEncodingProvider.Instance.GetEncoding(949)!.GetBytes(text);
            var utf8 = Encoding.UTF8.GetBytes(text);
            return Encoding.Latin1.GetString(utf8.Length == count ? utf8 : korean);
        }

        private Item Values(SecsFormat format)
        {
            Skip(Count);
            int close = Find(">");
            var words = Comment.Replace(_text[_pos..close], " ").Split(new[] { ' ', '\t', '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries);
            _pos = close + 1;
            if (format == SecsFormat.B && words.Any(word => BareHex.IsMatch(word))) words = words.Select(word => word.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? word : "0x" + word).ToArray();
            var values = string.Join(' ', words.Where(IsValue)); // 나머지 낱말은 항목 이름이나 단위
            try { return Item.Parse($"<{format} {values}>"); }
            catch (FormatException) { throw new FormatException($"{format} 값을 읽지 못했습니다: {values}"); }

            bool IsValue(string word) => char.IsAsciiDigit(word[0]) || word[0] is '-' or '+' or '.'
                || format == SecsFormat.Boolean && word.ToUpperInvariant() is "T" or "F" or "TRUE" or "FALSE"
                || format is SecsFormat.F4 or SecsFormat.F8 && word is "NaN" or "Infinity";
        }
    }
}

using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using SecsGem.Simulation.Scenarios;
using static SecsGem.Item;

namespace SecsGem.Simulation;

/// <summary>목록에 있는 ID의 종류.</summary>
public enum IdKind
{
    /// <summary>상태 변수: S1F11로 목록, S1F3으로 값.</summary>
    SV,

    /// <summary>데이터 변수: S1F21. 이벤트가 날 때만 값이 있어서 값은 물을 수 없다.</summary>
    DV,

    /// <summary>장비 상수: S2F29로 목록, S2F13으로 값.</summary>
    EC,

    /// <summary>수집 이벤트와 딸린 VID: S1F23.</summary>
    CE,

    /// <summary>알람: S5F5.</summary>
    Alarm,
}

/// <summary>목록의 한 줄. 장비가 알려 주지 않은 칸은 null이다. 기준에서 비운 칸(null)은 비교하지 않는다.</summary>
public sealed class IdRow
{
    public IdKind Kind { get; init; }

    public string Id { get; init; } = "";

    public string? Name { get; set; }

    public string? Units { get; set; }

    /// <summary>값의 형식 (SML 이름). 예: U4, A, BOOLEAN</summary>
    public string? Format { get; set; }

    /// <summary>지금 값. 알람은 "발생"이나 "해제".</summary>
    public string? Value { get; set; }

    public string? Min { get; set; }

    public string? Max { get; set; }

    public string? Default { get; set; }

    /// <summary>이벤트에 딸린 VID. 예: 100, 101</summary>
    public string? Vids { get; set; }

    /// <summary>이래야 하는 값: 5, ON, >=10, !=0, 10~20. 기준에만 있다.</summary>
    public string? Expected { get; set; }

    /// <summary>장비에 있는 ID인가. 목록에 없던 ID를 물어보기 전이면 null.</summary>
    public bool? Exists { get; set; }

    /// <summary>값을 묻지 못한 까닭. 예: S9F7 (잘못된 데이터)</summary>
    public string? Problem { get; set; }

    /// <summary>같은 ID인지 견줄 때 쓴다. 엑셀을 거치면 번호 앞의 0이 사라진다.</summary>
    [JsonIgnore] public (IdKind, string) Key => (Kind, IdList.Number(Id));

    /// <summary><see cref="IdList.Columns"/> 순서의 칸들.</summary>
    [JsonIgnore] public IReadOnlyList<string?> Cells => new[] { IdList.KindText(Kind), Id, Name, Units, Format, Value, Min, Max, Default, Vids };
}

/// <summary>한 줄과 그 판정. Passed는 맞으면 true, 고칠 것이 있으면 false, 견줄 것이 없거나 알 수 없으면 null.</summary>
public sealed record IdCheck(IdRow Row, bool? Passed, string Note);

/// <summary>
/// 장비에 물어서 받은 SV, DV, EC, 이벤트, 알람의 목록과 값. 장비의 설정은 바꾸지 않는다.
/// <see cref="Check"/>가 목록 안에서 어긋난 것을 찾고, 기준 목록(고객사 사양이나 지난번에 받은 목록)이 있으면 그것과 비교한다.
/// </summary>
public sealed class IdList
{
    private const int MaxAsked = 100; // 메시지 하나로 값을 묻는 ID의 수
    private const int MaxRefused = 10; // 하나도 답하지 않는 장비에 ID를 하나씩 물어보는 수

    private static readonly Regex Between = new(@"^(-?[\d.]+)\s*[-~～∼–]\s*(-?[\d.]+)$", RegexOptions.Compiled);
    private static readonly Regex IdRange = new(@"(?<=\d)[ \t]*[-~～∼–][ \t]*(?=\d)", RegexOptions.Compiled);

    private readonly Dictionary<IdKind, SecsFormat> _formats = new();
    private readonly Dictionary<(IdKind, string), IdRow> _byKey = new(); // Rows를 ID로 찾는 표
    private int _indexed; // Rows에서 _byKey에 넣은 줄의 수. Rows에는 더하기만 한다

    /// <summary>기준 목록 파일(CSV)의 열. 순서는 상관없고 모르는 열은 읽지 않는다.</summary>
    public static IReadOnlyList<string> Columns { get; } = new[] { "구분", "ID", "이름", "단위", "형식", "값", "최소", "최대", "기본값", "딸린 VID" };

    // 고객사의 표를 그대로 읽을 수 있게: 열마다 흔히 쓰는 이름 (대문자, 빈칸과 밑줄 없이). 둘 다 있으면 앞의 것을 쓴다: SVID 옆의 번호는 줄 번호다
    private static readonly string[][] ColumnNames =
    {
        new[] { "구분", "종류", "KIND", "CLASS" },
        new[] { "SVID", "DVID", "DVVALID", "ECID", "CEID", "ALID", "VID", "ID", "번호" },
        new[] { "이름", "명칭", "NAME", "SVNAME", "DVNAME", "DVVALNAME", "ECNAME", "CENAME", "ALTX", "설명", "DESCRIPTION" },
        new[] { "단위", "UNIT", "UNITS" },
        new[] { "형식", "FORMAT", "TYPE", "DATATYPE" },
        new[] { "처음값", "초기값", "값", "VALUE", "ECV" },
        new[] { "최소", "최소값", "MIN", "ECMIN" },
        new[] { "최대", "최대값", "MAX", "ECMAX" },
        new[] { "기본값", "DEFAULT", "ECDEF" },
        new[] { "딸린VID", "VIDS" },
        new[] { "기대값", "설정값", "기준값", "EXPECTED", "SPEC" },
    };

    public List<IdRow> Rows { get; } = new();

    /// <summary>목록을 받은 종류. 받지 못한 종류는 기준에만 있는 ID가 장비에 없는 것인지 알 수 없다.</summary>
    public HashSet<IdKind> Listed { get; } = new();

    /// <summary>받지 못한 것과 그 까닭. 예: S1F21: S9F5 (모르는 Function)</summary>
    public List<string> Problems { get; } = new();

    /// <summary>물을 때 쓸 ID의 형식. null이면 장비가 알려 준 형식으로, 그것도 모르면 U4로 묻는다.</summary>
    public SecsFormat? IdFormat { get; set; }

    public static string KindText(IdKind kind) => kind == IdKind.Alarm ? "알람" : $"{kind}";

    /// <summary>모든 목록을 묻는다. 장비가 거절하거나 회신하지 않은 것은 <see cref="Problems"/>에 적고 나머지를 읽는다. 연결이 없거나 끊기면 <see cref="SecsException"/>.</summary>
    public async Task ReadAsync(HsmsConnection connection, CancellationToken stop = default)
    {
        foreach (var kind in Enum.GetValues<IdKind>()) await ReadAsync(connection, kind, stop).ConfigureAwait(false);
    }

    /// <summary>한 종류의 목록만 묻는다.</summary>
    public async Task ReadAsync(HsmsConnection connection, IdKind kind, CancellationToken stop = default)
    {
        var message = kind switch
        {
            IdKind.SV => new SecsMessage(1, 11, true, L()),
            IdKind.DV => new SecsMessage(1, 21, true, L()),
            IdKind.EC => new SecsMessage(2, 29, true, L()),
            IdKind.CE => new SecsMessage(1, 23, true, L()),
            _ => new SecsMessage(5, 5, true, Item.Parse($"<{FormatOf(kind)}>")), // 길이가 0인 ALID는 "모든 알람"이라는 뜻이다
        };
        var (reply, problem, _) = await AskAsync(connection, message, stop).ConfigureAwait(false);
        if (reply != null) Read(kind, reply);
        else Problems.Add($"{message.Name}: {problem}");
    }

    /// <summary>
    /// SV와 EC의 지금 값을 묻는다 (S1F3, S2F13). 목록에 없던 ID면 장비에 있는지도 이것으로 안다.
    /// 틀린 ID가 하나만 있어도 통째로 거절하는 장비에는 반씩 나눠서 다시 물어, 그 ID만 가려낸다 (<see cref="IdRow.Problem"/>).
    /// 여러 메시지로 나눠 묻는다. progress에는 답을 안 줄들을 그때마다 준다.
    /// </summary>
    public async Task ReadValuesAsync(HsmsConnection connection, IEnumerable<IdRow> rows, CancellationToken stop = default, IProgress<IReadOnlyList<IdRow>>? progress = null)
    {
        foreach (var kind in rows.Where(row => row.Kind is IdKind.SV or IdKind.EC).GroupBy(row => row.Kind))
        {
            var format = FormatOf(kind.Key);
            var (stream, function) = kind.Key == IdKind.SV ? ((byte)1, (byte)3) : ((byte)2, (byte)13);
            string hint = _formats.TryGetValue(kind.Key, out var own) && own == format ? "" : ". ID 형식이 다를 수 있음"; // 장비가 알려 준 형식이 아니다
            var asked = new List<(IdRow Row, Item Id)>();
            foreach (var row in kind)
            {
                var id = ToItem(row.Id, format);
                row.Problem = id == null ? $"ID를 {format}로 보낼 수 없음" : null;
                if (id != null) asked.Add((row, id));
            }
            var parts = new Stack<(IdRow Row, Item Id)[]>(asked.Chunk(MaxAsked).Reverse());
            int refused = 0;
            bool answered = false;
            while (parts.TryPop(out var part))
            {
                var message = new SecsMessage(stream, function, true, L(part.Select(one => one.Id)));
                var (reply, problem, isRefusal) = await AskAsync(connection, message, stop).ConfigureAwait(false);
                if (reply?.Item!.Count == part.Length)
                {
                    for (int i = 0; i < part.Length; i++) SetValue(part[i].Row, reply.Item[i]);
                    progress?.Report(part.Select(one => one.Row).ToList());
                    answered = true;
                    continue;
                }
                if (reply != null) problem = $"{reply.Name}: 값의 수가 물은 것({part.Length}개)과 다름";
                else if (!isRefusal)
                {
                    Problems.Add($"{message.Name}: {problem}");
                    break;
                }
                if (part.Length > 1)
                {
                    parts.Push(part[(part.Length / 2)..]);
                    parts.Push(part[..(part.Length / 2)]);
                    continue;
                }
                if (reply?.Item!.Count == 0) SetValue(part[0].Row, L()); // 값의 자리까지 비워서 답하는 장비
                else part[0].Row.Problem = problem;
                progress?.Report(new[] { part[0].Row });
                if (answered || ++refused < MaxRefused) continue;
                Problems.Add($"{message.Name}: {problem}. ID를 하나씩 물어도 같아서 나머지는 묻지 않음{hint}");
                foreach (var (row, _) in parts.SelectMany(rest => rest)) row.Problem = $"묻지 않음 (다른 {MaxRefused}개를 모두 거절함)";
                break;
            }
            if (hint.Length > 0 && asked.Count > 1 && asked.All(one => one.Row.Exists == false)) Problems.Add($"S{stream}F{function}: 모두 없는 ID라고 답함{hint}");
        }
    }

    /// <summary>이 ID의 줄. 목록에 없으면 더한다: 값을 물으면 장비에 있는지 알 수 있다.</summary>
    public IdRow Get(IdKind kind, string id)
    {
        for (; _indexed < Rows.Count; _indexed++) _byKey.TryAdd(Rows[_indexed].Key, Rows[_indexed]);
        var wanted = new IdRow { Kind = kind, Id = id.Trim() };
        if (_byKey.TryGetValue(wanted.Key, out var row)) return row;
        Rows.Add(wanted);
        return wanted;
    }

    /// <summary>줄마다 판정한다. 기준에만 있는 ID는 끝에 더한다.</summary>
    public IReadOnlyList<IdCheck> Check(IReadOnlyList<IdRow>? reference = null)
    {
        var expected = new Dictionary<(IdKind, string), IdRow>();
        foreach (var row in reference ?? Array.Empty<IdRow>()) expected.TryAdd(row.Key, row);
        var vids = new[] { IdKind.SV, IdKind.DV, IdKind.EC }.All(Listed.Contains) ? Rows.Where(row => row.Kind is IdKind.SV or IdKind.DV or IdKind.EC).Select(row => Number(row.Id)).ToHashSet() : null;
        var seen = new HashSet<(IdKind, string)>();
        var checks = new List<IdCheck>();
        foreach (var row in Rows)
        {
            var notes = new List<string>();
            if (!seen.Add(row.Key)) notes.Add("같은 ID가 또 있음");
            if (Trouble(row) is { } trouble) notes.Add(trouble);
            if (row.Name == "") notes.Add("이름 없음");
            if (vids != null && Ids(row.Vids).Where(id => !vids.Contains(id)).ToList() is { Count: > 0 } unknown) notes.Add($"목록에 없는 VID {string.Join(", ", unknown)}");
            bool known = expected.Remove(row.Key, out var wanted);
            if (known && row.Exists != false) AddDifferences(notes, row, wanted!);
            checks.Add(notes.Count > 0 ? new(row, false, string.Join(", ", notes))
                : row.Exists == null ? new(row, null, "확인 못 함")
                : known ? new(row, true, "일치") : new(row, null, reference == null ? "" : "기준에 없음"));
        }
        checks.AddRange(expected.Values.Select(row => Listed.Contains(row.Kind) ? new IdCheck(row, false, "장비에 없음") : new IdCheck(row, null, "확인 못 함")));
        return checks;
    }

    /// <summary>줄 하나만 보고 판정한다: 장비에 있는지, EC면 최소와 최대 사이인지, 기대값(<see cref="IdRow.Expected"/>)이 있으면 그것에 맞는지.</summary>
    public static IdCheck CheckValue(IdRow row)
    {
        if (Trouble(row) is { } trouble) return new(row, false, trouble);
        if (row.Value == null || string.IsNullOrWhiteSpace(row.Expected)) return new(row, null, "");
        var (passed, note) = Meets(row.Value, row.Expected);
        return new(row, passed, passed ? "일치" : note);
    }

    /// <summary>적은 ID들. 한 줄에 하나씩이나 쉼표로 나누고, 10-20은 그 사이의 모든 번호다. 같이 복사된 열 이름(SVID 등)은 뺀다.</summary>
    public static IEnumerable<string> ParseIds(string text) => Parts(text).SelectMany(Range);

    /// <summary>적은 ID들에서 몇 개를 뺀 글. 10-20 같은 범위는 그 안의 것을 뺄 때만 풀어 쓴다.</summary>
    public static string Without(string text, IEnumerable<string> ids)
    {
        var gone = ids.Select(Number).ToHashSet();
        bool IsGone(string id) => gone.Contains(Number(id));
        return string.Join(Environment.NewLine, Parts(text).SelectMany(part => Range(part).Any(IsGone) ? Range(part).Where(id => !IsGone(id)) : new[] { part }));
    }

    /// <summary>
    /// 기준 목록을 읽는다. 쉼표나 탭으로 나눈 표이고 열 이름(<see cref="Columns"/>나 SVID, SVNAME 같은 표준 이름, 기대값)이 있는 줄의 아래부터 읽는다.
    /// 구분 열이 없으면 ID 열의 이름(SVID, CEID 등)으로 종류를 안다. 읽을 수 없으면 <see cref="FormatException"/>.
    /// kind는 표를 보고 종류를 알 수 없을 때의 종류다. 이것을 주면 열 이름이 없어도 된다: 첫 칸이 ID이고, 그 다음 칸은 숫자면 기대값, 아니면 이름이다.
    /// </summary>
    public static List<IdRow> Parse(string table, IdKind? kind = null)
    {
        var lines = Split(table.TrimStart('\uFEFF'));
        int[] at = Array.Empty<int>(); // 열마다 표에서의 자리. 없으면 -1
        int top = lines.FindIndex(line =>
        {
            var names = line.Select(Title).ToList();
            at = ColumnNames.Select(known => known.Select(name => names.IndexOf(name)).FirstOrDefault(column => column >= 0, -1)).ToArray();
            return at[1] >= 0 && at.Count(column => column >= 0) > 1; // 표 위에 제목이 있으면 넘어간다
        });
        if (top < 0 && kind is { } own) return WithoutTitles(lines, own);
        if (top < 0) throw new FormatException("열 이름이 있는 줄이 없습니다 (구분, ID, 이름 같은 이름이 있어야 합니다)");
        IdKind? kindOfAll = ToKind(Title(lines[top][at[1]])) ?? kind;
        if (at[0] < 0 && kindOfAll == null) throw new FormatException("구분 열이 없습니다 (구분에는 SV, DV, EC, CE, 알람을 씁니다)");
        var rows = new List<IdRow>();
        for (int i = top + 1; i < lines.Count; i++)
        {
            string? Cell(int column) => at[column] >= 0 && at[column] < lines[i].Count && lines[i][at[column]].Trim() is { Length: > 0 } text ? text : null;
            if (Cell(1) is not { } id) continue; // 빈 줄
            rows.Add(new IdRow
            {
                Kind = (at[0] < 0 ? kindOfAll : ToKind((Cell(0) ?? "").ToUpperInvariant())) ?? throw new FormatException($"{i + 1}번째 줄의 구분 '{Cell(0)}'을(를) 알 수 없습니다 (SV, DV, EC, CE, 알람)"),
                Id = id, Name = Cell(2), Units = Cell(3), Format = Cell(4), Value = Cell(5), Min = Cell(6), Max = Cell(7), Default = Cell(8), Vids = Cell(9), Expected = Cell(10),
            });
        }
        return rows;

        static IdKind? ToKind(string text) => text.Length < 2 ? null : text[..2] switch
        {
            "SV" => IdKind.SV,
            "DV" => IdKind.DV,
            "EC" => IdKind.EC,
            "CE" or "EV" or "이벤" => IdKind.CE,
            "AL" or "알람" => IdKind.Alarm,
            _ => null,
        };
    }

    // ---------- 내부 ----------

    private SecsFormat FormatOf(IdKind kind) => IdFormat ?? (_formats.TryGetValue(kind, out var own) ? own : _formats.Values.Append(SecsFormat.U4).First());

    // 이 형식으로 쓸 수 없는 ID(글자, 너무 큰 번호)면 null
    private static Item? ToItem(string id, SecsFormat format)
    {
        if (format == SecsFormat.A) return A(id);
        try { return Item.Parse($"<{format} {id}>") is { Count: 1 } item ? item : null; }
        catch (FormatException) { return null; }
    }

    // 본문이 L인 회신, 아니면 null과 그 까닭. IsRefusal: 장비가 본문을 거절했다 (그 안의 ID 하나 때문일 수 있다)
    private static async Task<(SecsMessage? Reply, string Problem, bool IsRefusal)> AskAsync(HsmsConnection connection, SecsMessage message, CancellationToken stop)
    {
        try
        {
            var reply = await connection.SendAsync(message, stop).ConfigureAwait(false);
            if (reply is { Item.Format: SecsFormat.L } && reply.Function == message.Function + 1) return (reply, "", false);
            return (null, reply!.Function == 0 ? $"{reply.Name} (중단, 장비가 OFF-LINE일 수 있음)" : $"{reply.Name}: 본문이 목록이 아님", false);
        }
        catch (TimeoutException) { return (null, "T3 초과", false); }
        catch (SecsException ex) when (ex.ErrorReport != null) { return (null, ReplyCode.DescribeError(ex.ErrorReport), ex.ErrorReport.Function is 7 or 11); }
    }

    // S1F12, S1F22 <L ID NAME UNITS>, S2F30 <L ID NAME MIN MAX DEFAULT UNITS>, S1F24 <L ID NAME <L VID...>>, S5F6 <L ALCD ALID ALTX>. 장비마다 조금씩 달라서 없는 칸은 모르는 것으로 둔다
    private void Read(IdKind kind, SecsMessage reply)
    {
        Listed.Add(kind);
        int skipped = 0;
        foreach (var line in reply.Item!.Items)
        {
            var cells = line.Format == SecsFormat.L ? line.Items : Array.Empty<Item>();
            string? Text(int i) => i < cells.Count ? ScenarioText.ValueText(cells[i]).Trim() : null;
            int id = kind == IdKind.Alarm ? 1 : 0;
            if (Text(id) is not { Length: > 0 } number || cells[id].Format == SecsFormat.L)
            {
                skipped++;
                continue;
            }
            _formats.TryAdd(kind, cells[id].Format);
            var row = new IdRow { Kind = kind, Id = number, Name = Text(kind == IdKind.Alarm ? 2 : 1), Exists = true };
            if (kind is IdKind.SV or IdKind.DV) row.Units = Text(2);
            else if (kind == IdKind.EC)
            {
                (row.Min, row.Max, row.Default, row.Units) = (Text(2), Text(3), Text(4), Text(5));
                if (cells.Count > 4) row.Format = FormatText(cells[4]);
            }
            else if (kind == IdKind.CE && cells.Count > 2 && cells[2].Format == SecsFormat.L) row.Vids = string.Join(", ", cells[2].Items.Select(ScenarioText.ValueText));
            else if (kind == IdKind.Alarm && cells[0] is { Format: SecsFormat.B or SecsFormat.U1, Count: 1 } code) row.Value = (code.GetValue<byte>() & 0x80) != 0 ? "발생" : "해제"; // ALCD의 맨 위 비트
            Rows.Add(row);
        }
        if (skipped > 0) Problems.Add($"{reply.Name}: 모양이 다른 줄 {skipped}개는 뺌");
    }

    // 모르는 ID의 값은 빈 L이다 (E5). 목록에 있던 ID면 빈 목록인 값이다
    private static void SetValue(IdRow row, Item value)
    {
        bool empty = value is { Format: SecsFormat.L, Count: 0 };
        if (row.Exists != true) row.Exists = !empty;
        row.Value = row.Exists == false ? null : ScenarioText.ValueText(value);
        row.Format = row.Exists == false ? null : FormatText(value);
    }

    private static string FormatText(Item item) => item.Format == SecsFormat.Boolean ? "BOOLEAN" : $"{item.Format}";

    // 기준이 없어도 아는 잘못. 없으면 null
    private static string? Trouble(IdRow row)
    {
        if (row.Problem != null) return row.Problem;
        if (row.Exists == false) return "장비에 없음";
        bool outside = row is { Value: { } value, Min: { } min, Max: { } max } && ScenarioText.TryNumber(value, out var now) && ScenarioText.TryNumber(min, out var low) && ScenarioText.TryNumber(max, out var high)
            && low < high && (now < low || now > high); // 둘이 같으면(흔히 0) 한계가 없다는 뜻이다
        return outside ? $"값이 범위({row.Min}~{row.Max}) 밖" : null;
    }

    // 값이 기대값(5, ON, >=10, !=0, 10~20)에 맞는가. 크기는 숫자끼리만 견준다
    private static (bool Passed, string Note) Meets(string value, string expected)
    {
        expected = expected.Trim();
        if (ScenarioText.TryNumber(value, out _))
        {
            if (Between.Match(expected) is { Success: true } range)
                return ScenarioText.Compare(value, CompareOp.GreaterOrEqual, range.Groups[1].Value) is { Passed: false } below ? below : ScenarioText.Compare(value, CompareOp.LessOrEqual, range.Groups[2].Value);
            foreach (var op in new[] { CompareOp.GreaterOrEqual, CompareOp.LessOrEqual, CompareOp.Greater, CompareOp.Less })
                if (expected.StartsWith(ScenarioText.Symbol(op)) && expected[ScenarioText.Symbol(op).Length..] is var limit && ScenarioText.TryNumber(limit, out _)) return ScenarioText.Compare(value, op, limit);
        }
        return expected.StartsWith("!=") ? ScenarioText.Compare(value, CompareOp.NotEqual, expected[2..].Trim()) : ScenarioText.Compare(value, CompareOp.Equal, expected.TrimStart('=').Trim());
    }

    private static void AddDifferences(List<string> notes, IdRow row, IdRow wanted)
    {
        void Compare(string what, string? actual, string? expected, Func<string, string, bool> same)
        {
            if (actual != null && expected is { Length: > 0 } && !same(actual, expected)) notes.Add($"{what} 다름 (기준 {expected})");
        }
        bool SameValue(string a, string b) => ScenarioText.Compare(a, CompareOp.Equal, b).Passed;
        Compare("이름", row.Name, wanted.Name, string.Equals);
        Compare("단위", row.Units, wanted.Units, string.Equals);
        Compare("형식", row.Format, wanted.Format, (a, b) => a == b || ToFormat(a) is { } format && format == ToFormat(b));
        if (wanted.Expected is { Length: > 0 }) Compare("값", row.Value, wanted.Expected, (a, b) => Meets(a, b).Passed);
        else if (row.Kind == IdKind.EC) Compare("값", row.Value, wanted.Value, SameValue); // SV의 값은 늘 바뀐다
        Compare("최소", row.Min, wanted.Min, SameValue);
        Compare("최대", row.Max, wanted.Max, SameValue);
        Compare("기본값", row.Default, wanted.Default, SameValue);
        Compare("딸린 VID", row.Vids, wanted.Vids, (a, b) => Ids(a).ToHashSet().SetEquals(Ids(b)));
    }

    /// <summary>표에 쓴 형식. A[20], ASCII, BOOL, UINT4처럼 써도 된다. 모르는 이름이면 null.</summary>
    internal static SecsFormat? ToFormat(string? text)
    {
        string name = (text ?? "").Split('[', '(')[0].Trim(' ', '<', '>').ToUpperInvariant();
        name = name switch
        {
            "ASCII" or "STRING" => "A",
            "BINARY" or "BIN" => "B",
            "BOOL" or "BL" => "BOOLEAN",
            "LIST" => "L",
            "JIS8" or "JIS-8" => "J",
            "FLOAT" => "F4",
            "DOUBLE" => "F8",
            _ => name.Replace("UINT", "U").Replace("INT", "I").Replace("FLOAT", "F"),
        };
        return Enum.GetNames<SecsFormat>().Contains(name, StringComparer.OrdinalIgnoreCase) ? Enum.Parse<SecsFormat>(name, ignoreCase: true) : null;
    }

    private static IEnumerable<string> Ids(string? list) => (list ?? "").Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(Number);

    internal static string Number(string id) => ulong.TryParse(id.Trim(), out ulong number) ? $"{number}" : id.Trim();

    // SVID(DEC)나 이름(Name)의 괄호는 뺀다
    private static string Title(string cell) => string.Concat(cell.Split('(')[0].Where(c => !char.IsWhiteSpace(c) && c != '_')).ToUpperInvariant();

    private static bool IsIdTitle(string cell) => ColumnNames[1].Contains(Title(cell));

    // 열 이름이 없는 표. 세 칸 이상이고 모두 번호면 ID만 늘어놓은 것이다
    private static List<IdRow> WithoutTitles(List<List<string>> lines, IdKind kind)
    {
        bool onlyIds = lines.Max(line => line.Count) > 2 && lines.All(line => line.All(cell => cell.Trim().All(char.IsDigit)));
        var rows = new List<IdRow>();
        foreach (var line in lines)
            foreach (var id in (onlyIds ? line : line.Take(1)).Select(cell => cell.Trim()).Where(id => id.Length > 0 && !IsIdTitle(id)))
            {
                var next = onlyIds || line.Count < 2 ? "" : line[1].Trim();
                rows.Add(ScenarioText.TryNumber(next, out _) ? new() { Kind = kind, Id = id, Expected = next } : new() { Kind = kind, Id = id, Name = next.Length > 0 ? next : null });
            }
        return rows;
    }

    // 10 ~ 20처럼 띄어 쓴 범위도 한 덩어리로
    private static IEnumerable<string> Parts(string text) => IdRange.Replace(text, "-")
        .Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Where(part => !IsIdTitle(part));

    private static IEnumerable<string> Range(string part) =>
        part.Split('-') is [var a, var b] && uint.TryParse(a, NumberStyles.None, null, out uint from) && uint.TryParse(b, NumberStyles.None, null, out uint to) && from <= to && to - from < 100000 // 더 넓으면 잘못 친 것으로 본다
            ? Enumerable.Range(0, (int)(to - from) + 1).Select(i => $"{from + i}")
            : new[] { part };

    private static List<List<string>> Split(string table)
    {
        char separator = table.Split('\n')[0].Contains('\t') ? '\t' : ',';
        var lines = new List<List<string>> { new() };
        var cell = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < table.Length; i++)
        {
            char c = table[i];
            if (quoted && c == '"' && i + 1 < table.Length && table[i + 1] == '"') cell.Append(table[i++]);
            else if (c == '"' && (quoted || cell.Length == 0)) quoted = !quoted;
            else if (quoted || c != separator && c is not ('\n' or '\r')) cell.Append(c);
            else if (c != '\r')
            {
                EndCell();
                if (c == '\n') lines.Add(new());
            }
        }
        EndCell();
        return lines;

        void EndCell()
        {
            lines[^1].Add(cell.ToString());
            cell.Clear();
        }
    }
}

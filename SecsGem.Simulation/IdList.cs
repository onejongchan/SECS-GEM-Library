using System.Text;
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

    /// <summary>장비에 있는 ID인가. 목록에 없던 ID를 물어보기 전이면 null.</summary>
    public bool? Exists { get; set; }

    /// <summary><see cref="IdList.Columns"/> 순서의 칸들.</summary>
    public IReadOnlyList<string?> Cells => new[] { IdList.KindText(Kind), Id, Name, Units, Format, Value, Min, Max, Default, Vids };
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

    private readonly Dictionary<IdKind, SecsFormat> _formats = new();

    /// <summary>기준 목록 파일(CSV)의 열. 순서는 상관없고 모르는 열은 읽지 않는다.</summary>
    public static IReadOnlyList<string> Columns { get; } = new[] { "구분", "ID", "이름", "단위", "형식", "값", "최소", "최대", "기본값", "딸린 VID" };

    // 고객사의 표를 그대로 읽을 수 있게: 열마다 흔히 쓰는 이름 (대문자, 빈칸과 밑줄 없이)
    private static readonly string[][] ColumnNames =
    {
        new[] { "구분", "종류", "KIND", "CLASS" },
        new[] { "ID", "SVID", "DVID", "DVVALID", "ECID", "CEID", "ALID", "VID", "번호" },
        new[] { "이름", "명칭", "NAME", "SVNAME", "DVNAME", "DVVALNAME", "ECNAME", "CENAME", "ALTX" },
        new[] { "단위", "UNIT", "UNITS" },
        new[] { "형식", "FORMAT", "TYPE", "DATATYPE" },
        new[] { "값", "VALUE", "ECV" },
        new[] { "최소", "최소값", "MIN", "ECMIN" },
        new[] { "최대", "최대값", "MAX", "ECMAX" },
        new[] { "기본값", "DEFAULT", "ECDEF" },
        new[] { "딸린VID", "VIDS" },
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
        foreach (var kind in Enum.GetValues<IdKind>())
        {
            var message = kind switch
            {
                IdKind.SV => new SecsMessage(1, 11, true, L()),
                IdKind.DV => new SecsMessage(1, 21, true, L()),
                IdKind.EC => new SecsMessage(2, 29, true, L()),
                IdKind.CE => new SecsMessage(1, 23, true, L()),
                _ => new SecsMessage(5, 5, true, Item.Parse($"<{FormatOf(kind)}>")), // 길이가 0인 ALID는 "모든 알람"이라는 뜻이다
            };
            if (await AskAsync(connection, message, stop).ConfigureAwait(false) is { } reply) Read(kind, reply);
        }
    }

    /// <summary>SV와 EC의 지금 값을 묻는다 (S1F3, S2F13). 목록에 없던 ID면 장비에 있는지도 이것으로 안다.</summary>
    public async Task ReadValuesAsync(HsmsConnection connection, IEnumerable<IdRow> rows, CancellationToken stop = default)
    {
        foreach (var kind in rows.Where(row => row.Kind is IdKind.SV or IdKind.EC).GroupBy(row => row.Kind))
        {
            var format = FormatOf(kind.Key);
            foreach (var part in kind.Where(row => format == SecsFormat.A || ulong.TryParse(row.Id, out _)).Chunk(MaxAsked))
            {
                var ids = L(part.Select(row => format == SecsFormat.A ? A(row.Id) : Item.Parse($"<{format} {row.Id}>")));
                if (await AskAsync(connection, kind.Key == IdKind.SV ? new(1, 3, true, ids) : new(2, 13, true, ids), stop).ConfigureAwait(false) is not { } reply) break;
                if (reply.Item!.Count != part.Length)
                {
                    Problems.Add($"{reply.Name}: 값의 수가 물은 것({part.Length}개)과 다름");
                    break;
                }
                for (int i = 0; i < part.Length; i++) SetValue(part[i], reply.Item[i]);
            }
        }
    }

    /// <summary>이 ID의 줄. 목록에 없으면 더한다: 값을 물으면 장비에 있는지 알 수 있다.</summary>
    public IdRow Get(IdKind kind, string id)
    {
        var row = Rows.Find(r => r.Kind == kind && Number(r.Id) == Number(id));
        if (row == null) Rows.Add(row = new IdRow { Kind = kind, Id = id.Trim() });
        return row;
    }

    /// <summary>줄마다 판정한다. 기준에만 있는 ID는 끝에 더한다.</summary>
    public IReadOnlyList<IdCheck> Check(IReadOnlyList<IdRow>? reference = null)
    {
        var expected = new Dictionary<(IdKind, string), IdRow>();
        foreach (var row in reference ?? Array.Empty<IdRow>()) expected.TryAdd((row.Kind, Number(row.Id)), row);
        var vids = new[] { IdKind.SV, IdKind.DV, IdKind.EC }.All(Listed.Contains) ? Rows.Where(row => row.Kind is IdKind.SV or IdKind.DV or IdKind.EC).Select(row => Number(row.Id)).ToHashSet() : null;
        var seen = new HashSet<(IdKind, string)>();
        var checks = new List<IdCheck>();
        foreach (var row in Rows)
        {
            var notes = new List<string>();
            var key = (row.Kind, Number(row.Id));
            if (!seen.Add(key)) notes.Add("같은 ID가 또 있음");
            if (row.Exists == false) notes.Add("장비에 없음");
            if (row.Name == "") notes.Add("이름 없음");
            if (row is { Value: { } value, Min: { } min, Max: { } max } && ScenarioText.TryNumber(value, out var now) && ScenarioText.TryNumber(min, out var low) && ScenarioText.TryNumber(max, out var high)
                && low < high && (now < low || now > high)) notes.Add("값이 최소와 최대 밖"); // 둘이 같으면(흔히 0) 한계가 없다는 뜻이다
            if (vids != null && Ids(row.Vids).Where(id => !vids.Contains(id)).ToList() is { Count: > 0 } unknown) notes.Add($"목록에 없는 VID {string.Join(", ", unknown)}");
            bool known = expected.Remove(key, out var wanted);
            if (known && row.Exists != false) AddDifferences(notes, row, wanted!);
            checks.Add(notes.Count > 0 ? new(row, false, string.Join(", ", notes))
                : row.Exists == null ? new(row, null, "확인 못 함")
                : known ? new(row, true, "일치") : new(row, null, reference == null ? "" : "기준에 없음"));
        }
        checks.AddRange(expected.Values.Select(row => Listed.Contains(row.Kind) ? new IdCheck(row, false, "장비에 없음") : new IdCheck(row, null, "확인 못 함")));
        return checks;
    }

    /// <summary>
    /// 기준 목록을 읽는다. 쉼표나 탭으로 나눈 표이고 열 이름(<see cref="Columns"/>나 SVID, SVNAME 같은 표준 이름)이 있는 줄의 아래부터 읽는다.
    /// 구분 열이 없으면 ID 열의 이름(SVID, CEID 등)으로 종류를 안다. 읽을 수 없으면 <see cref="FormatException"/>.
    /// </summary>
    public static List<IdRow> Parse(string table)
    {
        var lines = Split(table.TrimStart('\uFEFF'));
        int[] at = Array.Empty<int>(); // 열마다 표에서의 자리. 없으면 -1
        int top = lines.FindIndex(line =>
        {
            var names = line.Select(Title).ToList();
            at = ColumnNames.Select(known => names.FindIndex(name => known.Contains(name))).ToArray();
            return at[1] >= 0 && at.Count(column => column >= 0) > 1; // 표 위에 제목이 있으면 넘어간다
        });
        if (top < 0) throw new FormatException("열 이름이 있는 줄이 없습니다 (구분, ID, 이름 같은 이름이 있어야 합니다)");
        IdKind? kindOfAll = ToKind(Title(lines[top][at[1]]));
        if (at[0] < 0 && kindOfAll == null) throw new FormatException("구분 열이 없습니다 (구분에는 SV, DV, EC, CE, 알람을 씁니다)");
        var rows = new List<IdRow>();
        for (int i = top + 1; i < lines.Count; i++)
        {
            string? Cell(int column) => at[column] >= 0 && at[column] < lines[i].Count && lines[i][at[column]].Trim() is { Length: > 0 } text ? text : null;
            if (Cell(1) is not { } id) continue; // 빈 줄
            var kind = at[0] < 0 ? kindOfAll : ToKind((Cell(0) ?? "").ToUpperInvariant());
            rows.Add(new IdRow
            {
                Kind = kind ?? throw new FormatException($"{i + 1}번째 줄의 구분 '{Cell(0)}'을(를) 알 수 없습니다 (SV, DV, EC, CE, 알람)"),
                Id = id, Name = Cell(2), Units = Cell(3), Format = Cell(4), Value = Cell(5), Min = Cell(6), Max = Cell(7), Default = Cell(8), Vids = Cell(9),
            });
        }
        return rows;

        static string Title(string cell) => cell.Trim().Replace(" ", "").Replace("_", "").ToUpperInvariant();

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

    // 회신을 받으면 본문이 L인 그 회신, 아니면 까닭을 적고 null
    private async Task<SecsMessage?> AskAsync(HsmsConnection connection, SecsMessage message, CancellationToken stop)
    {
        string problem;
        try
        {
            var reply = await connection.SendAsync(message, stop).ConfigureAwait(false);
            if (reply is { Item.Format: SecsFormat.L } && reply.Function == message.Function + 1) return reply;
            problem = reply!.Function == 0 ? $"{reply.Name} (중단, 장비가 OFF-LINE일 수 있음)" : $"{reply.Name}: 본문이 목록이 아님";
        }
        catch (TimeoutException) { problem = "T3 초과"; }
        catch (SecsException ex) when (ex.ErrorReport != null) { problem = ReplyCode.DescribeError(ex.ErrorReport); }
        Problems.Add($"{message.Name}: {problem}");
        return null;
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

    private static void AddDifferences(List<string> notes, IdRow row, IdRow wanted)
    {
        void Compare(string what, string? actual, string? expected, Func<string, string, bool> same)
        {
            if (actual != null && expected is { Length: > 0 } && !same(actual, expected)) notes.Add($"{what} 다름 (기준 {expected})");
        }
        bool SameValue(string a, string b) => ScenarioText.Compare(a, CompareOp.Equal, b).Passed;
        Compare("이름", row.Name, wanted.Name, string.Equals);
        Compare("단위", row.Units, wanted.Units, string.Equals);
        Compare("형식", row.Format, wanted.Format, (a, b) => SmlName(a) == SmlName(b));
        if (row.Kind == IdKind.EC) Compare("값", row.Value, wanted.Value, SameValue); // SV의 값은 늘 바뀐다
        Compare("최소", row.Min, wanted.Min, SameValue);
        Compare("최대", row.Max, wanted.Max, SameValue);
        Compare("기본값", row.Default, wanted.Default, SameValue);
        Compare("딸린 VID", row.Vids, wanted.Vids, (a, b) => Ids(a).ToHashSet().SetEquals(Ids(b)));

        // 고객사 표의 형식: A[20], ASCII, BOOL도 같은 것으로 본다
        static string SmlName(string format) => format.Split('[', '(')[0].Trim(' ', '<', '>').ToUpperInvariant() switch
        {
            "ASCII" => "A",
            "BINARY" => "B",
            "BOOL" => "BOOLEAN",
            "LIST" => "L",
            var name => name,
        };
    }

    private static IEnumerable<string> Ids(string? list) => (list ?? "").Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(Number);

    // 엑셀을 거치면 번호 앞의 0이 사라진다
    private static string Number(string id) => ulong.TryParse(id.Trim(), out ulong number) ? $"{number}" : id.Trim();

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

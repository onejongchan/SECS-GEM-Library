using System.Text.Json.Serialization;
using static SecsGem.Item;

namespace SecsGem.Simulation.Lots;

/// <summary>
/// Strip이나 Tray의 Map 하나: 칸마다 Bin 코드 한 글자, 첫 줄이 위쪽 행이다.
/// Stream 12(SEMI E5)의 Type 2(배열) 메시지를 만들고 읽는 일도 여기서 한다.
/// shortcut: FNLOC·FFROT 회전은 하지 않는다. Map을 돌려 달라고 하는 장비가 있으면 더한다.
/// </summary>
public sealed class StripMap
{
    /// <summary>빈 자리. 장비가 다른 코드(NULBC)를 쓰면 읽고 쓸 때 바꾼다.</summary>
    public const char Empty = '.';

    private const char EmptyNumber = (char)(0x100 + 255); // BINLT가 U1인데 NULBC를 안 정한 장비에는 255

    public StripMap() // JSON
    {
    }

    public StripMap(IEnumerable<string> rows) => Rows = rows.ToList();

    /// <summary>위쪽 행부터 한 줄씩.</summary>
    public List<string> Rows { get; set; } = new();

    [JsonIgnore] public int RowCount => Rows.Count;

    [JsonIgnore] public int ColumnCount => Rows.Count == 0 ? 0 : Rows[0].Length;

    /// <summary>빈 자리를 뺀 칸 수.</summary>
    [JsonIgnore] public int Units => Rows.Sum(row => row.Count(code => code != Empty));

    /// <summary>한 줄에 한 행씩 쓴 글자를 읽는다. 비었거나 줄마다 칸 수가 다르면 <see cref="FormatException"/>.</summary>
    public static StripMap Parse(string text)
    {
        var rows = text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (rows.Length == 0) throw new FormatException("Map이 비어 있습니다");
        for (int i = 0; i < rows.Length; i++)
        {
            if (rows[i].Length != rows[0].Length) throw new FormatException($"Map {i + 1}행은 {rows[i].Length}칸, 1행은 {rows[0].Length}칸입니다");
            if (rows[i].Any(code => code is <= ' ' or > '~')) throw new FormatException($"Map {i + 1}행에 쓸 수 없는 글자가 있습니다 (영문자, 숫자, 기호만)");
        }
        return new StripMap(rows);
    }

    public override string ToString() => string.Join("\n", Rows);

    /// <summary>양품 코드(<paramref name="good"/>에 든 글자)인 Unit 수.</summary>
    public int Good(string good) => Rows.Sum(row => row.Count(good.Contains));

    // ---------- 장비가 보내는 메시지 ----------

    /// <summary>S12F1 Map Set-up Data Send: 올릴 Map의 크기.</summary>
    public SecsMessage SetupSend(string mid) => new(12, 1, true, L(
        A(mid), B(0), U2(0), U2(0), B(2), U1(0), L(), A(""), U2(0), U2(0), // MID IDTYP FNLOC FFROT ORLOC RPSEL REFP DUTMS XDIES YDIES
        U2((ushort)RowCount), U2((ushort)ColumnCount), A(Empty.ToString()), U4((uint)Units), B(0))); // ROWCT COLCT NULBC PRDCT PRAXI

    /// <summary>S12F5 Map Transmit Inquire: 배열(MAPFT 1)로 보내도 되는지.</summary>
    public SecsMessage TransmitInquire(string mid) => new(12, 5, true, L(A(mid), B(0), B(1), U4(Length(mid))));

    /// <summary>S12F9 Map Data Send Type 2.</summary>
    public SecsMessage DataSend(string mid) => new(12, 9, true, L(A(mid), B(0), I2(0, 0), A(Bins(0, Empty))));

    /// <summary>S12F3 Map Set-up Data Request.</summary>
    public static SecsMessage SetupRequest(string mid) => new(12, 3, true, L(
        A(mid), B(0), B(1), U2(0), U2(0), B(2), B(0), A(""), A(Empty.ToString()))); // MID IDTYP MAPFT FNLOC FFROT ORLOC PRAXI BCEQU NULBC

    /// <summary>S12F15 Map Data Request Type 2.</summary>
    public static SecsMessage DataRequest(string mid) => new(12, 15, true, L(A(mid), B(0)));

    // ---------- 호스트의 회신: 장비가 S12F3에 적은 방향(PRAXI)과 코드 형식(NULBC)을 따른다 ----------

    /// <summary>S12F4 Map Set-up Data. request는 S12F3 본문, good은 양품 코드(BCEQU).</summary>
    public SecsMessage SetupReply(Item request, string good)
    {
        char empty = EmptyOf(request[8]);
        bool numbers = request[8].Format == SecsFormat.U1;
        return new(12, 4, false, L(
            request[0], request[1], U2(0), request[5], U1(0), L(), A(""), U2(0), U2(0), // MID IDTYP FNLOC ORLOC RPSEL REFP DUTMS XDIES YDIES
            U2((ushort)RowCount), U2((ushort)ColumnCount), U4((uint)Units), Codes(good, numbers), Codes(empty.ToString(), numbers), // ROWCT COLCT PRDCT BCEQU NULBC
            U4(Length(MidOf(request))))); // MLCL
    }

    /// <summary>S12F16 Map Data Type 2. request는 S12F15 본문, setup은 앞서 받은 S12F3 본문.</summary>
    public SecsMessage DataReply(Item request, Item? setup) => new(12, 16, false, L(request[0], request[1], I2(0, 0), setup == null
        ? A(Bins(0, Empty))
        : Codes(Bins(setup[6].GetValue<byte>(), EmptyOf(setup[8])), setup[8].Format == SecsFormat.U1)));

    // ---------- 읽기 ----------

    /// <summary>장비가 올린 Map: S12F1 본문과 S12F9 본문. 칸 수가 ROWCT x COLCT가 아니면 <see cref="FormatException"/>.</summary>
    public static StripMap FromSend(Item setup, Item data) => Read(data[3], setup[10], setup[11], setup[12], setup[14].GetValue<byte>());

    /// <summary>호스트가 준 Map: S12F4 본문과 S12F16 본문 (S12F3에 PRAXI 0으로 물었을 때).</summary>
    public static StripMap FromReply(Item setup, Item data) => Read(data[3], setup[9], setup[10], setup[13], 0);

    /// <summary>S12F4 본문의 양품 코드 (BCEQU).</summary>
    public static string GoodOf(Item setup) => Codes(setup[12]);

    /// <summary>본문 첫 항목 MID. A 또는 B(글자의 바이트)다.</summary>
    public static string MidOf(Item body) =>
        (body[0].Format == SecsFormat.B ? new string(body[0].GetValues<byte>().Select(b => (char)b).ToArray()) : body[0].GetString()).Trim();

    private static StripMap Read(Item binlt, Item rowct, Item colct, Item nulbc, byte praxi)
    {
        int rows = rowct.GetValue<int>(), columns = colct.GetValue<int>();
        string bins = Codes(binlt);
        if (bins.Length != (long)rows * columns || bins.Length == 0) throw new FormatException($"BINLT {bins.Length}칸, ROWCT {rows} x COLCT {columns}");
        char empty = EmptyOf(nulbc);
        var cells = Enumerable.Range(0, rows).Select(_ => new char[columns]).ToArray();
        foreach (var ((row, column), code) in Order(rows, columns, praxi).Zip(bins))
            cells[row][column] = code == empty ? Empty : code == Empty ? '?' : code;
        return new StripMap(cells.Select(row => new string(row)));
    }

    private string Bins(byte praxi, char empty) =>
        new(Order(RowCount, ColumnCount, praxi).Select(at => Rows[at.Row][at.Column] is var code && code == Empty ? empty : code).ToArray());

    // PRAXI 0~3은 행마다(0·1 위에서부터, 2·3 아래에서부터), 4~7은 열마다(4·5 왼쪽부터, 6·7 오른쪽부터).
    // 짝수는 왼쪽 → 오른쪽(열이면 위 → 아래), 홀수는 그 반대다.
    private static IEnumerable<(int Row, int Column)> Order(int rows, int columns, byte praxi)
    {
        if (praxi > 7) throw new FormatException($"PRAXI {praxi} (0~7이어야 합니다)");
        bool byColumn = praxi >= 4, farSideFirst = praxi % 4 >= 2, backward = praxi % 2 == 1;
        int lines = byColumn ? columns : rows, cells = byColumn ? rows : columns;
        for (int i = 0; i < lines; i++)
            for (int j = 0; j < cells; j++)
            {
                int line = farSideFirst ? lines - 1 - i : i, cell = backward ? cells - 1 - j : j;
                yield return byColumn ? (cell, line) : (line, cell);
            }
    }

    // BINLT·NULBC·BCEQU는 A(글자)나 U1(숫자)이다. 숫자는 0~9를 '0'~'9', 10~35를 'A'~'Z'로, 그 위는 겹치지 않는 글자로 바꿔 둔다
    private static string Codes(Item item) => item.Format == SecsFormat.A ? item.GetString()
        : new(item.GetValues<byte>().Select(b => (char)(b < 10 ? '0' + b : b < 36 ? 'A' + b - 10 : 0x100 + b)).ToArray());

    private static Item Codes(string codes, bool numbers) => !numbers ? A(codes)
        : U1(codes.Select(code => (byte)(code is >= '0' and <= '9' ? code - '0' : code is >= 'A' and <= 'Z' ? code - 'A' + 10 : code)).ToArray());

    private static char EmptyOf(Item nulbc) => Codes(nulbc) is { Length: > 0 } code ? code[0] : nulbc.Format == SecsFormat.U1 ? EmptyNumber : Empty;

    // MLCL: S12F9·S12F16 본문의 바이트 수. 글자를 뺀 L, IDTYP, STRP와 항목의 머리는 많아야 17바이트다
    private uint Length(string mid) => (uint)(mid.Length + RowCount * ColumnCount + 17);
}

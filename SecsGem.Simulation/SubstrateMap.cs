using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using SecsGem.Simulation.Scenarios;

namespace SecsGem.Simulation;

/// <summary>맵 XML의 형식. 장비와 호스트는 둘 다 S14F1~F4(SEMI G84)의 MapData에 실어 주고받는다.</summary>
public enum MapFormat
{
    /// <summary>SEMI E142: MapData 안의 SubstrateMap과 BinCodeMap.</summary>
    E142,

    /// <summary>SEMI G85: Map 안의 Device와 Data.</summary>
    G85,
}

/// <summary>맵의 Bin 하나.</summary>
/// <param name="Quality">Pass나 Fail. 맵에 정의가 없으면 빈 글자.</param>
/// <param name="Count">이 Bin인 칸 수.</param>
public sealed record MapBin(string Code, string Quality, string Description, int Count)
{
    public bool IsGood => Quality.Equals("Pass", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// 맵 XML 하나 (SEMI E142, G85). 읽은 XML을 들고 있다가 고친 곳만 바꾸므로, 다루지 않는 부분(치수, 다른 Overlay 등)도 그대로 남는다.
/// shortcut: XML의 첫 줄을 맨 위에 두고 OriginLocation, AxisDirection, Orientation대로 돌리지 않는다, 장비 화면과 뒤집혀 보이면 보일 때만 돌린다
/// shortcut: 맵이 여러 개 든 XML은 첫 번째 것만 다룬다, 한 번에 여러 장을 주고받는 장비가 있으면 고르게 한다
/// </summary>
public sealed class SubstrateMap
{
    private static readonly char[] Around = { '\uFEFF', '\u00EF', '\u00BB', '\u00BF', '\0', ' ', '\t', '\r', '\n' }; // 앞에 붙어 온 BOM(글자로 읽으면 EF BB BF)도 뺀다

    private readonly XDocument _xml;
    private readonly string _newLine;
    private readonly XElement _map;     // E142의 SubstrateMap, G85의 Map
    private readonly XElement _body;    // E142의 BinCodeMap, G85의 Device
    private readonly string _separator; // 코드 사이의 빈칸. 보통은 붙여 쓴다
    private readonly List<string[]> _cells;
    private readonly List<string> _readProblems = new(); // 줄마다 길이가 다른 것. 고쳐 쓰면 맞춰진다

    private SubstrateMap(string text)
    {
        text = text.Trim(Around);
        _newLine = text.Contains("\r\n") ? "\r\n" : "\n";
        try
        {
            using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
            _xml = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException ex) { throw new FormatException($"XML을 읽지 못했습니다. {ex.Message}", ex); }

        var all = _xml.Root!.DescendantsAndSelf().ToList();
        if (all.Find(e => Is(e, "BinCodeMap") && e.Ancestors().Any(a => Is(a, "SubstrateMap"))) is { } bins)
            (Format, _body, _map) = (MapFormat.E142, bins, bins.Ancestors().First(a => Is(a, "SubstrateMap")));
        else if (all.Find(e => Is(e, "Device") && e.Parent is { } parent && Is(parent, "Map")) is { } device)
            (Format, _body, _map) = (MapFormat.G85, device, device.Parent!);
        else throw new FormatException("E142의 BinCodeMap이나 G85의 Map이 없습니다");

        var rows = Rows().ToList();
        if (rows.Count == 0) throw new FormatException($"맵에 {(Format == MapFormat.E142 ? "BinCode" : "Row")}가 없습니다");
        var texts = rows.Select(row => row.Value.Trim('\r', '\n', '\t')).ToArray();
        // 코드 하나의 글자 수: BinType이 정한 것. 그것으로 적힌 열 수가 나오지 않으면 NullBin이나 정의된 코드의 길이를 본다
        int byType = BinType.ToUpperInvariant() switch { "ASCII" => 1, "HEXADECIMAL" => 2, "DECIMAL" => 3, "INTEGER2" => 4, _ => 0 };
        var widths = new[] { byType, NullBin.Length, Definitions().Select(d => Get(d, "BinCode").Length).FirstOrDefault(), 1 }.Where(n => n > 0).ToArray();
        int declared = Declared().Columns;
        int fit = widths.FirstOrDefault(n => declared > 0 && texts.All(t => t.Length == declared * n));
        (Width, _separator) = (fit > 0 ? fit : widths[0], "");
        bool isBlank = NullBin.Length > 0 && string.IsNullOrWhiteSpace(NullBin); // 빈칸이 빈 자리의 코드다
        if (fit == 0 && !isBlank)
        {
            texts = texts.Select(t => t.Trim()).ToArray();
            if (texts.Any(t => t.Contains(' '))) _separator = " ";
        }
        _cells = texts.Select(t => _separator.Length > 0 ? t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) : t.Chunk(Width).Select(code => new string(code)).ToArray()).ToList();
        if (_separator.Length > 0) Width = _cells.SelectMany(row => row).Select(code => code.Length).DefaultIfEmpty(1).Max();

        int columns = _cells.Max(row => row.Length);
        if (columns == 0) throw new FormatException("맵이 비어 있습니다");
        if (columns == 1 && rows.Count > 1 && declared != 1 && rows.All(row => Get(row, "X").Length > 0 && Get(row, "Y").Length > 0)) throw new FormatException("칸마다 X, Y를 적은 맵은 다루지 않습니다");
        for (int i = 0; i < _cells.Count; i++)
        {
            if (_separator.Length == 0 && texts[i].Length % Width != 0) _readProblems.Add($"{i + 1}번째 줄: {texts[i].Length}글자가 코드의 길이({Width}글자)로 나누어지지 않음");
            else if (_cells[i].Length < columns) _readProblems.Add($"{i + 1}번째 줄: {_cells[i].Length}칸, 가장 긴 줄은 {columns}칸");
            if (_cells[i].Length < columns) _cells[i] = _cells[i].Concat(Enumerable.Repeat(NullBin, columns - _cells[i].Length)).ToArray();
        }
    }

    public MapFormat Format { get; }

    /// <summary>코드 하나의 글자 수.</summary>
    public int Width { get; }

    /// <summary>코드를 견주는 법: 16진수 코드는 대소문자를 가리지 않는다.</summary>
    public StringComparer Codes => Width > 1 ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>예: Strip, Wafer</summary>
    public string Type
    {
        get => Get(_map, "SubstrateType");
        set => SetAll("SubstrateType", value);
    }

    public string Id
    {
        get => Get(_map, "SubstrateId");
        set => SetAll("SubstrateId", value);
    }

    /// <summary>예: Ascii, Integer2</summary>
    public string BinType => Get(_body, "BinType");

    /// <summary>빈 자리의 코드. 정하지 않은 맵이면 빈 글자.</summary>
    public string NullBin => Get(_body, "NullBin");

    /// <summary>맵의 원점과 방향으로 적힌 것. 예: OriginLocation UpperLeft, AxisDirection DownRight, Orientation 0</summary>
    public string Origin => string.Join(", ", new[] { "OriginLocation", "AxisDirection", "Orientation" }
        .Select(name => (Name: name, Value: Get(Format == MapFormat.E142 ? _map : _body, name))).Where(a => a.Value.Length > 0).Select(a => $"{a.Name} {a.Value}"));

    public int RowCount => _cells.Count;

    public int ColumnCount => _cells[0].Length;

    /// <summary>칸의 코드. 맨 위 줄과 왼쪽 칸이 0이다.</summary>
    public string this[int row, int column] => _cells[row][column];

    /// <summary>빈 자리를 뺀 칸 수.</summary>
    public int Units => Counts().Values.Sum();

    /// <summary>판정이 Pass인 칸 수. Bin의 판정을 적지 않은 맵이면 null.</summary>
    public int? Good => Bins() is var bins && bins.Any(bin => bin.Quality.Length > 0) ? bins.Where(bin => bin.IsGood).Sum(bin => bin.Count) : null;

    /// <summary>한 줄로 줄인 것. 예: E142 맵 5행 x 10열, 양품 48/50</summary>
    public string Summary => $"{Format} 맵 {RowCount}행 x {ColumnCount}열, {(Good is { } good ? $"양품 {good}/{Units}" : $"{Units}칸")}";

    public bool IsNull(string code) => Codes.Equals(code, NullBin);

    /// <summary>맵 XML을 읽는다. XML이 아니거나 맵이 없으면 <see cref="FormatException"/>.</summary>
    public static SubstrateMap Parse(string xml) => new(xml);

    /// <summary>글이 맵 XML이면 그 맵, 아니면 null.</summary>
    public static SubstrateMap? Find(string text)
    {
        if (text.AsSpan().TrimStart(Around) is not ['<', ..] || !text.Contains("BinCode", StringComparison.OrdinalIgnoreCase) && !text.Contains("<Row", StringComparison.OrdinalIgnoreCase)) return null;
        try { return Parse(text); }
        catch (FormatException) { return null; }
    }

    /// <summary>글자 아이템에 든 맵. 없으면 null.</summary>
    public static SubstrateMap? Find(Item? item) => item is { Format: SecsFormat.A } ? Find(item.GetString()) : null;

    /// <summary>메시지 본문에 든 맵들.</summary>
    public static IReadOnlyList<SubstrateMap> In(Item? body) => ScenarioText.Walk(body).Select(x => Find(x.Item)).OfType<SubstrateMap>().ToArray();

    /// <summary>모두 양품인 새 맵.</summary>
    /// <param name="binType">코드의 모양: Ascii(1글자), HexaDecimal(2), Decimal(3), Integer2(16진수 4글자, E142만).</param>
    public static SubstrateMap Create(MapFormat format, string binType, string type, string id, int rows, int columns)
    {
        var (good, reject, none) = binType.ToUpperInvariant() switch
        {
            "INTEGER2" => ("0001", "0002", "FFFF"),
            "HEXADECIMAL" => ("01", "02", "FF"),
            "DECIMAL" => ("001", "002", "255"),
            _ => ("1", "X", "."),
        };
        string Bins(string pad, string name) => $"""
            {pad}<{name} BinCode="{good}" BinCount="{rows * columns}" BinQuality="Pass" BinDescription="Good"/>
            {pad}<{name} BinCode="{reject}" BinCount="0" BinQuality="Fail" BinDescription="Reject"/>
            """.ReplaceLineEndings("\n");
        string Cells(string start, string end) => string.Join("\n", Enumerable.Repeat(start + string.Concat(Enumerable.Repeat(good, columns)) + end, rows));
        // 줄은 원점(왼쪽 위)에서 시작해 아래로 간다고 적는다: 그대로 읽으면 화면에 보이는 모양이다
        return new SubstrateMap((format == MapFormat.E142
            ? $"""
               <?xml version="1.0" encoding="utf-8"?>
               <MapData xmlns="urn:semi-org:xsd.E142-1.V1005.SubstrateMap">
                 <Layouts>
                   <Layout LayoutId="SubstrateLayout" DefaultUnits="mm" TopLevel="true">
                     <Dimension X="1" Y="1"/>
                     <ChildLayouts>
                       <ChildLayout LayoutId="DeviceLayout"/>
                     </ChildLayouts>
                   </Layout>
                   <Layout LayoutId="DeviceLayout" DefaultUnits="mm">
                     <Dimension X="{columns}" Y="{rows}"/>
                   </Layout>
                 </Layouts>
                 <Substrates>
                   <Substrate SubstrateType="Strip" SubstrateId=""/>
                 </Substrates>
                 <SubstrateMaps>
                   <SubstrateMap SubstrateType="Strip" SubstrateId="" LayoutSpecifier="SubstrateLayout/DeviceLayout" SubstrateSide="TopSide" Orientation="0" OriginLocation="UpperLeft" AxisDirection="DownRight">
                     <Overlay MapName="BinCodeMap" MapVersion="1">
                       <BinCodeMap BinType="{binType}" NullBin="{none}">
                         <BinDefinitions>
               {Bins("            ", "BinDefinition")}
                         </BinDefinitions>
               {Cells("          <BinCode>", "</BinCode>")}
                       </BinCodeMap>
                     </Overlay>
                   </SubstrateMap>
                 </SubstrateMaps>
               </MapData>
               """
            : $"""
               <?xml version="1.0" encoding="utf-8"?>
               <Map xmlns="http://www.semi.org" SubstrateType="Strip" SubstrateId="" FormatRevision="SEMI G85-0703">
                 <Device BinType="{(binType.Equals("Ascii", StringComparison.OrdinalIgnoreCase) ? "ASCII" : binType)}" NullBin="{none}" Rows="{rows}" Columns="{columns}" MapType="Array" Orientation="0" OriginLocation="2">
               {Bins("    ", "Bin")}
                   <Data>
               {Cells("      <Row><![CDATA[", "]]></Row>")}
                   </Data>
                 </Device>
               </Map>
               """).ReplaceLineEndings("\n")) { Type = type, Id = id };
    }

    /// <summary>맵에 있는 Bin들: 정의한 순서대로, 그 뒤에 정의 없이 쓴 것들. 빈 자리는 뺀다.</summary>
    public IReadOnlyList<MapBin> Bins()
    {
        var counts = Counts();
        var defined = Definitions().Select(d => new MapBin(Get(d, "BinCode"), Get(d, "BinQuality"), Get(d, "BinDescription"), counts.GetValueOrDefault(Get(d, "BinCode")))).Where(bin => !IsNull(bin.Code)).ToList();
        return defined.Concat(counts.Where(c => !defined.Exists(bin => Codes.Equals(bin.Code, c.Key))).OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => new MapBin(c.Key, "", "", c.Value))).ToList();
    }

    /// <summary>맵 안에서 서로 맞지 않는 것. 비었으면 맞다.</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>(_readProblems);
        if (Id.Trim().Length == 0) problems.Add("SubstrateId가 비어 있음");
        var (rows, columns) = Declared();
        if (rows > 0 && columns > 0 && (rows, columns) != (RowCount, ColumnCount))
            problems.Add($"{(Format == MapFormat.E142 ? "Layout의 Dimension" : "Rows, Columns")}은(는) {rows}행 x {columns}열, 맵은 {RowCount}행 x {ColumnCount}열");
        var counts = Counts();
        var defined = Definitions().ToList();
        foreach (var d in defined)
        {
            string code = Get(d, "BinCode"), count = Get(d, "BinCount");
            if (code.Length != Width) problems.Add($"Bin {code}: 코드가 {Width}글자가 아님");
            if (count.Length > 0 && !IsNull(code) && Number(count) != counts.GetValueOrDefault(code)) problems.Add($"Bin {code}: BinCount {count}, 맵에는 {counts.GetValueOrDefault(code)}칸");
        }
        if (defined.Count > 0) problems.AddRange(counts.Where(c => !defined.Exists(d => Codes.Equals(Get(d, "BinCode"), c.Key))).OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => $"Bin {c.Key}: 정의가 없음 ({c.Value}칸)"));
        return problems;
    }

    /// <summary>시나리오의 조건과 변수에 {경로.이름}으로 쓰는 값들.</summary>
    public IEnumerable<(string Name, Item Value)> Values()
    {
        static Item Text(string text) => text.Any(c => c > '\xFF') ? Item.C2(text) : Item.A(text);
        yield return ("Id", Text(Id));
        yield return ("Type", Text(Type));
        yield return ("Rows", Item.U4((uint)RowCount));
        yield return ("Columns", Item.U4((uint)ColumnCount));
        yield return ("Units", Item.U4((uint)Units));
        if (Good is { } good) yield return ("Good", Item.U4((uint)good));
        foreach (var bin in Bins()) yield return ($"Bin({bin.Code})", Item.U4((uint)bin.Count));
    }

    /// <summary>그 이름의 값. 맵에 없는 Bin은 0칸이고, 모르는 이름이면 null.</summary>
    public Item? Value(string name) => Values().FirstOrDefault(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Value
        ?? (name.StartsWith("Bin(", StringComparison.OrdinalIgnoreCase) && name.EndsWith(')') ? Item.U4(0) : null);

    /// <summary>같은 칸과 Bin을 다른 형식으로 적은 새 맵. 코드의 모양이 달라지면 Bin의 순서대로 새 코드를 붙인다.</summary>
    public SubstrateMap To(MapFormat format, string binType)
    {
        var map = Create(format, binType, Type, Id, RowCount, ColumnCount);
        map.Fill(0, 0, RowCount, ColumnCount, map.NullBin);
        foreach (var bin in map.Bins()) map.RemoveBin(bin.Code);
        bool keeps = map.Width == Width && binType.Equals(BinType, StringComparison.OrdinalIgnoreCase);
        if (keeps && NullBin.Length > 0)
        {
            Set(map._body, "NullBin", NullBin);
            map.Fill(0, 0, RowCount, ColumnCount, NullBin);
        }
        var bins = Bins();
        keeps &= bins.All(bin => !map.IsNull(bin.Code));
        var codes = new Dictionary<string, string>(Codes);
        foreach (var bin in bins) map.SetBin(null, codes[bin.Code] = keeps ? bin.Code : map.NextCode(), bin.Quality, bin.Description);
        for (int row = 0; row < RowCount; row++)
            for (int column = 0; column < ColumnCount; column++) map._cells[row][column] = codes.GetValueOrDefault(_cells[row][column], map.NullBin);
        map.Write();
        return map;
    }

    /// <summary>아직 쓰지 않은 Bin 코드. 다 썼으면 빈 글자.</summary>
    public string NextCode()
    {
        var used = Bins().Select(bin => bin.Code).Append(NullBin).ToHashSet(Codes);
        string number = (BinType.Equals("Decimal", StringComparison.OrdinalIgnoreCase) ? "D" : "X") + Width;
        var codes = Width == 1 ? "123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0".Select(c => $"{c}") : Enumerable.Range(1, 0xFFFF).Select(n => n.ToString(number, CultureInfo.InvariantCulture)).TakeWhile(code => code.Length == Width);
        return codes.FirstOrDefault(code => !used.Contains(code)) ?? "";
    }

    /// <summary>두 맵에서 다른 값과 칸들. 이름은 <see cref="Values"/>와 같고, 칸은 "칸"으로 모은다.</summary>
    public IEnumerable<(string Name, string Before, string After)> Differences(SubstrateMap before)
    {
        static string Text(Item? item) => item == null ? "없음" : ScenarioText.ValueText(item);
        foreach (string name in Values().Concat(before.Values()).Select(v => v.Name).Distinct(StringComparer.OrdinalIgnoreCase))
            if (Text(before.Value(name)) is var was && Text(Value(name)) is var now && was != now) yield return (name, was, now);
        if ((RowCount, ColumnCount) != (before.RowCount, before.ColumnCount)) yield break;
        var cells = Enumerable.Range(0, RowCount * ColumnCount).Select(i => (Row: i / ColumnCount, Column: i % ColumnCount)).Where(at => !Codes.Equals(this[at.Row, at.Column], before[at.Row, at.Column])).ToList();
        if (cells.Count == 0) yield break;
        string List(SubstrateMap map) => string.Join(", ", cells.Take(5).Select(at => $"{at.Row + 1}행 {at.Column + 1}열 {map[at.Row, at.Column]}")) + (cells.Count > 5 ? $" 외 {cells.Count - 5}칸" : "");
        yield return ("칸", List(before), List(this));
    }

    // ---------- 고치기 ----------

    /// <summary>네모 안의 칸들을 이 코드로 바꾼다. 끝 칸도 들어간다.</summary>
    public void Fill(int top, int left, int bottom, int right, string code)
    {
        for (int row = Math.Max(top, 0); row <= Math.Min(bottom, RowCount - 1); row++)
            for (int column = Math.Max(left, 0); column <= Math.Min(right, ColumnCount - 1); column++) _cells[row][column] = code;
        Write();
    }

    /// <summary>크기를 바꾼다: 아래와 오른쪽에서 줄이거나, 이 코드로 늘린다.</summary>
    public void Resize(int rows, int columns, string code)
    {
        if (rows < 1 || columns < 1) throw new ArgumentOutOfRangeException(nameof(rows));
        for (int i = 0; i < _cells.Count; i++) _cells[i] = _cells[i].Take(columns).Concat(Enumerable.Repeat(code, Math.Max(0, columns - _cells[i].Length))).ToArray();
        if (rows < _cells.Count) _cells.RemoveRange(rows, _cells.Count - rows);
        while (_cells.Count < rows) _cells.Add(Enumerable.Repeat(code, columns).ToArray());

        var elements = Rows().ToList();
        static XText? Before(XElement row) => row.PreviousNode is XText text && string.IsNullOrWhiteSpace(text.Value) ? text : null; // 들여쓰기
        foreach (var row in elements.Skip(rows))
        {
            Before(row)?.Remove();
            row.Remove();
        }
        for (var last = elements[Math.Min(rows, elements.Count) - 1]; elements.Count < rows; elements.Add(last))
        {
            var copy = new XElement(last);
            last.AddAfterSelf(Before(last) is { } indent ? new object[] { new XText(indent.Value), copy } : new object[] { copy });
            last = copy;
        }

        if (Format == MapFormat.G85)
        {
            Set(_body, "Rows", Text(rows));
            Set(_body, "Columns", Text(columns));
        }
        else if (Dimensions() is { Count: > 0 } sizes)
            foreach (var (name, size) in new[] { ("X", columns), ("Y", rows) })
            {
                // 안쪽 Layout에서 맞춘다. 바깥 Layout의 수로 나누어지지 않으면 그대로 두고 Problems가 알린다
                long outer = Product(sizes.SkipLast(1), name);
                if (outer > 0 && size % outer == 0) Set(sizes[^1], name, Text((int)(size / outer)));
            }
        Write();
    }

    /// <summary>Bin을 더하거나(old가 null) 고친다. 코드를 바꾸면 그 칸들도 바뀐다. 쓸 수 없는 코드면 <see cref="FormatException"/>.</summary>
    public void SetBin(string? old, string code, string quality, string description)
    {
        code = code.Trim();
        if (code.Length != Width) throw new FormatException($"이 맵의 코드는 {Width}글자입니다");
        if (IsNull(code)) throw new FormatException($"{code}은(는) 빈 자리의 코드입니다");
        if ((old == null || !Codes.Equals(old, code)) && Bins().Any(bin => Codes.Equals(bin.Code, code))) throw new FormatException($"{code}은(는) 이미 있습니다");
        if (old != null && !Codes.Equals(old, code))
            foreach (var row in _cells)
                for (int i = 0; i < row.Length; i++) if (Codes.Equals(row[i], old)) row[i] = code;
        var element = Definitions().FirstOrDefault(d => old != null && Codes.Equals(Get(d, "BinCode"), old)) ?? AddDefinition();
        foreach (var (name, value) in new[] { ("BinCode", code), ("BinCount", "0"), ("BinQuality", quality), ("BinDescription", description) }) Set(element, name, value);
        Write();
    }

    /// <summary>쓰지 않는 Bin의 정의를 지운다.</summary>
    public void RemoveBin(string code)
    {
        foreach (var d in Definitions().Where(d => Codes.Equals(Get(d, "BinCode"), code)).ToList())
        {
            if (d.PreviousNode is XText text && string.IsNullOrWhiteSpace(text.Value)) text.Remove();
            d.Remove();
        }
    }

    public override string ToString() => (_xml.Declaration + _xml.ToString(SaveOptions.DisableFormatting)).ReplaceLineEndings(_newLine);

    // ---------- 도우미 ----------

    // 고친 줄만 다시 쓰고, 적혀 있는 BinCount를 칸 수에 맞춘다
    private void Write()
    {
        foreach (var (row, cells) in Rows().Zip(_cells))
        {
            string text = string.Join(_separator, cells);
            if (row.Value == text) continue;
            if (row.Nodes().OfType<XCData>().FirstOrDefault() is { } data) data.Value = text;
            else row.Value = text;
        }
        var counts = Counts();
        foreach (var d in Definitions()) if (Attribute(d, "BinCount") is { } count) count.Value = Text(IsNull(Get(d, "BinCode")) ? RowCount * ColumnCount - Units : counts.GetValueOrDefault(Get(d, "BinCode")));
        _readProblems.Clear();
    }

    private Dictionary<string, int> Counts()
    {
        var counts = new Dictionary<string, int>(Codes);
        foreach (var row in _cells)
            foreach (string code in row) counts[code] = counts.GetValueOrDefault(code) + 1;
        counts.Remove(NullBin);
        return counts;
    }

    private IEnumerable<XElement> Rows() => Format == MapFormat.E142 ? Children(_body, "BinCode") : Children(_body, "Data").Take(1).SelectMany(data => Children(data, "Row"));

    private IEnumerable<XElement> Definitions() => Format == MapFormat.E142 ? Children(_body, "BinDefinitions").SelectMany(d => Children(d, "BinDefinition")) : Children(_body, "Bin");

    private XElement AddDefinition()
    {
        var last = Definitions().LastOrDefault();
        var added = last == null ? new XElement(_body.Name.Namespace + (Format == MapFormat.E142 ? "BinDefinition" : "Bin")) : new XElement(last.Name);
        if (last != null) last.AddAfterSelf(last.PreviousNode is XText text && string.IsNullOrWhiteSpace(text.Value) ? new object[] { new XText(text.Value), added } : new object[] { added });
        else if (Format == MapFormat.G85) _body.AddFirst(added);
        else if (Children(_body, "BinDefinitions").FirstOrDefault() is { } list) list.Add(added);
        else _body.AddFirst(new XElement(_body.Name.Namespace + "BinDefinitions", added));
        return added;
    }

    // 적혀 있는 크기: E142는 LayoutSpecifier를 따라 내려가며 Dimension을 곱한 것, G85는 Rows와 Columns. 모르면 0
    private (int Rows, int Columns) Declared()
    {
        if (Format == MapFormat.G85) return (Number(Get(_body, "Rows")), Number(Get(_body, "Columns")));
        var sizes = Dimensions();
        int Total(string name) => Product(sizes, name) is > 0 and <= int.MaxValue and var total ? (int)total : 0;
        return sizes.Count == 0 ? (0, 0) : (Total("Y"), Total("X"));
    }

    private List<XElement> Dimensions()
    {
        var layouts = Children(_xml.Root!, "Layouts").SelectMany(l => Children(l, "Layout")).ToList();
        var ids = Get(_map, "LayoutSpecifier").Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var sizes = ids.SelectMany(id => layouts.Where(l => Get(l, "LayoutId") == id).Take(1).SelectMany(l => Children(l, "Dimension").Take(1))).ToList();
        return sizes.Count == ids.Length ? sizes : new(); // 하나라도 없으면 크기를 모른다
    }

    private static long Product(IEnumerable<XElement> sizes, string name) => sizes.Aggregate(1L, (total, size) => total > int.MaxValue ? total : total * Number(Get(size, name)));

    // 맵과, 같은 ID로 적힌 Substrate와 다른 면의 맵에 함께 쓴다
    private void SetAll(string name, string value)
    {
        string id = Id;
        foreach (var element in _xml.Root!.DescendantsAndSelf().Where(e => e == _map || (Is(e, "Substrate") || Is(e, "SubstrateMap")) && Get(e, "SubstrateId") == id).ToList()) Set(element, name, value);
    }

    private static int Number(string text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : 0;

    private static string Text(int number) => number.ToString(CultureInfo.InvariantCulture);

    // 네임스페이스는 보지 않는다: 버전마다 다르고, 적지 않은 파일도 있다
    private static bool Is(XElement element, string name) => element.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<XElement> Children(XElement parent, string name) => parent.Elements().Where(e => Is(e, name));

    private static XAttribute? Attribute(XElement element, string name) => element.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static string Get(XElement element, string name) => Attribute(element, name)?.Value ?? "";

    private static void Set(XElement element, string name, string value)
    {
        if (Attribute(element, name) is { } attribute) attribute.Value = value;
        else element.SetAttributeValue(name, value);
    }
}

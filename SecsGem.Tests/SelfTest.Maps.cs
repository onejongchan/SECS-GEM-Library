using SecsGem.Simulation;
using SecsGem.Simulation.Scenarios;

namespace SecsGem.Tests;

// 맵 XML(E142, G85)과, 그것을 싣는 S14F1~F4
internal sealed partial class Checks
{
    // 다른 프로그램이 만든 모양: Layout이 두 겹이고, 16진수 4글자 코드이고, 뒤에 다른 Overlay가 있다
    private const string E142 = """
        <?xml version="1.0" encoding="utf-8"?>
        <MapData xmlns="urn:semi-org:xsd.E142-1.V1005.SubstrateMap">
          <Layouts>
            <Layout LayoutId="StripLayout" DefaultUnits="mm" TopLevel="true">
              <Dimension X="2" Y="1" />
              <DeviceSize X="70.5" Y="60" />
              <ChildLayouts>
                <ChildLayout LayoutId="ChipLayout" />
              </ChildLayouts>
            </Layout>
            <Layout LayoutId="ChipLayout" DefaultUnits="mm">
              <Dimension X="2" Y="3" />
            </Layout>
          </Layouts>
          <Substrates>
            <Substrate SubstrateType="Strip" SubstrateId="STRIP-000001">
              <LotId>LOT-01</LotId>
            </Substrate>
          </Substrates>
          <SubstrateMaps>
            <SubstrateMap SubstrateType="Strip" SubstrateId="STRIP-000001" LayoutSpecifier="StripLayout/ChipLayout" Orientation="0" OriginLocation="UpperLeft" AxisDirection="DownRight">
              <Overlay MapName="BinCodeMap" MapVersion="1">
                <BinCodeMap BinType="Integer2" NullBin="FFFF">
                  <BinDefinitions>
                    <BinDefinition BinCode="0001" BinCount="7" BinQuality="Pass" BinDescription="Good" />
                    <BinDefinition BinCode="000A" BinCount="3" BinQuality="Fail" BinDescription="Chipping" />
                    <BinDefinition BinCode="FFFF" BinCount="2" BinQuality="Fail" BinDescription="No device" />
                  </BinDefinitions>
                  <BinCode>0001000100010001</BinCode>
                  <BinCode>0001000A000A0001</BinCode>
                  <BinCode>FFFF000a0001FFFF</BinCode>
                </BinCodeMap>
              </Overlay>
              <Overlay MapName="DeviceIds" MapVersion="1">
                <DeviceIdMap>
                  <Id X="0" Y="0">U-1</Id>
                </DeviceIdMap>
              </Overlay>
            </SubstrateMap>
          </SubstrateMaps>
        </MapData>
        """;

    private const string G85 = """
        <?xml version="1.0" encoding="utf-8"?>
        <Map xmlns="http://www.semi.org" SubstrateType="Wafer" SubstrateId="LOT-01-03" FormatRevision="SEMI G85-0703">
          <Device ProductId="CHIP-A" LotId="LOT-01" Rows="3" Columns="5" BinType="ASCII" NullBin="." MapType="Array" OriginLocation="2">
            <ReferenceDevice ReferenceDeviceX="1" ReferenceDeviceY="2" />
            <Bin BinCode="1" BinCount="9" BinQuality="Pass" />
            <Bin BinCode="X" BinCount="2" BinQuality="Fail" />
            <Data MapName="Sort">
              <Row><![CDATA[.111.]]></Row>
              <Row><![CDATA[1X111]]></Row>
              <Row><![CDATA[.11X.]]></Row>
            </Data>
          </Device>
        </Map>
        """;

    public Task Maps()
    {
        string Cells(SubstrateMap map) => string.Join("/", Enumerable.Range(0, map.RowCount).Select(row => string.Join(" ", Enumerable.Range(0, map.ColumnCount).Select(column => map[row, column]))));
        string Bins(SubstrateMap map) => string.Join(", ", map.Bins().Select(bin => $"{bin.Code} {bin.Quality} {bin.Count}"));
        string Values(SubstrateMap map) => string.Join(", ", map.Values().Select(v => $"{v.Name}={ScenarioText.ValueText(v.Value)}"));
        string Plain(string text) => text.ReplaceLineEndings("\n");

        var map = SubstrateMap.Parse(E142);
        Check(map is { Format: MapFormat.E142, Type: "Strip", Id: "STRIP-000001", BinType: "Integer2", NullBin: "FFFF", Width: 4 } && Cells(map) == "0001 0001 0001 0001/0001 000A 000A 0001/FFFF 000a 0001 FFFF"
              && Bins(map) == "0001 Pass 7, 000A Fail 3" && map.Problems().Count == 0 && map.Origin == "OriginLocation UpperLeft, AxisDirection DownRight, Orientation 0", "E142 as other programs write it: two nested layouts, 4-digit codes, hex codes in either case");
        Check(map.Summary == "E142 맵 3행 x 4열, 양품 7/10" && Values(map) == "Id=STRIP-000001, Type=Strip, Rows=3, Columns=4, Units=10, Good=7, Bin(0001)=7, Bin(000A)=3", $"its summary and the values for conditions: {Values(map)}");
        Check(Plain(map.ToString()) == Plain(E142), "reading and writing changes nothing");
        map.Fill(0, 2, 1, 9, "000A");
        map.Id = "STRIP-2";
        var edited = E142.Replace("STRIP-000001", "STRIP-2").Replace("<BinCode>0001000100010001<", "<BinCode>00010001000A000A<").Replace("<BinCode>0001000A000A0001<", "<BinCode>0001000A000A000A<").Replace("BinCount=\"7\"", "BinCount=\"4\"").Replace("BinCount=\"3\"", "BinCount=\"6\"");
        Check(Plain(map.ToString()) == Plain(edited), "putting a bin on a range and renaming the strip changes only the rows, the counts and both IDs");

        var wafer = SubstrateMap.Parse(G85);
        Check(wafer is { Format: MapFormat.G85, Type: "Wafer", Id: "LOT-01-03", Width: 1 } && Cells(wafer) == ". 1 1 1 ./1 X 1 1 1/. 1 1 X ." && Bins(wafer) == "1 Pass 9, X Fail 2" && wafer.Problems().Count == 0 && Plain(wafer.ToString()) == Plain(G85),
              "G85: rows in CDATA, one character for a device");
        wafer.Resize(4, 6, "1");
        Check(Plain(wafer.ToString()) == Plain(G85.Replace("Rows=\"3\" Columns=\"5\"", "Rows=\"4\" Columns=\"6\"").Replace("BinCount=\"9\"", "BinCount=\"18\"").Replace("[.111.]", "[.111.1]").Replace("[1X111]", "[1X1111]")
              .Replace("[.11X.]]></Row>", "[.11X.1]]></Row>\n      <Row><![CDATA[111111]]></Row>")), "more rows and columns: Rows, Columns and BinCount follow");
        wafer.Resize(2, 3, "1");
        Check(Cells(wafer) == ". 1 1/1 X 1" && SubstrateMap.Parse(wafer.ToString()) is var smaller && Cells(smaller) == Cells(wafer) && smaller.Problems().Count == 0, "fewer rows and columns");

        // 코드를 빈칸으로 띄운 것, 코드의 길이가 BinType과 다른 것, 네임스페이스가 없는 것
        string Rows(string binType, string nullBin, string size, params string[] rows) => $"<Map SubstrateId=\"S\"><Device {size} BinType=\"{binType}\" NullBin=\"{nullBin}\"><Data>{string.Concat(rows.Select(row => $"<Row>{row}</Row>"))}</Data></Device></Map>";
        foreach (var (xml, cells, name) in new[]
        {
            (Rows("Decimal", "255", "Rows=\"2\" Columns=\"3\"", "001002255", "001001001"), "001 002 255/001 001 001", "Decimal without separators"),
            (Rows("Decimal", "255", "Rows=\"2\" Columns=\"3\"", " 1 2 255 ", "1 1 1"), "1 2 255/1 1 1", "Decimal with spaces between the codes"),
            (Rows("HexaDecimal", "FF", "", "01 02 FF", "01 01 01"), "01 02 FF/01 01 01", "HexaDecimal with spaces, no size"),
            (Rows("HexaDecimal", "FF", "", "0102FF", "010101"), "01 02 FF/01 01 01", "HexaDecimal without spaces, no size"),
            (Rows("Ascii", "000", "Rows=\"1\" Columns=\"3\"", "001002000"), "001 002 000", "Ascii with 3 characters for a device: the declared size decides"),
            (Rows("ASCII", " ", "Rows=\"2\" Columns=\"3\"", " 1 ", "1 1"), "  1  /1   1", "a space as the empty place"),
            (Rows("", "", "", "ABA", "BBB"), "A B A/B B B", "neither type nor empty place"),
        })
            Check(Cells(SubstrateMap.Parse(xml)) == cells && Cells(SubstrateMap.Parse(SubstrateMap.Parse(xml).ToString())) == cells, $"codes in a row: {name}");
        Check(SubstrateMap.Parse(Rows("ASCII", ".", "Rows=\"2\" Columns=\"3\"", "111", "11")) is var ragged && Cells(ragged) == "1 1 1/1 1 ." && string.Join(" | ", ragged.Problems()) == "2번째 줄: 2칸, 가장 긴 줄은 3칸", "a short row is filled with the empty place and reported");
        Check(string.Join(" | ", SubstrateMap.Parse(E142.Replace("BinCount=\"7\"", "BinCount=\"8\"").Replace("X=\"2\" Y=\"3\"", "X=\"3\" Y=\"3\"").Replace("BinCode=\"000A\"", "BinCode=\"000B\"").Replace("SubstrateId=\"STRIP-000001\"", "SubstrateId=\"\"")).Problems())
              == "SubstrateId가 비어 있음 | Layout의 Dimension은(는) 3행 x 6열, 맵은 3행 x 4열 | Bin 0001: BinCount 8, 맵에는 7칸 | Bin 000B: BinCount 3, 맵에는 0칸 | Bin 000A: 정의가 없음 (3칸)", "a missing ID, a wrong size, a wrong count and a bin without its definition are reported");

        foreach (var format in Enum.GetValues<MapFormat>())
            foreach (string type in new[] { "Ascii", "HexaDecimal", "Decimal", "Integer2" })
            {
                var made = SubstrateMap.Create(format, type, "Strip", "{STRIP} & 1", 5, 20);
                bool isNew = made is { RowCount: 5, ColumnCount: 20, Units: 100, Good: 100, Id: "{STRIP} & 1" } && made.Problems().Count == 0;
                string reject = made.Bins()[1].Code;
                made.Fill(4, 18, 4, 19, reject);
                made.Fill(0, 0, 0, 0, made.NullBin);
                made.SetBin(null, new string('7', made.Width), "Fail", "Chipping <1>");
                made.Fill(1, 1, 1, 1, new string('7', made.Width));
                made.SetBin(reject, new string('8', made.Width), "Fail", "Reject");
                made.Resize(6, 10, made.Bins()[0].Code);
                var read = SubstrateMap.Parse(made.ToString());
                Check(isNew && read.ToString() == made.ToString() && read.Problems().Count == 0 && read is { RowCount: 6, ColumnCount: 10, Units: 59, Good: 58 } && Bins(read).EndsWith($"{new string('8', made.Width)} Fail 0, {new string('7', made.Width)} Fail 1"), $"a new {format} map with {type} codes: ranges, a new bin, a renamed bin, another size ({Bins(read)})");
            }
        var strip = SubstrateMap.Parse(E142).To(MapFormat.G85, "Ascii");
        Check(strip is { Format: MapFormat.G85, Type: "Strip", Id: "STRIP-000001" } && Cells(strip) == "1 1 1 1/1 2 2 1/. 2 1 ." && Bins(strip) == "1 Pass 7, 2 Fail 3" && strip.Problems().Count == 0
              && strip.To(MapFormat.E142, "Integer2") is var back && Cells(back) == "0001 0001 0001 0001/0001 0002 0002 0001/FFFF 0002 0001 FFFF" && back.Problems().Count == 0, $"the same map in the other format gets codes of the new kind ({Cells(strip)})");
        Check(SubstrateMap.Parse(G85).To(MapFormat.E142, "ascii") is var kept && Cells(kept) == ". 1 1 1 ./1 X 1 1 1/. 1 1 X ." && Bins(kept) == "1 Pass 9, X Fail 2" && kept.Problems().Count == 0, "and keeps them when the kind stays");
        var changed = SubstrateMap.Parse(E142);
        changed.Fill(0, 0, 0, 1, "000a");
        Check(string.Join(" | ", changed.Differences(SubstrateMap.Parse(E142)).Select(d => $"{d.Name}: {d.Before} -> {d.After}")) == "Good: 7 -> 5 | Bin(0001): 7 -> 5 | Bin(000A): 3 -> 5 | 칸: 1행 1열 0001, 1행 2열 0001 -> 1행 1열 000a, 1행 2열 000a"
              && !SubstrateMap.Parse(E142.Replace("000A", "000a")).Differences(SubstrateMap.Parse(E142)).Any(), "what differs between two maps: values and cells, not the case of a hex code");
        Check(new[] { "Ascii", "HexaDecimal", "Decimal", "Integer2" }.Select(type => SubstrateMap.Create(MapFormat.E142, type, "Strip", "S", 1, 1).NextCode()).SequenceEqual(new[] { "2", "03", "003", "0003" }), "the next free code of every kind");
        foreach (var (code, why) in new[] { ("12", "another length"), ("FFFF", "the empty place"), ("0001", "a code that exists") }) Throws<FormatException>(() => SubstrateMap.Parse(E142).SetBin(null, code, "Fail", ""), $"a bin with {why} is refused");
        foreach (var (xml, why) in new[]
        {
            ("<MapData><Layouts/></MapData>", "no map"), ("<MapData", "broken XML"), ("", "nothing"), ("OK", "not XML"), (Rows("ASCII", ".", ""), "no rows"), (Rows("ASCII", ".", "", ""), "an empty row"),
            ("""<SubstrateMap><Overlay><BinCodeMap BinType="Ascii" NullBin="."><BinCode X="0" Y="0">1</BinCode><BinCode X="1" Y="0">1</BinCode></BinCodeMap></Overlay></SubstrateMap>""", "a device per element"),
        })
        {
            Throws<FormatException>(() => SubstrateMap.Parse(xml), $"not a map: {why}");
            Check(SubstrateMap.Find(xml) == null, $"not found as a map: {why}");
        }
        Check(SubstrateMap.Find(Item.A("\u00EF\u00BB\u00BF" + E142)) is { RowCount: 3 } && SubstrateMap.Find(Item.A("STRIP-000001")) == null && SubstrateMap.Find(Item.U4(1)) == null && SubstrateMap.Find((Item?)null) == null, "a map in an item, also behind a byte order mark");

        // 호스트의 보관함: 올린 맵을 그대로 돌려준다
        var store = new ObjectStore();
        Item Ask(string sml) => store.Answer(SecsMessage.Parse(sml))!.Item!;
        const string Request = """S14F1 W <L <A ""> <A "StripMap"> <L <A "STRIP-000001">> <L <L <A "SubstrateType"> <A "Strip"> <U1 0>>> <L <A "MapData">>>""";
        Check(Ask(Request).ToString() == Item.Parse("""<L <L> <L <U1 1> <L <L <U4 3> <A "Unknown StripMap STRIP-000001">>>>>""").ToString(), "S14F1 for a map the host does not have -> OBJACK 1, ERRCODE 3");
        var upload = new SecsMessage(14, 3, true, Item.L(Item.A(""), Item.A("StripMap"), Item.L(Item.A("STRIP-000001")), Item.L(Item.L(Item.A("MapData"), Item.A(E142)), Item.L(Item.A("LotID"), Item.A("LOT-01")))));
        Check(store.Answer(upload)!.Item![1].ToString() == Item.L(Item.U1(0), Item.L()).ToString(), "S14F3 stores it -> OBJACK 0");
        var answer = Ask(Request);
        Check(answer[1][0].GetValue<byte>() == 0 && answer[0].Count == 1 && answer[0][0][0].GetString() == "STRIP-000001" && answer[0][0][1].Count == 1 && answer[0][0][1][0][1].GetString() == E142, "then S14F1 gets the same XML");
        Check(Ask("""S14F1 W <L <A ""> <A "StripMap"> <L <A "STRIP-000001">> <L> <L <A "LotID"> <A "Rows">>>""").ToString()
              == Item.Parse("""<L <L <L <A "STRIP-000001"> <L <L <A "LotID"> <A "LOT-01">>>>> <L <U1 1> <L <L <U4 4> <A "Unknown attribute Rows">>>>>""").ToString() && store.Answer(SecsMessage.Parse("S14F1 W <L>"))!.Name == "S14F0" && store.Answer(SecsMessage.Parse("S14F5 W <A \"\">")) == null,
              "an attribute it does not have -> ERRCODE 4, a wrong body -> S14F0");
        return Task.CompletedTask;
    }

    public async Task MapScenarios()
    {
        // 카탈로그의 보기로 만든 메시지 설정. 회신의 {3.1}은 물은 Strip ID다
        var presets = MessageCatalog.All.Where(spec => spec.Message.Stream == 14 && spec.IsSentBy(equipment: true)).Concat(MessageCatalog.Replies).Select(spec => MessagePreset.From(spec.Name, spec.Message)).ToDictionary(preset => preset.Name);
        MessagePreset? Find(string name) => presets.GetValueOrDefault(name);
        const string Get = "GetAttr Request, StripMap", Set = "SetAttr Request, StripMap", Map142 = "GetAttr Data, StripMap E142", Map85 = "GetAttr Data, StripMap G85", None = "GetAttr Data, 없는 맵", Stored = "SetAttr Data, StripMap";
        presets[Get].Body!.Items[2].Items[0].Value = "{STRIP}";
        Check(new[] { Get, Set, Map142, Map85, None, Stored }.All(presets.ContainsKey) && presets.Count == 6, "the catalog has the requests of the equipment and the replies of the host");
        Check(MessageCatalog.Sample(14, 2, fromEquipment: false) is { Item: { } reply } && ScenarioText.Summary(new SecsMessage(14, 2, false, reply)) == "STRIP-000001, MapData, E142 맵 5행 x 20열, 양품 100/100, OBJACK 0 (성공)" && SubstrateMap.Find(reply[0][0][1][0][1])!.Id == "STRIP-000001"
              && MessageCatalog.Sample(14, 1, fromEquipment: true)!.Item![1].GetString() == "StripMap" && MessageCatalog.Sample(14, 1, fromEquipment: false)!.Item![1].GetString() == "Carrier" && MessageCatalog.Sample(14, 2, fromEquipment: true) == null && MessageCatalog.Sample(6, 11, fromEquipment: false)!.Name == "S6F11",
              "samples of a message: the reply answers the standard request, S14F1 differs by who sends it");
        // 화면에 보일 만큼 줄이기: 줄이 많은 메시지, 줄이 긴 맵
        Check(ScenarioText.Shorten("S1F1 W") == "S1F1 W" && ScenarioText.Shorten(string.Join("\r\n", Enumerable.Range(1, 5000))) is var many && many.Split('\n').Length == 1001 && many.EndsWith("\r\n1000\r\n... 뒤의 4,000줄을 줄임"),
              "a message with thousands of rows is shown with its first thousand");
        string large = new SecsMessage(14, 2, false, Item.L(Item.A(SubstrateMap.Create(MapFormat.E142, "Integer2", "Strip", "STRIP-000001", 300, 300).ToString().Replace("\r\n", "\n")), Item.U1(0))).ToString();
        string cut = ScenarioText.Shorten(large, "로그 파일");
        Check(large.Length > 370_000 && cut.Length < 65_000 && cut.Split('\n').Length == large.Split('\n').Length + 1 && cut.Contains("<U1 0>") && cut.EndsWith("... 긴 줄을 줄임 (로그 파일)"),
              $"a large map is shown with every row, but only the start of it ({large.Length:N0} -> {cut.Length:N0} characters)");
        var paths = ScenarioText.WalkMaps(MessageCatalog.Sample(14, 2, false)!.Item).Select(x => x.Path).ToList();
        string Value(string path) => ScenarioText.Find(MessageCatalog.Sample(14, 2, false)!.Item, path) is { } item ? ScenarioText.ValueText(item) : "-";
        Check(paths.Contains("1.1.2.1.2.Good") && paths.All(path => Value(path) != "-") && string.Join(" ", new[] { "1.1.2.1.2.Good", "1.1.2.1.2.rows", "1.1.2.1.2.Bin(0002)", "1.1.2.1.2.Bin(0009)", "1.1.2.1.2.Size", "1.1.1.Good", "1.1.2.1.2.", "1.9.Good" }.Select(Value)) == "100 5 0 0 - - - -",
              "paths of map values: 1.1.2.1.2.Good, a bin that is not in the map is 0, no value for other names and items");

        await using var pair = new ScenarioPair(this);
        Check(await WaitUntil(() => pair.Virtual.IsCommunicating), "connected");
        Scenario Answer(string message) => new() { Name = "host", Steps = { Wait("01", "S14F1", "02", "99", Cond("{2}", CompareOp.Equal, "StripMap")).With(s => s.Timeout = 5), Send("02", message, "03", "99"), End("03", EndResult.Pass), End("99", EndResult.Fail) } };
        var ask = new Scenario
        {
            Name = "equipment", Role = ScenarioRole.Equipment, Variables = { Var("STRIP", "STRIP-000007") },
            Steps =
            {
                Send("01", Get, "02"),
                Wait("02", "S14F2", "03", "99", Cond("{2.1}", CompareOp.Equal, "0"), Cond("{1.1.1}", CompareOp.Equal, "{STRIP}"), Cond("{1.1.2.1.2.Id}", CompareOp.Equal, "{01:3.1}"), Cond("{1.1.2.1.2.Good}", CompareOp.GreaterOrEqual, "95")).With(s => s.Set = new() { Var("Columns", "{1.1.2.1.2.Columns}") }),
                End("03", EndResult.Pass), End("99", EndResult.Fail),
            },
        };
        Check(ScenarioCheck.Problems(Answer(Map142), Find).Count == 0 && ScenarioCheck.Problems(ask, Find).Count == 0, $"nothing to correct in either scenario ({string.Join(" / ", ScenarioCheck.Problems(Answer(Map142), Find).Concat(ScenarioCheck.Problems(ask, Find)))})");
        foreach (string message in new[] { Map142, Map85 })
        {
            var host = pair.RunHost(Answer(message), Find);
            var run = await pair.RunEquipment(ask, Find);
            Check((await host).Outcome == RunOutcome.Passed && run.Outcome == RunOutcome.Passed && run.Variables.Exists(v => v is { Variable: "Columns", Value: "20" }) && host.Result.Last("02")!.Message.Contains("SubstrateId=\"STRIP-000007\""),
                  $"the equipment asks with S14F1, the scenario of the host answers with the map of that strip: {message} ({run.Summary})");
        }
        presets["bad"] = presets[Map142].Clone();
        presets["bad"].Name = "bad";
        var few = SubstrateMap.Parse(presets["bad"].Body!.Items[0].Items[0].Items[1].Items[0].Items[1].Value);
        few.Fill(0, 0, 0, 7, "0002");
        presets["bad"].Body!.Items[0].Items[0].Items[1].Items[0].Items[1].Value = few.ToString();
        var answered = pair.RunHost(Answer("bad"), Find);
        var failed = await pair.RunEquipment(ask, Find);
        Check((await answered).Outcome == RunOutcome.Passed && failed.Outcome == RunOutcome.Failed && failed.Summary.Contains("{1.1.2.1.2.Good} 92 >= 95"), $"a map with too few good units fails the condition ({failed.Summary})");
        answered = pair.RunHost(Answer(None), Find);
        failed = await pair.RunEquipment(ask, Find);
        Check((await answered).Outcome == RunOutcome.Passed && failed.Summary.Contains("OBJACK 1 (오류)") && answered.Result.Last("02")!.Message.Contains("Unknown StripMap STRIP-000007"), $"no map for the strip: OBJACK 1 with the ID in the text ({failed.Summary})");
        failed = await pair.RunHost(new Scenario { Steps = { Send("01", Map142, null) } }, Find);
        Check(failed.Outcome == RunOutcome.Failed && failed.Summary.Contains("S14F1 W 메시지를 아직 받지 않았습니다"), $"a reply without its request says so ({failed.Summary})");

        // 장비가 맵을 올린다. 시나리오 없이 도는 가상 호스트는 받은 맵을 돌려준다
        var upload = new Scenario { Role = ScenarioRole.Equipment, Steps = { Send("01", Set, "02"), Wait("02", "S14F4", "03", null, Cond("{2.1}", CompareOp.Equal, "0")), End("03", EndResult.Pass) } };
        var take = new Scenario { Steps = { Wait("01", "S14F3", "02", "99", Cond("{4.1.2.Rows}", CompareOp.Equal, "5"), Cond("{4.1.2.Id}", CompareOp.Equal, "{3.1}")).With(s => s.Timeout = 5), Send("02", Stored, "03"), End("03", EndResult.Pass), End("99", EndResult.Fail) } };
        var taking = pair.RunHost(take, Find);
        var sent = await pair.RunEquipment(upload, Find);
        Check((await taking).Outcome == RunOutcome.Passed && sent.Outcome == RunOutcome.Passed, $"the equipment uploads a map with S14F3, the scenario of the host checks it and answers S14F4 ({taking.Result.Summary} / {sent.Summary})");
        sent = await pair.RunEquipment(upload, Find);
        var back = await pair.RunEquipment(ask, Find, new[] { Var("STRIP", "STRIP-000001") });
        failed = await pair.RunEquipment(ask, Find);
        Check(sent.Outcome == RunOutcome.Passed && back.Outcome == RunOutcome.Passed && failed.Outcome == RunOutcome.Failed, $"without a host scenario the virtual host keeps the uploaded map and gives it back ({back.Summary} / {failed.Summary})");

        // 장비 드라이버의 로그로 만든 시나리오: Strip ID는 변수가 되고, 회신과 맵 XML도 그 변수를 쓴다
        string Text(SecsMessage message) => message.ToString();
        var request = MessageCatalog.Sample(14, 1, true)!;
        var log = CommLog.Read(new[] { $"10:00:00.000 [0] {Text(request).Replace(" W", "W Primary outgoing len=90 tkx=256")}\n10:00:00.080 [0] {Text(MessageCatalog.Sample(14, 2, false)!).Replace("S14F2", "S14F2 Secondary incoming len=2534 tkx=256")}\n" });
        var writer = CommLog.GuessWriter(log.Primaries.ToList());
        var made = Enum.GetValues<ScenarioRole>().Select(role => new LogScenario($"{role}", role, writer ?? ScenarioRole.Host, log.Primaries, DefaultAnswer, log.EventNames, default)).ToList();
        string Steps(Scenario scenario) => string.Join(" | ", scenario.Steps.Select(s => $"{s.Kind} {s.Message}{s.Expect} {string.Join(", ", s.Conditions)} {string.Join(", ", s.Set)}".Trim()));
        Check(writer == ScenarioRole.Equipment && Steps(made[0].Scenario) == "Wait S14F1 {2} == StripMap OBJID = {3.1} | Send S14F2 OBJACK 0 | End" && Steps(made[1].Scenario) == "Send S14F1 StripMap | Wait S14F2 {2.1} == 0 | End",
              $"the log of an equipment driver becomes a scenario for either side ({writer}: {string.Join(" / ", made.Select(m => Steps(m.Scenario)))})");
        var ours = made[0].Messages[0].Body!;
        Check(made.TrueForAll(m => ScenarioCheck.Problems(m.Scenario, m.Find).Count == 0) && ours.Items[0].Items[0].Items[0].Value == "{OBJID}" && ours.Items[0].Items[0].Items[1].Items[0].Items[1].Value is var xml && xml.Contains("SubstrateId=\"{OBJID}\"") && !xml.Contains("STRIP-000001"),
              "the strip ID is a variable, also inside the XML");
        var logged = pair.RunHost(made[0].Scenario, made[0].Find);
        back = await pair.RunEquipment(ask, Find, new[] { Var("STRIP", "STRIP-000033") });
        Check((await logged).Outcome == RunOutcome.Passed && back.Outcome == RunOutcome.Passed, $"it answers another strip with the map from the log ({logged.Result.Summary} / {back.Summary})");
    }
}

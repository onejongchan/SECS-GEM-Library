// SecsGem 셀프 테스트 (회귀 테스트). 콘솔(SecsGem.SelfTest)과 시뮬레이터의 회귀 테스트 탭이 같은 검사를 돌린다.
// HSMS 바이트 검사는 라이브러리 인코더를 쓰지 않고 SEMI E37 그대로 손으로 만든 프레임과 비교한다 —
// 같은 코드끼리만 통신시키면 양쪽이 똑같이 틀려도 통과하기 때문.
// 카탈로그·GEM 섹션은 SecsGem.Simulation의 가상 장비·호스트가 표준대로 회신하는지 메시지로 확인한다.
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using SecsGem.Simulation;
using SecsGem.Simulation.Scenarios;

namespace SecsGem.Tests;

/// <summary>셀프 테스트 섹션 하나. 섹션끼리는 독립이라 하나만 돌려도 된다.</summary>
public sealed class SelfTest
{
    /// <summary>모든 섹션. 새 검사는 아래 Checks에 메서드를 만들고 여기에 한 줄 추가하면 콘솔과 시뮬레이터 양쪽에 나온다.</summary>
    public static IReadOnlyList<SelfTest> All { get; } = new SelfTest[]
    {
        new("SECS-II format bytes", c => c.FormatBytes()),
        new("SECS-II decode", c => c.Decode()),
        new("SML parser", c => c.SmlParser()),
        new("HSMS: host <-> equipment, raw frames", c => c.Loopback()),
        new("HSMS: active side -> hand-written equipment", c => c.ActiveSide()),
        new("SxFy catalog: every message gets its reply", c => c.Catalog()),
        new("GEM: virtual equipment behavior", c => c.GemBehavior()),
        new("Equipment: tables, checks and import", c => c.EquipmentModels()),
        new("Equipment: control states, commands with steps, changes while it runs", c => c.EquipmentRuns()),
        new("Lists: SVs, DVs, ECs, events and alarms against a reference", c => c.IdLists()),
        new("Scenarios: flowchart runner, host and equipment", c => c.Scenarios()),
        new("Scenarios: editing the flowchart", c => c.ScenarioEditing()),
        new("Scenarios: several in a row, and the basic GEM check", c => c.Suites()),
        new("Logs: messages of this and other tools", c => c.CommLogs()),
        new("Scenarios: made from a communication log", c => c.LogScenarios()),
        new("Projects: a folder per customer, and scenarios from another one", c => c.Projects()),
        new("Maps: E142 and G85 in S14F1 to S14F4", c => c.Maps()),
        new("Maps: scenarios that ask for, send and check them", c => c.MapScenarios()),
        new("Lots: strip map messages (S12)", c => c.StripMaps()),
        new("Lots: equipment, reports and steps as settings", c => c.LineSetups()),
        new("Lots: SAW and VISION, registration to Lot End", c => c.OneLot()),
        new("Lots: overlapping lots of one job", c => c.OverlappingLots()),
        new("Lots: other equipment and other flows", c => c.OtherLines()),
        new("Lots: finding what went wrong", c => c.LotProblems()),
        new("Lots: VIDs and events read from the equipment", c => c.NameLists()),
    };

    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1); // 회귀로 멈춘 섹션이 있어도 다음 섹션은 돈다

    private readonly Func<Checks, Task> _run;

    private SelfTest(string name, Func<Checks, Task> run)
    {
        Name = name;
        _run = run;
    }

    public string Name { get; }

    /// <summary>검사마다 report(통과 여부, 검사 이름)를 부른다. 예상 못 한 예외와 시간 초과도 실패 하나로 보고한다.</summary>
    public async Task RunAsync(Action<bool, string> report)
    {
        try { await _run(new Checks(report)).WaitAsync(Timeout).ConfigureAwait(false); }
        catch (Exception ex) { report(false, $"stopped by {ex.GetType().Name}: {ex.Message}"); }
    }
}

internal sealed partial class Checks
{
    // 모든 포맷이 들어간 아이템 (빈 값, 경곗값, 중첩 포함)
    private static readonly Item AllFormats = Item.L(
        Item.L(), Item.A("Hello"), Item.A(""), Item.J("x"), Item.B(0, 255), Item.Boolean(true, false),
        Item.I1(-128, 127), Item.I2(short.MinValue), Item.I4(int.MinValue, 0), Item.I8(long.MaxValue),
        Item.U1(), Item.U2(ushort.MaxValue), Item.U4(uint.MaxValue), Item.U8(ulong.MaxValue),
        Item.F4(1.5f, -0.25f), Item.F8(Math.PI), Item.L(Item.L(Item.U4(7))), Item.J("ｱｲｳ abc"), Item.C2("한글 ABC"));

    private readonly Action<bool, string> _report;

    public Checks(Action<bool, string> report) => _report = report;

    private void Check(bool ok, string name) => _report(ok, name);

    private Exception? Throws<T>(Action action, string name) where T : Exception
    {
        try { action(); Check(false, $"{name} (no exception)"); return null; }
        catch (Exception ex) { Check(ex is T, $"{name} ({ex.GetType().Name})"); return ex; }
    }

    // 처리기(async void)에서 난 예외가 프로세스를 죽이지 않고 실패 하나로 보이게
    private void OnPrimary(HsmsConnection connection, Func<PrimaryMessageEventArgs, Task> handle) =>
        connection.PrimaryMessageReceived += async (_, e) =>
        {
            try { await handle(e); }
            catch (Exception ex) { Check(false, $"{e.Message.Name} handler threw {ex.GetType().Name}: {ex.Message}"); }
        };

    // SEMI E5: 포맷 바이트 = 8진 포맷 코드 << 2 | 길이 바이트 수
    public Task FormatBytes()
    {
        foreach (var (item, hex) in new (Item, string)[]
        {
            (Item.L(), "0100"),
            (Item.L(Item.U1(1)), "0101A50101"),
            (Item.B(1), "210101"),
            (Item.Boolean(true), "250101"),
            (Item.A("AB"), "41024142"),
            (Item.J("A"), "450141"),
            (Item.J("ｱ"), "4501B1"),
            (Item.C2("A"), "490400010041"),
            (Item.I8(-1), "6108FFFFFFFFFFFFFFFF"),
            (Item.I1(-1), "6501FF"),
            (Item.I2(-2), "6902FFFE"),
            (Item.I4(-1), "7104FFFFFFFF"),
            (Item.F8(1), "81083FF0000000000000"),
            (Item.F4(1), "91043F800000"),
            (Item.U8(1), "A1080000000000000001"),
            (Item.U1(255), "A501FF"),
            (Item.U2(0x1234), "A9021234"),
            (Item.U4(1), "B10400000001"),
        })
            Check(Hex(Enc(item)) == hex, $"{item.Format,-7} -> {hex}");
        Check(Hex(Enc(Item.B(new byte[255])))[..4] == "21FF", "255 bytes -> 1 length byte");
        Check(Hex(Enc(Item.B(new byte[256])))[..6] == "220100", "256 bytes -> 2 length bytes");
        Check(Hex(Enc(Item.B(new byte[65536])))[..8] == "23010000", "65536 bytes -> 3 length bytes");
        Throws<SecsException>(() => Enc(Item.B(new byte[0x1000000])), "16 MB item is refused on encode");
        return Task.CompletedTask;
    }

    public Task Decode()
    {
        var decoded = Item.Decode(Enc(AllFormats));
        Check(Hex(Enc(decoded)) == Hex(Enc(AllFormats)) && decoded.ToString() == AllFormats.ToString(), "every format survives encode -> decode");
        Check(decoded[1].GetString() == "Hello" && decoded[13].GetValue<ulong>() == ulong.MaxValue
              && decoded[15].GetValue<double>() == Math.PI && decoded[16][0][0].GetValue<uint>() == 7, "decoded values");
        Check(Hex(Enc(Item.Decode(Convert.FromHexString("4102B0A1")))) == "4102B0A1", "non-ASCII bytes in <A> survive a round trip");
        Check(Item.Decode(Convert.FromHexString("4502B141")).GetString() == "ｱA" && Item.Decode(Convert.FromHexString("49050002ED959C")).GetString() == "한",
              "decoded text: J half-width katakana, C2 in UTF-8");
        var euc = Item.Decode(Convert.FromHexString("4904000AB0A1")); // 읽지 못하는 문자 집합 10
        Check(euc.ToString() == "<C2 0x00 0x0A 0xB0 0xA1>" && Hex(Enc(Item.Parse(euc.ToString()))) == "4904000AB0A1",
              "C2 in a character set it cannot read stays as bytes through ToString -> Parse");
        Throws<InvalidOperationException>(() => euc.GetString(), "C2 in an unknown character set has no text");
        Check(Item.U2(7).GetValue<uint>() == 7 && Item.U1(1, 2).GetValues<long>().SequenceEqual(new long[] { 1, 2 }), "numbers convert across formats (U2 -> uint)");
        Throws<OverflowException>(() => Item.U4(uint.MaxValue).GetValue<int>(), "U4 -> int out of range throws");
        Throws<OverflowException>(() => Item.I1(-1).GetValue<byte>(), "I1 -> byte negative throws");
        Throws<InvalidOperationException>(() => Item.A("x").GetValue<int>(), "<A> has no numbers");
        Throws<InvalidOperationException>(() => _ = Item.U4(1).Items, "<U4> has no children");
        foreach (var (hex, name) in new[]
        {
            ("410541", "truncated data"),
            ("03FFFFFF", "list count larger than the message"),
            ("40", "missing length bytes"),
            ("B103000001", "U4 data not a multiple of 4"),
            ("4D0100", "unknown format code"), // 8진 23: E5에 없는 코드 (22는 C2)
            ("01000100", "extra bytes after the item"),
        })
            Throws<SecsException>(() => Item.Decode(Convert.FromHexString(hex)), $"rejects {name}");
        Throws<SecsException>(() => Item.Decode(Enumerable.Repeat((byte)0x01, 200_000).ToArray()), "rejects 100k-deep nesting (no stack overflow)");
        var sml = new SecsMessage(1, 3, true, Item.L(Item.U4(1001), Item.A("ID"))).ToString().ReplaceLineEndings("\n");
        Check(sml == "S1F3 W\n<L [2]\n  <U4 1001>\n  <A \"ID\">\n>." && new SecsMessage(1, 1, true).ToString() == "S1F1 W.", "SML text");
        return Task.CompletedTask;
    }

    // 장비 드라이버가 로그에 쓰는 모양: 목록을 개수 뒤에서 바로 닫고, 자식은 그 뒤에 온다
    private const string ClosedLists = """
        S14F1W
                      _
                      <L  [5]>
                          <A  [0] "">
                          <A  [8] "StripMap">
                          <L  [1]>
                              <A  [12] "STRIP-000001">
                          <L  [1]>
                              <L  [3]>
                                  <A  [13] "SubstrateType">
                                  <A  [5] "Strip">
                                  <U1 [1] 0>
                          <L  [1]>
                              <A  [7] "MapData">
        """;

    private const string Xml = "<?xml version=\"1.0\" ?> <MapData xmlns=\"urn:semi-org:xsd.E142-1.V1005.SubstrateMap\"> <Layouts>\n  <Layout LayoutId=\"StripLayout\" DefaultUnits=\"mm\"/></Layouts>\n</MapData>";

    public Task SmlParser()
    {
        Check(Hex(Enc(Item.Parse(AllFormats.ToString()))) == Hex(Enc(AllFormats)), "every format survives ToString -> Parse");
        var tricky = Item.A("say \"hi\"\r\n\0é");
        Check(tricky.ToString() == "<A \"say \" 0x22 \"hi\" 0x22 0x0D 0x0A 0x00 \"é\">" && Item.Parse(tricky.ToString()).GetString() == tricky.GetString(),
              "quotes and control characters are written as 0x.. codes and read back");
        foreach (var message in new[] { new SecsMessage(1, 3, true, AllFormats), new SecsMessage(1, 1, true), new SecsMessage(127, 254, false) })
            Check(SecsMessage.Parse(message.ToString()).ToString() == message.ToString(), $"{message.Name} survives ToString -> Parse");
        Check(Item.Parse("<l <u2 0x10 7> <Boolean TRUE f 0> <A \"a\" 0x0D \"b\"> <B> <F4 -1.5e2> <I1 0xFF>>").ToString()
              == Item.L(Item.U2(16, 7), Item.Boolean(true, false, false), Item.A("a\rb"), Item.B(), Item.F4(-150), Item.I1(-1)).ToString(),
              "lenient item: any case, no [n], 0x hex, TRUE/f/0, character codes");
        Check(SecsMessage.Parse("s6f11 w <L>").ToString() == new SecsMessage(6, 11, true, Item.L()).ToString(), "lenient message: lower case, no '.'");
        Check(Item.Parse("<BL T><".TrimEnd('<')).ToString() == "<BOOLEAN T>" && Item.Parse("<LIST <bl [2] 1 0> <BOOL F> <UINT4 7> <FLOAT8 1.5> <ASCII \"x\"> <BINARY 1> <INT2 -1>>").ToString()
              == Item.L(Item.Boolean(true, false), Item.Boolean(false), Item.U4(7), Item.F8(1.5), Item.A("x"), Item.B(1), Item.I2(-1)).ToString(), "names of other tools: BL and BOOL for BOOLEAN, LIST, UINT4, FLOAT8, ASCII, BINARY, INT2");
        var closed = SecsMessage.Parse(ClosedLists);
        Check(closed.ToString() == SecsMessage.Parse("""S14F1 W <L <A ""> <A "StripMap"> <L <A "STRIP-000001">> <L <L <A "SubstrateType"> <A "Strip"> <U1 0>>> <L <A "MapData">>>""").ToString(),
              $"lists closed right after their count, W joined to the name, a line with only '_' ({closed.Name}, {closed.ReplyExpected}, {closed.Item!.Count})");
        Check(Throws<FormatException>(() => Item.Parse("<L [3]>\n  <U1 [1] 0>\n  <L [0]>"), "a closed list with fewer items than its count")?.Message == "SML line 1, column 4: [3] but 2 found"
              && Item.Parse("<L [2]> <L [1] <U1 1>> <L [1]> <U1 2>").ToString() == Item.L(Item.L(Item.U1(1)), Item.L(Item.U1(2))).ToString(), "the error names the count, and both ways of writing a list mix");

        // XML은 따옴표와 줄바꿈까지 그대로 쓰고, 그대로 읽는다
        foreach (var (xml, name) in new[]
        {
            (Xml, "an E142 map with a declaration and line breaks"),
            ("<Map Rows=\"4\" Columns=\"5\" Name=\"\"><Row>1</Row></Map>", "numbers right after a quote"),
            ("<a b=\"> 5 um\"><a/><a c=\"x\">\n</a></a> \n", "'>' in the first value, the same name inside, white space at the end"),
            ("<a b=\"1\"/>", "a root without content"),
        })
        {
            var item = Item.L(Item.A(xml), Item.A("next"));
            Check(item.ToString().Contains($"<A [{xml.Length}] \"{xml}\">") && Item.Parse(item.ToString())[0].GetString() == xml && Hex(Enc(Item.Parse(item.ToString()))) == Hex(Enc(item)), $"XML is written as it is and read back: {name}");
        }
        Check(Item.Parse($"<A \"{Xml}\">").GetString() == Xml && Item.Parse($"<L <A [5] \"{Xml.Replace("\n", "\r\n")}\"> <U1 1>>") is { Count: 2 } wrongCount && wrongCount[0].GetString() == Xml.Replace("\n", "\r\n"),
              "XML without a count or with a wrong one ends where its root element ends");
        Check(Item.Parse("<A \"" + Xml.Replace("\"", "\" 0x22 \"").Replace("\n", "\" 0x0A \"") + "\">").GetString() == Xml, "XML with its quotes written as codes, as before");
        Check(Item.Parse("<A [13] \"say \"hi\" > ok\">").GetString() == "say \"hi\" > ok" && Item.Parse("<L <A [32] \"SHORT\"> <A [2] \"longer\">>").ToString() == Item.L(Item.A("SHORT"), Item.A("longer")).ToString(),
              "a count finds the end of a text with quotes, and an old count left in an edited text does no harm");
        Check(Throws<FormatException>(() => Item.Parse("<L\n  <X 1>>"), "rejects unknown format <X>")?.Message.StartsWith("SML line 2, column 4:") == true,
              "error names line and column");
        foreach (var (text, name) in new[]
        {
            ("<U1 256>", "U1 out of range"),
            ("<U4 1.5>", "fraction in U4"),
            ("<L [2] <U1 1>>", "[2] with one child"),
            ("<U4 [2] 1>", "[2] with one value"),
            ("<L [1]> <U1 1> <U1 2>", "an item after a closed list"),
            ("<A \"a\" b \"c\">", "a word between two strings"),
            ("<A [2147483647] \"a\" b>", "a huge count"),
            ("<L <A \"x\">", "missing '>'"),
            ("<A \"x>", "unclosed string"),
            ("<A \"한\">", "character wider than one byte"),
            ("<J \"한\">", "J character that is not JIS-8"),
            ("<U1 1> <U1 2>", "two items"),
            (string.Concat(Enumerable.Repeat("<L ", 100_000)), "100k-deep nesting (no stack overflow)"),
        })
            Throws<FormatException>(() => Item.Parse(text), $"rejects {name}");
        foreach (var text in new[] { "S1X3", "S128F1", "S1F256", "S1F3 W W", "<U1 1>" })
            Throws<FormatException>(() => SecsMessage.Parse(text), $"rejects message '{text}'");
        return Task.CompletedTask;
    }

    // 라이브러리끼리 통신시킨 뒤, 같은 설비에 손으로 만든 프레임을 보낸다
    public async Task Loopback()
    {
        int port = FreePort();
        await using var equipment = new HsmsConnection(new HsmsOptions
        {
            Mode = HsmsMode.Passive, IpAddress = "127.0.0.1", Port = port, DeviceId = 1, IsEquipment = true,
            T3 = TimeSpan.FromSeconds(1), T7 = TimeSpan.FromMilliseconds(500), T8 = TimeSpan.FromMilliseconds(500),
        });
        OnPrimary(equipment, async e =>
        {
            if (e.Message.Name == "S1F1") await e.ReplyAsync(new SecsMessage(1, 2, false, Item.L(Item.A("MDLN"), Item.A("1.0"))));
            else if (e.Message.Name != "S1F3") await equipment.SendAsync(new SecsMessage(9, 5, false, Item.B(e.Header))); // S1F3은 일부러 무응답
        });
        var hostInbox = new ConcurrentQueue<SecsMessage>();
        var hostStates = new ConcurrentQueue<HsmsState>();
        await using var host = new HsmsConnection(new HsmsOptions
        {
            Mode = HsmsMode.Active, IpAddress = "127.0.0.1", Port = port, DeviceId = 1, T3 = TimeSpan.FromSeconds(1),
            T5 = TimeSpan.FromMilliseconds(200), T6 = TimeSpan.FromMilliseconds(500), LinktestInterval = TimeSpan.FromMilliseconds(200),
        });
        host.StateChanged += (_, state) => hostStates.Enqueue(state);
        OnPrimary(host, async e =>
        {
            hostInbox.Enqueue(e.Message);
            if (e.Message.Name == "S6F11") await e.ReplyAsync(new SecsMessage(6, 12, false, Item.B(0))); // S5F1은 일부러 무응답
        });

        equipment.Start();
        host.Start();
        Check(await WaitUntil(() => host.State == HsmsState.Selected && equipment.State == HsmsState.Selected), "both sides reach Selected");
        var s1f2 = await host.SendAsync(new SecsMessage(1, 1, true));
        Check(s1f2?.Name == "S1F2" && s1f2.Item![0].GetString() == "MDLN", "host S1F1 W -> equipment S1F2");
        var s6f12 = await equipment.SendAsync(new SecsMessage(6, 11, true, Item.L(Item.U4(1), Item.U4(100), Item.L())));
        Check(s6f12?.Item?.GetValue<byte>() == 0, "equipment S6F11 W -> host S6F12");
        var watch = Stopwatch.StartNew();
        Check(await TimesOut(host.SendAsync(new SecsMessage(1, 3, true, Item.L()))) && watch.ElapsedMilliseconds >= 900, "no reply -> TimeoutException after T3");
        Check(await TimesOut(equipment.SendAsync(new SecsMessage(5, 1, true, Item.L(Item.B(0x80), Item.U4(1), Item.A("ALARM"))))), "equipment T3 timeout");
        Check(await WaitUntil(() => hostInbox.Any(m => m.Name == "S9F9" && Hex(m.Item!.GetValues<byte>().AsSpan(2, 2)) == "8501")), "equipment reports its T3 timeout as S9F9 <SHEAD of S5F1 W>");
        watch.Restart();
        var unknown = host.SendAsync(new SecsMessage(7, 99, true));
        Check(await WaitUntil(() => hostInbox.Any(m => m.Name == "S9F5" && m.Item!.GetValues<byte>()[3] == 99)), "handler answers unknown S7F99 with S9F5 <MHEAD>");
        SecsException? refused = null;
        try { await unknown; }
        catch (SecsException ex) { refused = ex; }
        Check(refused?.ErrorReport?.Name == "S9F5" && watch.ElapsedMilliseconds < 900, "S9F5 ends the S7F99 transaction at once, no T3 wait");
        using (var extra = await Connect(port))
            Check(await IsClosed(extra), "a second connection is dropped (HSMS-SS: one at a time)");
        Check(host.State == HsmsState.Selected, "linktest every 200 ms kept the link");
        await host.StopAsync();
        Check(await WaitUntil(() => equipment.State == HsmsState.NotConnected), "host Stop -> equipment NotConnected");
        Check(hostStates.SequenceEqual(new[] { HsmsState.Connected, HsmsState.Selected, HsmsState.NotConnected }), "StateChanged: Connected, Selected, NotConnected");

        using (var raw = await Connect(port))
        {
            await raw.SendAsync(Frame(0xFFFF, 0, 0, 1, 11));
            Check(Hex(await ReadFrame(raw)) == "0000000AFFFF000000020000000B", "Select.req -> Select.rsp(0)");
            await raw.SendAsync(Frame(0xFFFF, 0, 0, 5, 12));
            Check(Hex(await ReadFrame(raw)) == "0000000AFFFF000000060000000C", "Linktest.req -> Linktest.rsp");
            await raw.SendAsync(Frame(0xFFFF, 0, 0, 3, 13));
            Check(Hex(await ReadFrame(raw)) == "0000000AFFFF030100070000000D", "Deselect.req (not in HSMS-SS) -> Reject.req(1)");
            await raw.SendAsync(Frame(1, 0x81, 1, 0, 14));
            Check(Hex((await ReadFrame(raw)).AsSpan(4, 10)) == "0001010200000000000E", "S1F1 W -> S1F2 echoes session ID and system bytes");
            await raw.SendAsync(Frame(2, 0x81, 1, 0, 15));
            var s9f1 = await ReadFrame(raw);
            Check(Hex(s9f1.AsSpan(4, 4)) == "00010901" && Hex(s9f1.AsSpan(14)) == "210A0002810100000000000F", "wrong device ID -> S9F1 <MHEAD>");
            await raw.SendAsync(Frame(1, 0x81, 1, 0, 16, 0x41, 0x05, 0x41));
            var s9f7 = await ReadFrame(raw);
            Check(Hex(s9f7.AsSpan(4, 4)) == "00010907" && Hex(s9f7.AsSpan(14)) == "210A00018101000000000010", "broken body -> S9F7 <MHEAD>");
            await raw.SendAsync(Frame(0xFFFF, 0, 0, 9, 17));
            Check(await IsClosed(raw), "Separate.req -> connection closed");
        }
        await WaitUntil(() => equipment.State == HsmsState.NotConnected);
        using (var raw = await Connect(port))
        {
            await raw.SendAsync(Frame(1, 0x81, 1, 0, 21));
            Check(Hex(await ReadFrame(raw)) == "0000000A00010004000700000015", "data before Select -> Reject.req(4)");
            await raw.SendAsync(Frame(0xFFFF, 0, 0, 1, 22));
            await ReadFrame(raw);
            await raw.SendAsync(Frame(1, 0x81, 1, 0, 23).AsMemory(0, 9)); // 메시지 절반만 보내고 멈춘다
            watch.Restart();
            Check(await IsClosed(raw) && watch.ElapsedMilliseconds >= 400, "stalled message -> closed after T8");
        }
        await WaitUntil(() => equipment.State == HsmsState.NotConnected);
        using (var idle = await Connect(port))
        {
            watch.Restart();
            Check(await IsClosed(idle) && watch.ElapsedMilliseconds >= 400, "no Select.req -> closed after T7");
        }
        await WaitUntil(() => equipment.State == HsmsState.NotConnected);
        host.Start();
        Check(await WaitUntil(() => host.State == HsmsState.Selected && equipment.State == HsmsState.Selected), "host restarts and selects again");
        Check((await host.SendAsync(new SecsMessage(1, 1, true)))?.Name == "S1F2", "messages flow after reconnect");
        await host.StopAsync();
    }

    // Active 쪽 바이트를 손으로 만든 설비로 확인한다
    public async Task ActiveSide()
    {
        var fake = new TcpListener(IPAddress.Loopback, 0);
        fake.Start();
        try
        {
            await using var host = new HsmsConnection(new HsmsOptions
            {
                Mode = HsmsMode.Active, IpAddress = "127.0.0.1", Port = ((IPEndPoint)fake.LocalEndpoint).Port, DeviceId = 1,
                T5 = TimeSpan.FromMilliseconds(200), T6 = TimeSpan.FromMilliseconds(500), LinktestInterval = TimeSpan.FromMilliseconds(200),
            });
            host.Start();
            var watch = new Stopwatch();
            using (var eq = await Accept(fake))
            {
                var select = await ReadFrame(eq);
                Check(Hex(select) == "0000000AFFFF00000001" + Hex(select.AsSpan(10)), "Select.req: length 10, session 0xFFFF, SType 1");
                await eq.SendAsync(Response(select, 2));
                Check(await WaitUntil(() => host.State == HsmsState.Selected), "Select.rsp(0) -> Selected");
                var linktest = await ReadFrame(eq);
                Check(linktest[9] == 5, "Linktest.req every LinktestInterval");
                await eq.SendAsync(Response(linktest, 6));
                Check((await ReadFrame(eq))[9] == 5, "Linktest.rsp accepted -> next Linktest.req");
                watch.Restart();
                Check(await IsClosed(eq) && watch.ElapsedMilliseconds >= 400, "no Linktest.rsp -> disconnect after T6");
            }
            using (var eq = await Accept(fake))
            {
                Check(true, "reconnects after T5");
                await eq.SendAsync(Response(await ReadFrame(eq), 2));
                await WaitUntil(() => host.State == HsmsState.Selected);
                var asking = host.SendAsync(new SecsMessage(1, 1, true));
                byte[] asked;
                do asked = await ReadFrame(eq); while (asked[9] == 5);
                uint systemBytes = BinaryPrimitives.ReadUInt32BigEndian(asked.AsSpan(10));
                byte[] Report(byte stream, byte function) => Enc(Item.B(Frame(1, stream, function, 0, systemBytes)[4..]));
                await eq.SendAsync(Frame(1, 9, 9, 0, 901, Report(0x85, 1))); // 설비가 보낸 S5F1 W의 T3 초과
                await eq.SendAsync(Frame(1, 9, 7, 0, 902, Report(6, 12)));   // 호스트의 회신 S6F12가 잘못됨
                await eq.SendAsync(Frame(1, 1, 2, 0, systemBytes));
                Check((await asking)?.Name == "S1F2", "S9F9, and S9F7 about a reply, do not end a host transaction with the same system bytes");
                var stopping = host.StopAsync();
                byte[] frame;
                do frame = await ReadFrame(eq); while (frame[9] == 5); // 진행 중이던 Linktest.req는 건너뛴다
                Check(frame[9] == 9, "Stop sends Separate.req");
                await stopping;
            }
        }
        finally
        {
            fake.Stop();
        }
    }

    // 카탈로그의 모든 메시지를 보내는 쪽에서 보내고 표준 회신 SxF(y+1)이 오는지 본다
    public async Task Catalog()
    {
        await using var gem = new Gem(this);
        Check(await WaitUntil(() => gem.Virtual.IsCommunicating), "equipment establishes communication by itself (S1F13 -> S1F14)");
        var codes = new List<string>();
        foreach (var spec in MessageCatalog.All)
            foreach (bool fromEquipment in new[] { false, true }.Where(spec.IsSentBy))
            {
                var reply = await (fromEquipment ? gem.Equipment : gem.Host).SendAsync(spec.Message);
                Check(reply != null && reply.Stream == spec.Message.Stream && reply.Function == spec.Message.Function + 1,
                      $"{(fromEquipment ? "E->H" : "H->E")} {spec.Id,-9} -> {reply?.Name ?? "no reply"}");
                if (reply != null && ReplyCode.Of(reply.Stream, reply.Function) != null) codes.Add(ReplyCode.Describe(reply));
            }
        Check(codes.Count > 20 && codes.All(code => code.Length > 0), $"the acknowledge codes in those replies are read with their meaning ({codes.Count} replies)");
    }

    // 가상 장비의 GEM 동작을 호스트가 보낸 메시지와 받은 보고로 확인한다
    public async Task GemBehavior()
    {
        await using var gem = new Gem(this);
        var inbox = gem.Inbox;
        async Task<Item> Ask(string sml) => (await gem.Host.SendAsync(SecsMessage.Parse(sml)))?.Item ?? Item.L();
        async Task<int> Ack(string sml) => await Ask(sml) is { Format: SecsFormat.B, Count: 1 } ack ? ack.GetValue<byte>() : -1;
        async Task<int> Command(string command, string parameters = "") =>
            await Ask($"""S2F41 W <L <A "{command}"> <L {parameters}>>""") is { Count: 2 } reply ? reply[0].GetValue<byte>() : -1;
        bool IsEvent(SecsMessage m, uint ceid) => m.Name == "S6F11" && m.Item![1].GetValue<uint>() == ceid;
        int Events(uint ceid) => inbox.Count(m => IsEvent(m, ceid));
        int Alarms() => inbox.Count(m => m.Name == "S5F1");

        Check(await WaitUntil(() => gem.Virtual.IsCommunicating) && inbox.Any(m => m.Name == "S1F13"), "connect -> equipment S1F13, host COMMACK 0 -> communicating");
        var sv = await Ask("S1F3 W <L <U4 2> <U4 3> <U4 4> <U4 999>>");
        Check(sv.Count == 4 && sv[0].GetValue<byte>() == 5 && sv[1].GetValue<byte>() == 1 && sv[2].GetString() == "PP001" && sv[3] is { Format: SecsFormat.L, Count: 0 },
              "S1F3: ControlState 5, ProcessState IDLE, PPExecName, unknown SVID -> <L>");
        Check((await Ask("S1F3 W <L>")).Count == 10, "S1F3 <L> -> all 10 SVs");
        var svName = await Ask("S1F11 W <L <U4 8>>");
        Check(svName[0][1].GetString() == "ChamberTemperature" && svName[0][2].GetString() == "degC", "S1F11 -> SV name and units");
        Check((await Ask("S1F23 W <L <U4 321>>"))[0][2].Count == 2, "S1F23 ProcessProgramChanged -> its 2 DVs");

        Check(await Ack("S2F15 W <L <L <U4 202> <F4 30>>>") == 0, "S2F15 TemperatureSetpoint 30 -> EAC 0");
        Check(await Ack("S2F15 W <L <L <U4 999> <U4 1>>>") == 1, "S2F15 unknown ECID -> EAC 1");
        Check(await Ack("S2F15 W <L <L <U4 202> <F4 99>> <L <U4 203> <U4 0>>>") == 3, "S2F15 one value out of range -> EAC 3");
        var ec = await Ask("S2F13 W <L <U4 202> <U4 999>>");
        Check(ec[0].GetValue<float>() == 30 && ec[1] is { Format: SecsFormat.L, Count: 0 }, "S2F13: rejected S2F15 changed nothing, unknown ECID -> <L>");
        var ecName = await Ask("S2F29 W <L <U4 201>>");
        Check(ecName[0][1].GetString() == "EstablishCommunicationsTimeout" && ecName[0][3].GetValue<ushort>() == 120, "S2F29 -> EC name, min, max, default, units");
        Check(await Ack("""S2F31 W <A "2030010112000000">""") == 0 && (await Ask("S2F17 W")).GetString().StartsWith("20300101"), "S2F31 sets the clock, S2F17 reads it back");
        Check(await Ack("""S2F31 W <A "20301301">""") == 1, "S2F31 bad time -> TIACK 1");
        Check((await Ask("S2F25 W <B 0x01 0xFF>")).ToString() == "<B 0x01 0xFF>", "S2F25 loopback echoes the bytes");

        Check(await Ack("""S2F23 W <L <U4 5> <A "000000"> <U4 3> <U4 1> <L <U4 9>>>""") == 3, "S2F23 period 0 -> TIAACK 3");
        Check(await Ack("""S2F23 W <L <U4 5> <A "00000010"> <U4 3> <U4 1> <L <U4 999>>>""") == 4, "S2F23 unknown SVID -> TIAACK 4");
        Check(await Ack("""S2F23 W <L <U4 5> <A "00000010"> <U4 3> <U4 1> <L <U4 9>>>""") == 0, "S2F23 3 samples every 100 ms -> TIAACK 0");
        bool traced = await WaitUntil(() => inbox.Count(m => m.Name == "S6F1") == 3);
        var samples = inbox.Where(m => m.Name == "S6F1").Select(m => m.Item!).ToArray();
        Check(traced && samples.Select(s => s[1].GetValue<uint>()).SequenceEqual(new uint[] { 1, 2, 3 }) && samples[0][3][0].GetValue<float>() == 760,
              "trace -> S6F1 samples 1, 2, 3 with ChamberPressure 760");

        Check(await Ack("S2F33 W <L <U4 1> <L <L <U4 1> <L <U4 3> <U4 4> <U4 102>>>>>") == 0, "S2F33 report 1 = ProcessState, PPExecName, AlarmID -> DRACK 0");
        Check(await Ack("S2F33 W <L <U4 2> <L <L <U4 1> <L <U4 3>>>>>") == 3, "S2F33 RPTID 1 again -> DRACK 3");
        Check(await Ack("S2F33 W <L <U4 3> <L <L <U4 2> <L <U4 999>>>>>") == 4, "S2F33 unknown VID -> DRACK 4");
        Check(await Ack("S2F35 W <L <U4 4> <L <L <U4 999> <L <U4 1>>>>>") == 4, "S2F35 unknown CEID -> LRACK 4");
        Check(await Ack("S2F35 W <L <U4 5> <L <L <U4 310> <L <U4 9>>>>>") == 5, "S2F35 unknown RPTID -> LRACK 5");
        Check(await Ack("S2F35 W <L <U4 6> <L <L <U4 310> <L <U4 1>>> <L <U4 330> <L <U4 1>>>>>") == 0, "S2F35 report 1 -> ProcessStarted, AlarmSet -> LRACK 0");
        Check(await Ack("S2F35 W <L <U4 7> <L <L <U4 310> <L <U4 1>>>>>") == 3, "S2F35 ProcessStarted again -> LRACK 3");
        Check(await Ack("S2F37 W <L <BOOLEAN T> <L <U4 999>>>") == 1, "S2F37 unknown CEID -> ERACK 1");
        Check((await Ask("S6F19 W <U4 1>")).ToString() == Item.L(Item.U1(1), Item.A("PP001"), Item.U4(0)).ToString(), "S6F19 report 1 -> IDLE, PP001, AlarmID 0");
        var s6f16 = await Ask("S6F15 W <U4 310>");
        Check(s6f16[1].GetValue<uint>() == 310 && s6f16[2][0][0].GetValue<uint>() == 1, "S6F15 ProcessStarted -> S6F16 with report 1");

        var badPp = await Ask("""S2F41 W <L <A "PP-SELECT"> <L <L <A "PPID"> <A "NOPE">>>>""");
        Check(badPp[0].GetValue<byte>() == 3 && badPp[1][0][1].GetValue<byte>() == 2, "PP-SELECT unknown PPID -> HCACK 3, CPACK 2");
        Check(await Command("PP-SELECT", """<L <A "PPID"> <A "PP002">>""") == 0 && (await Ask("S1F3 W <L <U4 4>>"))[0].GetString() == "PP002" && await WaitUntil(() => Events(320) == 1),
              "PP-SELECT PP002 -> HCACK 0, PPExecName PP002, event PPSelected");
        Check(await Command("FLY") == 1 && await Command("PAUSE") == 2, "unknown command -> HCACK 1, PAUSE while IDLE -> 2");
        Check(await Command("START") == 4 && await WaitUntil(() => Events(310) == 1), "START -> HCACK 4, then event ProcessStarted");
        var report = inbox.First(m => IsEvent(m, 310)).Item![2][0][1];
        Check(report[0].GetValue<byte>() == 2 && report[1].GetString() == "PP002", "ProcessStarted carries report 1: EXECUTING, PP002");
        Check(await Command("START") == 5, "START while EXECUTING -> HCACK 5");
        Check(await Command("PAUSE") == 0 && await Command("PAUSE") == 5 && await Command("RESUME") == 0 && await WaitUntil(() => Events(311) == 1 && Events(312) == 1),
              "PAUSE -> 0, again -> 5, RESUME -> 0, events ProcessPaused/Resumed");
        Check(await Command("STOP") == 0 && await WaitUntil(() => Events(313) == 1) && await Command("STOP") == 5, "STOP -> 0, event ProcessStopped, STOP while IDLE -> 5");
        Check(await Ack("S2F15 W <L <L <U4 203> <U4 1>>>") == 0 && await Command("START") == 4 && await WaitUntil(() => Events(315) == 1)
              && (await Ask("S1F3 W <L <U4 10>>"))[0].GetValue<uint>() == 1, "ProcessTime 1 s -> START ends with event ProcessCompleted, WaferCount 1");
        Check((await Ask("""S2F49 W <L <U4 1> <A ""> <A "PP-SELECT"> <L <L <A "PPID"> <A "PP001">>>>"""))[0].GetValue<byte>() == 0, "S2F49 enhanced PP-SELECT PP001 -> HCACK 0");

        Check(await Ack("S5F3 W <L <B 0x00> <U4 2>>") == 0 && await Ack("S5F3 W <L <B 0x80> <U4 99>>") == 1, "S5F3 disable alarm 2 -> ACKC5 0, unknown ALID -> 1");
        gem.Virtual.SetAlarm(1, true);
        bool alarmed = await WaitUntil(() => Events(330) == 1);
        var messages = inbox.ToList();
        var s5f1 = messages.Find(m => m.Name == "S5F1")?.Item;
        Check(alarmed && s5f1?[0].GetValue<byte>() == 0x84 && messages.FindIndex(m => m.Name == "S5F1") < messages.FindIndex(m => IsEvent(m, 330))
              && messages.First(m => IsEvent(m, 330)).Item![2][0][1][2].GetValue<uint>() == 1, "alarm 1 set -> S5F1 ALCD 0x84, then event AlarmSet with AlarmID 1");
        gem.Virtual.SetAlarm(2, true);
        Check(await WaitUntil(() => Events(330) == 2) && Alarms() == 1, "alarm 2 set with its report disabled -> no S5F1, event AlarmSet still sent");
        var listed = await Ask("S5F5 W <U4>");
        Check(listed.Count == 3 && listed[0][0].GetValue<byte>() == 0x84 && listed[2][0].GetValue<byte>() == 0x01, "S5F5 all -> ALCD 0x84 for set alarm 1, 0x01 for clear alarm 3");
        Check((await Ask("S5F7 W")).Count == 2 && (await Ask("S1F3 W <L <U4 6>>"))[0].ToString() == Item.L(Item.U4(1), Item.U4(2)).ToString(),
              "S5F7 -> 2 enabled alarms, SV AlarmsSet -> [1, 2]");
        gem.Virtual.SetAlarm(1, false);
        Check(await WaitUntil(() => Alarms() == 2) && inbox.Last(m => m.Name == "S5F1").Item![0].GetValue<byte>() == 0x04, "alarm 1 cleared -> S5F1 ALCD 0x04");

        Check(await Ack("""S7F1 W <L <A "PP001"> <U4 10>>""") == 1, "S7F1 existing PPID -> PPGNT 1");
        Check(await Ack("""S7F3 W <L <A "PP003"> <B 0x10 0x20 0x30 0x40>>""") == 0 && await WaitUntil(() => Events(321) == 1),
              "S7F3 PP003 binary PPBODY -> ACKC7 0, event ProcessProgramChanged");
        Check((await Ask("S7F19 W")).Items.Select(i => i.GetString()).SequenceEqual(new[] { "PP001", "PP002", "PP003" }), "S7F19 -> PP001, PP002, PP003");
        Check((await Ask("""S7F5 W <A "PP003">"""))[1].ToString() == Item.B(0x10, 0x20, 0x30, 0x40).ToString(), "S7F5 PP003 -> the same binary body");
        Check(await Ack("""S7F17 W <L <A "PP003">>""") == 0 && await Ack("""S7F17 W <L <A "PP003">>""") == 4 && (await Ask("""S7F5 W <A "PP003">""")).Count == 0,
              "S7F17 PP003 -> 0, again -> ACKC7 4, S7F5 -> <L>");
        Check(await Ack("""S7F3 W <L <A "PP-A"> <A "STEP1 TEMP=40">>""") == 0 && await Ack("""S7F3 W <L <A "PP-U"> <U2 1 2 3>>""") == 0,
              "S7F3 A and U2 PPBODY -> ACKC7 0 (E5 allows B, A, I, U)");
        Check((await gem.Host.SendAsync(SecsMessage.Parse("""S7F3 W <L <A "PP-L"> <L <A "STEP1">>>""")))?.Name == "S7F0"
              && (await gem.Host.SendAsync(SecsMessage.Parse("""S7F3 W <L <A "PP-F"> <F4 1.5>>""")))?.Name == "S7F0"
              && (await Ask("""S7F5 W <A "PP-L">""")).Count == 0,
              "S7F3 L or F4 PPBODY -> S7F0, nothing stored");
        const string formatted = """S7F23 W <L <A "FPP9"> <A "SIMULATOR"> <A "1.0"> <L <L <U2 1> <L <F4 25>>>>>""";
        Check(await Ack(formatted) == 0 && (await Ask("""S7F25 W <A "FPP9">""")).ToString() == SecsMessage.Parse(formatted).Item!.ToString(), "S7F23 then S7F25 -> the same formatted PP");
        Check(await Ack("""S10F3 W <L <B 0> <A "hello">>""") == 0 && await Ack("""S10F3 W <L <B 7> <A "hello">>""") == 2, "S10F3 TID 0 -> ACKC10 0, TID 7 -> 2");

        var carriers = await Ask("""S14F1 W <L <A ""> <A "Carrier"> <L> <L> <L <A "Usage">>>""");
        Check(carriers[0].Count == 2 && carriers[0][0][1][0][1].GetString() == "PRODUCT" && carriers[1][0].GetValue<byte>() == 0, "S14F1 Carrier -> 2 objects with Usage, OBJACK 0");
        var few = await Ask("""S14F1 W <L <A ""> <A "Carrier"> <L> <L <L <A "SubstrateCount"> <U1 20> <U1 2>>> <L>>""");
        Check(few[0].Count == 1 && few[0][0][0].GetString() == "CARRIER-02", "S14F1 filter SubstrateCount < 20 -> CARRIER-02");
        Check((await Ask("""S14F1 W <L <A ""> <A "Robot"> <L> <L> <L>>"""))[1][1][0][0].GetValue<uint>() == 2, "S14F1 unknown type -> ERRCODE 2");
        Check((await Ask("""S14F3 W <L <A ""> <A "Carrier"> <L <A "CARRIER-01">> <L <L <A "Usage"> <A "TEST">>>>"""))[1][0].GetValue<byte>() == 0
              && (await Ask("""S14F1 W <L <A ""> <A "Carrier"> <L <A "CARRIER-01">> <L> <L <A "Usage">>>"""))[0][0][1][0][1].GetString() == "TEST",
              "S14F3 Usage TEST -> OBJACK 0, S14F1 reads TEST");
        var readOnly = await Ask("""S14F3 W <L <A ""> <A "Carrier"> <L <A "CARRIER-01">> <L <L <A "Capacity"> <U1 1>>>>""");
        Check(readOnly[1][0].GetValue<byte>() == 1 && readOnly[1][1][0][0].GetValue<uint>() == 5, "S14F3 read-only Capacity -> OBJACK 1, ERRCODE 5");
        Check((await Ask("""S14F5 W <A "">"""))[0].Count == 3 && (await Ask("""S14F7 W <L <A ""> <L <A "Substrate">>>"""))[0][0][1].Items.Any(a => a.GetString() == "LotID"),
              "S14F5 -> 3 types, S14F7 Substrate -> its attributes");
        const string create = """S14F9 W <L <A ""> <A "ControlJob"> <L <L <A "ObjID"> <A "CJ-9">>>>""";
        var created = await Ask(create);
        Check(created[0].GetString() == "ControlJob:CJ-9" && created[2][0].GetValue<byte>() == 0, "S14F9 ControlJob CJ-9 -> OBJSPEC ControlJob:CJ-9, OBJACK 0");
        Check((await Ask(create))[2][1][0][0].GetValue<uint>() == 11, "S14F9 same ObjID -> ERRCODE 11");
        Check((await Ask("""S14F11 W <L <A "ControlJob:CJ-9"> <L>>"""))[0].GetValue<byte>() == 0
              && (await Ask("""S14F11 W <L <A "ControlJob:CJ-9"> <L>>"""))[1][0][0].GetValue<uint>() == 3, "S14F11 delete -> OBJACK 0, again -> ERRCODE 3");

        Check((await gem.Host.SendAsync(SecsMessage.Parse("S2F41 W <U4 1>")))?.Name == "S2F0", "malformed S2F41 -> S2F0");
        Check(await Ack("S1F15 W") == 0 && (await gem.Host.SendAsync(SecsMessage.Parse("S1F3 W <L>")))?.Name == "S1F0", "S1F15 -> OFLACK 0, then S1F3 -> S1F0 (HOST OFF-LINE)");
        Check(await Ack("S1F17 W") == 0 && await WaitUntil(() => Events(300) == 1) && await Ack("S1F17 W") == 2, "S1F17 -> ONLACK 0, event ControlStateRemote, again -> ONLACK 2");
        Check((await gem.Equipment.SendAsync(SecsMessage.Parse("""S7F3 W <L <A "UP1"> <A "BODY">>""")))?.Item?.GetValue<byte>() == 0
              && (await gem.Equipment.SendAsync(SecsMessage.Parse("""S7F5 W <A "UP1">""")))?.Item?[1].GetString() == "BODY", "virtual host keeps a PP from S7F3 and returns it on S7F5");
        Check((await gem.Equipment.SendAsync(SecsMessage.Parse("""S7F3 W <L <A "UP2"> <BOOLEAN T>>""")))?.Name == "S7F0", "virtual host rejects a BOOLEAN PPBODY -> S7F0");
    }

    // 시나리오 실행기: 흐름도(송신·대기·IF·변수·지연·종료)를 호스트와 장비 양쪽에서 돌려 결과, 문제 단계, 판정 근거, 통신 로그를 본다
    public async Task Scenarios()
    {
        Check(ScenarioText.Compare("0.053", CompareOp.LessOrEqual, "0.050") == (false, "상한보다 0.003 높음")
              && ScenarioText.Compare("0.039", CompareOp.GreaterOrEqual, "0.040") == (false, "하한보다 0.001 낮음")
              && ScenarioText.Compare("T", CompareOp.Equal, "true").Passed && ScenarioText.Compare("LOT_01", CompareOp.Contains, "LOT").Passed,
              "compare: numbers with how far off, T = true, contains");
        Check(ScenarioText.Compute("= 2 * (3 + 1)") == "8" && ScenarioText.Compute("2026-01-01") == "2026-01-01", "'= 2 * (3 + 1)' -> 8, text without '=' stays");
        var report = Item.Parse("<L <U4 21> <U4 8> <L <L <U4 101> <L <U1 1> <A \"Z1\"> <F8 0.053>>>>>");
        Check(ScenarioText.ValueText(ScenarioText.Find(report, "3.1.2.3")!) == "0.053" && ScenarioText.Find(report, "2")!.GetValue<uint>() == 8
              && ScenarioText.Find(report, "4") == null && ScenarioText.ValueText(ScenarioText.Find(Item.B(0), "1")!) == "0",
              "item paths: 3.1.2.3 -> F8 0.053, 2 -> CEID, 4 -> none, {1} of a B body -> 0");
        string Differences(string? before, string? after) => string.Join(", ", ScenarioText.Differences(before == null ? null : Item.Parse(before), after == null ? null : Item.Parse(after)).Select(d => $"{d.Path} {d.Before?.ToString() ?? "-"} {d.After?.ToString() ?? "-"}"));
        Check(Differences("<L <U4 21> <L <F8 0.05> <A \"Z1\">>>", "<L <U2 21> <L <F8 0.05> <A \"Z2\"> <U1 1>>>") == "1 <U4 21> <U2 21>, 2.2 <A \"Z1\"> <A \"Z2\">, 2.3 - <U1 1>"
              && Differences("<B 0>", "<B 2>") == "0 <B 0x00> <B 0x02>" && Differences(null, "<L>").StartsWith("0 - <L") && Differences("<L <L>>", "<L <A \"\">>").StartsWith("1 <L") && Differences(report.ToString(), report.ToString()) == "",
              $"two bodies differ in a value, a format, or an item that only one has ({Differences("<L <U4 21> <L <A \"Z1\">>>", "<L <U2 21> <L <A \"Z1\"> <U1 1>>>")})");

        string Code(string sml, string? path = null) => ReplyCode.Describe(SecsMessage.Parse(sml), path);
        Check(Code("S2F42 <L <B 2> <L>>") == "HCACK 2 (지금은 할 수 없음)" && Code("S2F34 <B 4>", "0") == "DRACK 4 (없는 VID)" && Code("S2F34 <B 4>", "1") == "DRACK 4 (없는 VID)"
              && Code("S6F12 <B 9>") == "ACKC6 9 (오류, 받지 않음)" && Code("S2F42 <L <B 2> <L>>", "2") == "" && Code("S1F4 <L <U4 2>>") == "",
              "reply codes with their meaning: HCACK 2, DRACK 4 at {0} or {1}, nothing for other items and messages");

        var presets = new Dictionary<string, MessagePreset>();
        MessagePreset Preset(string name, string sml) => presets[name] = MessagePreset.From(name, SecsMessage.Parse(sml));
        MessagePreset? Find(string name) => presets.GetValueOrDefault(name);
        Preset("clear", "S2F33 W <L <U4 1> <L>>");
        Preset("define", "S2F33 W <L <U4 2> <L <L <U4 1> <L <U4 3> <U4 4> <U4 8>>>>>");
        Preset("link", "S2F35 W <L <U4 3> <L <L <U4 310> <L <U4 1>>>>>");
        Preset("time", "S2F15 W <L <L <U4 203> <U4 1>>>");
        Preset("hot", "S2F15 W <L <L <U4 202> <F4 30>>>");
        Preset("normal", "S2F15 W <L <L <U4 202> <F4 25>>>");
        Preset("start", """S2F41 W <L <A "START"> <L <L <A "LOTID"> <A "{LotId}">>>>""");
        Preset("abort", """S2F41 W <L <A "ABORT"> <L>>""");
        Preset("fly", """S2F41 W <L <A "FLY"> <L>>""");
        Preset("map", "S12F1 W <L>");
        Preset("ack6", "S6F12 <B 0>");
        Preset("abort6", "S6F0");
        Preset("accept", "S2F42 <L <B 0> <L>>");
        Preset("kerf", """S6F11 W <L <U4 21> <U4 8> <L <L <U4 101> <L <U1 1> <A "Z1"> <F8 0>>>>>""").Body!.Items[2].Items[0].Items[1].Items[2].Value = "{Kerf}";

        var bad = MessagePreset.From("bad", SecsMessage.Parse("S1F3 W <L <U4 1>>"));
        bad.Body!.Items[0].Name = "SVID";
        bad.Body.Items[0].Value = "{X}";
        try { bad.Build(_ => "abc"); Check(false, "U4 'abc' -> FormatException (none)"); }
        catch (FormatException ex) { Check(ex.Message.Contains("'SVID' (1, U4)"), $"U4 'abc' -> FormatException naming the item: {ex.Message}"); }

        await using var pair = new ScenarioPair(this);
        Check(await WaitUntil(() => pair.Virtual.IsCommunicating), "host and virtual equipment connected and communicating");
        var abort = new Scenario { Steps = { Send("01", "abort", "02"), Wait("02", "S2F42", null, null) } };
        var setup = new[]
        {
            Send("01", "clear", "02"), Wait("02", "S2F34", "03", "99", Cond("{0}", CompareOp.Equal, "0")),
            Send("03", "define", "04"), Wait("04", "S2F34", "05", "99", Cond("{0}", CompareOp.Equal, "0")),
            Send("05", "link", "06"), Wait("06", "S2F36", "07", "99", Cond("{0}", CompareOp.Equal, "0")),
            Send("07", "time", "08"), Wait("08", "S2F16", "09", "99", Cond("{0}", CompareOp.Equal, "0")),
        };
        var startCheck = new Scenario
        {
            Name = "공정 시작 확인",
            Variables = { Var("LotId", "LOT_01"), Var("Min", "24"), Var("Max", "26") },
            Steps =
            {
                Send("09", "start", "10"),
                Wait("10", "S2F42", "11", "99", Cond("{1}", CompareOp.Equal, "0"), Cond("{1}", CompareOp.Equal, "4")).With(s => s.Any = true),
                Wait("11", "S6F11", "12", "99", Cond("{2}", CompareOp.Equal, "310")).With(s =>
                {
                    s.Timeout = 5;
                    s.Set = new() { Var("Temp", "{3.1.2.3}"), Var("State", "{3.1.2.1}") };
                }),
                If("12", "13", "98", Cond("{Temp}", CompareOp.GreaterOrEqual, "{Min}"), Cond("{Temp}", CompareOp.LessOrEqual, "{Max}")),
                End("13", EndResult.Pass), End("98", EndResult.Fail), End("99", EndResult.Fail),
            },
        };
        startCheck.Steps.InsertRange(0, setup);
        Check(ScenarioCheck.Problems(startCheck, Find).Count == 0, "the process start scenario passes the check");

        var run = await pair.RunHost(startCheck, Find);
        Check(run.Outcome == RunOutcome.Passed && run.Variables.Any(v => v.Variable == "State" && v.Value == "2")
              && decimal.Parse(run.Variables.First(v => v.Variable == "Temp").Value, System.Globalization.CultureInfo.InvariantCulture) is >= 24 and <= 26,
              $"process start: setup, S2F41 -> HCACK 4, S6F11 310 -> Temp in 24..26 -> PASS ({run.Summary})");
        Check(run.Log.Any(e => e.Sent && e.Message == "S2F41 W" && e.StepId == "09") && run.Log.Any(e => !e.Sent && e.Message == "S2F42" && e.StepId == "10" && e.Result == "회신 수신")
              && run.Log.Any(e => e.Message == "S6F11 W" && e.StepId == "11" && e.Result == "수신 (자동 회신)"),
              "log: S2F41 at 09, its reply at 10, S6F11 at 11 answered by the default reply");
        Check(run.Inputs.Any(v => v.Variable == "LotId" && v.Value == "LOT_01") && run.Messages.Count == 5 && run.Snapshot?.Steps.Count == startCheck.Steps.Count,
              "record keeps the inputs, the messages it sent and the scenario it ran");
        Check(run.Log.First(e => e.Message == "S2F41 W").Sml.Contains("\"LOT_01\""), "{LotId} filled in the sent S2F41");
        await pair.RunHost(abort, Find);

        await pair.Host.SendAsync(presets["hot"].Build(_ => null));
        run = await pair.RunHost(startCheck, Find);
        var ifStep = run.Last("12");
        Check(run.Outcome == RunOutcome.Failed && run.ProblemStep == "12" && ifStep?.Outcome == StepOutcome.Branched
              && ifStep.Judgements[1] is { Passed: false } limit && limit.Note.StartsWith("상한보다") && run.Summary.StartsWith("12 "),
              $"setpoint 30 -> IF false -> FAIL, problem step 12 with the judgement ({run.Summary})");
        await pair.Host.SendAsync(presets["normal"].Build(_ => null));
        await pair.RunHost(abort, Find);

        run = await pair.RunHost(new Scenario { Steps = { Wait("01", "S6F11", "02", "03", Cond("{2}", CompareOp.Equal, "331")).With(s => s.Timeout = 0.3), End("02", EndResult.Pass), End("03", EndResult.Fail) } }, Find);
        Check(run.Outcome == RunOutcome.Failed && run.ProblemStep == "01" && run.Steps[0].Detail.StartsWith("0.3초 동안"), $"event that never comes -> timeout path -> FAIL at 01 ({run.Steps[0].Detail})");

        run = await pair.RunHost(new Scenario
        {
            Steps =
            {
                Send("01", "fly", "02"), Wait("02", "S2F42", "03", "04", Cond("{1}", CompareOp.Equal, "0"), Cond("{1}", CompareOp.Equal, "4")).With(s => s.Any = true),
                End("03", EndResult.Pass), End("04", EndResult.Fail),
            },
        }, Find);
        Check(run.Outcome == RunOutcome.Failed && run.ProblemStep == "02" && run.Summary == "02 S2F42: S2F42 확인 실패, HCACK 1 (없는 명령), 기준값 0 또는 4"
              && run.Last("02")!.Judgements[0] is { Actual: "1", Code: "HCACK 1 (없는 명령)", Note: "" } && run.Log.Any(e => e.Message == "S2F42" && e.Data.StartsWith("HCACK 1 (없는 명령)")),
              $"unknown command fails at 02 with the meaning of HCACK 1 ({run.Summary})");

        run = await pair.RunHost(new Scenario { Steps = { Send("01", "map", "02"), Wait("02", "S12F2", null, null) } }, Find);
        Check(run.Outcome == RunOutcome.Failed && run.ProblemStep == "02" && run.Last("02") is { Detail: "장비가 S12F1을(를) 거절했습니다, S9F3 (모르는 Stream)", Seconds: < 1 },
              $"equipment answers S9F3 -> the wait ends at once, no T3 wait ({run.Summary}, {run.Last("02")!.Seconds:0.000} s)");

        run = await pair.RunHost(new Scenario
        {
            Variables = { Var("Count", "0"), Var("LotId", "L2") },
            Steps =
            {
                Send("01", "start", "02"), Wait("02", "S2F42", "03", "99", Cond("{1}", CompareOp.Equal, "4")),
                Wait("03", "S6F11", "04", "99", Cond("{2}", CompareOp.Equal, "310")).With(s => s.Timeout = 5),
                Send("04", "ack6", "05", "99"),
                new() { Id = "05", Kind = StepKind.SetVariable, Next = "06", Set = { Var("Count", "= {Count} + 1"), Var("Ceid", "{03:2}") } },
                If("06", "07", "05", Cond("{Count}", CompareOp.GreaterOrEqual, "3")),
                End("07", EndResult.Pass), End("99", EndResult.Fail),
            },
        }, Find);
        Check(run.Outcome == RunOutcome.Passed && run.Steps.Count(s => s.StepId == "05") == 3 && run.Variables.Any(v => v.Variable == "Count" && v.Value == "3")
              && run.Variables.Any(v => v.Variable == "Ceid" && v.Value == "310"), "loop: '= {Count} + 1' three times, {03:2} reads CEID from step 03");
        Check(run.Log.Any(e => e.Message == "S6F11 W" && e.Result == "수신 (시나리오가 회신)") && run.Log.Any(e => e.Sent && e.Message == "S6F12" && e.StepId == "04" && e.Result == "회신 송신"),
              "a scenario with an S6F12 step replies to the S6F11 itself (no default reply)");
        await pair.RunHost(abort, Find);

        // 설계안의 예: 장비 역할 시나리오가 S2F41에 회신하고 Kerf 값을 S6F11로 보내면, 호스트 시나리오가 범위를 판정한다
        var mock = new Scenario
        {
            Role = ScenarioRole.Equipment,
            Variables = { Var("Kerf", "0.053") },
            Steps =
            {
                Wait("01", "S2F41", "02", "99", Cond("{1}", CompareOp.Equal, "START")).With(s => s.Timeout = 5),
                Send("02", "accept", "03"), Send("03", "kerf", "04"),
                Wait("04", "S6F12", "05", "99", Cond("{0}", CompareOp.Equal, "0")),
                End("05", EndResult.Pass), End("99", EndResult.Fail),
            },
        };
        var kerfCheck = new Scenario
        {
            Name = "Kerf Check End",
            Variables = { Var("LotId", "LOT_01") },
            Steps =
            {
                Send("01", "start", "02"), Wait("02", "S2F42", "03", "98", Cond("{1}", CompareOp.Equal, "0")),
                Wait("03", "S6F11", "04", "98", Cond("{2}", CompareOp.Equal, "8")).With(s => { s.Timeout = 5; s.Set = new() { Var("KerfWidth", "{3.1.2.3}") }; }),
                Send("04", "ack6", "05"),
                If("05", "06", "07", Cond("{KerfWidth}", CompareOp.GreaterOrEqual, "0.040"), Cond("{KerfWidth}", CompareOp.LessOrEqual, "0.050")),
                End("06", EndResult.Pass), End("07", EndResult.Fail), End("98", EndResult.Fail),
            },
        };
        foreach (var (kerf, pass) in new[] { ("0.053", false), ("0.046", true) })
        {
            var equipment = pair.RunEquipment(mock, Find, new[] { Var("Kerf", kerf) });
            run = await pair.RunHost(kerfCheck, Find);
            var mocked = await equipment;
            var upper = run.Last("05")?.Judgements.ElementAtOrDefault(1);
            Check(mocked.Outcome == RunOutcome.Passed && run.Outcome == (pass ? RunOutcome.Passed : RunOutcome.Failed) && upper?.Actual == kerf
                  && (pass ? upper.Passed : upper.Note == "상한보다 0.003 높음" && run.ProblemStep == "05"),
                  $"equipment mock sends Kerf {kerf} -> host {(pass ? "PASS" : "FAIL at 05, 상한보다 0.003 높음")} ({run.Summary})");
        }

        var refusing = pair.RunHost(new Scenario { Steps = { Wait("01", "S6F11", "02", null).With(s => s.Timeout = 5), Send("02", "abort6", null) } }, Find);
        run = await pair.RunEquipment(new Scenario { Role = ScenarioRole.Equipment, Steps = { Send("01", "kerf", "02"), Wait("02", "S6F12", null, null) } }, Find, new[] { Var("Kerf", "0.046") });
        Check((await refusing).Outcome == RunOutcome.Passed && run.Summary.Contains("S6F0: 상대가 트랜잭션을 중단(거절)했습니다"), $"a scenario refuses the S6F11 with S6F0 instead of the default reply ({run.Summary})");

        var pausedAt = new List<string?>();
        var pausing = new ScenarioRunner(pair.Host, new Scenario
        {
            Steps =
            {
                new() { Id = "01", Kind = StepKind.SetVariable, Next = "02", Set = { Var("X", "1") } },
                Wait("02", "S5F1", "03", null).With(s => s.Breakpoint = true), End("03", EndResult.Pass),
            },
        }, Find, pair.HostReply);
        pausing.Updated += update => { if (update.Event == RunEvent.Paused) lock (pausedAt) pausedAt.Add(update.StepId); };
        var paused = pausing.RunAsync();
        Check(await WaitUntil(() => { lock (pausedAt) return pausedAt.Count > 0; }) && pausing.IsPaused && pausedAt.SequenceEqual(new[] { "02" }), "breakpoint on 02 pauses before 02");
        pausing.Resume(stepMode: false);
        await Task.Delay(100);
        pausing.Stop();
        run = await paused;
        Check(run.Outcome == RunOutcome.Stopped && run.Steps.Last().StepId == "02", "resume, then Stop while waiting -> Stopped at 02");

        var broken = new Scenario
        {
            Steps =
            {
                Send("01", "missing", "77"), Wait("02", "S2F42", "03", null), If("03", null, null),
                new() { Id = "04", Kind = StepKind.SetVariable, Set = { Var("Y", "{Nope}") } },
            },
        };
        var problems = ScenarioCheck.Problems(broken, Find);
        Check(problems.Contains("01: 메시지 설정 'missing'이(가) 없습니다") && problems.Contains("01: 다음 단계 '77'가 없습니다")
              && problems.Contains("02: 첫 단계에서 이어지지 않아 실행되지 않습니다") && problems.Any(p => p.StartsWith("02: S2F42은(는) 회신입니다"))
              && problems.Contains("03: 판정 조건이 없습니다") && problems.Any(p => p.StartsWith("04: {Nope} 변수가 없습니다")) && problems.Any(p => p.StartsWith("종료 단계가 없습니다")),
              $"check finds {problems.Count} problems: missing message and step, unreachable, reply without send, empty IF, unknown variable, no end");

        Check(ScenarioCheck.Problems(kerfCheck, Find).Count == 0 && ScenarioCheck.Problems(mock, Find).Count == 0, "a reply after its message passes the check");
        problems = ScenarioCheck.Problems(new Scenario
        {
            Steps = { Wait("01", "S6F11", "02", "02", Cond("{2}", CompareOp.Equal, "")), Send("02", "ack6", "03"), Wait("03", "S6F0", "04", null), End("04", EndResult.Pass) },
        }, Find);
        Check(problems.SequenceEqual(new[]
            {
                "01: 조건 {2}의 기준값을 넣으세요", "02: S6F12은(는) 회신입니다. 앞에 S6F11을(를) 기다리는 단계가 필요합니다",
                "03: S6F0은(는) 기다릴 수 없습니다. 기다리던 회신 대신 오면 그 단계의 실패 쪽으로 갑니다",
            }), $"check finds a reply that can come before its message, an empty value and a wait for S6F0 ({problems.Count} problems)");

        var json = ScenarioJson.Serialize(kerfCheck);
        Check(ScenarioJson.Serialize(ScenarioJson.Deserialize<Scenario>(json)) == json && json.Contains("\"Kind\": \"Wait\"") && json.Contains("Kerf Check End")
              && !json.Contains("\"Breakpoint\""), "scenario JSON round trip: enum names, defaults left out");
    }

    // 흐름도 편집: 넣기·옮기기·지우기·붙여넣기가 선과 번호, {번호:경로}를 함께 고치는가. 모양은 "단계>다음/실패"를 번호 순서대로 쓴다
    public Task ScenarioEditing()
    {
        static ScenarioStep Step(string title, StepKind kind = StepKind.Delay) => new() { Title = title, Kind = kind };
        static string Name(ScenarioStep? step) => step == null ? "" : step.Title.Length > 0 ? step.Title : step.Result.ToString();
        static string Shape(Scenario s) => string.Join(" ", s.Steps.Select(step => Name(step) + (step.Kind == StepKind.End ? "" : ">")
            + Name(s.Find(step.Next)) + (step.Else == null ? "" : "/" + Name(s.Find(step.Else)))));
        static Scenario Flow() => new()
        {
            Steps =
            {
                Send("01", "a", "02").With(s => s.Title = "a"), Wait("02", "S2F42", "03", "06").With(s => s.Title = "b"), Wait("03", "S6F11", "04", "06").With(s => s.Title = "c"),
                If("04", "05", "07", Cond("{03:2}", CompareOp.Equal, "8")).With(s => s.Title = "d"),
                End("05", EndResult.Pass).With(s => s.Title = "p"), End("06", EndResult.Fail).With(s => s.Title = "f"), End("07", EndResult.Fail).With(s => s.Title = "g"),
            },
        };
        Scenario After(Action<Scenario, Func<string, ScenarioStep>> edit)
        {
            var scenario = Flow();
            edit(scenario, title => scenario.Steps.Find(s => s.Title == title)!);
            ScenarioEdit.Renumber(scenario, _ => null);
            return scenario;
        }

        foreach (var (what, expected, edit) in new (string, string, Action<Scenario, Func<string, ScenarioStep>>)[]
        {
            ("no change", "a>b b>c/f c>d/f d>p/g p f g", (s, at) => { }),
            ("add after b", "a>b b>x/f x>c c>d/f d>p/g p f g", (s, at) => ScenarioEdit.Add(s, Step("x"), at("b"))),
            ("add with nothing selected goes before the PASS", "a>b b>c/f c>d/f d>x/g x>p p f g", (s, at) => ScenarioEdit.Add(s, Step("x"), null)),
            ("add before the first step", "x>a a>b b>c/f c>d/f d>p/g p f g", (s, at) => ScenarioEdit.Insert(s, Step("x"), null, false)),
            ("add on an empty failure side brings a FAIL end", "a>b/x b>c/f c>d/f d>p/g p x>Fail Fail f g", (s, at) => ScenarioEdit.Add(s, Step("x"), at("a"), isElse: true)),
            ("add an IF on the failure side: when false it goes where the line went", "a>b b>c/x c>d/f d>p/g p x>/f f g", (s, at) => ScenarioEdit.Add(s, Step("x", StepKind.If), at("b"), isElse: true)),
            ("add before a shared FAIL end takes every line to it", "a>b b>c/x c>d/x d>p/g p x>f f g", (s, at) => ScenarioEdit.Add(s, Step("x"), at("f"))),
            ("delete the first step: its next one starts", "b>c/f c>d/f d>p/g p f g", (s, at) => ScenarioEdit.Remove(s, at("a"))),
            ("delete an IF: the true side goes on", "a>b b>c/f c>p/f p f g", (s, at) => ScenarioEdit.Remove(s, at("d"))),
            ("move the IF up front, its false side goes along", "a>d d>b/g b>c/f c>p/f p g f", (s, at) => ScenarioEdit.Move(s, at("d"), at("a"), false)),
            ("move to the start", "c>a/f a>b b>d/f d>p/g p f g", (s, at) => ScenarioEdit.Move(s, at("c"), null, false)),
            ("move the first step to a failure side", "b>c/a c>d/f d>p/g p a>f f g", (s, at) => ScenarioEdit.Move(s, at("a"), at("b"), true)),
            ("one step up", "a>c c>b/f b>d/f d>p/g p f g", (s, at) => ScenarioEdit.MoveBy(s, at("c"), up: true)),
            ("one step down, past the IF on its true side", "a>b b>d/f d>c/g c>p/f p f g", (s, at) => ScenarioEdit.MoveBy(s, at("c"), up: false)),
            ("an end, the same place and its own branch are refused", "a>b/x b>c/f c>d/f d>p/g p x>Fail Fail f g", (s, at) =>
            {
                ScenarioEdit.Add(s, Step("x"), at("a"), isElse: true);
                ScenarioEdit.Move(s, at("p"), at("a"), false);
                ScenarioEdit.Move(s, at("b"), at("a"), false);
                ScenarioEdit.Move(s, at("b"), at("b"), true);
                ScenarioEdit.Move(s, at("a"), at("x"), false);
                ScenarioEdit.MoveBy(s, at("a"), up: true);
                ScenarioEdit.MoveBy(s, at("d"), up: false);
            }),
        })
            Check(Shape(After(edit)) == expected, $"{what}: {Shape(After(edit))}");

        var edited = After((s, at) => ScenarioEdit.Add(s, Step("x"), at("b")));
        var d = edited.Steps.Find(s => s.Title == "d")!;
        Check(edited.Steps.Select(s => s.Id).SequenceEqual(new[] { "01", "02", "03", "04", "05", "06", "07", "08" }) && d.Conditions[0].Left == "{04:2}"
              && edited.Same(Flow().Find("03")!)?.Title == "c" && edited.Steps[2].Key != "03", "numbers follow the flow, {03:2} -> {04:2}, step 03 of an old run is found again as 04");

        ScenarioStep? cut = null;
        edited = After((s, at) => { cut = ScenarioEdit.Copy(s, at("c")); ScenarioEdit.Remove(s, at("c")); });
        d = edited.Steps.Find(s => s.Title == "d")!;
        var lost = ScenarioCheck.Problems(edited, _ => null);
        string readsCut = d.Conditions[0].Left;
        ScenarioEdit.Add(edited, ScenarioEdit.Paste(cut!, sameScenario: true), edited.Steps[0]);
        ScenarioEdit.Renumber(edited, _ => null);
        Check(readsCut == "{?03:2}" && lost.Any(p => p.Contains("가리키던 단계가 없어졌습니다")) && Shape(edited) == "a>c c>b/f b>d/f d>p/g p f g" && d.Conditions[0].Left == "{02:2}",
              $"cut c, then paste it after a: {readsCut} -> {d.Conditions[0].Left}, its failure line is back");
        ScenarioEdit.Add(edited, ScenarioEdit.Paste(cut!, sameScenario: true), edited.Steps[0]);
        Check(edited.Steps.Select(s => s.Key).Distinct().Count() == edited.Steps.Count && d.Conditions[0].Left == "{02:2}", "paste the same step again: a new step, the condition still reads the first one");
        var other = new Scenario();
        ScenarioEdit.Add(other, ScenarioEdit.Paste(ScenarioEdit.Copy(Flow(), Flow().Find("04")!), sameScenario: false), null);
        Check(other.Steps is [{ Id: "01", Next: null, Else: null } only] && only.Conditions[0].Left == "{?:2}", "paste into another scenario: no lines, {?:2} for the step it cannot know");

        edited = After((s, at) =>
        {
            ScenarioEdit.Add(s, Step("x"), at("b"));
            ScenarioEdit.Renumber(s, _ => null);
            ScenarioEdit.Remove(s, at("x"));
        });
        Check(ScenarioJson.Serialize(edited) == ScenarioJson.Serialize(Flow()), "add a step and delete it again: the scenario is exactly as before");

        edited = Flow();
        ScenarioEdit.Add(edited, Step("x"), edited.Steps[0]);
        ScenarioEdit.Renumber(edited, name => name == "a" ? MessagePreset.From(name, SecsMessage.Parse("S2F41 W <A \"{03:2}\">")) : null);
        Check(edited.Steps[^1].Id == "08" && edited.Find("03")!.Title == "c", "a message that reads {03:2} keeps the numbers as they are");

        // 아무렇게나 고쳐도: 선은 있는 단계로만 가고, 혼자 도는 선이 없고, 번호는 차례대로고, 넣거나 옮겨서 끊기는 단계가 없다
        string? broken = null;
        for (int seed = 0; seed < 400 && broken == null; seed++)
        {
            var random = new Random(seed);
            var s = Flow();
            var done = new List<string>();
            for (int i = 0; i < 12 && broken == null; i++)
            {
                ScenarioStep Any() => s.Steps[random.Next(s.Steps.Count)];
                HashSet<string> Unlinked() => ScenarioCheck.Problems(s, _ => null).Where(p => p.Contains("이어지지 않아")).Select(p => s.Find(p[..2])!.Key).ToHashSet();
                var (step, target, before, was) = (Any(), Any(), Unlinked(), Shape(s));
                var from = target.Kind == StepKind.End ? null : target;
                bool isElse = random.Next(3) == 0, linked = from == null || !before.Contains(from.Key);
                int action = random.Next(6);
                switch (action)
                {
                    case 0: ScenarioEdit.Insert(s, Step($"n{i}", random.Next(2) == 0 ? StepKind.If : StepKind.Wait), from, from != null && isElse); break;
                    case 1: ScenarioEdit.InsertBefore(s, Step($"n{i}", random.Next(2) == 0 ? StepKind.If : StepKind.Send), target); break;
                    case 2: ScenarioEdit.Move(s, step, from, from != null && isElse); break;
                    case 3: ScenarioEdit.MoveBy(s, step, isElse); break;
                    case 4 when s.Steps.Count > 3: ScenarioEdit.Remove(s, step); break;
                    case 5 when step != target && step.Kind != StepKind.End: if (isElse) step.Else = target.Id; else step.Next = target.Id; break; // 되돌아가는 선도 생긴다
                }
                ScenarioEdit.Renumber(s, _ => null);
                done.Add($"{action} {step.Title} {(from == null ? "" : from.Title)}{(isElse ? "/" : "")}: {Shape(s)}");
                if (!s.Steps.Select(o => o.Id).SequenceEqual(Enumerable.Range(1, s.Steps.Count).Select(n => $"{n:00}"))) broken = "numbers";
                else if (s.Steps.Any(o => o.Next != null && s.Find(o.Next) == null || o.Else != null && s.Find(o.Else) == null)) broken = "a line to nowhere";
                else if (s.Steps.Any(o => o.Next == o.Id || o.Else == o.Id)) broken = "a line to itself";
                else if (action <= 3 && linked && Unlinked().Except(before).Where(key => !done[^1].StartsWith("1")).Any()) broken = "a step lost its line";
                if (broken != null) broken = $"seed {seed}, {broken}: {was} -> {done[^1]}";
            }
        }
        Check(broken == null, broken ?? "4800 random edits: every line goes to a step, numbers in order, no step cut off by adding or moving");
        return Task.CompletedTask;
    }

    private static ScenarioStep Send(string id, string message, string? next, string? @else = null) =>
        new() { Id = id, Kind = StepKind.Send, Message = message, Next = next, Else = @else };

    private static ScenarioStep Wait(string id, string expect, string? next, string? @else, params Condition[] conditions) =>
        new() { Id = id, Kind = StepKind.Wait, Expect = expect, Next = next, Else = @else, Conditions = conditions.ToList() };

    private static ScenarioStep If(string id, string? next, string? @else, params Condition[] conditions) =>
        new() { Id = id, Kind = StepKind.If, Next = next, Else = @else, Conditions = conditions.ToList() };

    private static ScenarioStep End(string id, EndResult result) => new() { Id = id, Kind = StepKind.End, Result = result };

    private static Condition Cond(string left, CompareOp op, string right) => new() { Left = left, Op = op, Right = right };

    private static Assignment Var(string name, string value) => new() { Variable = name, Value = value };

    // 시나리오 검사용 연결: 실행 중인 시나리오가 있으면 받은 1차 메시지를 그 시나리오로, 없으면 가상 호스트·장비가 회신한다
    private sealed class ScenarioPair : IAsyncDisposable
    {
        private volatile ScenarioRunner? _hostRun, _equipmentRun;

        public ScenarioPair(Checks checks, EquipmentModel? model = null)
        {
            int port = FreePort();
            Equipment = new HsmsConnection(new HsmsOptions { Mode = HsmsMode.Passive, IpAddress = "127.0.0.1", Port = port, IsEquipment = true, T3 = TimeSpan.FromSeconds(3) });
            Host = new HsmsConnection(new HsmsOptions { Mode = HsmsMode.Active, IpAddress = "127.0.0.1", Port = port, T3 = TimeSpan.FromSeconds(3), T5 = TimeSpan.FromMilliseconds(200) });
            Virtual = new VirtualEquipment(Equipment, model);
            var virtualHost = new VirtualHost();
            HostReply = async e =>
            {
                if (!await virtualHost.HandleAsync(e) && e.Message.ReplyExpected) await e.ReplyAsync(new SecsMessage(e.Message.Stream, 0, false));
            };
            EquipmentReply = async e =>
            {
                if (!await Virtual.HandleAsync(e)) await Equipment.SendAsync(VirtualEquipment.Refuse(e));
            };
            checks.OnPrimary(Host, e => Route(e, _hostRun, HostReply));
            checks.OnPrimary(Equipment, e => Route(e, _equipmentRun, EquipmentReply));
            Equipment.Start();
            Host.Start();
        }

        public HsmsConnection Host { get; }

        public HsmsConnection Equipment { get; }

        public VirtualEquipment Virtual { get; }

        public Func<PrimaryMessageEventArgs, Task> HostReply { get; }

        public Func<PrimaryMessageEventArgs, Task> EquipmentReply { get; }

        public async Task<RunRecord> RunHost(Scenario scenario, Func<string, MessagePreset?> find, IEnumerable<Assignment>? inputs = null)
        {
            var run = new ScenarioRunner(Host, scenario, find, HostReply);
            _hostRun = run;
            try { return await run.RunAsync(inputs); }
            finally { _hostRun = null; }
        }

        public async Task<RunRecord> RunEquipment(Scenario scenario, Func<string, MessagePreset?> find, IEnumerable<Assignment>? inputs = null)
        {
            var run = new ScenarioRunner(Equipment, scenario, find, EquipmentReply);
            _equipmentRun = run;
            try { return await run.RunAsync(inputs); }
            finally { _equipmentRun = null; }
        }

        public async ValueTask DisposeAsync()
        {
            Virtual.Dispose();
            await Host.StopAsync();
            await Equipment.StopAsync();
        }

        private static Task Route(PrimaryMessageEventArgs e, ScenarioRunner? run, Func<PrimaryMessageEventArgs, Task> reply)
        {
            if (run == null) return reply(e);
            run.Receive(e);
            return Task.CompletedTask;
        }
    }

    // 가상 장비(Passive) <-> 가상 호스트(Active). 어느 쪽이든 처리기가 모르는 메시지를 받으면 실패로 센다.
    private sealed class Gem : IAsyncDisposable
    {
        /// <param name="answers">이 메시지에는 가상 장비 대신 이 본문으로 답한다. null이면 S9F5.</param>
        /// <param name="model">가상 장비가 어떤 장비인지.</param>
        /// <param name="host">호스트가 가상 호스트 대신 이것으로 답한다. null을 돌려주면 가상 호스트가 답한다.</param>
        public Gem(Checks checks, IReadOnlyDictionary<string, Item?>? answers = null, EquipmentModel? model = null, Func<SecsMessage, SecsMessage?>? host = null)
        {
            int port = FreePort();
            Equipment = new HsmsConnection(new HsmsOptions { Mode = HsmsMode.Passive, IpAddress = "127.0.0.1", Port = port, IsEquipment = true, T3 = TimeSpan.FromSeconds(3) });
            Host = new HsmsConnection(new HsmsOptions { Mode = HsmsMode.Active, IpAddress = "127.0.0.1", Port = port, T3 = TimeSpan.FromSeconds(3), T5 = TimeSpan.FromMilliseconds(200) });
            Virtual = new VirtualEquipment(Equipment, model);
            var virtualHost = new VirtualHost();
            async Task Handle(PrimaryMessageEventArgs e, Func<PrimaryMessageEventArgs, Task<bool>> handle, string who)
            {
                if (await handle(e)) return;
                checks.Check(false, $"{who} has no reply for {e.Message.Name}");
                if (e.Message.ReplyExpected) await e.ReplyAsync(new SecsMessage(e.Message.Stream, 0, false)); // 보낸 쪽이 T3까지 기다리지 않게
            }
            checks.OnPrimary(Equipment, async e =>
            {
                Asked.Enqueue(e.Message);
                if (Before is { } before && await before(e)) return;
                if (answers == null || !answers.TryGetValue(e.Message.Name, out var body)) await Handle(e, Virtual.HandleAsync, "virtual equipment");
                else if (body == null) await Equipment.SendAsync(new SecsMessage(9, 5, false, Item.B(e.Header)));
                else await e.ReplyAsync(new SecsMessage(e.Message.Stream, (byte)(e.Message.Function + 1), false, body));
            });
            checks.OnPrimary(Host, e =>
            {
                Inbox.Enqueue(e.Message);
                if (host?.Invoke(e.Message) is { } reply) return e.ReplyAsync(reply);
                return e.Message.Stream == 9 ? Task.CompletedTask : Handle(e, virtualHost.HandleAsync, "virtual host");
            });
            Equipment.Start();
            Host.Start();
        }

        public HsmsConnection Host { get; }

        public HsmsConnection Equipment { get; }

        public VirtualEquipment Virtual { get; }

        /// <summary>장비가 받은 메시지를 가상 장비보다 먼저 본다. true를 돌려주면 가상 장비는 답하지 않는다.</summary>
        public Func<PrimaryMessageEventArgs, Task<bool>>? Before { get; set; }

        /// <summary>호스트가 받은 1차 메시지 (받은 순서).</summary>
        public ConcurrentQueue<SecsMessage> Inbox { get; } = new();

        /// <summary>장비가 받은 1차 메시지 (받은 순서).</summary>
        public ConcurrentQueue<SecsMessage> Asked { get; } = new();

        /// <summary>장비가 이 메시지를 마지막으로 받았을 때의 본문.</summary>
        public Item? LastBody(string name) => Asked.LastOrDefault(message => message.Name == name)?.Item;

        public async ValueTask DisposeAsync()
        {
            Virtual.Dispose();
            await Host.StopAsync();
            await Equipment.StopAsync();
        }
    }

    private static byte[] Enc(Item item)
    {
        using var output = new MemoryStream();
        item.Encode(output);
        return output.ToArray();
    }

    private static string Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexString(bytes);

    // SEMI E37 프레임: 길이 4 + Session ID 2 + Byte2 + Byte3 + PType(0) + SType + System Bytes 4 + 본문
    private static byte[] Frame(ushort session, byte byte2, byte byte3, byte stype, uint systemBytes, params byte[] body)
    {
        var frame = new byte[14 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)(10 + body.Length));
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4), session);
        frame[6] = byte2;
        frame[7] = byte3;
        frame[9] = stype;
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(10), systemBytes);
        body.CopyTo(frame, 14);
        return frame;
    }

    private static byte[] Response(byte[] request, byte stype) =>
        Frame(BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(4)), 0, 0, stype, BinaryPrimitives.ReadUInt32BigEndian(request.AsSpan(10)));

    private static async Task<byte[]> ReadFrame(Socket socket)
    {
        var length = new byte[4];
        await ReadExactly(socket, length);
        var frame = new byte[4 + BinaryPrimitives.ReadUInt32BigEndian(length)];
        length.CopyTo(frame, 0);
        await ReadExactly(socket, frame.AsMemory(4));
        return frame;
    }

    private static async Task ReadExactly(Socket socket, Memory<byte> buffer)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!buffer.IsEmpty)
        {
            int read = await socket.ReceiveAsync(buffer, SocketFlags.None, timeout.Token);
            if (read == 0) throw new IOException("closed by peer");
            buffer = buffer[read..];
        }
    }

    private static async Task<bool> IsClosed(Socket socket)
    {
        var buffer = new byte[1024];
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            while (await socket.ReceiveAsync(buffer.AsMemory(), SocketFlags.None, timeout.Token) > 0) { }
            return true;
        }
        catch (SocketException) { return true; } // RST도 닫힌 것
        catch (OperationCanceledException) { return false; }
    }

    private static async Task<bool> TimesOut(Task task)
    {
        try { await task; return false; }
        catch (TimeoutException) { return true; }
    }

    private static async Task<bool> WaitUntil(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(5)) return false;
            await Task.Delay(20);
        }
        return true;
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task<Socket> Connect(int port)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        await socket.ConnectAsync(IPAddress.Loopback, port);
        return socket;
    }

    private static Task<Socket> Accept(TcpListener listener) => listener.AcceptSocketAsync().WaitAsync(TimeSpan.FromSeconds(3));
}

internal static class ScenarioStepExtensions
{
    // 검사 코드에서 단계 속성을 이어 쓴다: Wait(...).With(s => s.Timeout = 5)
    public static ScenarioStep With(this ScenarioStep step, Action<ScenarioStep> change)
    {
        change(step);
        return step;
    }
}

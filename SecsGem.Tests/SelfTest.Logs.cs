using System.Text;
using SecsGem.Simulation;
using SecsGem.Simulation.Scenarios;

namespace SecsGem.Tests;

// 통신 로그 읽기와, 로그로 시나리오 만들기
internal sealed partial class Checks
{
    // 이 라이브러리의 로그. 메시지를 말하기만 하는 줄은 메시지가 아니다
    private const string OwnLog = """
        2026-12-28 01:01:06.440 DEBUG [Active 127.0.0.1:5891] NotSelected -> Selected
        2026-12-28 01:01:06.495 DEBUG [Active 127.0.0.1:5891] SEND SystemBytes=2
        S1F13 W
        <L [0]>.
        2026-12-28 01:01:06.499 DEBUG [Active 127.0.0.1:5891] RECV SystemBytes=2
        S1F14
        <L [2]
          <B 0x00>
          <L [2]
            <A "SIM > 1">
            <A "it's 1.0" 0x0D "x">
          >
        >.
        2026-12-28 01:01:06.500 DEBUG 통신 확립 (S1F14 COMMACK 0)
        2026-12-28 01:01:07.321 DEBUG [Active 127.0.0.1:5891] SEND SystemBytes=4
        S1F1 W.
        2026-12-28 01:01:07.330 DEBUG [Active 127.0.0.1:5891] RECV SystemBytes=1
        S1F1 W.
        2026-12-28 01:01:07.331 DEBUG [Active 127.0.0.1:5891] SEND SystemBytes=1
        S1F2
        <L [0]>.
        2026-12-28 01:01:52.322 WARN [Active 127.0.0.1:5891] unexpected reply S1F2 (SystemBytes=4), maybe after T3
        2026-12-28 01:01:53.000 DEBUG [Active 127.0.0.1:5891] SEND SystemBytes=10
        S1F99 W.
        2026-12-28 01:01:53.010 DEBUG [Active 127.0.0.1:5891] RECV SystemBytes=9
        S9F5
        <B 0x00 0x00 0x81 0x63 0x00 0x00 0x00 0x00 0x00 0x0A>.
        """;

    // 줄마다 시각이 붙고, 보낸 쪽과 Stream, Function을 따로 적는 로그
    private const string EveryLineLog = """
        [221530123] EQ>>HOST Stream=6 Function=11 Wbit=1 TxID=0000000258
        [221530123] <L [3]
        [221530123]   <U4 1>
        [221530123]   <U4 1001>
        [221530123]   <L [1]
        [221530123]     < L 2
        [221530123]       <U4, 1 10> /* RPTID <10> */
        [221530123]       <L,2
        [221530123]         <A 5 STATE 'START'>
        [221530123]         <A [2/1] "AB">
        [221530123]       >
        [221530123]     >
        [221530123]   >
        [221530123] >
        [221530130] HOST>>EQ Stream=6 Function=12 Wbit=0 TxID=0000000258
        [221530130] <B 00>
        """;

    // 작은따옴표를 그대로 쓰고, 메시지를 마침표로 끝내는 로그
    private const string SingleQuoteLog = """
        12:00:02.000 INFO --> [0x0000001B] Name:'S2F41'W
            <L [2] 
                <A [5] 'START'>
                <L [2] 
                    <L [2] 
                        <A [5] 'LOTID'>
                        <A [10] 'it's>A'01''>
                    >
                    <L [2] 
                        <A [4] 'FLAG'>
                        <Boolean [2] True False>
                    >
                >
            >
        .
        12:00:02.050 INFO <-- [0x0000001B] Name:'S2F42'
            <L [2] 
                <B [1] 0x04>
                <L [0] >
            >
        .
        12:00:03.000 INFO --> [0x0000001C] Name:'S1F1'W
        .
        12:00:48.000 WARN T3 timeout: [0x0000001C] S1F1 W
        """;

    // 헤더를 한 줄에 따로 적는 로그. 방향은 꺾쇠 하나다
    private const string HeaderLineLog = """
        2026-03-01 10:00:01,000 - communication - INFO - < {device_id:0x0000, stream:06, function:11, p_type:0x00, s_type:0x00, system:0x00000007, require_response:True}
        S6F11 W
          <L [3]
            <U1 1 >
            <U2 1337 >
            <L [1] <L [2] <U4 1000 > <L [3] <BOOLEAN True > <F4 12.5 > <A > > > >
          > .
        2026-03-01 10:00:01,010 - communication - INFO - > {device_id:0x0000, stream:06, function:12, p_type:0x00, s_type:0x00, system:0x00000007, require_response:False}
        S6F12
          <B 0x0 > .
        2026-03-01 10:00:02,000 - communication - INFO - > {device_id:0x0000, stream:01, function:17, p_type:0x00, s_type:0x00, system:0x00000009, require_response:True}
        S1F17 W .
        """;

    // 장비 드라이버의 로그: 시각 뒤가 ':'이고, 이름 뒤에 Primary/Secondary, outgoing/incoming과 tkx(트랜잭션 번호)가 온다. 목록은 개수 뒤에서 바로 닫는다
    private const string DriverLog = """
        23:06:50:166:  [0] S14F1W Primary outgoing len=90  tkx=256 status= status okay or ready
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

        23:06:50:171:  [0] S2F42  Secondary outgoing len=7  tkx=192 status= status okay or ready

        23:06:50:245:  [0] S14F2  Secondary incoming len=229  tkx=256 status= activity detected on secs device (99982/1020)
                      _
                      <L  [2]>
                        <L  [1]>
                          <L  [2]>
                            <A  [12] "STRIP-000001">
                            <L  [1]>
                              <L  [2]>
                                <A  [7] "MapData">
                                <A  [999] "<?xml version="1.0" ?> <MapData xmlns="urn:semi-org:xsd.E142-1.V1005.SubstrateMap"> <Layouts></Layouts> </MapData>">
                        <L  [2]>
                          <U1 [1] 0>
                          <L  [0]>
        """;

    public Task CommLogs()
    {
        // 1차 메시지마다 한 줄: 방향(H>E), 시각, System Bytes, 메시지 => 회신
        static string Row(LogMessage m, ScenarioRole writer) =>
            $"{m.IsFromEquipment(writer) switch { true => "E>H", false => "H>E", _ => "?" }} {m.Time:HH:mm:ss.fff} {m.SystemBytes} {One(m)} => {(m.Reply == null ? "-" : One(m.Reply))}";
        static string One(LogMessage m) => m.Problem.Length > 0 ? $"{m.Message.Name}! {m.Problem}" : string.Join(' ', m.Message.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        CommLog Expect(string name, string text, ScenarioRole? writer, params string[] rows)
        {
            var log = CommLog.Read(new[] { text });
            var guess = CommLog.GuessWriter(log.Primaries.ToList());
            var read = log.Primaries.Select(m => Row(m, guess ?? ScenarioRole.Host)).ToList();
            Check(guess == writer && read.SequenceEqual(rows), $"{name} ({string.Join(" / ", read.Except(rows).Prepend($"written by {guess}"))})");
            return log;
        }

        var own = Expect("this library: direction, time and system bytes from the line above, lines that only mention a message are skipped", OwnLog, ScenarioRole.Host,
            """H>E 01:01:06.495 2 S1F13 W <L [0]>. => S1F14 <L [2] <B 0x00> <L [2] <A "SIM > 1"> <A "it's 1.0" 0x0D "x"> > >.""",
            "H>E 01:01:07.321 4 S1F1 W. => -",
            "E>H 01:01:07.330 1 S1F1 W. => S1F2 <L [0]>.",
            "H>E 01:01:53.000 10 S1F99 W. => S9F5 <B 0x00 0x00 0x81 0x63 0x00 0x00 0x00 0x00 0x00 0x0A>.");
        Check(own is { MessageCount: 7, LoneReplies: 0 } && own.Primaries[1] is { Line: 16, Connection: "Active 127.0.0.1:5891" }, $"line numbers and the connection ({own.MessageCount}, {own.LoneReplies}, line {own.Primaries[1].Line}, {own.Primaries[1].Connection})");
        Expect("a time on every line, EQ>>HOST, Stream=6 Function=11, <L,2, names and comments", EveryLineLog, null,
            """E>H 22:15:30.123 258 S6F11 W <L [3] <U4 1> <U4 1001> <L [1] <L [2] <U4 10> <L [2] <A "START"> <A "AB"> > > > >. => S6F12 <B 0x00>.""");
        Expect("single quotes written as they are, an arrow, [0x..]", SingleQuoteLog, ScenarioRole.Host,
            """H>E 12:00:02.000 1B S2F41 W <L [2] <A "START"> <L [2] <L [2] <A "LOTID"> <A "it's>A'01'"> > <L [2] <A "FLAG"> <BOOLEAN T F> > > >. => S2F42 <L [2] <B 0x04> <L [0]> >.""",
            "H>E 12:00:03.000 1C S1F1 W. => -");
        Expect("the header on a line of its own, > and < as directions", HeaderLineLog, ScenarioRole.Host,
            """E>H 10:00:01.000 7 S6F11 W <L [3] <U1 1> <U2 1337> <L [1] <L [2] <U4 1000> <L [3] <BOOLEAN T> <F4 12.5> <A ""> > > > >. => S6F12 <B 0x00>.""",
            "H>E 10:00:02.000 9 S1F17 W. => -");
        Expect("one line each, no quotes, hex without 0x, other format names, W in brackets", """
            20260701 080001200 RECV S06F11 (W) SysByte=0000001F <LIST [2] <ASCII HELLO WORLD> <LIST <INT2 -5> <B 0A 81> <UINT4 1, 2, 3> <FLOAT8,8 1E-3>>>
            20260701080001250 SEND S6,F12 SysByte=1F <BINARY 0>
            """, ScenarioRole.Host,
            """E>H 08:00:01.200 1F S6F11 W <L [2] <A "HELLO WORLD"> <L [4] <I2 -5> <B 0x0A 0x81> <U4 1 2 3> <F8 0.001> > >. => S6F12 <B 0x00>.""");
        Expect("a body cut off, an XML body and an unknown format are told, and the next message is still read", """
            10:00:01 SEND S1F3 W <L [2] <U4 1>
            10:00:02 SEND S1F11 W <L><U4>1</U4></L>
            10:00:03 SEND S1F13 W <L <X9 1>>
            10:00:04 SEND S7F5 W <A 'PP001>
            10:00:05 SEND S2F41 W <L <A "START"> <L>>
            """, ScenarioRole.Host,
            "H>E 10:00:01.000  S1F3! 본문이 중간에 끊겼습니다 => -", "H>E 10:00:02.000  S1F11! SML 본문이 아닙니다 => -", "H>E 10:00:03.000  S1F13! 모르는 항목 형식 'X9' => -",
            "H>E 10:00:04.000  S7F5! 닫는 따옴표가 없습니다 => -", """H>E 10:00:05.000  S2F41 W <L [2] <A "START"> <L [0]> >. => -""");
        Expect("another name in the rest of the line only explains the message", """
            10:00:01 SEND S1F1 W (reply S1F2)
            10:00:02 SEND S1F3 W <L <X9 1>>, then S1F4 W
            10:00:03 SEND S1F5 W
            """, ScenarioRole.Host,
            "H>E 10:00:01.000  S1F1 W. => -", "H>E 10:00:02.000  S1F3! 모르는 항목 형식 'X9' => -", "H>E 10:00:03.000  S1F5 W. => -");
        Expect("without system bytes the oldest one is answered, unless it is older than any T3, and W is known from the reply", """
            10:00:00 SEND S1F3 <L <U4 1>>
            10:05:00 SEND S1F3 <L <U4 2>>
            10:05:01 SEND S1F3 <L <U4 3>>
            10:05:02 RECV S1F4 <L <U1 2>>
            10:05:03 RECV S1F0
            10:05:04 RECV S6F12 <B 0>
            """, ScenarioRole.Host,
            "H>E 10:00:00.000  S1F3 <L [1] <U4 1> >. => -", "H>E 10:05:00.000  S1F3 W <L [1] <U4 2> >. => S1F4 <L [1] <U1 2> >.", "H>E 10:05:01.000  S1F3 W <L [1] <U4 3> >. => S1F0.");
        Expect("without a direction the message tells who sent it, if only one side sends it", """
            S2F41 W <L <A "START"> <L>>
            S6F11 W <L <U4 1> <U4 2> <L>>
            S1F13 W <L <A "EQP"> <A "1">>
            S7F5 W <A "PP001">
            """, null,
            """H>E   S2F41 W <L [2] <A "START"> <L [0]> >. => -""", "E>H   S6F11 W <L [3] <U4 1> <U4 2> <L [0]> >. => -", """E>H   S1F13 W <L [2] <A "EQP"> <A "1"> >. => -""", """?   S7F5 W <A "PP001">. => -""");

        var driver = Expect("a driver log: lists closed after their count, the transaction number tkx, an XML text with its quotes", DriverLog, ScenarioRole.Equipment,
            """E>H 23:06:50.166 256 S14F1 W <L [5] <A ""> <A "StripMap"> <L [1] <A "STRIP-000001"> > <L [1] <L [3] <A "SubstrateType"> <A "Strip"> <U1 0> > > <L [1] <A "MapData"> > >. => """
            + """S14F2 <L [2] <L [1] <L [2] <A "STRIP-000001"> <L [1] <L [2] <A "MapData"> <A [114] "<?xml version="1.0" ?> <MapData xmlns="urn:semi-org:xsd.E142-1.V1005.SubstrateMap"> <Layouts></Layouts> </MapData>"> > > > > <L [2] <U1 0> <L [0]> > >.""");
        Check(driver is { MessageCount: 3, LoneReplies: 1 }, $"a message whose body is not in the log ({driver.MessageCount}, {driver.LoneReplies})");
        var parts = DriverLog.Split("\n\n").Select(part => part.Trim('\r', '\n')).ToArray();
        Check(CommLog.ReadMessage(parts[0]).ToString() == SecsMessage.Parse(ClosedLists).ToString() && CommLog.ReadMessage(parts[^1]) is { Name: "S14F2", ReplyExpected: false, Item.Count: 2 }
              && CommLog.ReadMessage(parts[0][parts[0].IndexOf("S14F1W", StringComparison.Ordinal)..]).ReplyExpected && CommLog.ReadMessage("S1F1 W") is { Name: "S1F1", ReplyExpected: true },
              "one entry copied from a log is read as a message, with or without its time");
        foreach (var text in new[] { "S1F3 V <L>", "S1F3 W <L <U4 1>> and more", "nothing", "10:00:01 SEND S1F3 W <L <X9 1>>" })
            Throws<FormatException>(() => CommLog.ReadMessage(text), $"but a mistake in typed SML is told: {text}");

        var korean = CommLog.Read(new[] { "S5F1 W <L <B 0x81> <U4 7> <A [6] '정상'>>\nS5F1 W <L <B 0x81> <U4 7> <A [4] '정상'>>\n１０:00:00 S10F1 W <L <B 0> <C2 \"정상\">>" }).Primaries.Select(m => m.Message.Item![m.Message.Item!.Count - 1]).ToList();
        Check(korean.Count == 3 && Hex(Enc(korean[0])) == "4106ECA095EC8381" && Hex(Enc(korean[1])) == "4104C1A4BBF3" && korean[2].GetString() == "정상", "Korean in <A> becomes the bytes the length tells, UTF-8 or CP949");
        var files = CommLog.Read(new[] { "2026-01-02 00:00:01 RECV S6F12 <B 0>", "2026-01-01 23:59:59 SEND S6F11 W <L <U4 1> <U4 2> <L>>" });
        Check(files.Primaries is [{ Reply: not null }], "several files are put in the order of their times");
        Check(CommLog.Read(new[] { "", "nothing here\n<L>\n" }) is { MessageCount: 0 }, "a file without messages");
        return Task.CompletedTask;
    }

    public async Task LogScenarios()
    {
        // 가상 장비와 한 번 주고받으며 Host 쪽 로그를 쓴다
        var text = new StringBuilder();
        await using (var pair = new ScenarioPair(this))
        {
            int id = 0;
            var events = new List<uint>();
            void Write(bool sent, SecsMessage message, int number) => text.Append($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} DEBUG [Active 127.0.0.1:5000] {(sent ? "SEND" : "RECV")} SystemBytes={number}\n{message}\n");
            pair.Host.PrimaryMessageReceived += (_, e) =>
            {
                if (e.Message.Name != "S6F11") return;
                lock (text)
                {
                    Write(false, e.Message, ++id);
                    Write(true, SecsMessage.Parse("S6F12 <B 0>"), id);
                    events.Add(e.Message.Item![1].GetValue<uint>());
                }
            };
            Check(await WaitUntil(() => pair.Virtual.IsCommunicating), "connected");
            foreach (var sml in new[]
            {
                "S1F13 W <L>", "S1F23 W <L>", "S2F33 W <L <U4 1> <L <L <U4 1> <L <U4 3> <U4 4> <U4 8>>>>>", "S2F35 W <L <U4 1> <L <L <U4 310> <L <U4 1>>> <L <U4 315> <L <U4 1>>>>>",
                "S2F37 W <L <BOOLEAN T> <L>>", "S2F15 W <L <L <U4 203> <U4 1>>>", "S2F41 W <L <A \"FLY\"> <L>>", "S2F41 W <L <A \"PP-SELECT\"> <L <L <A \"PPID\"> <A \"PP002\">>>>",
                "S2F41 W <L <A \"START\"> <L <L <A \"LOTID\"> <A \"LOT-001\">> <L <A \"PPID\"> <A \"PP002\">>>>",
            })
            {
                var message = SecsMessage.Parse(sml);
                int number;
                lock (text) Write(true, message, number = ++id);
                var reply = await pair.Host.SendAsync(message);
                lock (text) Write(false, reply!, number);
            }
            Check(await WaitUntil(() => { lock (text) return events.Contains(315); }), $"the lot is processed ({string.Join(", ", events)})");
        }
        var log = CommLog.Read(new[] { text.ToString() });
        var host = Make(log, ScenarioRole.Host);
        var equipment = Make(log, ScenarioRole.Equipment);
        Check(ScenarioCheck.Problems(host.Scenario, host.Find).Count == 0 && ScenarioCheck.Problems(equipment.Scenario, equipment.Find).Count == 0, "both sides of the log become scenarios with nothing to correct");
        Check(Steps(host.Scenario).EndsWith(" | S2F41 PP-SELECT | S2F42 {1} == 0 or {1} == 4 | S2F41 START | S2F42 {1} == 0 or {1} == 4 | S6F11 {2} == 320 | S6F11 {2} == 310 and {3.1.2.2} == {PPID} | S6F11 {2} == 315 and {3.1.2.2} == {PPID} | End")
              && string.Join(", ", host.Scenario.Variables) == "PPID = PP002, LOTID = LOT-001" && host.Scenario.Steps[^2].Title == "CEID 315 ProcessCompleted",
              $"the host sends its commands with the lot and the recipe as variables, and waits for the events ({Steps(host.Scenario)})");
        Check(Steps(equipment.Scenario).EndsWith(" | S2F41 {1} == START and {2.2.2} == {PPID} set LOTID = {2.1.2} | S2F42 HCACK 4 | S6F11 320 PPSelected | S6F12 {0} == 0 | S6F11 310 ProcessStarted | S6F12 {0} == 0 | S6F11 315 ProcessCompleted | S6F12 {0} == 0 | End")
              && equipment.Scenario.Steps[0] is { Expect: "S1F23", Timeout: 0 } && equipment.Scenario.Steps[2].Timeout is >= 30 and <= 60 && equipment.Find("S6F11 315 ProcessCompleted")!.Body!.Items[2].Items[0].Items[1].Items[1].Value == "{PPID}",
              $"the equipment waits for the commands, keeps their values and answers as in the log ({Steps(equipment.Scenario)})");
        Check(!log.Primaries.Any(m => m.Message.Name == "S2F41" && ScenarioText.ValueText(m.Message.Item![0]) == "FLY" && LogScenario.Doubt(m, ScenarioRole.Host, ScenarioRole.Host) != "HCACK 1 (없는 명령)") && !Steps(host.Scenario).Contains("FLY"), "a refused command is left out");

        await using (var pair = new ScenarioPair(this))
        {
            Check(await WaitUntil(() => pair.Virtual.IsCommunicating), "connected");
            var inputs = new[] { Var("PPID", "PP001"), Var("LOTID", "LOT-777") };
            var run = await pair.RunHost(host.Scenario, host.Find, inputs);
            Check(run.Outcome == RunOutcome.Passed && run.Last("15")!.Message.Contains("LOT-777"), $"the host scenario passes on the virtual equipment, with another lot and recipe ({run.Summary})");
            var changed = Enumerable.Range(0, run.Steps.Count - 1).SelectMany(i => ScenarioText.Differences(Body(host.Record.Steps[i]), Body(run.Steps[i])).Select(d => $"{run.Steps[i].StepId}:{d.Path}")).ToList();
            Check(host.Record.Outcome == RunOutcome.Logged && host.Record.Steps.Select(s => s.StepId).SequenceEqual(run.Steps.Select(s => s.StepId)) && changed.Contains("15:2.1.2") && changed.Contains("19:3.1.2.2") && !changed.Contains("19:2"),
                  $"the log, kept as a run, tells item by item what is different ({string.Join(", ", changed)})");

            var both = pair.RunEquipment(equipment.Scenario, equipment.Find);
            run = await pair.RunHost(host.Scenario, host.Find, inputs);
            Check(run.Outcome == RunOutcome.Passed && (await both).Outcome == RunOutcome.Passed, $"the two sides made from one log work with each other ({run.Summary} / {(await both).Summary})");
            Check(both.Result.Variables.Exists(v => v is { Variable: "LOTID", Value: "LOT-777" }) && run.Last("19")!.Message.Contains("PP001"), "the equipment side reports the recipe that the host commanded");
        }

        var other = CommLog.Read(new[] { """
            10:00:00 SEND S2F41 W <L <A "START"> <L <L <A "LOTID"> <A "LOT-001">> <L <A "QTY"> <U4 25>>>>
            10:00:01 RECV S2F42 <L <B 4> <L>>
            10:00:11 RECV S6F11 W <L <U4 1> <U4 100> <L <L <U4 1> <L <A "LOT-001"> <U4 25>>>>>
            10:00:11 SEND S6F12 <B 1>
            10:01:11 RECV S6F11 W <L <U4 1> <U4 101> <L>>
            10:01:11 SEND S6F12 <B 0>
            10:01:12 RECV S5F1 W <L <B 0x81> <U4 7> <A "HOT">>
            10:01:12 SEND S5F2 <B 0>
            10:01:13 RECV S2F17 W
            10:01:13 SEND S2F18 <A "2026010110011300">
            10:01:14 SEND S2F41 W <L <A "START"> <L <L <A "LOTID"> <A "LOT-002">> <L <A "QTY"> <U4 25>>>>
            10:01:15 RECV S2F42 <L <B 0> <L>>
            10:01:16 SEND S1F99 W
            10:01:17 RECV S9F5 <B 0x00 0x00 0x81 0x63 0x00 0x00 0x00 0x00 0x00 0x0A>
            10:01:18 SEND S2F31 W <A "2026010110011800">
            10:01:18 RECV S2F32 <B 0>
            10:01:19 SEND S1F3 W <L>
            """ });
        string Doubts(ScenarioRole role) => string.Join(", ", other.Primaries.Select(m => LogScenario.Doubt(m, role, ScenarioRole.Host)).Where(d => d.Length > 0));
        Check(Doubts(ScenarioRole.Host) == "ACKC6 1 (오류, 받지 않음), 알람, 연결할 때 오는 메시지, S9F5 (모르는 Function), 시계를 로그의 시각으로 맞춤, 회신 없음"
              && Doubts(ScenarioRole.Equipment) == "ACKC6 1 (오류, 받지 않음), S9F5 (모르는 Function), 회신 없음",
              $"what does not belong to the normal flow is left out, with the reason ({Doubts(ScenarioRole.Host)} / {Doubts(ScenarioRole.Equipment)})");
        var all = new LogScenario("all", ScenarioRole.Host, ScenarioRole.Host, other.Primaries, DefaultAnswer, other.EventNames, new DateTime(2026, 1, 2));
        Check(Steps(all.Scenario) == "S2F41 START | S2F42 {1} == 0 or {1} == 4 | S6F11 {2} == 100 and {3.1.2.1} == {LOTID} | S6F12 ACKC6 1 | S6F11 {2} == 101 | S6F12 ACKC6 0"
              + " | S5F1 {2} == 7 and {1} == 129 | S2F17 | S2F41 START (2) | S2F42 {1} == 0 or {1} == 4 | S1F99 | S9F5 | S2F31 | S2F32 {0} == 0 | S1F3 | S1F4 | End"
              && string.Join(", ", all.Scenario.Variables) == "LOTID = LOT-001, QTY = 25, LOTID2 = LOT-002" && ScenarioCheck.Problems(all.Scenario, all.Find).Count == 0,
              $"a reply unlike the automatic one makes the scenario answer all of that message, and another lot gets a variable of its own ({Steps(all.Scenario)}; {string.Join(", ", all.Scenario.Variables)})");
        Check(all.Scenario.Steps[2].Timeout == 50 && all.Scenario.Steps[4].Timeout == 150 && all.Record.Started == new DateTime(2026, 1, 2, 10, 0, 0) && all.Record.Seconds == 79 && all.Record.Last("16") == null,
              $"time limits come from the times of the log ({all.Scenario.Steps[2].Timeout}, {all.Scenario.Steps[4].Timeout}, {all.Record.Started:yyyy-MM-dd HH:mm:ss}, {all.Record.Seconds}s)");

        var odd = CommLog.Read(new[] { """
            10:00:00 SEND S2F41 W <A "START">
            10:00:01 RECV S2F42 <L <B> <L>>
            10:00:02 RECV S5F1 W <L <B> <U4 7> <A "HOT">>
            10:00:02 SEND S5F2 <B 0>
            10:00:03 RECV S1F13 W <L <A "EQP"> <A "1">>
            10:00:03 SEND S1F14 <L <B 0> <L>>
            """ });
        var sides = Enum.GetValues<ScenarioRole>().Select(role => new LogScenario("odd", role, ScenarioRole.Host, odd.Primaries, DefaultAnswer, odd.EventNames, default)).ToList();
        Check(sides.TrueForAll(side => ScenarioCheck.Problems(side.Scenario, side.Find).Count == 0) && Steps(sides[0].Scenario) == "S2F41 START | S2F42 | S5F1 {2} == 7 | S1F13 | S1F14 COMMACK 0 | End",
              $"bodies unlike the standard and empty codes leave nothing to correct ({string.Join(" / ", sides.Select(side => Steps(side.Scenario)))})");

        static Item? Body(StepResult step) => step.Message.Length == 0 ? null : SecsMessage.Parse(step.Message).Item;
        static string Steps(Scenario scenario) => string.Join(" | ", scenario.Steps.Select(s => string.Join(" ", new[]
        {
            s.Kind == StepKind.End ? "End" : s.Message + s.Expect, string.Join(s.Any ? " or " : " and ", s.Conditions), s.Set.Count > 0 ? "set " + string.Join(", ", s.Set) : "",
        }.Where(part => part.Length > 0))));
    }

    private static SecsMessage DefaultAnswer(SecsMessage message) => message.Name switch
    {
        "S6F11" => SecsMessage.Parse("S6F12 <B 0>"),
        "S5F1" => SecsMessage.Parse("S5F2 <B 0>"),
        _ => new SecsMessage(message.Stream, 0, false),
    };

    // 기본으로 고르는 메시지로 만든다
    private static LogScenario Make(CommLog log, ScenarioRole role)
    {
        var writer = CommLog.GuessWriter(log.Primaries) ?? ScenarioRole.Host;
        return new LogScenario("made", role, writer, log.Primaries.Where(m => LogScenario.Doubt(m, role, writer).Length == 0).ToList(), DefaultAnswer, log.EventNames, new DateTime(2026, 1, 2));
    }
}

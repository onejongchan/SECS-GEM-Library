using SecsGem.Simulation;
using SecsGem.Simulation.Lots;
using SecsGem.Simulation.Scenarios;
using static SecsGem.Item;

namespace SecsGem.Tests;

// 표로 적은 가상 장비: 점검, 가져오기, 명령의 단계, Control State, 도는 중에 고치기
internal sealed partial class Checks
{
    public Task EquipmentModels()
    {
        foreach (var (name, model) in new[] { ("simulator", EquipmentModel.Simulator()), ("sample", EquipmentModel.Sample()), ("blank", EquipmentModel.Blank()) })
            Check(model.Problems().Count == 0 && ScenarioJson.Serialize(ScenarioJson.Clone(model)) == ScenarioJson.Serialize(model), $"the {name} equipment has nothing to correct and survives saving ({string.Join(" / ", model.Problems())})");

        // 고칠 것을 어디의 무엇인지와 함께 알려 준다
        string Wrong(Action<EquipmentModel> change)
        {
            var model = EquipmentModel.Sample();
            change(model);
            return string.Join(" / ", model.Problems());
        }
        VariableModel Vid(EquipmentModel model, uint vid) => model.Variables.Find(v => v.Vid == vid)!;
        var expected = new (string What, Action<EquipmentModel> Change, string Problem)[]
        {
            ("two variables with one number", m => m.Variables.Add(new() { Vid = 9 }), "VID 9: 여러 번 있습니다"),
            ("a value of another format", m => Vid(m, 10).Value = "x", "VID 10: 'x'은(는) U4 값이 아닙니다"),
            ("Korean text in A", m => Vid(m, 111).Value = "가", "VID 111: A에는 1바이트 글자만 넣을 수 있습니다 (한글은 C2)"),
            ("a list that is not SML", m => (Vid(m, 10).Format, Vid(m, 10).Value) = (SecsFormat.L, "1 2"), "VID 10: '1 2': 형식이 L이면 <L <U4 1>>처럼 SML로 씁니다"),
            ("an EC outside of its limits", m => Vid(m, 203).Value = "9999", "VID 203: 9999이(가) 최소와 최대 사이에 없습니다"),
            ("a limit that is not a number", m => Vid(m, 203).Max = "many", "VID 203: 'many'은(는) U4 값이 아닙니다"),
            ("a value that follows nothing", m => Vid(m, 8).Of = 999, "VID 8: 어느 변수의 값인지 VID를 넣으세요"),
            ("a clock that is a number", m => Vid(m, 1).Format = SecsFormat.U4, "VID 1: 이 쓰임의 형식은 A입니다"),
            ("two variables that hold the chosen recipe", m => m.Variables.Add(new() { Vid = 13, Use = VariableUse.PPExecName }), "VID 4, 13: 쓰임이 같은 변수가 여러 개입니다"),
            ("a report with an unknown VID", m => m.Reports[0].Vids = "110, 999", "RPTID 101: 표에 없는 VID 999"),
            ("an event of an unknown alarm", m => m.Events.Find(e => e.Ceid == 330)!.Of = 9, "CEID 330: 표에 없는 ALID 9"),
            ("an event that watches the clock", m => (m.Events[0].When, m.Events[0].Of) = (EventTrigger.ValueChanged, 1), "CEID 8: VID 1은(는) 읽을 때마다 만드는 값이라 바뀌는 때를 알 수 없습니다"),
            ("a step for an unknown event", m => m.Commands[1].Steps[1].Target = 999, "RCMD PAUSE: 2단계: 표에 없는 CEID 999"),
            ("a step that sets the clock", m => m.Commands[1].Steps[0].Target = 1, "RCMD PAUSE: 1단계: VID 1은(는) 스스로 채우는 값이라 넣을 수 없습니다"),
            ("a name that is neither a parameter nor a variable", m => m.Commands[0].Steps[0].Value = "{LOT}", "RCMD START: 1단계: {LOT}이라는 CPNAME이나 변수가 없습니다"),
            ("an endless loop that never waits", m => m.Commands[1].Steps.Add(new() { Action = EquipmentAction.Repeat, Target = 1 }), "RCMD PAUSE: 3단계: 끝없이 되풀이하려면 그 사이에 기다리는 단계가 있어야 합니다"),
            ("a message that is a reply", m => m.Commands[1].Steps.Add(new() { Action = EquipmentAction.Send, Value = "S14F2 <L>" }), "RCMD PAUSE: 3단계: F2은(는) 회신입니다. 1차 메시지를 넣으세요"),
            ("a message with a mistake", m => m.Commands[0].Steps.Insert(0, new() { Action = EquipmentAction.Send, Value = "S14F1 W <L <A \"{LOTID}\"> <U4 {8:0}> <X 1>>" }), "RCMD START: 1단계: SML line 1, column 38: "),
            ("an item of a reply without the message before it", m => m.Commands[1].Steps[0].Value = "{2.1}", "RCMD PAUSE: 1단계: {2.1}: 앞에 메시지를 보내는 단계가 없습니다"),
            ("a recipe in a format E5 does not allow", m => m.Recipes[0].Body = "<L>", "PPID PP001: PPBODY must be B, A, I or U, not L"),
            ("a reply that does not fit", m => m.Replies.Add(new() { Message = "S3F17", Reply = "S3F20 <L>" }), "S3F17의 회신은 S3F18, S3F0이나 S9입니다 (S3F20)"),
            ("an ID format that is too small", m => m.IdFormat = SecsFormat.U1, "ID 형식 U1: 310은(는) U1에 들어가지 않는 번호입니다"),
        };
        foreach (var (what, change, problem) in expected)
        {
            string found = Wrong(change);
            Check(found.StartsWith(problem), $"{what} is told ({found})");
        }

        // 고객사 사양서의 표를 그대로 넣는다
        var made = EquipmentModel.Blank();
        int count = made.Add(IdList.Parse("SVID\tSVNAME\tFormat\tUnit\tValue\n1\tClock\tASCII\t\t\n0010\tLot ID\tA[20]\t\tL1\n11\tTemp\tFLOAT\tdegC\t25.5\n12\tPrevious Process\t\t\t3\n13\tEvents Enabled\tLIST\t\t<L>\n11\tTemperature\t\t\t"));
        string Row(uint vid) => Vid(made, vid) is var v ? $"{v.Kind} {v.Name} {v.Format} {v.Units} {v.Value} {v.Use}" : "";
        Check(count == 6 && made.Variables.Count == 6 && Row(10) == "SV Lot ID A  L1 None" && Row(11) == "SV Temperature F4 degC 25.5 None" && Row(12) == "SV Previous Process U4  3 None" && Row(13) == "SV Events Enabled L   EventsEnabled",
              $"a table of a specification becomes variables: formats by their other names, unknown ones by the value, E30 names with their use ({Row(10)} | {Row(11)} | {Row(12)} | {Row(13)})");
        made.Add(IdList.Parse("구분,ID,이름,단위,형식,값,최소,최대,기본값,딸린 VID\nEC,100,Speed,rpm,U4,10,1,50,5,\nCE,7,Lot End,,,,,,,\"10, 11\"\n알람,3,Door,,,해제,,,,\nEC,100,,,,20,,,,"));
        Check(made.Problems().Count == 0 && Vid(made, 100) is { Name: "Speed", Units: "rpm", Value: "20", Min: "1", Max: "50", Default: "5", Format: SecsFormat.U4 } && made.Events.Single() is { Ceid: 7, Vids: "10, 11" } && made.Alarms.Single() is { Alid: 3, Text: "Door" },
              $"and so does the list the host exported; a second row changes only what it gives ({string.Join(" / ", made.Problems())})");

        // 장비 구성의 장비를 대신한다
        var line = LineTemplates.SawVision();
        foreach (var setting in line.Equipments)
        {
            var model = EquipmentModel.From(setting, line);
            Check(model.Problems().Count == 0 && model.Link.Mode != setting.Link.Mode && model.Link.Port == setting.Link.Port && model.Variables.Count == setting.Variables.Count && model.Commands.Count > 0,
                  $"{setting.Name} of a line setup becomes an equipment that connects the other way round ({string.Join(" / ", model.Problems())})");
        }
        return Task.CompletedTask;
    }

    public async Task EquipmentRuns()
    {
        await ControlStates();
        await CommandSteps();
        await ChangesWhileRunning();

        // 견본 장비로 기본 점검
        await using var pair = new ScenarioPair(this, EquipmentModel.Sample());
        Check(await WaitUntil(() => pair.Virtual.IsCommunicating), "the sample equipment is connected");
        var messages = GemCheck.Messages().ToDictionary(message => message.Name);
        var scenarios = GemCheck.Scenarios().ToDictionary(scenario => scenario.Name);
        var record = new SuiteRecord();
        await GemCheck.Suite().RunAsync(record, scenarios.GetValueOrDefault, (scenario, inputs) => pair.RunHost(scenario, messages.GetValueOrDefault, inputs), _ => { }, default);
        Check(record.Outcome == RunOutcome.Passed, $"the sample equipment passes the basic GEM check ({string.Join(" / ", record.Results.Where(r => r.Outcome != RunOutcome.Passed).Select(r => $"{r.Scenario}: {r.Summary}"))})");
    }

    private static async Task<string> AskText(Gem gem, string sml)
    {
        try { return await gem.Host.SendAsync(SecsMessage.Parse(sml)) is { } reply ? $"{reply.Name} {(reply.Item == null ? "" : ScenarioText.ValueText(reply.Item))}".Trim() : ""; }
        catch (SecsException ex) when (ex.ErrorReport != null) { return ex.ErrorReport.Name; }
    }

    // 받은 이벤트: "CEID 값 값..."
    private static string[] EventsOf(Gem gem) => gem.Inbox.Where(m => m.Name == "S6F11")
        .Select(m => string.Join(" ", m.Item![2].Items.SelectMany(report => report[1].Items).Select(ScenarioText.ValueText).Prepend($"{m.Item[1].GetValue<uint>()}"))).ToArray();

    // E30의 통신 확립과 Control State
    private async Task ControlStates()
    {
        var model = EquipmentModel.Blank();
        (model.Name, model.Start) = ("EQP", ControlState.AttemptOnline);
        model.Variables.Add(new() { Kind = IdKind.EC, Vid = 3, Name = "Retry", Format = SecsFormat.U2, Value = "1", Use = VariableUse.EstablishCommunicationsTimeout });
        model.Variables.Add(new() { Vid = 4, Name = "Before", Format = SecsFormat.U1, Use = VariableUse.PreviousValue, Of = 2 });
        model.Reports.Add(new() { Rptid = 1, Vids = "2, 4" });
        model.Events = new()
        {
            new() { Ceid = 1, When = EventTrigger.EquipmentOffline, Rptids = "1" }, new() { Ceid = 2, When = EventTrigger.OnlineLocal, Rptids = "1" }, new() { Ceid = 3, When = EventTrigger.OnlineRemote, Rptids = "1" },
            new() { Ceid = 4, When = EventTrigger.HostOffline, Rptids = "1" }, new() { Ceid = 5, When = EventTrigger.ValueChanged, Of = 2, Off = true },
        };
        model.Commands.Add(new() { Name = "GO" });
        int asked = 0;
        bool refuses = false;
        await using var gem = new Gem(this, null, model, m => m.Name switch
        {
            "S1F13" when ++asked < 2 => new SecsMessage(1, 14, false, L(B(1), L())), // 처음은 거절
            "S1F1" when refuses => new SecsMessage(1, 0, false),
            _ => null,
        });
        Check(await WaitUntil(() => asked == 1) && await AskText(gem, "S1F3 W <L>") == "S1F0" && gem.Virtual.Control == ControlState.AttemptOnline, "before communications are established everything but S1F13 is aborted, and going ON-LINE waits");
        Check(await WaitUntil(() => gem.Virtual.IsOnline) && asked == 2, "S1F13 is sent again after the EC's seconds, then S1F1 brings the equipment ON-LINE");
        gem.Virtual.IsRemote = false;
        Check(await AskText(gem, "S2F41 W <L <A \"GO\"> <L>>") == "S2F42 <L [2] <B 0x02> <L [0]> >", "remote commands are refused with HCACK 2 while LOCAL");
        gem.Virtual.GoOffline();
        Check(await AskText(gem, "S1F3 W <L>") == "S1F0" && await AskText(gem, "S1F17 W") == "S1F18 1", "the operator's OFF-LINE cannot be undone by the host (ONLACK 1)");
        refuses = true;
        gem.Virtual.GoOnline();
        Check(await WaitUntil(() => gem.Virtual.Control == ControlState.EquipmentOffline), "S1F0 to S1F1 -> EQUIPMENT OFF-LINE again");
        refuses = false;
        gem.Virtual.GoOnline();
        await WaitUntil(() => gem.Virtual.IsOnline);
        gem.Virtual.IsRemote = true;
        Check(await AskText(gem, "S1F17 W") == "S1F18 2" && await AskText(gem, "S1F15 W") == "S1F16 0" && await AskText(gem, "S1F17 W") == "S1F18 0", "S1F17 when ON-LINE -> 2, S1F15 -> HOST OFF-LINE, from where S1F17 -> 0");
        await WaitUntil(() => EventsOf(gem).Length == 7);
        string events = string.Join(" | ", EventsOf(gem));
        Check(events == "3 5 2 | 2 4 5 | 1 1 4 | 2 4 2 | 3 5 4 | 4 3 5 | 3 5 3", $"every control state has its event, the one for leaving ON-LINE too, with the state before it ({events})");
    }

    // 명령의 단계, 파라미터, 정해진 HCACK과 회신
    private async Task CommandSteps()
    {
        static EquipmentStep Step(EquipmentAction action, uint target = 0, string value = "") => new() { Action = action, Target = target, Value = value };
        var model = EquipmentModel.Blank();
        model.IdFormat = SecsFormat.U2;
        model.Variables.AddRange(new VariableModel[]
        {
            new() { Vid = 10, Name = "Lot" }, new() { Vid = 11, Name = "Count", Format = SecsFormat.U2 }, new() { Vid = 12, Name = "Width", Format = SecsFormat.F4, Value = "1.5" }, new() { Vid = 13, Name = "온도", Format = SecsFormat.I2, Value = "20", Swing = 2 },
        });
        model.Reports.Add(new() { Rptid = 1, Vids = "10, 11" });
        model.Reports.Add(new() { Rptid = 2, Vids = "12" });
        model.Events = new() { new() { Ceid = 20, Rptids = "1" }, new() { Ceid = 21, Rptids = "2, 1" }, new() { Ceid = 22, When = EventTrigger.ValueChanged, Of = 12 }, new() { Ceid = 23, When = EventTrigger.AlarmSet, Of = 7 }, new() { Ceid = 24, When = EventTrigger.AlarmSet } };
        model.Alarms = new() { new() { Alid = 7, Text = "Blade", Category = 4 }, new() { Alid = 8, Text = "Water", Category = 4 } };
        model.Commands = new()
        {
            new()
            {
                Name = "CUT", Params = "LOTID, COUNT", Effect = CommandEffect.Start,
                Steps =
                {
                    Step(EquipmentAction.Set, 10, "{LOTID}"), Step(EquipmentAction.Set, 11, "0"),
                    Step(EquipmentAction.Set, 11, "={Count}+1"), Step(EquipmentAction.Report, 20), Step(EquipmentAction.Repeat, 3, "2"), Step(EquipmentAction.Repeat, 3, "{COUNT}"),
                    Step(EquipmentAction.Wait, 0, "0.1"), Step(EquipmentAction.Set, 12, "=({12:0.0}+0.5)*2"), Step(EquipmentAction.Report, 21),
                },
            },
            new() { Name = "ALARM", Steps = { Step(EquipmentAction.SetAlarm, 7), Step(EquipmentAction.SetAlarm, 8), Step(EquipmentAction.ClearAlarm, 7) } },
            new() { Name = "BUSY", Hcack = "6", Steps = { Step(EquipmentAction.Report, 20) } },
            new() { Name = "SPIN", Steps = { Step(EquipmentAction.Set, 11, "={11}+1"), Step(EquipmentAction.Repeat, 1, "100000") } },
            new()
            {
                Name = "MAP", Params = "STRIP",
                Steps =
                {
                    Step(EquipmentAction.Send, 0, """S14F1 W <L <A ""> <A "StripMap"> <L <A "{STRIP}">> <L> <L <A "MapData">>>"""),
                    Step(EquipmentAction.Set, 10, "{1.1.2.1.2.Id}"), Step(EquipmentAction.Set, 11, "{1.1.2.1.2.Good}"), Step(EquipmentAction.Set, 12, "={2.1:0}+1"), Step(EquipmentAction.Report, 20),
                },
            },
            new() { Name = "BAD", Steps = { Step(EquipmentAction.Set, 11, "{X}{12}"), Step(EquipmentAction.Report, 20) } },
        };
        model.Replies = new()
        {
            new() { Message = "S3F17", Reply = "S3F18 <L <U1 0> <L>>" }, new() { Off = true, Message = "S1F3" }, new() { Message = "S7F19", Reply = "S9F7", Delay = 0.1 }, new() { Message = "S2F25" },
        };
        Check(model.Problems().Count == 0, $"an equipment with commands of several steps has nothing to correct ({string.Join(" / ", model.Problems())})");
        await using var gem = new Gem(this, null, model);
        Check(await WaitUntil(() => gem.Virtual.IsCommunicating), "connected");

        Check(await AskText(gem, """S2F41 W <L <A "CUT"> <L <L <A "LOTID"> <A "L1">> <L <A "COUNT"> <U1 2>>>>""") == "S2F42 <L [2] <B 0x04> <L [0]> >" && gem.Virtual.Progress.StartsWith("CUT 7/9"), "a command that takes time -> HCACK 4, and what it is doing can be seen");
        Check(await AskText(gem, """S2F41 W <L <A "CUT"> <L>>""") == "S2F42 <L [2] <B 0x05> <L [0]> >", "a second one while it runs -> HCACK 5");
        await WaitUntil(() => EventsOf(gem).Length == 6);
        string events = string.Join(" | ", EventsOf(gem));
        Check(events == "20 L1 1 | 20 L1 2 | 20 L1 3 | 20 L1 4 | 22 | 21 4 L1 4", $"steps set values from the parameters, count, repeat inside a repeat, wait, compute and report; a change raises its event ({events})");
        Check(await AskText(gem, """S2F41 W <L <A "CUT"> <L <L <A "LOT"> <A "L1">>>>""") == "S2F42 <L [2] <B 0x03> <L [1] <L [2] <A \"LOT\"> <B 0x01> > > >", "an unknown CPNAME -> HCACK 3, CPACK 1");
        Check(await AskText(gem, """S2F41 W <L <A "BUSY"> <L>>""") == "S2F42 <L [2] <B 0x06> <L [0]> >" && gem.Virtual.Start("BUSY") == 6 && EventsOf(gem).Length == 6, "a given HCACK other than 0 and 4 refuses and does nothing");
        await AskText(gem, """S2F41 W <L <A "ALARM"> <L>>""");
        await WaitUntil(() => EventsOf(gem).Length == 9);
        Check(string.Join(" | ", EventsOf(gem).Skip(6)) == "23 | 24 | 24" && gem.Inbox.Count(m => m.Name == "S5F1") == 3 && await AskText(gem, "S5F5 W <U4 7 9>") == "S5F6 <L [2] <L [3] <B 0x04> <U2 7> <A \"Blade\"> > <L [3] <B> <U2 9> <A \"\"> > >", "alarms set and cleared by steps raise S5F1 and the events that watch them");
        Check(await AskText(gem, """S2F41 W <L <A "SPIN"> <L>>""") == "S2F42 <L [2] <B 0x00> <L [0]> >" && gem.Virtual.Value(11) == "5004", $"a loop that never waits is given up instead of blocking the equipment ({gem.Virtual.Value(11)})");
        Check(await AskText(gem, """S2F41 W <L <A "BAD"> <L>>""") == "S2F42 <L [2] <B 0x00> <L [0]> >" && await WaitUntil(() => EventsOf(gem).Length == 10), "a step that cannot be done is logged and passed over");

        // ID는 받은 대로 읽고 정한 형식으로 보낸다. 한글 이름은 C2
        Check(await AskText(gem, """S1F11 W <L <A "13"> <I4 12> <U4 99>>""") == """S1F12 <L [3] <L [3] <U2 13> <C2 "온도"> <A ""> > <L [3] <U2 12> <A "Width"> <A ""> > <L [3] <U4 99> <A ""> <A ""> > >""", "IDs of any format are understood and sent in the equipment's own");
        var swings = new HashSet<string>();
        for (int i = 0; i < 60; i++) swings.Add(await AskText(gem, "S1F3 W <L <U2 13>>"));
        Check(swings.SetEquals(new[] { 18, 19, 20, 21, 22 }.Select(n => $"S1F4 <L [1] <I2 {n}> >")) && gem.Virtual.Value(13) == "20", $"a value with a swing moves around its value ({swings.Count} values)");

        Check(await AskText(gem, "S3F17 W <L>") == "S3F18 <L [2] <U1 0> <L [0]> >" && (await AskText(gem, "S1F3 W <L <U4 12>>")).StartsWith("S1F4") && await AskText(gem, "S7F19 W") == "S9F7", "a given reply answers messages of one customer, or refuses");
        using var enough = new CancellationTokenSource(200);
        bool silent = false;
        try { await gem.Host.SendAsync(SecsMessage.Parse("S2F25 W <B 1>"), enough.Token); }
        catch (OperationCanceledException) { silent = true; }
        Check(silent, "and an empty one does not answer at all");
        Check(await AskText(gem, "S2F33 W <A \"x\">") == "S9F7" && await AskText(gem, "S2F41 W") == "S9F7", "a body of the wrong shape -> S9F7");

        // 명령을 받고 맵을 요청한다: 회신의 항목과 맵의 값을 변수에 넣고, 회신이 온 다음에 이어서 한다
        await gem.Equipment.SendAsync(MessageCatalog.Sample(14, 3, fromEquipment: true)!);
        int before = EventsOf(gem).Length; // VID 12를 바꾸면 CEID 22도 난다
        Check(await AskText(gem, """S2F41 W <L <A "MAP"> <L <L <A "STRIP"> <A "STRIP-000001">>>>""") == "S2F42 <L [2] <B 0x04> <L [0]> >" && await WaitUntil(() => EventsOf(gem).Length == before + 2) && EventsOf(gem)[^1] == "20 STRIP-000001 100" && gem.Virtual.Value(12) == "1",
              $"a step asks the host for a map with S14F1; the steps after the reply use its items and the values of the map ({EventsOf(gem)[^1]})");
        await AskText(gem, """S2F41 W <L <A "MAP"> <L <L <A "STRIP"> <A "STRIP-9">>>>""");
        Check(await WaitUntil(() => EventsOf(gem).Length == before + 4) && EventsOf(gem)[^1] == "20  0" && gem.Virtual.Value(12) == "2", $"a host without that map answers OBJACK 1 ({EventsOf(gem)[^1]})");

        string text = "";
        gem.Virtual.TerminalMessage += t => text = t;
        Check(await AskText(gem, """S10F3 W <L <B 0> <A "Hello">>""") == "S10F4 0" && text == "Hello" && gem.Virtual.SendTerminal("한글") && await WaitUntil(() => gem.Inbox.Any(m => m.Name == "S10F1" && m.Item![1].GetString() == "한글")), "texts go both ways between the terminals");
    }

    // 도는 중에 표를 고친다: 고치지 않은 것은 그대로
    private async Task ChangesWhileRunning()
    {
        var model = EquipmentModel.Sample();
        await using var gem = new Gem(this, null, model);
        Check(await WaitUntil(() => gem.Virtual.IsCommunicating), "connected");
        async Task<string> Links() => string.Join(" ", gem.Virtual.Reports(8), gem.Virtual.Reports(310), await AskText(gem, "S6F19 W <U4 1>"));
        await AskText(gem, "S2F15 W <L <L <U4 202> <F4 31>>>");
        await AskText(gem, "S2F33 W <L <U4 1> <L <L <U4 101> <L <U4 203> <U4 10>>> <L <U4 1> <L <U4 202> <U4 12>>>>>");
        Check(await AskText(gem, "S2F35 W <L <U4 1> <L <L <U4 310> <L <U4 1>>>>>") == "S2F36 0" && await Links() == "101 [203, 10] 1 [202, 12] S6F20 <L [2] <F4 31> <A \"\"> >", "the host may define the equipment's own reports and links anew");
        Check(await AskText(gem, "S2F35 W <L <U4 1> <L <L <U4 310> <L <U4 1>>>>>") == "S2F36 3", "but its own only once");
        await AskText(gem, "S2F37 W <L <BOOLEAN F> <L <U4 311>>>");
        await AskText(gem, "S7F3 W <L <A \"NEW\"> <B 1>>");

        var changed = ScenarioJson.Clone(model);
        changed.Variables.RemoveAll(v => v.Vid == 12);
        changed.Commands[0].Steps.RemoveAt(0);
        changed.Reports[2].Vids = "3, 4";
        changed.Variables.Add(new() { Vid = 500, Name = "Added", Format = SecsFormat.U4, Value = "7" });
        changed.Variables.Find(v => v.Vid == 203)!.Value = "2";
        changed.Events.Add(new() { Ceid = 500, Name = "Added", Rptids = "103" });
        changed.Recipes.RemoveAll(r => r.Ppid == "PP002");
        Check(changed.Problems().Count == 0, $"the changed equipment has nothing to correct ({string.Join(" / ", changed.Problems())})");
        gem.Virtual.Load(changed);
        Check(gem.Virtual.Value(202) == "31" && gem.Virtual.Value(203) == "2" && gem.Virtual.Value(500) == "7" && !gem.Virtual.IsEnabled(311) && gem.Virtual.IsEnabled(500) && gem.Virtual.IsCommunicating,
              "changing the tables while connected keeps the values and switches that were not touched, and new items are there at once");
        Check(await Links() == "101 [203, 10] 1 [202] S6F20 <L [1] <F4 31> >" && gem.Virtual.Reports(500) == "103 [3, 4]" && string.Join(" ", gem.Virtual.Programs) == "NEW PP001 SAW_01", $"what the host defined stays, without the variable that is gone ({await Links()}, {string.Join(" ", gem.Virtual.Programs)})");
        Check(gem.Virtual.SetValue(202, "500") == "0~400 밖의 값입니다" && gem.Virtual.SetValue(1, "x") != null && gem.Virtual.SetValue(10, "-1") == "'-1'은(는) U4 값이 아닙니다" && gem.Virtual.SetValue(10, "25") == null && await AskText(gem, "S1F3 W <L <U4 10>>") == "S1F4 <L [1] <U4 25> >",
              "the operator changes values within their formats and limits");
        gem.Virtual.Start("START", new Dictionary<string, string> { ["PPID"] = "SAW_01" });
        Check(gem.Virtual.Value(4) == "SAW_01" && gem.Virtual.Value(3) == "2" && gem.Virtual.Value(11) == "1", "a command given at the equipment works like the host's, with the recipe of its parameter");
        gem.Virtual.Reset();
        Check(gem.Virtual.Value(202) == "25" && gem.Virtual.Value(3) == "1" && gem.Virtual.Value(10) == "0" && gem.Virtual.Reports(8) == "101 [110, 111, 112]" && gem.Virtual.Progress == "" && string.Join(" ", gem.Virtual.Programs) == "PP001 SAW_01" && gem.Virtual.IsCommunicating,
              "back to the first state: values, reports and recipes, and what was running ends");
    }
}

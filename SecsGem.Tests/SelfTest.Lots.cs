// Lot 흐름 검사: 장비 구성과 이벤트 보고 설정, Map 메시지(S12), 여러 장비로 Job 돌리기, 겹치는 Lot, 문제 찾기, 장비에서 목록 읽기.
using SecsGem.Simulation;
using SecsGem.Simulation.Lots;
using SecsGem.Simulation.Scenarios;
using static SecsGem.Item;

namespace SecsGem.Tests;

internal sealed partial class Checks
{
    // Map의 방향과 코드 형식은 SEMI E5의 PRAXI·NULBC 뜻대로 손으로 편 글자와 비교한다
    public Task StripMaps()
    {
        var map = StripMap.Parse("ABC\r\n 1.F \n");
        Check(map.RowCount == 2 && map.ColumnCount == 3 && map.Units == 5 && map.Good("1F") == 2 && map.ToString() == "ABC\n1.F", "map text: rows, columns, units without the empty cell, good units");
        foreach (string text in new[] { "11\n1", " \n ", "1 1" }) Throws<FormatException>(() => StripMap.Parse(text), $"map text {text.Replace("\n", "/")} is refused");

        Item Setup(byte praxi, Item empty) => L(A("S-1"), B(0), B(1), U2(0), U2(0), B(2), B(praxi), A(""), empty); // S12F3
        var byRowsAndColumns = new[] { "ABC1.F", "CBAF.1", "1.FABC", "F.1CBA", "A1B.CF", "1A.BFC", "CFB.A1", "FC.B1A" };
        var sent = Enumerable.Range(0, 8).Select(praxi => map.DataReply(L(A("S-1"), B(0)), Setup((byte)praxi, A("."))).Item![3].GetString()).ToArray();
        Check(sent.SequenceEqual(byRowsAndColumns), $"S12F16 follows all 8 PRAXI directions of the S12F3 ({string.Join(" ", sent)})");
        Item Size(byte praxi, int columns) => L(A("S-1"), B(0), U2(0), U2(0), B(2), U1(0), L(), A(""), U2(0), U2(0), U2(2), U2((ushort)columns), A("."), U4(5), B(praxi)); // S12F1
        Check(Enumerable.Range(0, 8).All(praxi => StripMap.FromSend(Size((byte)praxi, 3), L(A("S-1"), B(0), I2(0, 0), A(byRowsAndColumns[praxi]))).ToString() == map.ToString()), "S12F1/F9 in any of the 8 directions reads back as the same map");
        Throws<FormatException>(() => StripMap.FromSend(Size(0, 4), L(A("S-1"), B(0), I2(0, 0), A("ABC1.F"))), "BINLT that is not ROWCT x COLCT is refused");
        Check(map.DataReply(L(A("S-1"), B(0)), Setup(0, U1(255))).Item![3] is { Format: SecsFormat.U1 } codes && codes.GetValues<byte>().SequenceEqual(new byte[] { 10, 11, 12, 1, 255, 15 }),
              "a numeric NULBC in the S12F3 gets numeric bin codes");
        var reply = map.SetupReply(Setup(0, A("-")), "1");
        Check(reply is { Function: 4, Item.Count: 15 } && StripMap.FromReply(reply.Item!, map.DataReply(L(A("S-1"), B(0)), Setup(0, A("-"))).Item!).ToString() == map.ToString() && StripMap.GoodOf(reply.Item!) == "1",
              "S12F4 and S12F16 with another empty code read back as the same map and good codes");

        StripMap? stored = null;
        var server = new MapServer("1", id => id == "S-1", id => id == "S-1" ? stored : null, (_, received) => stored = received);
        byte Code(SecsMessage message, out string problem) => server.Answer(message, out problem)!.Item!.GetValue<byte>();
        Check(Code(map.DataSend("S-1"), out string early) == 1 && early.Length > 0 && stored == null, "S12F9 without the S12F1 -> MDACK 1, nothing stored");
        Check(Code(map.SetupSend("S-1"), out _) == 0 && Code(map.DataSend("S-1"), out string rushed) == 0 && rushed.Contains("S12F5/6") && stored != null, "S12F9 without the S12F5 is stored but reported");
        Check(Code(map.TransmitInquire("S-9"), out _) == 5 && Code(map.DataSend("S-9"), out _) == 2, "unknown ID -> GRNT1 5, MDACK 2");
        Check(Code(new SecsMessage(12, 5, true, L(A("S-1"), B(0), B(2), U4(10))), out _) == 6, "a format other than type 2 -> GRNT1 6");
        Check(server.Answer(StripMap.SetupRequest("S-9"), out _)!.Item!.Count == 0 && server.Answer(StripMap.DataRequest("S-9"), out _)!.Item!.Count == 0, "no map for the ID -> empty S12F4 and S12F16");
        return Task.CompletedTask;
    }

    // 장비 구성: 견본, 고칠 것 알리기, S2F33·S2F35·S2F37 만들기, S6F11 읽기
    public Task LineSetups()
    {
        Check(LineTemplates.All.Select(create => create()).All(line => ScenarioJson.Serialize(Clone(line)) == ScenarioJson.Serialize(line)), "every line template survives JSON");
        Check(LineTemplates.SawVision().Problems().Count == 0 && LineTemplates.Single().Problems().Count == 0 && LineTemplates.Empty().Problems().SequenceEqual(new[] { "단계를 추가하세요" }), "the templates are valid, except that the empty one asks for steps");

        string Problems(LineProfile line) => string.Join(" | ", line.Problems());
        var line = LineTemplates.SawVision();
        line.Find("VISION")!.Link.Port = 5001;
        line.Find("SAW")!.Variables.Add(new() { Vid = 3001 });
        line.Find("SAW")!.Reports[2].Vids = "3002, 3004";
        line.Find("SAW")!.Events[1].Rptids = "2; 3";
        line.Find("VISION")!.Reports[0].Vids = "";
        line.Find("VISION")!.Events[0].Rptids = "3, 9";
        Check(Problems(line) == "SAW, VISION: IP와 Port가 같습니다 | SAW: VID 3001: 여러 번 있습니다 | SAW: RPTID 3: 표에 없는 VID 3004 | SAW: CEID 1002: '2;': 번호를 쉼표로 나눠 씁니다 (예: 3002, 3003)"
            + " | VISION: RPTID 2: VID를 넣으세요 | VISION: CEID 2101: 표에 없는 RPTID 9", $"equal ports, a VID used twice, and reports and events with wrong numbers are reported: {Problems(line)}");
        line = LineTemplates.SawVision();
        StepSetting Step(string id) => line.Steps.Find(s => s.Id == id)!;
        Step("SawEnd").Ceid = 1103;
        Step("StripIdRead").Ceid = 1999;
        line.Find("SAW")!.Event(1002)!.Off = true;
        line.Find("VISION")!.Event(2202)!.Rptids = "2, 6";
        Step("RegisterSaw").Parameters[2].Value = "{STRIPS}";
        Step("RegisterVision").Parameters[1].Value = "x";
        Step("SawMapUpload").Scope = StepScope.Lot;
        Step("SawStart").Id = "StripWorkStart";
        Check(line.Problems() is { Count: 8 } && new[] { "Id가 없거나 같은 단계: Strip Work Start, SAW Start", "SAW: CEID 1103: 여러 단계에 있습니다 (SAW Start, SAW End)", "5. Strip ID Read: 이벤트를 고르세요", "4. Lot Start: 이벤트 표에서 꺼 둔 CEID 1002", "20. Tray End: 리포트에 Tray ID가 있어야 합니다", "3. SAW Lot 등록: 항목 'STRIP_IDS' (CPVAL, A): {STRIPS} 값이 없습니다", "2. Vision Lot 등록: 항목 'STRIP_COUNT' (CPVAL, U2): ", "10. SAW Map Upload: Map의 단위는" }.All(text => line.Problems().Any(p => p.StartsWith(text))),
              $"steps with a CEID used twice or missing or switched off, no tray ID, a wrong parameter and a wrong unit are reported: {Problems(line)}");

        // SEMI E5의 모양대로 손으로 쓴 것과 비교한다
        var equipment = new EquipmentSetting
        {
            Variables = { new() { Vid = 100, Name = "A" }, new() { Vid = 101, Format = SecsFormat.U4 }, new() { Vid = 102, Name = "C", Format = SecsFormat.F4, Value = "1.5" } },
            Reports = { new() { Rptid = 1, Vids = "100, 101" }, new() { Rptid = 2, Vids = "102" } },
            Events = { new() { Ceid = 10, Rptids = "1, 2" }, new() { Ceid = 11, Off = true }, new() { Ceid = 12, Name = "END", Rptids = "2" } },
        };
        bool Same(IEnumerable<SecsMessage> messages, params SecsMessage[] expected) => messages.Select(m => m.ToString()).SequenceEqual(expected.Select(m => m.ToString()));
        SecsMessage off = new(2, 37, true, L(Item.Boolean(false), L())), clear = new(2, 33, true, L(U4(1), L()));
        Check(Same(equipment.ReportSetup(), off, clear,
            new(2, 33, true, L(U4(1), L(L(U4(1), L(U4(100), U4(101))), L(U4(2), L(U4(102)))))),
            new(2, 35, true, L(U4(1), L(L(U4(10), L(U4(1), U4(2))), L(U4(12), L(U4(2)))))),
            new(2, 37, true, L(Item.Boolean(true), L(U4(10), U4(12))))), "S2F33 puts the VIDs into the reports, S2F35 links the reports to the events, S2F37 enables only the events that are on");
        equipment.IdFormat = SecsFormat.A;
        Check(equipment.ReportSetup()[3].Item!.ToString() == L(A("1"), L(L(A("10"), L(A("1"), A("2"))), L(A("12"), L(A("2"))))).ToString(), "the IDs can have another format");
        (equipment.IdFormat, equipment.Events[2].Ceid) = (SecsFormat.U1, 300);
        Check(equipment.Problems() is { Count: 1 } narrow && narrow[0].StartsWith("ID 형식 U1"), "a CEID that does not fit the ID format is reported");
        Check(Same(new EquipmentSetting { Events = { new() { Ceid = 1, Off = true } } }.ReportSetup(), off, clear), "with no event on, S2F37 is not sent: its empty list would mean every event");

        string Read(uint ceid, params Item[] reports)
        {
            var problems = new List<string>();
            return string.Join(", ", equipment.Read(equipment.Event(ceid)!, L(reports), problems).Select(v => $"{v.Variable.Label}={v.Text}")) + (problems.Count == 0 ? "" : " | " + string.Join(", ", problems));
        }
        Item first = L(U4(1), L(A("x"), U4(7))), second = L(U4(2), L(F4(1.5f)));
        Check(Read(10, first, second) == "A=x, VID 101=7, C=1.5" && Read(10, second, first) == "C=1.5, A=x, VID 101=7", "S6F11 values are named after the RPTID, in whatever order the reports come");
        Check(Read(10, second) == "C=1.5 | RPTID 1 없음" && Read(300, second, first) == "C=1.5, A=x, VID 101=7 | END에 연결하지 않은 RPTID 1", $"a report that is missing or not linked: {Read(10, second)}, {Read(300, second, first)}");
        Check(Read(10, L(U4(1), L(A("x"))), second, L(U4(9), L())) == "A=x, C=1.5 | RPTID 1의 값이 1개 (VID는 2개), 정의하지 않은 RPTID 9", "a report with fewer values, and an unknown one");
        return Task.CompletedTask;
    }

    public async Task OneLot()
    {
        Check(new Job { Map = "11\n1", Lots = { Lot("A", "M", "1", "1"), Lot("A", "", "2") } }.Problems(LineTemplates.SawVision()).Count == 4, "job check: uneven map, no magazine ID, lot ID and strip ID used twice");
        Check(new Job { Lots = { Lot("A", "M", "1") } }.Problems(LineTemplates.Single()).SequenceEqual(new[] { "Recipe를 넣으세요 (Recipe 선택 명령의 {PPID})" }), "a line without maps needs no map in the job, but its command needs the recipe");

        // Lot 하나를 실제 HSMS 두 개로. 불량률 200%: SAW가 모든 Unit을 C로 바꾸므로 Vision이 SAW Map을 받았는지 알 수 있다
        await using var line = new Line(this, NewJob(("LOT-A", 2)), settings: settings => settings.NgPercent = 200);
        var record = await line.Run();
        var steps = record.Line.Steps;
        Check(record.Outcome == RunOutcome.Passed && record.Problems.Count == 0 && record.Lots[0].State == LotState.Done, $"one lot from Magazine ID Read to Lot End: {record.Summary}");
        var registered = record.Log.Where(e => e.Message == "S2F41").ToList();
        Check(registered.Select(e => e.Equipment).SequenceEqual(new[] { "VISION", "SAW" }) && registered.All(e => e.Reply == "S2F42 HCACK 0 (완료)"), "LOT_REGISTER goes to VISION first, then SAW, once each");
        Check(line.Commands.Count == 2 && line.Commands[1] == ScenarioText.ValueText(L(A("LOT_REGISTER"), L(L(A("LOT_ID"), A("LOT-A")), L(A("STRIP_COUNT"), U2(2)), L(A("STRIP_IDS"), A("LOT-A-1,LOT-A-2"))))), $"LOT_REGISTER carries LOT_ID, STRIP_COUNT and STRIP_IDS ({line.Commands[^1]})");
        var strip = record.Lots[0].Strips[0];
        var stripSteps = steps.Where(s => s.Scope == StepScope.Strip).ToList();
        Check(record.Log.Where(e => e.Target == strip.StripId && e.Message is not ("S12F1" or "S12F3" or "S12F5") && !e.OfUnit).Select(e => e.Step).SequenceEqual(stripSteps.Select(s => s.Title)), "every strip step arrives, in the order of the flow");
        var sawMap = strip.Maps["SawMapUpload"];
        Check(sawMap.ToString() == "CCCC\nCCXC" && strip.Maps["ResultMapUpload"].ToString() == sawMap.ToString() && strip is { Handed: 8, SortedNg: 8, Ok: 0, Ng: 8 }, "VISION gets the map the SAW uploaded, not the input map");
        var lot = record.Lots[0];
        Check(lot is { Handed: 16, Ok: 0, Ng: 16 } && lot.Trays.Count == 4 && lot.Trays.All(t => t.Ended != null && t.Map != null && t.Count == t.Reported), $"trays are changed when full and closed at the end: {string.Join(", ", lot.Trays.Select(t => $"{t.TrayId} {t.Count}"))}");
        Check(record.Finished(lot, "SAW") == 2 && record.Next(strip) == null && record.Waiting(lot) == "", "the record knows how many strips each equipment has finished");
        var saved = Clone(record);
        Check(saved.Lots[0].Strips[1].Steps.Count == stripSteps.Count && saved.Lots[0].Trays[1].Map!.Units == lot.Trays[1].Count && saved.Log.Count == record.Log.Count && saved.Outcome == RunOutcome.Passed && saved.Line.Steps.Count == steps.Count, "the job record survives JSON, with the line it ran on");

        // 호스트가 Job을 시작하기 전에 Magazine이 읽혔다. 장비는 Job을 몰라서 Lot을 LOT_REGISTER로만 안다
        await using var early = new Line(this, NewJob(("LOT-A", 1)), knowsJob: false);
        var ahead = await early.Run(startAfterMagazine: true);
        Check(ahead.Outcome == RunOutcome.Passed && ahead.Log.Any(e => e.Message == "S2F33") && ahead.Lots[0].Steps["MagazineIdRead"] < ahead.Started, $"a magazine read before the job starts is registered when it starts: {ahead.Summary}");

        // STRIP_IDS를 L로, 리포트는 장비에 정해진 대로, Unit Sorted 없이
        var fixedReports = LineTemplates.SawVision();
        foreach (var equipment in fixedReports.Equipments) (equipment.NoReportSetup, equipment.NoOnlineRequest) = (true, true);
        foreach (var step in fixedReports.Steps.Where(s => s.Message == StepMessage.Command)) step.Parameters[2].Format = SecsFormat.L;
        fixedReports.Steps.Find(s => s.Id == "UnitSorted")!.Off = true;
        await using var quiet = new Line(this, NewJob(("LOT-A", 1)), fixedReports, knowsJob: false);
        var second = await quiet.Run();
        Check(second.Outcome == RunOutcome.Passed && quiet.Commands[0].Contains("<L [1] <A \"LOT-A-1\">") && second.Log.All(e => e.Message is not ("S1F17" or "S2F33") && !e.OfUnit) && second.Lots[0].Handed == 8,
              $"STRIP_IDS as a list, reports fixed in the equipment, no Unit Sorted: {second.Summary}");

        // 2026-12-25까지의 기록: 단계 이름은 그대로이고 Map 두 개의 자리만 달랐다
        var old = ScenarioJson.Deserialize<JobRecord>("""
            { "Lots": [ { "LotId": "L", "State": "Done", "Steps": { "LotStart": "2026-12-25T12:39:00" },
              "Strips": [ { "StripId": "S", "Steps": { "StripEnd": "2026-12-25T12:40:00" }, "SawMap": { "Rows": [ "11" ] }, "ResultMap": { "Rows": [ "1X" ] }, "Handed": 2, "SortedOk": 1, "SortedNg": 1 } ] } ] }
            """)!;
        old.Line = LineTemplates.SawVision();
        Check(old.Lots[0].Strips[0].Maps["SawMapUpload"].Units == 2 && old.Lots[0].Strips[0].Maps["ResultMapUpload"].Good("1") == 1 && old.Finished(old.Lots[0], "VISION") == 1 && old.Lots[0].IsCounted, "a job record of the former version is still read");
    }

    // 첫 Lot이 끝나기 전에 둘째 Lot이 시작한다. 장비는 Lot을 두 개까지만 받으므로 셋째 Lot은 거절됐다가 다시 등록된다
    public async Task OverlappingLots()
    {
        var setup = LineTemplates.SawVision();
        await using var line = new Line(this, NewJob(("LOT-A", 2), ("LOT-B", 3), ("LOT-C", 2)), setup, unitSeconds: 0.002);
        var record = await line.Run();
        Check(record.Outcome == RunOutcome.Passed && record.Problems.Count == 0, $"three overlapping lots: {record.Summary}");
        var (a, b, c) = (record.Lots[0], record.Lots[1], record.Lots[2]);
        Check(b.Steps["RegisterSaw"] < a.Steps["LotEnd"] && b.Steps["LotStart"] < a.Steps["LotEnd"], "LOT-B is registered and started on the SAW before LOT-A ends on VISION");
        int stripSteps = setup.Steps.Count(s => s.Scope == StepScope.Strip);
        Check(record.Log.Any(e => e.Equipment == "SAW" && e.LotId == "LOT-B" && e.Target.Length > 0 && e.Time < a.Steps["LotEnd"]) && a.Strips.All(s => s.StripId.StartsWith("LOT-A") && s.Steps.Count == stripSteps), "strips of LOT-B are cut meanwhile, and each strip stays with its own lot");
        var refused = record.Log.Where(e => e.Message == "S2F41" && e.LotId == "LOT-C").ToList();
        Check(refused.Count > 2 && refused[0].Reply.StartsWith("S2F42 HCACK 2") && c.State == LotState.Done && c.Steps["RegisterVision"] > a.Steps["LotEnd"], $"LOT-C is refused with HCACK 2 while two lots are open, then registered ({refused.Count} tries)");
        Check(record.Lots.All(l => l.Handed == l.Strips.Count * 8 && l.Handed == l.Ok + l.Ng) && record.Lots.SelectMany(l => l.Trays).Select(t => t.TrayId).Distinct().Count() == record.Lots.Sum(l => l.Trays.Count), "quantities add up per lot and no tray is shared by two lots");
    }

    // SAW와 VISION이 아닌 장비들
    public async Task OtherLines()
    {
        async Task<(JobRecord Record, Line Line)> Run(LineProfile setup, Job job, double unitSeconds = 0)
        {
            Check(setup.Problems().Count == 0 && job.Problems(setup).Count == 0, $"{setup.Name}: the line and the job are valid {string.Join(" | ", setup.Problems().Concat(job.Problems(setup)))}");
            await using var line = new Line(this, job, setup, unitSeconds: unitSeconds);
            return (await line.Run(), line);
        }
        string Told(JobRecord record) => record.Summary + string.Concat(record.Problems.Select(p => $" | {p.LotId} {p.Target} {p.Text}"));
        bool Fine(JobRecord record) => record.Outcome == RunOutcome.Passed && record.Problems.Count == 0 && record.Lots.All(l => l.State == LotState.Done && l.Strips.All(s => record.Next(s) == null));

        // 단계 고치기: 장비와 단계의 이름, 번호, 순서를 바꾸고 단계를 더하고 뺀다
        var edited = LineTemplates.SawVision();
        (edited.Name, edited.Magazine, edited.Strip, edited.Tray) = ("edited", "Cassette", "Wafer", "Reel");
        var dicer = edited.Find("SAW")!;
        dicer.Name = "DICER";
        foreach (var step in edited.Steps.Where(s => s.Equipment == "SAW")) step.Equipment = "DICER";
        edited.Steps.RemoveAll(s => s.Id is "StripWorkStart" or "SawStart");
        dicer.Variables.Add(new() { Vid = 50, Name = "BLADE", Format = SecsFormat.F4, Value = "0.25" });
        dicer.Reports.Add(new() { Rptid = 50, Vids = "3003, 50" });
        dicer.Events.Add(new() { Ceid = 7777, Name = "Clean End", Rptids = "50" });
        int end = edited.Steps.FindIndex(s => s.Id == "SawEnd");
        edited.Steps.Insert(end + 1, new() { Id = "Clean", Equipment = "DICER", Title = "세정", Scope = StepScope.Strip, Ceid = 7777 });
        var (changed, _) = await Run(edited, NewJob(("LOT-A", 2), ("LOT-B", 1)));
        Check(Fine(changed) && changed.Log.Count(e => e.Step == "세정" && e.Data.EndsWith("BLADE=0.25")) == 3, $"a line with renamed, added and removed steps: {Told(changed)}");
        await using (var skipping = new Line(this, NewJob(("LOT-A", 1)), edited))
        {
            skipping.Equipment.SkipStep = "Clean";
            var skipped = await skipping.Run();
            Check(skipped.Problems.Count == 1 && skipped.Problems[0].Text == "세정(7777) 없이 SAW Map Upload(S12F9) 수신", $"a missing step is named as the user calls it: {Told(skipped)}");
        }

        // 장비 하나: 명령(PP-SELECT, START)을 받고 시작한다. Map이 없으니 수량은 이벤트에 실려 온 것으로 센다
        var single = NewJob(("LOT-A", 2), ("LOT-B", 2));
        (single.Map, single.Recipe) = ("", "RCP-7");
        var (one, line) = await Run(LineTemplates.Single(), single);
        Check(Fine(one) && one.Lots.All(l => l.Ok + l.Ng == 20 && l.Strips.All(s => s.Ok + s.Ng == 10)), $"one equipment without maps and trays: {Told(one)}");
        string select = ScenarioText.ValueText(L(A("PP-SELECT"), L(L(A("PPID"), A("RCP-7")))));
        string Start(string lot) => ScenarioText.ValueText(L(A("START"), L(L(A("LOTID"), A(lot)))));
        Check(line.Commands.SequenceEqual(new[] { select, Start("LOT-A"), select, Start("LOT-B") }), "the recipe and the start command go out for one lot after the other");
        Check(one.Log.First(e => e.Step == "Strip End").Data.EndsWith("TEMPERATURE=25"), $"a value without a use is only shown ({one.Log.First(e => e.Step == "Strip End").Data})");

        // 명령으로 시작하는 장비: 앞 Lot이 끝나야 다음 Lot을 시작한다
        var remote = LineTemplates.Single();
        remote.Steps.RemoveAt(0);
        var (started, _) = await Run(remote, single);
        Check(Fine(started) && started.Lots[1].Steps["RecipeSelect"] > started.Lots[0].Steps["LotEnd"], $"a flow that begins with a command starts one lot after the other: {Told(started)}");

        // Strip을 하나씩 다루지 않는 장비: Job에 Strip ID가 없어도 된다
        var batch = LineTemplates.Single();
        batch.Steps.RemoveAll(s => s.Scope == StepScope.Strip);
        var (whole, _) = await Run(batch, new Job { Name = "JOB", Recipe = "R", Lots = { Lot("LOT-A", "M1"), Lot("LOT-B", "M2") } });
        Check(Fine(whole) && whole.Summary.StartsWith("Lot 2개, Unit "), $"an equipment that takes whole lots needs no strips: {Told(whole)}");

        // Tray마다 보내는 명령: 장비는 Tray를 걸 때마다 받을 때까지 기다린다
        var trays = LineTemplates.SawVision();
        trays.Steps.Insert(trays.Steps.FindIndex(s => s.Id == "TrayIdRead") + 1, new() { Id = "TrayAccept", Equipment = "VISION", Title = "Tray 사용 허가", Message = StepMessage.Command, Scope = StepScope.Tray, Rcmd = "TRAY_ACCEPT", Parameters = { new() { Name = "TRAYID", Value = "{TRAY_ID}" } } });
        var (mounted, _) = await Run(trays, NewJob(("LOT-A", 2)));
        Check(Fine(mounted) && mounted.Log.Where(e => e.Step == "Tray 사용 허가").Select(e => e.Target).SequenceEqual(mounted.Lots[0].Trays.Select(t => t.TrayId)), $"a command for every tray: {Told(mounted)}");

        // 판정을 숫자로, Tray 구분을 다른 말로, ID를 A로 보고하는 장비
        var numbers = LineTemplates.SawVision();
        numbers.Find("VISION")!.Variables.Find(v => v.Role == ValueRole.Result)!.Format = SecsFormat.U1;
        numbers.Find("VISION")!.Variables.Find(v => v.Role == ValueRole.TrayType)!.Value = "GOOD, REJECT";
        numbers.Find("VISION")!.IdFormat = SecsFormat.A;
        var (binned, _) = await Run(numbers, NewJob(("LOT-A", 1)));
        Check(Fine(binned) && binned.Log.Where(e => e.OfUnit).All(e => e.Data.Contains("RESULT=1") || e.Data.Contains("RESULT=0")) && binned.Log.Where(e => e.Step == "Tray ID Read").Select(e => e.Data.Split('=')[^1]).Distinct().Order().SequenceEqual(new[] { "GOOD", "REJECT" }),
              $"results as numbers, tray types in other words, and IDs as text: {Told(binned)}");
        string Meaning(string value, SecsFormat format, string text) => new VariableSetting { Role = ValueRole.Result, Format = format, Value = value }.Meaning(text, "12");
        Check(new[] { Meaning("PASS, FAIL", SecsFormat.A, "pass"), Meaning("PASS, FAIL", SecsFormat.A, "1"), Meaning("", SecsFormat.A, "OK"), Meaning("", SecsFormat.A, "2"), Meaning("", SecsFormat.A, "PASS"), Meaning("", SecsFormat.U1, "0"), Meaning("0, 1", SecsFormat.U1, "0"), Meaning("TRUE, FALSE", SecsFormat.Boolean, "T"), Meaning("", SecsFormat.A, "") }
              .SequenceEqual(new[] { "OK", "NG", "OK", "OK", "NG", "NG", "OK", "OK", "" }), "what counts as good: the word of the equipment, else OK or 1, or a good code of the map");
        numbers.Find("VISION")!.Variables.Find(v => v.Role == ValueRole.TrayType)!.Value = "GOOD";
        Check(numbers.Problems() is [var half] && half.Contains("양품과 불량의 값"), "a word for good without one for bad");

        // 장비 셋: 한 장씩 붙이고(DA), Lot을 모아서 굽고(OVEN), 다시 한 장씩 검사한다(TEST). OVEN과 TEST의 명령은 앞 장비가 끝난 만큼만 기다린다
        EquipmentSetting Equipment(string name, string reports, params (uint Ceid, string Rptids)[] events)
        {
            var template = LineTemplates.SawVision().Find("VISION")!;
            return new() { Name = name, Variables = template.Variables, Reports = template.Reports, Events = events.Select(e => new EventSetting { Ceid = e.Ceid, Rptids = e.Rptids }).ToList() };
        }
        StepSetting On(string equipment, StepScope scope, uint ceid) => new() { Id = $"{equipment}{ceid}", Equipment = equipment, Title = $"{equipment} {ceid}", Scope = scope, Ceid = ceid };
        StepSetting Send(string equipment, StepScope scope, string rcmd, params PresetItem[] parameters) => new() { Id = rcmd, Equipment = equipment, Title = rcmd, Message = StepMessage.Command, Scope = scope, Rcmd = rcmd, Parameters = parameters.ToList() };
        var three = new LineProfile
        {
            Name = "three",
            Equipments =
            {
                Equipment("DA", "", (1, "2"), (11, "3"), (12, "3"), (2, "2")),
                Equipment("OVEN", "", (1, "2"), (2, "2")),
                Equipment("TEST", "", (11, "3"), (12, "3, 5"), (13, "3, 7"), (2, "2, 7")),
            },
            Steps =
            {
                On("DA", StepScope.Lot, 1), On("DA", StepScope.Strip, 11), On("DA", StepScope.Strip, 12), On("DA", StepScope.Lot, 2),
                Send("OVEN", StepScope.Lot, "CURE", new PresetItem { Name = "LOT", Value = "{LOT_ID}" }, new PresetItem { Name = "QTY", Format = SecsFormat.U1, Value = "{STRIP_COUNT}" }), On("OVEN", StepScope.Lot, 1), On("OVEN", StepScope.Lot, 2),
                Send("TEST", StepScope.Lot, "SELECT", new PresetItem { Name = "PPID", Value = "{PPID}" }), On("TEST", StepScope.Strip, 11), Send("TEST", StepScope.Strip, "TEST_START", new PresetItem { Name = "ID", Value = "{STRIP_ID}" }),
                On("TEST", StepScope.Unit, 12), On("TEST", StepScope.Strip, 13), On("TEST", StepScope.Lot, 2),
            },
        };
        for (int i = 0; i < 3; i++) three.Equipments[i].Link.Port = FreePort();
        var lots = NewJob(("LOT-A", 4), ("LOT-B", 3));
        lots.Recipe = "R";
        var (all, _) = await Run(three, lots, unitSeconds: 0.001);
        var (first, next) = (all.Lots[0], all.Lots[1]);
        Check(Fine(all) && all.Lots.All(l => l.Ok + l.Ng == l.Strips.Count * 8), $"three equipments with their own lot start and end: {Told(all)}");
        Check(first.Steps["CURE"] > first.Strips.Max(s => s.Steps["DA12"]) && first.Steps["SELECT"] < first.Steps["TEST2"] && first.Strips.All(s => s.Steps["TEST_START"] > s.Steps["TEST11"]), "the oven is started after every strip is in, and each strip command follows its own strip");
        Check(next.Steps["DA1"] < first.Steps["TEST2"], "the next lot starts on the first equipment while the last one is still busy");

        // ID를 하나도 보고하지 않는 장비: 들어온 순서대로 Lot과 Strip을 찾는다
        var blind = new LineProfile
        {
            Name = "blind",
            Equipments = { Equipment("EQP", "", (1, ""), (11, ""), (12, ""), (2, "")) },
            Steps = { On("EQP", StepScope.Lot, 1), On("EQP", StepScope.Strip, 11), On("EQP", StepScope.Strip, 12), On("EQP", StepScope.Lot, 2) },
        };
        var (nameless, _) = await Run(blind, NewJob(("LOT-A", 2), ("LOT-B", 1)));
        var times = nameless.Lots.SelectMany(l => l.Strips).SelectMany(s => new[] { s.Steps["EQP11"], s.Steps["EQP12"] }).ToList();
        Check(Fine(nameless) && times.SequenceEqual(times.OrderBy(t => t)), $"events without any ID go to the lots and strips in their order: {Told(nameless)}");
    }

    // 장비나 호스트를 일부러 틀리게 하고, 무엇이 틀렸는지 알아채는지와 흐름이 이어지는지 본다
    public async Task LotProblems()
    {
        async Task<JobRecord> Faulty(LineFault fault, string skip = "", Action<Line>? during = null)
        {
            await using var line = new Line(this, NewJob(("LOT-A", 2)), settings: settings => settings.NgPercent = 100);
            (line.Equipment.Fault, line.Equipment.SkipStep) = (fault, skip);
            var run = line.Run();
            during?.Invoke(line);
            return await run;
        }
        bool Only(JobRecord record, params string[] texts) => record.Outcome == RunOutcome.Failed && record.Lots[0].State == LotState.Done
            && record.Problems.Count == texts.Length && record.Problems.Zip(texts).All(p => p.First.Text.Contains(p.Second));
        string Problems(JobRecord record) => string.Join(" | ", record.Problems.Select(p => $"{p.Target} {p.Text}"));

        var skipped = await Faulty(LineFault.None, "SawEnd");
        Check(Only(skipped, "SAW End(1104) 없이 SAW Map Upload(S12F9) 수신") && skipped.Problems[0].Target == "LOT-A-1", $"a missing SAW End is named once and the lot goes on: {Problems(skipped)}");
        var noMap = await Faulty(LineFault.None, "SawMapUpload");
        Check(Only(noMap, "SAW Map Upload(S12F9) 없이 Vision Strip ID Read(2101) 수신"), $"a missing SAW map: {Problems(noMap)}");
        var misread = await Faulty(LineFault.MisreadStrip);
        Check(Only(misread, "등록하지 않은 Strip: LOT-A-?", "등록하지 않은 ID의 Map: LOT-A-?"), $"a misread strip ID: {Problems(misread)}");
        var wrongTray = await Faulty(LineFault.WrongTray);
        Check(Only(wrongTray, "NG Unit을 OK Tray TRAY-0001에 담음", "Lot 수량 불일치: Lot End OK"), $"an NG unit in the OK tray, and so other counts at Lot End: {Problems(wrongTray)}");
        bool held = false;
        var lost = await Faulty(LineFault.LoseUnit, during: line => _ = Task.Run(async () =>
        {
            held = await WaitUntil(() => line.Equipment.IsHeld) && await WaitUntil(() => line.State("LOT-A") == LotState.Held);
            line.Equipment.Release();
        }));
        Check(held && Only(lost, "Unit 수 불일치: 인계 8, 검사 결과 Map Upload 8, Unit Sorted 7", "수량 불일치: 인계 16, Tray 합계 15"), $"a lost unit holds the lot until somebody checks: {Problems(lost)}");

        async Task<JobRecord> Wrong(HostFault fault, Action<Line>? during = null)
        {
            await using var line = new Line(this, NewJob(("LOT-A", 1)));
            line.Host.Fault = fault;
            var run = line.Run();
            during?.Invoke(line);
            return await run;
        }
        foreach (var (fault, name) in new[] { (HostFault.NoMap, "S12F3"), (HostFault.MapBusy, "S12F5"), (HostFault.MapRejected, "S12F9") })
        {
            var record = await Wrong(fault);
            Check(record.Outcome == RunOutcome.Passed && record.Log.Count(e => e.Message == name && e.Reply.EndsWith("(오류 넣기)")) == 1, $"host fault {fault}: {record.Log.First(e => e.Message == name && e.Reply.EndsWith("(오류 넣기)")).Reply}, the equipment tries again");
        }
        var silent = await Wrong(HostFault.NoReply);
        Check(silent.Log.Count(e => e.Reply == "회신 안 함 (오류 넣기)") == 1 && Only(silent, "장비의 오류 보고: S9F9 (장비의 T3 초과)"), $"host fault NoReply: the equipment reports its T3: {Problems(silent)}");
        var count = await Wrong(HostFault.WrongStripCount, line => _ = Task.Run(async () =>
        {
            await WaitUntil(() => line.State("LOT-A") == LotState.Waiting && line.Note("LOT-A").Contains("HCACK 3"));
            line.Host.Push("LOT-A");
        }));
        Check(Only(count, "Vision Lot 등록 실패: S2F42 HCACK 3 (잘못된 파라미터)"), $"a refused LOT_REGISTER waits for the operator, who sends it again: {Problems(count)}");

        // 연결이 끊겼다 다시 이어져도 Lot을 이어서 따라간다
        await using var broken = new Line(this, NewJob(("LOT-A", 2)), unitSeconds: 0.01);
        var cut = broken.Run();
        bool dropped = await WaitUntil(() => broken.State("LOT-A") == LotState.Running) && await broken.Drop("VISION");
        var resumed = await cut;
        Check(dropped && resumed.Lots[0].State == LotState.Done && resumed.Problems.Any(p => p.Text == "VISION 연결 끊김") && resumed.Lots[0].Handed == resumed.Lots[0].Ok + resumed.Lots[0].Ng, $"a dropped connection is reported and the lot goes on after reconnecting: {Problems(resumed)}");

        // 연결한 채로 리포트를 고친다
        var setup = LineTemplates.SawVision();
        await using var mapped = new Line(this, NewJob(("LOT-A", 1)), setup);
        await mapped.Connect();
        bool ready = await WaitUntil(() => mapped.Host.IsReady("SAW") && mapped.Host.IsReady("VISION"));
        setup = Clone(mapped.Setup);
        setup.Find("SAW")!.Reports.Add(new() { Rptid = 77, Vids = "3003, 3002" });
        setup.Find("SAW")!.Event(1104)!.Rptids = "77";
        var replies = await mapped.Host.ApplyAsync(setup);
        var remapped = await mapped.Run();
        Check(ready && replies.Count == 2 && replies[0] == "SAW: S2F38 ERACK 0 (적용), S2F34 DRACK 0 (적용), S2F34 DRACK 0 (적용), S2F36 LRACK 0 (적용), S2F38 ERACK 0 (적용)" && remapped.Outcome == RunOutcome.Passed
            && remapped.Log.Single(e => e.Step == "SAW End").Data == "STRIP_ID=LOT-A-1, LOT_ID=LOT-A", $"reports changed while connected are sent again and used at once ({string.Join(" / ", replies)})");
        setup.Find("VISION")!.Reports[0].Vids += ", 9999";
        setup.Find("VISION")!.Variables.Add(new() { Vid = 9999 });
        replies = await mapped.Host.ApplyAsync(setup);
        Check(replies[1].Contains("DRACK 4") && replies[1].Contains("LRACK 5") && mapped.Host.Status("VISION") == "이벤트 보고 설정 거절: S2F34 DRACK 4 (없는 VID)" && mapped.Host.Status("SAW") == "준비됨",
              $"a VID the equipment does not have: the status shows the first refusal ({replies[1]})");
        setup.Find("SAW")!.Link.Port++;
        Throws<InvalidOperationException>(() => mapped.Host.ApplyAsync(setup).GetAwaiter().GetResult(), "another port needs a new connection");

        // SAW가 실제 장비일 때는 작업자가 Strip이 도착했다고 알린다
        var vision = new VirtualLine(LineTemplates.SawVision(), new Dictionary<string, IEquipmentPort> { ["VISION"] = new NoPort() }, new VirtualLineSettings { MaxLots = 1 });
        byte Register(string lot, int strips, string ids) => vision.Command("VISION", L(A("LOT_REGISTER"), L(L(A("LOT_ID"), A(lot)), L(A("STRIP_COUNT"), U2((ushort)strips)), L(A("STRIP_IDS"), A(ids)))));
        Check(vision.NeedsHandOver("VISION") && !vision.CanLoad && !vision.HandOver("VISION") && Register("LOT-A", 2, "1,2") == 0 && vision.HandOver("VISION") && vision.HandOver("VISION") && !vision.HandOver("VISION"), "strips handed over by hand: only the registered ones");
        Check(Register("LOT-A", 2, "1,2") == 5 && Register("LOT-B", 1, "3") == 2 && Register("LOT-B", 2, "3") == 3 && vision.Command("VISION", L(A("LOT_REGISTER"), L())) == 3 && vision.Command("VISION", L(A("STOP"), L())) == 1,
              "commands to the virtual equipment: 5 already registered, 2 no room, 3 wrong strip count or no parameters, 1 unknown command");

        TrackerProblems();
    }

    // 통신 없이 추적기만: 장비가 보낸 순서를 손으로 넣는다
    private void TrackerProblems()
    {
        LineProfile line = null!;
        LotTracker tracker = null!;
        void New(Action<LineProfile>? change = null)
        {
            line = LineTemplates.SawVision();
            change?.Invoke(line);
            tracker = new LotTracker(NewJob(("LOT-A", 2), ("LOT-B", 1)), line);
        }
        string Accept()
        {
            string sent = "";
            while (tracker.Due(_ => true) is { Count: > 0 } due)
                foreach (var command in due)
                {
                    tracker.OnAccepted(new LineEntry { Time = DateTime.Now, Equipment = command.Step.Equipment }, command);
                    sent += $"{command.Step.Id} {command.Target.Id} ";
                }
            return sent.TrimEnd();
        }
        string Event(string id, string values, bool accept = true)
        {
            var step = line.Steps.Find(s => s.Id == id)!;
            var entry = new LineEntry { Time = DateTime.Now, Equipment = step.Equipment, Step = step.Title };
            tracker.OnEvent(entry, step, values.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => v.Split('=')).ToDictionary(v => Enum.Parse<ValueRole>(v[0]), v => v[1]));
            if (accept) Accept();
            return entry.Problem;
        }

        New();
        Check(Event("MagazineIdRead", "MagazineId=M-9").Contains("Job에 없는 Magazine") && Event("LotStart", "LotId=LOT-A") == "Magazine ID Read(1001), Vision Lot 등록(S2F41), SAW Lot 등록(S2F41) 없이 Lot Start(1002) 수신",
              "Lot Start before the magazine is read and registered");
        Check(Event("MagazineIdRead", "MagazineId=MAG-LOT-A").Contains("늦게 수신") && Event("LotStart", "LotId=LOT-A").Contains("중복 수신"), "a late magazine read and a second Lot Start");

        New();
        Event("MagazineIdRead", "MagazineId=MAG-LOT-A");
        Event("MagazineIdRead", "MagazineId=MAG-LOT-B");
        Check(Event("LotStart", "LotId=LOT-A") == "" && Event("StripIdRead", "LotId=LOT-A StripId=LOT-A-1") == "" && Event("StripWorkStart", "LotId=LOT-A") == "" && tracker.Record.Lots[0].Strips[0].Steps.ContainsKey("StripWorkStart"),
              "an event without STRIP_ID belongs to the strip that equipment read last");
        Check(Event("StripWorkStart", "StripId=LOT-A-1 LotId=LOT-A").Contains("중복 수신") && Event("StripIdRead", "LotId=LOT-B StripId=LOT-A-2") == "LOT_ID 불일치: LOT-A-2의 Lot은 LOT-A, 받은 LOT_ID는 LOT-B", "a repeated event, and a strip reported with the LOT_ID of another lot");
        Check(tracker.Record.Lots[1].Strips[0].Steps.Count == 0 && tracker.Record.Lots[0].Strips[1].Steps.Count == 1, "that strip still counts for its own lot");

        New();
        Event("MagazineIdRead", "MagazineId=MAG-LOT-A");
        Event("MagazineIdRead", "MagazineId=MAG-LOT-B");
        Event("LotStart", "LotId=LOT-A");
        Event("StripIdRead", "StripId=LOT-A-1");
        Check(Event("LotStart", "LotId=LOT-B") == "LOT-B 시작, LOT-A에 남은 Strip: LOT-A-2", "the SAW starts the next lot with a strip left behind");
        Check(Event("TrayIdRead", "LotId=LOT-A TrayId=T-1 TrayType=OK") == "" && Event("TrayIdRead", "LotId=LOT-A TrayId=T-1 TrayType=OK").Contains("이미 쓰고 있는 Tray"), "a tray mounted twice");
        Event("VisionStripIdRead", "StripId=LOT-A-1");
        Check(Event("UnitSorted", "StripId=LOT-A-1 Result=OK TrayId=T-1 PocketNo=1").StartsWith("SAW Map Download(S12F15), Vision P&P Start(2102) 없이") && Event("UnitSorted", "StripId=LOT-A-1 Result=OK TrayId=T-1 PocketNo=1") == "이미 찬 포켓에 담음: T-1의 1번", "a unit sorted before P&P Start, and two units in one pocket");
        Check(Event("TrayEnd", "TrayId=T-1 UnitCount=5") == "Tray Map Upload(S12F9) 없이 Tray End(2202) 수신. Tray 수량 불일치: Tray End 5, Unit Sorted 2" && Event("UnitSorted", "StripId=LOT-A-1 Result=OK TrayId=T-1 PocketNo=3") == "마감한 Tray에 담음: T-1", "a tray closed without its map and with another count, then used again");
        Check(Event("UnitSorted", "StripId=LOT-B-1 Result=NG TrayId=T-2 PocketNo=1").Contains("Tray ID Read(2201) 없이 쓴 Tray: T-2") && Event("VisionStripIdRead", "StripId=LOT-B-1").Contains("LOT-B 시작, LOT-A에 남은 Strip: LOT-A-2"), "a tray nobody read, and VISION on the next lot too early");
        Check(Event("LotEnd", "LotId=LOT-A OkCount=9 NgCount=0") is var ended && ended.Contains("Lot End(2001) 때 끝나지 않은 Strip: LOT-A-1, LOT-A-2") && ended.Contains("수량 불일치: 인계 8, Tray 합계 5") && ended.Contains("Lot End OK 9") && tracker.Record.Lots[0].State == LotState.Done, "Lot End too early: unfinished strips and quantities");
        tracker.Finish();
        Check(tracker.Record.Outcome == RunOutcome.Failed && tracker.Record.Summary.Contains("끝나지 않은 Lot: LOT-B"), $"the summary names the first problem and the open lot: {tracker.Record.Summary}");

        New();
        Check(tracker.Push("LOT-A") && !tracker.Push("LOT-A") && Accept() == "RegisterVision LOT-A RegisterSaw LOT-A" && tracker.Record.Lots[0].State == LotState.Registered && Event("LotStart", "LotId=LOT-A") == "" && !tracker.Push("LOT-A"),
              "the operator starts a lot whose magazine was not reported, and nothing is missed later");
        New(profile => profile.Steps.ForEach(s => s.Off = s.Id is "MagazineIdRead" or "StripWorkStart" or "LotEnd"));
        Check(tracker.Due(equipment => equipment != "VISION").Count == 0 && tracker.Record.Waiting(tracker.Record.Lots[0]) == "VISION 준비 대기" && tracker.Due(_ => true) is { Count: 1 } due && due[0].Step.Id == "RegisterVision" && tracker.Record.Lots[0].State == LotState.Registering, "without the magazine event the first lot starts by itself, when its equipment is ready");
        Check(Event("LotStart", "LotId=LOT-A", accept: false) == "SAW Lot 등록(S2F41) 없이 Lot Start(1002) 수신", "a step that is switched off is not missed, and a command still waiting for its reply counts as sent");

        // 뒤 장비의 Lot 명령은 앞 단계를 모두 지난 다음에 나간다. Strip 하나가 버려져서 안 오면 작업자가 보낸다
        New(profile =>
        {
            profile.Steps.RemoveAll(s => s.Equipment == "VISION" || s.Id == "RegisterSaw");
            profile.Steps.Add(new() { Id = "Cure", Equipment = "VISION", Title = "Cure", Message = StepMessage.Command, Rcmd = "CURE" });
        });
        Event("MagazineIdRead", "MagazineId=MAG-LOT-A");
        Event("LotStart", "LotId=LOT-A");
        foreach (var step in line.Steps.Where(s => s.Scope == StepScope.Strip && s.Message == StepMessage.Event)) Event(step.Id, "StripId=LOT-A-1");
        Check(Accept() == "" && tracker.Push("LOT-A") && Accept() == "Cure LOT-A" && !tracker.Push("LOT-A"), "the operator sends a later command although one strip never came");

        // Tray 구분을 보고하지 않는 장비: 처음 담은 Unit이 정한다
        New();
        Event("TrayIdRead", "LotId=LOT-A TrayId=T-1");
        Event("TrayIdRead", "LotId=LOT-A TrayId=T-2");
        Event("UnitSorted", "StripId=LOT-A-1 Result=NG TrayId=T-1 PocketNo=1");
        Check(Event("UnitSorted", "StripId=LOT-A-1 Result=NG TrayId=T-1 PocketNo=2") == "" && Event("UnitSorted", "StripId=LOT-A-1 Result=OK TrayId=T-1 PocketNo=3") == "OK Unit을 NG Tray T-1에 담음" && tracker.Record.Lots[0].Trays.Select(t => t.IsNg).SequenceEqual(new[] { true, false }),
              "a tray whose type is not reported is what its first unit makes it");

        // Lot End가 없는 흐름: 남은 단계가 없으면 끝난다
        New(profile => profile.Steps.RemoveAll(s => s.Scope is StepScope.Unit or StepScope.Tray || s.Message != StepMessage.Event || s.Id is "LotEnd" or "MagazineIdRead"));
        foreach (string id in line.Steps.Where(s => s.Scope == StepScope.Strip).Select(s => s.Id).Prepend("LotStart")) Event(id, id == "LotStart" ? "LotId=LOT-B" : "StripId=LOT-B-1");
        Check(tracker.Record.Lots[1].State == LotState.Done && tracker.Record.Lots[0].State == LotState.Waiting && tracker.Record.Problems.Count == 0, "without a lot end step, a lot ends when nothing is left to do");
    }

    // 표와 단계가 빈 장비 설정으로 가상 장비(SV 10개, DV 3개, CE 11개)에 연결해서 목록을 묻고, 고른 것만 표에 넣는다
    public async Task NameLists()
    {
        var answers = new Dictionary<string, Item?>(); // 이 메시지에는 가상 장비 대신 이 본문으로 답한다. null이면 S9F5
        int refused = 0;
        var connection = new HsmsConnection(new HsmsOptions { Mode = HsmsMode.Passive, IpAddress = "127.0.0.1", Port = FreePort(), IsEquipment = true, T3 = TimeSpan.FromSeconds(3) });
        using var equipment = new VirtualEquipment(connection);
        OnPrimary(connection, async e =>
        {
            if (e.Message.Name == "S2F37" && answers.ContainsKey("S2F37")) refused++;
            if (!answers.TryGetValue(e.Message.Name, out var body)) await equipment.HandleAsync(e);
            else if (body == null) await connection.SendAsync(new SecsMessage(9, 5, false, B(e.Header)));
            else await e.ReplyAsync(new SecsMessage(e.Message.Stream, (byte)(e.Message.Function + 1), false, body));
        });
        connection.Start();
        var setting = new EquipmentSetting { Name = "EQP", Link = { Port = connection.Options.Port, T3 = 3 }, NoReportSetup = true };
        LineHost NewHost() => new(new LineProfile { Equipments = { setting } }, m => new SecsMessage(m.Stream, (byte)(m.Function + 1), false, m.Name == "S1F13" ? L(B(0), L()) : B(0)));

        await using (var host = NewHost())
        {
            await host.ConnectAsync();
            Check(await WaitUntil(() => host.IsOnline("EQP")), "an equipment whose tables are still empty can be connected and asked");
            var names = await host.ReadNamesAsync("EQP", default);
            Check(names.Variables.Count(v => v.Kind == "SV") == 10 && names.Variables.Count(v => v.Kind == "DV") == 3 && names.Variables.Contains(new(8, "ChamberTemperature", "degC", "SV")) && names.Problems.Count == 0,
                  "S1F12 and S1F22 give the VIDs with their names and units");
            Check(names.Events.Count == 11 && names.Events.Find(e => e.Ceid == 321) is { Name: "ProcessProgramChanged" } changed && changed.Vids.SequenceEqual(new uint[] { 100, 101 }) && names.IdFormat == SecsFormat.U4,
                  "S1F24 gives the events with their VIDs, and the IDs show the ID format");
            await host.ReadFormatsAsync("EQP", names, new uint[] { 1, 2, 6, 8 }, default);
            Check(string.Join(" ", names.Formats.Select(f => $"{f.Key}:{f.Value}")) == "1:A 2:U1 6:L 8:F4", "S1F4 shows the formats of the chosen SVs");

            setting.IdFormat = SecsFormat.U2;
            setting.Variables.Add(new() { Vid = 100, Name = "Recipe", Role = ValueRole.LotId });
            string Tables() => $"{setting.IdFormat} | {string.Join(" ", setting.Variables.Select(v => $"{v.Vid}:{v.Name}:{v.Format}"))} | {string.Join(" ", setting.Reports.Select(r => $"{r.Rptid}[{r.Vids}]"))} | {string.Join(" ", setting.Events.Select(e => $"{e.Ceid}>{e.Rptids}"))}";
            void Add(bool withReports, uint[] vids, params uint[] ceids) => names.AddTo(setting, vids.ToHashSet(), ceids.ToHashSet(), withReports);
            Add(true, new uint[] { 8, 100, 101, 102 }, 300, 321, 330, 331);
            const string Filled = "U4 | 100:Recipe:A 8:ChamberTemperature:F4 101:PPChangeStatus:A 102:AlarmID:A | 1[100, 101] 2[102] | 300> 321>1 330>2 331>2";
            Check(Tables() == Filled && setting.Problems().Count == 0, "the chosen rows go to the end of the tables, and events with the same VIDs share a report");
            Add(true, new uint[] { 8, 100 }, 321);
            Check(Tables() == Filled && setting.Variables[0].Role == ValueRole.LotId, "numbers that are already in the tables stay as they are");
            Add(false, new uint[] { 2 }, 310);
            names.Events.Add(new(900, "Mixed", new uint[] { 2, 3 }));
            Add(true, Array.Empty<uint>(), 900);
            Check(Tables() == Filled.Replace(" | 1[", " 2:ControlState:U1 | 1[").Replace(" | 300>", " 3[2] | 300>") + " 310> 900>3", "without reports only the rows are added, and a report takes only VIDs that are in the table");

            setting.NoReportSetup = false;
            setting.Events.RemoveAt(setting.Events.Count - 1);
            var replies = await host.ApplyAsync(new LineProfile { Equipments = { setting } });
            Check(replies.Count == 1 && replies[0].Count(c => c == ',') == 4 && !replies[0].Contains("S9") && host.Status("EQP") == "준비됨", $"the equipment accepts the reports made from its own lists ({string.Join(" ", replies)})");
            equipment.SetAlarm(2, true);
            Check(await WaitUntil(() =>
            {
                bool read = false;
                host.Read((_, log) => read = log.Any(e => e is { Step: "AlarmSet", Data: "AlarmID=2", Problem: "" }));
                return read;
            }), "and its events are read with those tables");

            answers["S1F21"] = null;
            names = await host.ReadNamesAsync("EQP", default);
            Check(names.Problems.SequenceEqual(new[] { "S1F21: S9F5 (모르는 Function)" }) && names.Variables.Count == 13 && names.Variables.Contains(new(102, "", "", "")) && names.Events.Count == 11,
                  "S1F21 refused with S9F5: the other lists are read, with the VIDs that only an event names");
            answers["S1F11"] = L(L(U2(7), A(" Temp ")), L(A("LOT-ID"), A("Lot"), A("")), A("?"));
            answers["S1F21"] = A("?");
            answers["S1F23"] = L(L(U2(5)), L(U2(5), A("again"), L()), L(U4(6), A("End"), L(U2(7), A("LOT-ID"))));
            names = await host.ReadNamesAsync("EQP", default);
            Check(names.IdFormat == SecsFormat.U2 && names.Variables.SequenceEqual(new NamedVariable[] { new(7, "Temp", "", "SV") }) && string.Join(" ", names.Events.Select(e => $"{e.Ceid}:{e.Name}:{string.Join(",", e.Vids)}")) == "5:: 6:End:7",
                  "bodies that differ from the standard are read as far as they go");
            Check(string.Join(" / ", names.Problems).StartsWith("S1F12: 번호가 아닌 ID 2개는 뺌 / S1F22: 본문이 목록이 아님 / S1F24: 번호가 아닌 ID 1개는 뺌 / S1F24: ID 형식이 U2만이 아님 (U4도 씀)"), $"and what was left out is told, and so are IDs of another format ({string.Join(" / ", names.Problems)})");
            answers["S1F3"] = L(U1(1));
            await host.ReadFormatsAsync("EQP", names, new uint[] { 7, 8 }, default);
            Check(names.Formats.Count == 0 && names.Problems[^1].StartsWith("S1F4: 값의 수가"), "an S1F4 with another number of values tells no format");

            answers.Clear();
            await host.Connection("EQP").SendAsync(new SecsMessage(1, 15, true));
            names = await host.ReadNamesAsync("EQP", default);
            Check(string.Join(" / ", names.Problems) == "S1F11: S1F0 (중단) / S1F21: S1F0 (중단) / S1F23: S1F0 (중단)" && names.IdFormat == null, "an OFF-LINE equipment aborts all three");
        }

        answers["S2F37"] = null;
        await using (var host = NewHost())
        {
            await host.ConnectAsync();
            Check(await WaitUntil(() => host.Status("EQP").StartsWith("이벤트 보고 설정 거절")) && host.IsOnline("EQP") && !host.IsReady("EQP") && (await host.ReadNamesAsync("EQP", default)).Events.Count == 11,
                  "an equipment that refuses the report setup can still be asked for its lists");
            await Task.Delay(200);
            Check(refused <= 2, $"and it is not asked over and over because of its refusals (S2F37 {refused}번)"); // 한 번 더: ON-LINE이 되면서 이벤트를 보낸다
        }
        await connection.StopAsync();
    }

    private static T Clone<T>(T value) => ScenarioJson.Clone(value);

    private static Lot Lot(string id, string magazine, params string[] strips) => new() { LotId = id, MagazineId = magazine, StripIds = strips.ToList() };

    // Unit 8개짜리 Strip: 처음부터 불량(X)이 하나 있다
    private static Job NewJob(params (string LotId, int Strips)[] lots) => new()
    {
        Name = "JOB",
        Map = "1111\n11X1",
        Lots = lots.Select(l => Lot(l.LotId, $"MAG-{l.LotId}", Enumerable.Range(1, l.Strips).Select(n => $"{l.LotId}-{n}").ToArray())).ToList(),
    };

    // 장비마다 HSMS 하나로 이은 호스트와 가상 장비들. 단계의 시간은 unitSeconds만 쓴다
    private sealed class Line : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly TaskCompletionSource<JobRecord> _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Dictionary<string, LinePort> _ports;
        private readonly Job _job;

        public Line(Checks checks, Job job, LineProfile? setup = null, Action<VirtualLineSettings>? settings = null, double unitSeconds = 0, bool knowsJob = true)
        {
            _job = job;
            Setup = Clone(setup ?? LineTemplates.SawVision());
            foreach (var equipment in Setup.Equipments) equipment.Link.Port = FreePort();
            foreach (var step in Setup.Steps) step.Seconds = step.Scope == StepScope.Unit ? unitSeconds : 0;
            var speed = new VirtualLineSettings { NgPercent = 30, TrayRows = 2, TrayColumns = 3 };
            settings?.Invoke(speed);
            VirtualLine? line = null;
            _ports = Setup.Equipments.ToDictionary(e => e.Name, e => new LinePort(checks, e, body =>
            {
                lock (Commands) Commands.Add(ScenarioText.ValueText(body));
                return line!.Command(e.Name, body);
            }));
            Equipment = line = new VirtualLine(Setup, _ports.ToDictionary(p => p.Key, p => (IEquipmentPort)p.Value), speed, knowsJob ? new[] { job } : null) { RetryDelay = TimeSpan.FromMilliseconds(50) };
            Host = new LineHost(Setup, m => new SecsMessage(m.Stream, (byte)(m.Function + 1), false, B(0))) { RetryDelay = TimeSpan.FromMilliseconds(100) };
            Host.Finished += record => _finished.TrySetResult(record);
        }

        public LineProfile Setup { get; }

        public LineHost Host { get; }

        public VirtualLine Equipment { get; }

        /// <summary>장비가 받은 S2F41 본문들.</summary>
        public List<string> Commands { get; } = new();

        public async Task Connect()
        {
            if (Setup.Equipments.Any(e => Host.Connection(e.Name).State != HsmsState.NotConnected || Host.Status(e.Name) != "끊김")) return;
            foreach (var equipment in Setup.Equipments) Host.Connection(equipment.Name).Options.T5 = TimeSpan.FromMilliseconds(100);
            await Host.ConnectAsync();
        }

        public async Task<JobRecord> Run(bool startAfterMagazine = false)
        {
            await Connect();
            if (!startAfterMagazine) Host.Start(_job);
            var running = Equipment.RunAsync(_stop.Token);
            foreach (var lot in _job.Lots) Equipment.Load(lot.MagazineId);
            if (startAfterMagazine)
            {
                await WaitUntil(() => IsRead());
                Host.Start(_job);
            }
            var first = await Task.WhenAny(running, _finished.Task, Task.Delay(TimeSpan.FromSeconds(15)));
            if (first == running) await running; // 가상 장비의 오류를 그대로 보인다
            return first == _finished.Task ? await _finished.Task : Host.Stop()!;
        }

        /// <summary>장비 하나의 연결을 끊었다가 다시 연다. 호스트가 다시 준비되면 true.</summary>
        public async Task<bool> Drop(string equipment)
        {
            var port = _ports[equipment];
            await port.Connection.StopAsync();
            bool lost = await WaitUntil(() => !Host.IsReady(equipment));
            port.Connection.Start();
            return lost && await WaitUntil(() => Host.IsReady(equipment));
        }

        public LotState State(string lotId) => Lot(lotId)?.State ?? LotState.Done;

        public string Note(string lotId) => Lot(lotId)?.Note ?? "";

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            await Host.DisposeAsync();
            await Task.WhenAll(_ports.Values.Select(port => port.Connection.StopAsync()));
        }

        private bool IsRead()
        {
            bool read = false;
            Host.Read((_, log) => read = log.Any(e => e.Step == "Magazine ID Read"));
            return read;
        }

        private LotRecord? Lot(string lotId)
        {
            LotRecord? found = null;
            Host.Read((record, _) => found = record?.Lots.Find(lot => lot.LotId == lotId));
            return found;
        }
    }

    // 이벤트 보고 설정(S2F33·S2F35·S2F37)과 명령을 받는 장비. 정의받은 리포트대로, 정의받지 않으면 처음 설정대로 값을 싣는다
    private sealed class LinePort : IEquipmentPort
    {
        private readonly EquipmentSetting _setting;
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Dictionary<uint, uint[]> _reports = new(), _links = new();

        public LinePort(Checks checks, EquipmentSetting setting, Func<Item, byte> command)
        {
            _setting = setting;
            Connection = new HsmsConnection(new HsmsOptions { Mode = HsmsMode.Passive, IpAddress = "127.0.0.1", Port = setting.Link.Port, IsEquipment = true, T3 = TimeSpan.FromSeconds(1) });
            checks.OnPrimary(Connection, async e =>
            {
                var body = e.Message.Item ?? L();
                uint Id(Item id) => uint.Parse(ScenarioText.ValueText(id)); // 형식은 장비마다 다르다
                IEnumerable<(uint Id, uint[] Ids)> Lists() => body[1].Items.Select(x => (Id(x[0]), x[1].Items.Select(Id).ToArray()));
                var reply = B(0);
                switch (e.Message.Name)
                {
                    case "S1F13":
                        reply = L(B(0), L(A("LINE"), A("1.0")));
                        if (setting.NoReportSetup) _ready.TrySetResult();
                        break;
                    case "S2F33" when Lists().Any(report => report.Ids.Any(vid => !setting.Variables.Exists(v => v.Vid == vid))):
                        reply = B(4);
                        break;
                    case "S2F35" when Lists().Any(link => link.Ids.Any(id => !_reports.ContainsKey(id))):
                        reply = B(5);
                        break;
                    case "S2F33":
                        if (body[1].Count == 0) _reports.Clear();
                        foreach (var (id, vids) in Lists()) _reports[id] = vids;
                        break;
                    case "S2F35":
                        foreach (var (ceid, ids) in Lists()) _links[ceid] = ids;
                        break;
                    case "S2F37" when body[0].GetValue<bool>():
                        _ready.TrySetResult();
                        break;
                    case "S2F41":
                        reply = L(B(command(body)), L());
                        break;
                }
                await e.ReplyAsync(new SecsMessage(e.Message.Stream, (byte)(e.Message.Function + 1), false, reply));
            });
            Connection.Start();
        }

        public HsmsConnection Connection { get; }

        public async Task ReportAsync(StepSetting step, IReadOnlyDictionary<ValueRole, string> values, CancellationToken stop)
        {
            await _ready.Task.WaitAsync(stop);
            if (_setting.NoReportSetup)
                foreach (var report in _setting.Reports) _reports[report.Rptid] = EquipmentSetting.Ids(report.Vids).ToArray();
            var ids = _setting.NoReportSetup ? EquipmentSetting.Ids(_setting.Event(step.Ceid)!.Rptids).ToArray() : _links.GetValueOrDefault(step.Ceid, Array.Empty<uint>());
            Item Id(uint id) => EquipmentSetting.ToId(id, _setting.IdFormat);
            await SendAsync(new SecsMessage(6, 11, true, L(Id(1), Id(step.Ceid), L(ids.Select(id => L(Id(id), L(_reports[id].Select(vid => _setting.Variables.Find(v => v.Vid == vid)!.Fill(values)))))))), stop);
        }

        public async Task<SecsMessage?> SendAsync(SecsMessage message, CancellationToken stop)
        {
            await _ready.Task.WaitAsync(stop);
            while (true)
            {
                try { return await Connection.SendAsync(message, stop); }
                catch (TimeoutException) { return null; }
                catch (SecsException) { await Task.Delay(50, stop); } // 끊겼으면 다시 이어질 때까지
            }
        }
    }

    // 아무것도 보내지 않는 장비
    private sealed class NoPort : IEquipmentPort
    {
        public Task ReportAsync(StepSetting step, IReadOnlyDictionary<ValueRole, string> values, CancellationToken stop) => Task.CompletedTask;

        public Task<SecsMessage?> SendAsync(SecsMessage message, CancellationToken stop) => Task.FromResult<SecsMessage?>(null);
    }
}

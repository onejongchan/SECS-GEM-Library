using SecsGem.Simulation;
using SecsGem.Simulation.Scenarios;
using static SecsGem.Item;

namespace SecsGem.Tests;

// 장비에서 받은 목록과 기준 목록의 비교
internal sealed partial class Checks
{
    public async Task IdLists()
    {
        // 기준 목록 (CSV)
        var rows = IdList.Parse("\uFEFFSVID List,,,,\r\nSVID,SV_NAME,Format,Unit,Remark\r\n0001,Clock,A[16],,\"a, \"\"b\"\"\"\r\n,,,,\r\n8,\"Chamber\nTemp\",F4,degC,\r\n");
        Check(rows.Count == 2 && rows[0] is { Kind: IdKind.SV, Id: "0001", Name: "Clock", Format: "A[16]", Units: null } && rows[1] is { Id: "8", Name: "Chamber\nTemp", Units: "degC" },
              "a customer's table is read: a title above the column names, quoted cells, empty lines, columns by their standard names");
        rows = IdList.Parse("이름\tID\t구분\t딸린 VID\nLotEnd\t11\tCEID\t1, 2\nDoor\t3\t알람\t");
        Check(rows.Count == 2 && rows[0] is { Kind: IdKind.CE, Name: "LotEnd", Vids: "1, 2" } && rows[1] is { Kind: IdKind.Alarm, Vids: null }, "and so is a table copied from Excel, with the kind of each row");
        Check(Throws<FormatException>(() => IdList.Parse("1,2\n3,4"), "a table without column names is refused")!.Message.StartsWith("열 이름이")
              && Throws<FormatException>(() => IdList.Parse("ID,이름\n1,x"), "IDs of an unknown kind are refused")!.Message.StartsWith("구분 열이")
              && Throws<FormatException>(() => IdList.Parse("구분,ID\nSV,1\n?,2"), "and so is an unknown word")!.Message.StartsWith("3번째 줄의 구분 '?'"), "the reasons say what to correct");
        IdValues();

        var answers = new Dictionary<string, Item?>(); // 이 메시지에는 가상 장비 대신 이 본문으로 답한다. null이면 S9F5
        await using var gem = new Gem(this, answers);
        Check(await WaitUntil(() => gem.Virtual.IsCommunicating), "connected");
        async Task<IdList> Read(IReadOnlyList<IdRow>? reference = null)
        {
            var list = new IdList();
            await list.ReadAsync(gem.Host);
            foreach (var row in reference ?? Array.Empty<IdRow>())
                if (!list.Listed.Contains(row.Kind)) list.Get(row.Kind, row.Id);
            await list.ReadValuesAsync(gem.Host, list.Rows.ToList());
            return list;
        }
        static string Notes(IEnumerable<IdCheck> checks) => string.Join(" | ", checks.Where(c => c.Note.Length > 0 && c.Passed != true).Select(c => $"{IdList.KindText(c.Row.Kind)} {c.Row.Id} {(c.Passed == false ? "" : "? ")}{c.Note}"));

        var list = await Read();
        string counts = string.Join(" ", list.Rows.GroupBy(row => row.Kind).Select(kind => $"{kind.Key}:{kind.Count()}"));
        Check(counts == "SV:10 DV:3 EC:4 CE:11 Alarm:3" && list.Problems.Count == 0 && Notes(list.Check()) == "", $"all five lists are read ({counts}), and the virtual equipment has nothing wrong in them");
        Check(list.Get(IdKind.SV, "8") is { Name: "ChamberTemperature", Units: "degC", Format: "F4", Value: not null } && list.Get(IdKind.EC, "202") is { Format: "F4", Min: "0", Default: "25", Value: "25" }
              && list.Get(IdKind.CE, "321").Vids == "100, 101" && list.Get(IdKind.Alarm, "1").Value == "해제" && list.Get(IdKind.DV, "100") is { Name: "PPChangeName", Value: null }, "with names, units, limits, linked VIDs and the values of SVs and ECs");

        // 내보낸 것을 그대로 기준으로 쓴다
        string Csv(IEnumerable<IdRow> all) => string.Join("\n", all.Select(row => row.Cells).Prepend(IdList.Columns).Select(cells => string.Join(",", cells.Select(cell => $"\"{cell}\""))));
        var reference = IdList.Parse(Csv(list.Rows));
        await gem.Host.SendAsync(SecsMessage.Parse("S2F41 W <L <A \"PP-SELECT\"> <L <L <A \"PPID\"> <A \"PP002\">>>>")); // SV의 값은 달라져도 된다
        list = await Read();
        Check(list.Check(reference).All(check => check is { Passed: true, Note: "일치" }), "a list compared with its own export matches, whatever the SVs are now");

        reference[0].Name = "Zeit";
        reference[1].Units = "x";
        reference[8].Format = "f4";
        reference[9].Format = "A[20]";
        reference.RemoveAt(2);
        reference.Add(new() { Kind = IdKind.SV, Id = "77", Name = "Missing" });
        reference.Find(row => row is { Kind: IdKind.EC, Id: "202" })!.Value = "30.0";
        reference.Find(row => row is { Kind: IdKind.EC, Id: "203" })!.Max = "1";
        reference.Find(row => row is { Kind: IdKind.CE, Id: "321" })!.Vids = "101 0100";
        reference.Find(row => row is { Kind: IdKind.CE, Id: "330" })!.Vids = "100";
        reference.Find(row => row is { Kind: IdKind.SV, Id: "8" })!.Expected = "0~1000";
        reference.Find(row => row is { Kind: IdKind.SV, Id: "9" })!.Expected = ">1000";
        var notes = Notes(list.Check(reference));
        Check(notes == "SV 1 이름 다름 (기준 Zeit) | SV 2 단위 다름 (기준 x) | SV 3 ? 기준에 없음 | SV 9 값 다름 (기준 >1000) | SV 10 형식 다름 (기준 A[20]) | EC 202 값 다름 (기준 30.0) | EC 203 최대 다름 (기준 1) | CE 330 딸린 VID 다름 (기준 100) | SV 77 장비에 없음",
              $"each difference is named with what the reference says ({notes})");

        // 목록을 알려 주지 않는 장비: 기준의 ID로 값을 물어서 있는지 안다
        answers["S1F11"] = null;
        answers["S1F21"] = A("?");
        answers["S5F5"] = L(L(B(0x81), U4(1), A("")), A("?"));
        reference = new() { new() { Kind = IdKind.SV, Id = "8", Name = "Temperature" }, new() { Kind = IdKind.SV, Id = "77" }, new() { Kind = IdKind.SV, Id = "LOT" }, new() { Kind = IdKind.DV, Id = "100" } };
        list = await Read(reference);
        Check(list.Problems.SequenceEqual(new[] { "S1F11: S9F5 (모르는 Function)", "S1F21: S1F22: 본문이 목록이 아님", "S5F6: 모양이 다른 줄 1개는 뺌" }), $"what could not be read is told ({string.Join(" / ", list.Problems)})");
        notes = Notes(list.Check(reference).Where(check => check.Passed == false || check.Row.Kind is IdKind.SV or IdKind.DV));
        Check(notes == "알람 1 이름 없음 | SV 77 장비에 없음 | SV LOT ID를 U4로 보낼 수 없음 | DV 100 ? 확인 못 함" && list.Get(IdKind.SV, "8") is { Exists: true, Format: "F4" },
              $"SVs the equipment does not list are asked for by the IDs of the reference ({notes})");

        // 목록 안에서 어긋난 것
        answers.Clear();
        answers["S1F11"] = L(L(U2(1), A("A"), A("")), L(U2(1), A("B"), A("")), L(U2(6), A("Empty"), A("")));
        answers["S1F3"] = L(U4(1), U4(1), L());
        answers["S2F29"] = L(L(U2(5), A("Limit"), U1(1), U1(3), U1(2), A("")), L(U2(6), A("Free"), U1(0), U1(0), U1(2), A("")));
        answers["S2F13"] = L(U1(4), U1(4));
        answers["S1F23"] = L(L(U2(9), A("End"), L(U2(1), U2(50))));
        list = await Read();
        Check(Notes(list.Check()) == "SV 1 같은 ID가 또 있음 | EC 5 값이 범위(1~3) 밖 | CE 9 목록에 없는 VID 50" && list.Get(IdKind.SV, "6") is { Exists: true, Value: "<L [0]>" }, $"without a reference, what contradicts itself is found ({Notes(list.Check())})");
        Check(gem.LastBody("S1F3") is { } asked && asked.Items.All(id => id.Format == SecsFormat.U2) && gem.LastBody("S5F5") is { Format: SecsFormat.U2, Count: 0 }, "and the equipment is asked in its own ID format");

        // 틀린 ID가 하나만 있어도 S1F3을 통째로 거절하는 장비
        answers.Clear();
        int questions = 0;
        Item? refusal = null; // null이면 S9F7
        Func<string, bool> isWrong = id => id is "77" or "99";
        gem.Before = async e =>
        {
            if (e.Message.Name != "S1F3") return false;
            questions++;
            if (!e.Message.Item!.Items.Select(ScenarioText.ValueText).Any(isWrong)) return false;
            if (refusal != null) await e.ReplyAsync(new SecsMessage(1, 4, false, refusal));
            else await gem.Equipment.SendAsync(new SecsMessage(9, 7, false, B(e.Header)));
            return true;
        };
        Told told = new();
        async Task<IdList> Ask(string ids)
        {
            questions = 0;
            told = new Told();
            var asked = new IdList();
            asked.Rows.AddRange(IdList.ParseIds(ids).Select(id => new IdRow { Kind = IdKind.SV, Id = id }));
            await asked.ReadValuesAsync(gem.Host, asked.Rows, progress: told);
            return asked;
        }
        const string Mixed = "1-5, 77, 7-10, 99"; // SV 6은 값이 빈 목록이라, 이름을 모르고 물으면 없는 ID와 구별되지 않는다
        list = await Ask(Mixed);
        Check(Notes(list.Check()) == "SV 77 S9F7 (잘못된 데이터) | SV 99 S9F7 (잘못된 데이터)" && list.Rows.Count(row => row.Value != null) == 9 && list.Problems.Count == 0 && questions < 16 && told.Parts.SelectMany(part => part).SequenceEqual(list.Rows),
              $"an equipment that refuses the whole question for one wrong ID: the wrong ones are found by asking in halves ({Notes(list.Check())}; {questions} questions for 11 IDs)");
        refusal = L();
        list = await Ask(Mixed);
        Check(Notes(list.Check()) == "SV 77 장비에 없음 | SV 99 장비에 없음" && list.Rows.Count(row => row.Value != null) == 9, $"and so with one that answers it with an empty list ({Notes(list.Check())})");
        refusal = null;
        isWrong = _ => true;
        list = await Ask("1-60");
        Check(questions < 30 && list.Rows.Count(row => row.Problem == "묻지 않음 (다른 10개를 모두 거절함)") == 50 && list.Problems.Single() == "S1F3: S9F7 (잘못된 데이터). ID를 하나씩 물어도 같아서 나머지는 묻지 않음. ID 형식이 다를 수 있음", $"one that refuses everything is left alone soon ({questions} questions for 60 IDs)");
        answers["S1F3"] = L(L(), L());
        gem.Before = null;
        list = await Ask("1, 2");
        string unlisted = string.Join(" | ", list.Problems);
        list.Problems.Clear();
        await list.ReadAsync(gem.Host, IdKind.SV); // 이제 장비의 ID 형식을 안다
        await list.ReadValuesAsync(gem.Host, list.Rows.Take(2));
        Check(unlisted == "S1F3: 모두 없는 ID라고 답함. ID 형식이 다를 수 있음" && list.Problems.Count == 0, $"one that knows none of the IDs may want another ID format, unless it told the format itself ({unlisted})");
        answers.Clear();
        list = await Ask("1-250");
        Check(told.Parts.Select(part => part.Count).SequenceEqual(new[] { 100, 100, 50 }) && told.Parts.SelectMany(part => part).SequenceEqual(list.Rows) && list.Rows.All(row => row.Exists != null)
              && list.Get(IdKind.SV, "0008") == list.Rows[7] && list.Get(IdKind.SV, "251") == list.Rows[250] && list.Get(IdKind.SV, "251") == list.Rows[250], "250 values are asked for in three parts, each is told as soon as it is there, and every ID is found again by its number");
        int before = gem.Asked.Count;
        list = new IdList();
        await list.ReadAsync(gem.Host, IdKind.EC);
        Check(gem.Asked.Skip(before).Select(message => message.Name).SequenceEqual(new[] { "S2F29" }) && list.Listed.SetEquals(new[] { IdKind.EC }), "one kind can be listed on its own");

        await gem.Host.SendAsync(new SecsMessage(1, 15, true));
        list = await Read();
        Check(list.Rows.Count == 0 && list.Problems.Count == 5 && list.Problems[0] == "S1F11: S1F0 (중단, 장비가 OFF-LINE일 수 있음)", "an OFF-LINE equipment aborts every question");
    }

    private sealed class Told : IProgress<IReadOnlyList<IdRow>>
    {
        public List<IReadOnlyList<IdRow>> Parts { get; } = new();

        public void Report(IReadOnlyList<IdRow> rows) => Parts.Add(rows);
    }

    // 값을 확인할 ID를 적거나 붙여 넣은 글과, 기대값
    private void IdValues()
    {
        string Ids(string text) => string.Join(" ", IdList.ParseIds(text));
        Check(Ids("SVID\r\n0001\r\n2, 3;4\t5\r\n10-12 20 ~ 22\r\n9-7 LOT") == "0001 2 3 4 5 10 11 12 20 21 22 9-7 LOT", $"typed IDs: lines, commas, ranges, and the column name copied with them ({Ids("10-12 20 ~ 22")})");
        Check(IdList.ParseIds("1-50000").Count() == 50000 && Ids("1-4000000000") == "1-4000000000", "a range may have tens of thousands of IDs, but one that was mistyped is not spread out");
        Check(IdList.Without("1, 2\n10-13, 30-31", new[] { "02", "11" }).Split(Environment.NewLine).SequenceEqual(new[] { "1", "10", "12", "13", "30-31" }), "taking IDs out leaves the other ranges as they were typed");

        static string Text(IEnumerable<IdRow> rows) => string.Join(" | ", rows.Select(row => $"{row.Kind} {row.Id} {row.Name}={row.Expected}"));
        var pasted = Text(IdList.Parse("번호\tECID (DEC)\t설명\t값\t설정값\r\n1\t200\tTimeFormat\t0\t1\r\n", IdKind.SV)) + " / " + Text(IdList.Parse("ID\t이름\n8\tTemp", IdKind.SV));
        Check(pasted == "EC 200 TimeFormat=1 / SV 8 Temp=", $"a pasted table: its own column names tell the ID and the kind, or the box it went into ({pasted})");
        pasted = Text(IdList.Parse("SVID\tRemark\r\n1\tClock\r\n8\t10\r\n", IdKind.SV)) + " / " + Text(IdList.Parse("1\t2\t3\n4\t5\t", IdKind.EC));
        Check(pasted == "SV 1 Clock= | SV 8 =10 / EC 1 = | EC 2 = | EC 3 = | EC 4 = | EC 5 =", $"without them: the ID and its name or expected value, or nothing but IDs ({pasted})");

        string Judge(string value, string expected) => IdList.CheckValue(new IdRow { Exists = true, Value = value, Expected = expected }) is var check ? $"{check.Passed switch { true => "O", false => "X", _ => "-" }}{check.Note}" : "";
        var wrong = new[]
        {
            ("5", "5.0", "O일치"), ("ON", "ON", "O일치"), ("T", "TRUE", "O일치"), ("5", "=5", "O일치"), ("10", ">=10", "O일치"), ("10", "!=0", "O일치"), ("-3", "-5 ~ 5", "O일치"), ("15", "10-20", "O일치"), ("<L [0]>", "<L [0]>", "O일치"), ("5", " ", "-"),
            ("4", "5", "X기준값과 -1 차이"), ("9", ">=10", "X하한보다 1 낮음"), ("20.5", "10~20", "X상한보다 0.5 높음"), ("ON", ">=10", "X값이 다름"), ("ON", "!=ON", "X기준값과 같음"), ("<L [0]>", "5", "X값이 다름"),
        }.Where(x => Judge(x.Item1, x.Item2) != x.Item3).Select(x => $"{x.Item1} {x.Item2} {Judge(x.Item1, x.Item2)}").ToList();
        Check(wrong.Count == 0, $"expected values: equal, limits, ranges and not equal ({string.Join(" | ", wrong)})");
        Check(IdList.CheckValue(new IdRow { Exists = false, Expected = "5" }) is { Passed: false, Note: "장비에 없음" } && IdList.CheckValue(new IdRow { Expected = "5" }) is { Passed: null, Note: "" }
              && IdList.CheckValue(new IdRow { Exists = true, Value = "9", Min = "1", Max = "8", Expected = "9" }) is { Passed: false, Note: "값이 범위(1~8) 밖" }, "an ID that is not there and a value out of its limits fail whatever is expected, and one not read yet is not judged");
        var saved = ScenarioJson.Serialize(new IdRow { Kind = IdKind.EC, Id = "200", Expected = "1" });
        Check(string.Concat(saved.Where(c => !char.IsWhiteSpace(c))) == "{\"Kind\":\"EC\",\"Id\":\"200\",\"Expected\":\"1\"}" && ScenarioJson.Deserialize<IdRow>(saved) is { Kind: IdKind.EC, Id: "200", Expected: "1" }, "a row is saved with only what it holds");
    }
}

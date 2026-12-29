using SecsGem.Simulation;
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
        var notes = Notes(list.Check(reference));
        Check(notes == "SV 1 이름 다름 (기준 Zeit) | SV 2 단위 다름 (기준 x) | SV 3 ? 기준에 없음 | SV 10 형식 다름 (기준 A[20]) | EC 202 값 다름 (기준 30.0) | EC 203 최대 다름 (기준 1) | CE 330 딸린 VID 다름 (기준 100) | SV 77 장비에 없음",
              $"each difference is named with what the reference says ({notes})");

        // 목록을 알려 주지 않는 장비: 기준의 ID로 값을 물어서 있는지 안다
        answers["S1F11"] = null;
        answers["S1F21"] = A("?");
        answers["S5F5"] = L(L(B(0x81), U4(1), A("")), A("?"));
        reference = new() { new() { Kind = IdKind.SV, Id = "8", Name = "Temperature" }, new() { Kind = IdKind.SV, Id = "77" }, new() { Kind = IdKind.SV, Id = "LOT" }, new() { Kind = IdKind.DV, Id = "100" } };
        list = await Read(reference);
        Check(list.Problems.SequenceEqual(new[] { "S1F11: S9F5 (모르는 Function)", "S1F21: S1F22: 본문이 목록이 아님", "S5F6: 모양이 다른 줄 1개는 뺌" }), $"what could not be read is told ({string.Join(" / ", list.Problems)})");
        notes = Notes(list.Check(reference).Where(check => check.Passed == false || check.Row.Kind is IdKind.SV or IdKind.DV));
        Check(notes == "알람 1 이름 없음 | SV 77 장비에 없음 | SV LOT ? 확인 못 함 | DV 100 ? 확인 못 함" && list.Get(IdKind.SV, "8") is { Exists: true, Format: "F4" },
              $"SVs the equipment does not list are asked for by the IDs of the reference ({notes})");

        // 목록 안에서 어긋난 것
        answers.Clear();
        answers["S1F11"] = L(L(U2(1), A("A"), A("")), L(U2(1), A("B"), A("")), L(U2(6), A("Empty"), A("")));
        answers["S1F3"] = L(U4(1), U4(1), L());
        answers["S2F29"] = L(L(U2(5), A("Limit"), U1(1), U1(3), U1(2), A("")), L(U2(6), A("Free"), U1(0), U1(0), U1(2), A("")));
        answers["S2F13"] = L(U1(4), U1(4));
        answers["S1F23"] = L(L(U2(9), A("End"), L(U2(1), U2(50))));
        list = await Read();
        Check(Notes(list.Check()) == "SV 1 같은 ID가 또 있음 | EC 5 값이 최소와 최대 밖 | CE 9 목록에 없는 VID 50" && list.Get(IdKind.SV, "6") is { Exists: true, Value: "<L [0]>" }, $"without a reference, what contradicts itself is found ({Notes(list.Check())})");
        Check(gem.LastBody("S1F3") is { } asked && asked.Items.All(id => id.Format == SecsFormat.U2) && gem.LastBody("S5F5") is { Format: SecsFormat.U2, Count: 0 }, "and the equipment is asked in its own ID format");

        await gem.Host.SendAsync(new SecsMessage(1, 15, true));
        answers.Clear();
        list = await Read();
        Check(list.Rows.Count == 0 && list.Problems.Count == 5 && list.Problems[0] == "S1F11: S1F0 (중단, 장비가 OFF-LINE일 수 있음)", "an OFF-LINE equipment aborts every question");
    }
}

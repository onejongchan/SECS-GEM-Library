using SecsGem.Simulation.Scenarios;

namespace SecsGem.Simulation.Lots;

/// <summary>장비가 알려 준 VID 하나. Kind는 SV(S1F12)나 DV(S1F22)이고, 이벤트에만 적혀 있는 VID(S1F24)면 비어 있다.</summary>
public sealed record NamedVariable(uint Vid, string Name, string Units, string Kind);

/// <summary>장비가 알려 준 이벤트 하나와, 그 이벤트에 딸린 VID (S1F24).</summary>
public sealed record NamedEvent(uint Ceid, string Name, IReadOnlyList<uint> Vids);

/// <summary>
/// 장비에 물어서 받은 VID와 이벤트의 목록 (<see cref="LineHost.ReadNamesAsync"/>). <see cref="AddTo"/>가 고른 것만 장비의 표에 더한다.
/// 장비가 알려 주지 않는 것은 사람이 적는다: 값의 쓰임(어느 VID가 Lot ID인지), DV의 형식, 장비에 정해져 있는 RPTID.
/// </summary>
public sealed class NameList
{
    private readonly HashSet<uint> _vids = new();

    public List<NamedVariable> Variables { get; } = new();

    public List<NamedEvent> Events { get; } = new();

    /// <summary>장비가 쓰는 ID의 형식. 받은 번호가 없으면 null.</summary>
    public SecsFormat? IdFormat { get; private set; }

    /// <summary>지금 값에서 알아낸 SV의 형식 (<see cref="LineHost.ReadFormatsAsync"/>).</summary>
    public Dictionary<uint, SecsFormat> Formats { get; } = new();

    /// <summary>받지 못한 것과 그 까닭. 예: S1F21: S9F5 (모르는 Function)</summary>
    public List<string> Problems { get; } = new();

    // S1F12, S1F22 <L <L VID NAME UNITS>...>와 S1F24 <L <L CEID NAME <L VID...>>...>. 장비마다 조금씩 달라서 없는 칸은 빈 것으로 본다
    internal void Read(SecsMessage reply)
    {
        if (reply.Item?.Format != SecsFormat.L) Problems.Add($"{reply.Name}: 본문이 목록이 아님");
        int skipped = 0;
        var others = new HashSet<SecsFormat>();
        foreach (var row in Items(reply.Item))
        {
            var cells = Items(row);
            if (ToId(cells.ElementAtOrDefault(0)) is not { } id)
            {
                skipped++;
                continue;
            }
            string name = Text(cells.ElementAtOrDefault(1));
            if (reply.Function != 24)
            {
                if (_vids.Add(id)) Variables.Add(new(id, name, Text(cells.ElementAtOrDefault(2)), reply.Function == 12 ? "SV" : "DV"));
                continue;
            }
            var vids = Items(cells.ElementAtOrDefault(2)).Select(ToId).ToList();
            skipped += vids.Count(vid => vid == null);
            if (Events.All(e => e.Ceid != id)) Events.Add(new(id, name, vids.OfType<uint>().ToList()));
            foreach (uint vid in vids.OfType<uint>())
                if (_vids.Add(vid)) Variables.Add(new(vid, "", "", ""));
        }
        if (skipped > 0) Problems.Add($"{reply.Name}: 번호가 아닌 ID {skipped}개는 뺌"); // 표에는 번호만 적을 수 있다
        if (others.Count > 0) Problems.Add($"{reply.Name}: ID 형식이 {IdFormat}만이 아님 ({string.Join(", ", others)}도 씀). ID 형식은 장비마다 하나라서 설정을 거절당할 수 있음");

        uint? ToId(Item? item)
        {
            if (!uint.TryParse(Text(item), out uint id)) return null;
            if (item!.Format != (IdFormat ??= item.Format)) others.Add(item.Format);
            return id;
        }
    }

    private static IReadOnlyList<Item> Items(Item? item) => item is { Format: SecsFormat.L } ? item.Items : Array.Empty<Item>();

    private static string Text(Item? item) => item == null ? "" : ScenarioText.ValueText(item).Trim();

    /// <summary>
    /// 고른 VID와 이벤트를 장비의 표 끝에 더하고 ID 형식을 장비의 것으로 맞춘다. 표에 이미 있는 번호는 그대로 둔다.
    /// withReports면 이벤트마다 딸린 VID 가운데 표에 있는 것으로 리포트를 만들어 연결한다. 같은 VID를 싣는 리포트가 있으면 그것을 함께 쓴다.
    /// </summary>
    public void AddTo(EquipmentSetting setting, IReadOnlySet<uint> vids, IReadOnlySet<uint> ceids, bool withReports)
    {
        setting.IdFormat = IdFormat ?? setting.IdFormat;
        var known = setting.Variables.Select(v => v.Vid).ToHashSet();
        foreach (var variable in Variables.Where(v => vids.Contains(v.Vid) && known.Add(v.Vid)))
            setting.Variables.Add(new() { Vid = variable.Vid, Name = variable.Name, Format = Formats.GetValueOrDefault(variable.Vid, SecsFormat.A) });
        uint rptid = 1;
        foreach (var item in Events.Where(e => ceids.Contains(e.Ceid) && setting.Event(e.Ceid) == null))
        {
            var added = new EventSetting { Ceid = item.Ceid, Name = item.Name };
            string list = withReports ? string.Join(", ", item.Vids.Where(known.Contains)) : "";
            if (list.Length > 0)
            {
                var report = setting.Reports.Find(r => string.Join(", ", r.Vids.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)) == list);
                if (report == null)
                {
                    while (setting.Reports.Exists(r => r.Rptid == rptid)) rptid++;
                    setting.Reports.Add(report = new() { Rptid = rptid, Name = item.Name, Vids = list });
                }
                added.Rptids = $"{report.Rptid}";
            }
            setting.Events.Add(added);
        }
    }
}

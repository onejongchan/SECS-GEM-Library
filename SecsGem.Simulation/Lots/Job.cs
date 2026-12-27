namespace SecsGem.Simulation.Lots;

/// <summary>
/// Job: 같은 제품의 Lot 묶음. 호스트가 Lot을 묶어 세는 단위일 뿐이고, 장비에는 Lot 단위로만 보낸다.
/// Lot은 장비가 알려 오는 순서대로 시작하므로 목록 순서와 달라도 된다.
/// </summary>
public sealed class Job
{
    public string Name { get; set; } = "";

    /// <summary>쓰는 장비 구성의 이름 (<see cref="LineProfile.Name"/>).</summary>
    public string Line { get; set; } = "";

    /// <summary>명령의 {PPID}에 들어가는 Recipe.</summary>
    public string Recipe { get; set; } = "";

    /// <summary>장비가 받아 갈 처음 Map. 한 줄이 한 행이고 모든 Strip이 같다. 예: "1111\n11X1". Map이 없는 흐름이면 비워도 된다.</summary>
    public string Map { get; set; } = "";

    public List<Lot> Lots { get; set; } = new();

    /// <summary>시작하기 전에 고칠 것. 비었으면 시작할 수 있다. ID는 Job 안에서 겹치지 않아야 메시지의 주인 Lot을 찾을 수 있다.</summary>
    public IReadOnlyList<string> Problems(LineProfile line)
    {
        var problems = new List<string>();
        if (Map.Trim().Length > 0 || line.NeedsMap)
        {
            try { StripMap.Parse(Map); }
            catch (FormatException ex) { problems.Add(ex.Message); }
        }
        if (Recipe.Trim().Length == 0 && line.Used.FirstOrDefault(s => s.Message == StepMessage.Command && s.Parameters.Any(p => p.Value.Contains("{PPID}"))) is { } step)
            problems.Add($"Recipe를 넣으세요 ({step.Title} 명령의 {{PPID}})");
        if (Lots.Count == 0) problems.Add("Lot이 없습니다");
        foreach (var lot in Lots)
        {
            if (lot.LotId.Length == 0) problems.Add("Lot ID가 빈 Lot이 있습니다");
            if (lot.MagazineId.Length == 0) problems.Add($"{lot.LotId}: {line.Magazine} ID가 없습니다");
            if (lot.StripIds.Count == 0 && line.NeedsStrips) problems.Add($"{lot.LotId}: {line.Strip} ID가 없습니다");
        }
        void Unique(string what, IEnumerable<string> ids)
        {
            foreach (var same in ids.Where(id => id.Length > 0).GroupBy(id => id).Where(g => g.Count() > 1)) problems.Add($"{what} ID {same.Key}: 여러 번 있습니다");
        }
        Unique("Lot", Lots.Select(l => l.LotId));
        Unique(line.Magazine, Lots.Select(l => l.MagazineId));
        Unique(line.Strip, Lots.SelectMany(l => l.StripIds));
        foreach (var id in Lots.SelectMany(l => l.StripIds.Append(l.LotId).Append(l.MagazineId)).Where(id => id.Any(c => c is <= ' ' or > '~' or ',')))
            problems.Add($"'{id}': ID에는 빈칸 없는 영문자, 숫자, 기호만 쓰고 쉼표는 쓰지 않습니다");
        return problems;
    }
}

/// <summary>Magazine 하나에 든 Strip들.</summary>
public sealed class Lot
{
    public string LotId { get; set; } = "";

    public string MagazineId { get; set; } = "";

    public List<string> StripIds { get; set; } = new();
}

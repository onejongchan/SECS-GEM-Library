using System.Text.Json.Serialization;
using SecsGem.Simulation.Scenarios;

namespace SecsGem.Simulation.Lots;

/// <summary>단계를 주고받는 메시지.</summary>
public enum StepMessage
{
    /// <summary>S6F11: 장비가 보고한다.</summary>
    Event,

    /// <summary>S2F41: 앞 단계가 끝나면 호스트가 보낸다.</summary>
    Command,

    /// <summary>S12F3, S12F15: 장비가 Map을 받아 간다.</summary>
    MapDownload,

    /// <summary>S12F1, S12F5, S12F9: 장비가 Map을 올린다.</summary>
    MapUpload,
}

/// <summary>단계가 무엇마다 한 번인지. Strip, Tray는 장비 구성에서 다른 이름(Wafer, Reel 등)으로 부를 수 있다.</summary>
public enum StepScope
{
    Lot,
    Strip,
    Unit,
    Tray,
}

/// <summary>흐름의 단계 하나: 어느 장비와, 어떤 메시지로, 무엇마다 한 번.</summary>
public sealed class StepSetting
{
    /// <summary>실행 기록이 이 단계를 가리키는 이름. 제목을 바꿔도 그대로 둔다.</summary>
    public string Id { get; set; } = "";

    public string Equipment { get; set; } = "";

    public string Title { get; set; } = "";

    public StepMessage Message { get; set; }

    public StepScope Scope { get; set; }

    /// <summary>쓰지 않는 단계. 오지 않아도 문제로 보지 않는다.</summary>
    public bool Off { get; set; }

    /// <summary>S6F11 단계의 이벤트.</summary>
    public uint Ceid { get; set; }

    /// <summary>S2F41 단계의 명령.</summary>
    public string Rcmd { get; set; } = "";

    /// <summary>S2F41 단계의 파라미터: CPNAME, 형식, 값. 값에는 {LOT_ID}처럼 쓸 수 있고(<see cref="LotCommand.Names"/>), 형식이 L이면 쉼표로 나눈 값마다 A 하나가 된다.</summary>
    public List<PresetItem> Parameters { get; set; } = new();

    /// <summary>가상 장비가 이 단계를 하기 전에 쓰는 시간(초).</summary>
    public double Seconds { get; set; }

    /// <summary>문제를 알릴 때 쓰는 이름. 예: SAW End(1104), SAW Map Upload(S12F9)</summary>
    [JsonIgnore] public string Name => $"{Title}({(Message == StepMessage.Event ? Ceid.ToString() : MessageName)})";

    [JsonIgnore] public string MessageName => Message switch
    {
        StepMessage.Event => "S6F11",
        StepMessage.Command => "S2F41",
        StepMessage.MapDownload => "S12F15",
        _ => "S12F9",
    };
}

/// <summary>
/// 장비 구성: Lot을 차례로 다루는 장비들과 그 흐름. 장비는 하나여도 되고 여럿이어도 된다. 장비 사양서를 보고 적는다.
/// 단계는 목록 순서대로 온다. Strip은 단계에 나오는 순서로 장비를 지나가고, 앞 장비가 다음 Strip을 다루는 동안 뒤 장비가 앞 Strip을 다룬다.
/// shortcut: 같은 일을 나눠 하는 병렬 장비(예: SAW 두 대)는 다루지 못한다. 그런 라인이 있으면 단계에 장비를 여러 개 적게 한다
/// </summary>
public sealed class LineProfile
{
    public string Name { get; set; } = "";

    /// <summary>Lot을 담아 오는 것의 이름. 예: Magazine, Cassette</summary>
    public string Magazine { get; set; } = "Magazine";

    /// <summary>한 장씩 다루는 것의 이름. 예: Strip, Wafer</summary>
    public string Strip { get; set; } = "Strip";

    /// <summary>Unit을 나눠 담는 것의 이름. 예: Tray, Reel</summary>
    public string Tray { get; set; } = "Tray";

    /// <summary>Map에서 양품으로 보는 코드들 (S12F4의 BCEQU). 판정을 Map의 코드로 보고하는 장비면 그 판정에도 쓴다.</summary>
    public string GoodCodes { get; set; } = "1";

    public List<EquipmentSetting> Equipments { get; set; } = new();

    /// <summary>흐름 순서.</summary>
    public List<StepSetting> Steps { get; set; } = new();

    /// <summary>쓰는 단계들.</summary>
    [JsonIgnore] public IEnumerable<StepSetting> Used => Steps.Where(s => !s.Off);

    /// <summary>처음 Map이 있어야 하는 흐름인가: Map을 받아 가거나 Unit을 세는 단계가 있다.</summary>
    [JsonIgnore] public bool NeedsMap => Used.Any(s => s.Message == StepMessage.MapDownload || s.Scope is StepScope.Unit or StepScope.Tray);

    /// <summary>Lot마다 Strip ID가 있어야 하는 흐름인가: Strip마다 하는 단계가 있거나, 명령에 Strip을 싣는다.</summary>
    [JsonIgnore] public bool NeedsStrips => Used.Any(s => s.Scope is StepScope.Strip or StepScope.Unit || s.Message == StepMessage.Command && s.Parameters.Any(p => p.Value.Contains("{STRIP_")));

    public EquipmentSetting? Find(string equipment) => Equipments.Find(e => e.Name == equipment);

    /// <summary>이 장비의 CEID가 어느 단계인지. 흐름에 없는 이벤트면 null.</summary>
    public StepSetting? Find(string equipment, uint ceid) => Steps.Find(s => !s.Off && s.Message == StepMessage.Event && s.Ceid == ceid && s.Equipment == equipment);

    /// <summary>단계의 이벤트에 이 쓰임의 값이 실리는가.</summary>
    public bool Carries(StepSetting step, ValueRole role) => step.Message == StepMessage.Event && Find(step.Equipment) is { } equipment
        && equipment.Event(step.Ceid) is { } item && equipment.Values(item).Any(v => v.Role == role);

    /// <summary>Strip이 지나는 순서대로 장비 이름. 쓰는 단계가 없는 장비는 빠진다.</summary>
    public IReadOnlyList<string> Route()
    {
        var steps = Used.ToList();
        int At(string equipment) => steps.FindIndex(s => s.Equipment == equipment && s.Scope != StepScope.Lot) is >= 0 and var at ? at : steps.FindIndex(s => s.Equipment == equipment);
        return steps.Select(s => s.Equipment).Distinct().OrderBy(At).ToArray();
    }

    public string ScopeName(StepScope scope) => scope switch
    {
        StepScope.Lot => "Lot",
        StepScope.Strip => Strip,
        StepScope.Unit => "Unit",
        _ => Tray,
    };

    /// <summary>연결하기 전에 고칠 것. 비었으면 쓸 수 있다.</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        if (Equipments.Count == 0) problems.Add("장비를 추가하세요");
        if (Equipments.Any(e => string.IsNullOrWhiteSpace(e.Name))) problems.Add("이름이 빈 장비가 있습니다");
        foreach (var same in Equipments.GroupBy(e => e.Name).Where(g => g.Count() > 1)) problems.Add($"{same.Key}: 이름이 같은 장비가 여러 개입니다");
        foreach (var same in Equipments.GroupBy(e => (e.Link.IpAddress.Trim(), e.Link.Port)).Where(g => g.Count() > 1)) problems.Add($"{string.Join(", ", same.Select(e => e.Name))}: IP와 Port가 같습니다");
        foreach (var equipment in Equipments) problems.AddRange(equipment.Problems().Select(p => $"{equipment.Name}: {p}"));
        if (new[] { Magazine, Strip, Tray }.Any(string.IsNullOrWhiteSpace)) problems.Add("부르는 이름을 모두 넣으세요");
        if (GoodCodes.Length == 0 || GoodCodes.Contains(StripMap.Empty)) problems.Add($"양품 코드를 넣으세요 ('{StripMap.Empty}'는 빈 자리)");
        if (problems.Count > 0) return problems; // 아래는 장비의 표를 읽는다

        var used = Used.ToList();
        if (used.Count == 0) problems.Add("단계를 추가하세요");
        foreach (var same in Steps.GroupBy(s => s.Id).Where(g => g.Key.Length == 0 || g.Count() > 1)) problems.Add($"Id가 없거나 같은 단계: {string.Join(", ", same.Select(s => s.Title))}"); // 화면은 겹치지 않게 만든다. 파일을 손으로 고친 경우
        foreach (var same in used.Where(s => s.Message == StepMessage.Event).GroupBy(s => (s.Equipment, s.Ceid)).Where(g => g.Count() > 1))
            problems.Add($"{same.Key.Equipment}: CEID {same.Key.Ceid}: 여러 단계에 있습니다 ({string.Join(", ", same.Select(s => s.Title))})");
        for (int i = 0; i < used.Count; i++) problems.AddRange(Problems(used[i], used.Take(i).ToList()).Select(p => $"{Steps.IndexOf(used[i]) + 1}. {used[i].Title}: {p}"));
        return problems;
    }

    private IEnumerable<string> Problems(StepSetting step, IReadOnlyList<StepSetting> before)
    {
        if (string.IsNullOrWhiteSpace(step.Title)) yield return "단계 이름을 넣으세요";
        if (Find(step.Equipment) is not { } equipment)
        {
            yield return "장비를 고르세요";
            yield break;
        }
        switch (step.Message)
        {
            case StepMessage.Event:
                if (equipment.Event(step.Ceid) is not { } item) yield return step.Ceid == 0 ? "이벤트를 고르세요" : $"이벤트를 고르세요 ({step.Equipment}의 이벤트 표에 CEID {step.Ceid} 없음)";
                else if (item.Off && !equipment.NoReportSetup) yield return $"이벤트 표에서 꺼 둔 CEID {step.Ceid}";
                // Tray는 ID로만 구별된다. Lot과 Strip은 ID가 없으면 순서로 찾는다
                else if (step.Scope == StepScope.Tray && !Carries(step, ValueRole.TrayId)) yield return $"리포트에 {Tray} ID가 있어야 합니다";
                break;
            case StepMessage.Command:
                if (string.IsNullOrWhiteSpace(step.Rcmd)) yield return "RCMD를 넣으세요";
                if (step.Scope == StepScope.Unit) yield return "Unit마다 명령을 보낼 수는 없습니다";
                if (step.Scope == StepScope.Tray && before.All(s => s.Scope != StepScope.Tray)) yield return $"앞에 {Tray} ID를 보고하는 단계가 있어야 합니다";
                foreach (var parameter in step.Parameters)
                {
                    if (string.IsNullOrWhiteSpace(parameter.Name)) yield return "CPNAME이 빈 파라미터가 있습니다";
                    string? error = null;
                    try { LotCommand.Value(parameter, name => LotCommand.Names(step.Scope).Contains(name) ? "1" : null); }
                    catch (FormatException ex) { error = ex.Message; }
                    if (error != null) yield return error;
                }
                break;
            default:
                if (step.Scope is StepScope.Lot or StepScope.Unit) yield return $"Map의 단위는 {Strip} 또는 {Tray}";
                else if (step.Scope == StepScope.Tray && step.Message == StepMessage.MapDownload) yield return $"{Tray} Map은 올리기만 됩니다";
                else if (step.Scope == StepScope.Tray && !before.Any(s => Carries(s, ValueRole.TrayId))) yield return $"앞에 {Tray} ID를 보고하는 단계가 있어야 합니다";
                break;
        }
    }
}

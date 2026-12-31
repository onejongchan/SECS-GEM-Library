using System.Text.Json.Serialization;
using SecsGem.Simulation.Scenarios;
using static SecsGem.Item;

namespace SecsGem.Simulation.Lots;

/// <summary>장비가 보고하는 값의 쓰임. 호스트는 이것으로 어느 Lot의 이벤트인지, 수량이 맞는지 안다. 쓰임이 없는 값은 통신 기록에 보이기만 한다.</summary>
public enum ValueRole
{
    None,
    LotId,
    MagazineId,
    StripId,
    UnitNo,

    /// <summary>Unit의 판정: 양품 또는 불량 (<see cref="VariableSetting.Value"/>).</summary>
    Result,
    TrayId,

    /// <summary>양품을 담는지 불량을 담는지 (<see cref="VariableSetting.Value"/>).</summary>
    TrayType,
    PocketNo,
    UnitCount,
    OkCount,
    NgCount,
}

/// <summary>장비 하나의 HSMS 연결.</summary>
public sealed class LinkSettings
{
    public HsmsMode Mode { get; set; }

    public string IpAddress { get; set; } = "127.0.0.1";

    public int Port { get; set; } = 5000;

    public ushort DeviceId { get; set; }

    /// <summary>T3 회신 대기 시간(초).</summary>
    public double T3 { get; set; } = 45;
}

/// <summary>장비가 보고하는 값 하나 (SVID, DVID).</summary>
public sealed class VariableSetting
{
    public uint Vid { get; set; }

    public string Name { get; set; } = "";

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)] public SecsFormat Format { get; set; } = SecsFormat.A;

    public ValueRole Role { get; set; }

    /// <summary>
    /// 쓰임이 없는 값이면 가상 장비가 싣는 값. 비우면 0이나 빈 글자.
    /// 판정과 Tray 구분이면 이 장비가 양품과 불량을 나타내는 값 (예: PASS, FAIL). 비우면 OK와 NG, 숫자 형식이면 1과 0이고, 호스트는 Map의 양품 코드도 양품으로 본다.
    /// </summary>
    public string Value { get; set; } = "";

    /// <summary>이름, 없으면 VID.</summary>
    [JsonIgnore] public string Label => Name.Length > 0 ? Name : $"VID {Vid}";

    /// <summary>글자로 쓴 값을 이 형식의 아이템으로 만든다 (L이면 빈 L). 맞지 않으면 <see cref="FormatException"/>.</summary>
    public Item ToItem(string text) => new PresetItem
    {
        Name = Name,
        Format = Format,
        Value = text.Length > 0 || Format is SecsFormat.A or SecsFormat.J or SecsFormat.C2 ? text : Format == SecsFormat.Boolean ? "F" : "0",
    }.Build($"VID {Vid}", name => $"{{{name}}}");

    /// <summary>가상 장비가 싣는 값: 쓰임이 있으면 values의 것(판정과 Tray 구분은 OK나 NG), 없으면 <see cref="Value"/>. 형식에 맞지 않으면 0.</summary>
    public Item Fill(IReadOnlyDictionary<ValueRole, string> values)
    {
        string text = Role == ValueRole.None ? Value : values.GetValueOrDefault(Role, "");
        if (IsJudged && text.Length > 0) text = text == "OK" ? Words().Ok : Words().Ng;
        try { return ToItem(text); }
        catch (FormatException) { return ToItem(""); }
    }

    /// <summary>호스트가 받은 값의 뜻: 판정과 Tray 구분은 OK나 NG로, 다른 값은 받은 그대로.</summary>
    public string Meaning(string text, string goodCodes)
    {
        if (!IsJudged || text.Length == 0) return text;
        var (ok, ng) = Words();
        bool Is(string word) => ScenarioText.ValueText(ToItem(word)).Trim().Equals(text, StringComparison.OrdinalIgnoreCase);
        return Is(ok) || Value.Length == 0 && !Is(ng) && goodCodes.Contains(text) ? "OK" : "NG";
    }

    /// <summary>값을 이 형식으로 쓸 수 없는 까닭. 없으면 null.</summary>
    internal string? Problem()
    {
        if (IsJudged && Value.Length > 0 && Split().Length != 2) return $"{Label}: 양품과 불량의 값을 쉼표로 나눠 씁니다 (예: PASS, FAIL)";
        try
        {
            foreach (string text in IsJudged ? Split() : new[] { Role == ValueRole.None ? Value : "" }) ToItem(text);
            return null;
        }
        catch (FormatException ex) { return ex.Message; }
    }

    private bool IsJudged => Role is ValueRole.Result or ValueRole.TrayType;

    private string[] Split() => Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private (string Ok, string Ng) Words() => Split() is [var ok, var ng] ? (ok, ng) : Format switch
    {
        SecsFormat.A or SecsFormat.J or SecsFormat.C2 => ("OK", "NG"),
        SecsFormat.Boolean => ("T", "F"),
        _ => ("1", "0"),
    };
}

/// <summary>리포트 하나 (S2F33): RPTID에 묶는 VID들.</summary>
public sealed class ReportSetting
{
    public uint Rptid { get; set; }

    public string Name { get; set; } = "";

    /// <summary>실리는 순서대로 VID. 예: 3002, 3003</summary>
    public string Vids { get; set; } = "";
}

/// <summary>이벤트 하나 (S2F35, S2F37): CEID에 연결하는 리포트들과, 켤지 말지.</summary>
public sealed class EventSetting
{
    public uint Ceid { get; set; }

    public string Name { get; set; } = "";

    /// <summary>연결하는 RPTID. 예: 3, 5</summary>
    public string Rptids { get; set; } = "";

    /// <summary>켜지 않는다: S2F37에서 빠져서 장비가 보고하지 않는다.</summary>
    public bool Off { get; set; }

    /// <summary>이름, 없으면 CEID.</summary>
    [JsonIgnore] public string Label => Name.Length > 0 ? Name : $"CEID {Ceid}";
}

/// <summary>장비 하나: 연결과, 장비 사양서에서 옮겨 적은 VID, 리포트, 이벤트.</summary>
public sealed class EquipmentSetting
{
    public string Name { get; set; } = "";

    public LinkSettings Link { get; set; } = new();

    /// <summary>S1F17(ON-LINE 요청)을 보내지 않는다. 장비가 스스로 ON-LINE이 된다.</summary>
    public bool NoOnlineRequest { get; set; }

    /// <summary>S2F33·S2F35·S2F37을 보내지 않는다. 아래 표는 장비에 정해져 있는 리포트를 옮겨 적은 것이다.</summary>
    public bool NoReportSetup { get; set; }

    /// <summary>DATAID, RPTID, VID, CEID의 형식. 장비마다 정해져 있고, 다르면 S9F7이나 DRACK 2로 거절한다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)] public SecsFormat IdFormat { get; set; } = SecsFormat.U4;

    public List<VariableSetting> Variables { get; set; } = new();

    public List<ReportSetting> Reports { get; set; } = new();

    public List<EventSetting> Events { get; set; } = new();

    public EventSetting? Event(uint ceid) => Events.Find(e => e.Ceid == ceid);

    /// <summary>쉼표나 빈칸으로 나눠 쓴 번호들. 틀리면 <see cref="FormatException"/>.</summary>
    public static IReadOnlyList<uint> Ids(string text) => text.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)
        .Select(id => uint.TryParse(id, out uint value) ? value : throw new FormatException($"'{id}': 번호를 쉼표로 나눠 씁니다 (예: 3002, 3003)")).ToArray();

    /// <summary>리포트에 실리는 값들, 실리는 순서대로. 표에 없는 VID는 이름 없는 A로 본다.</summary>
    public IEnumerable<VariableSetting> Values(ReportSetting report) => Ids(report.Vids).Select(vid => Variables.Find(v => v.Vid == vid) ?? new VariableSetting { Vid = vid });

    /// <summary>이벤트에 실리는 값들, 실리는 순서대로.</summary>
    public IEnumerable<VariableSetting> Values(EventSetting item) => Ids(item.Rptids).Select(id => Reports.Find(r => r.Rptid == id)).OfType<ReportSetting>().SelectMany(Values);

    /// <summary>
    /// 이벤트 보고 설정: 모두 끄고 지운 뒤, 리포트를 정의하고(S2F33) 이벤트에 연결해서(S2F35) 켠다(S2F37).
    /// S2F37의 빈 목록은 "모든 이벤트"라는 뜻이라 켤 것이 없으면 보내지 않는다.
    /// </summary>
    public IReadOnlyList<SecsMessage> ReportSetup()
    {
        var messages = new List<SecsMessage>
        {
            new(2, 37, true, L(Item.Boolean(false), L())),
            new(2, 33, true, L(Id(1), L())),
        };
        var linked = Events.Where(e => Ids(e.Rptids).Count > 0).ToList();
        var on = Events.Where(e => !e.Off).ToList();
        if (Reports.Count > 0) messages.Add(new(2, 33, true, L(Id(1), L(Reports.Select(r => L(Id(r.Rptid), L(Ids(r.Vids).Select(Id))))))));
        if (linked.Count > 0) messages.Add(new(2, 35, true, L(Id(1), L(linked.Select(e => L(Id(e.Ceid), L(Ids(e.Rptids).Select(Id))))))));
        if (on.Count > 0) messages.Add(new(2, 37, true, L(Item.Boolean(true), L(on.Select(e => Id(e.Ceid))))));
        return messages;
    }

    /// <summary>S6F11의 리포트들을 정의한 VID 순서로 읽는다. 정의와 다른 점은 problems에 넣고, 읽을 수 있는 만큼 읽는다.</summary>
    public IReadOnlyList<(VariableSetting Variable, string Text)> Read(EventSetting item, Item reports, ICollection<string> problems)
    {
        var values = new List<(VariableSetting, string)>();
        var expected = Ids(item.Rptids).ToList();
        foreach (var report in reports.Items)
        {
            string id = ScenarioText.ValueText(report[0]).Trim();
            if (Reports.Find(r => r.Rptid.ToString() == id) is not { } known)
            {
                problems.Add($"정의하지 않은 RPTID {id}");
                continue;
            }
            if (!expected.Remove(known.Rptid)) problems.Add($"{item.Label}에 연결하지 않은 RPTID {id}");
            var variables = Values(known).ToList();
            var items = report[1].Items;
            if (items.Count != variables.Count) problems.Add($"RPTID {id}의 값이 {items.Count}개 (VID는 {variables.Count}개)");
            values.AddRange(variables.Zip(items, (variable, value) => (variable, ScenarioText.ValueText(value).Trim())));
        }
        if (expected.Count > 0) problems.Add($"RPTID {string.Join(", ", expected)} 없음");
        return values;
    }

    /// <summary>연결하기 전에 고칠 것. 비었으면 쓸 수 있다.</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        if (Link.Port is < 1 or > 65535) problems.Add("Port는 1~65535입니다");
        if (Link.DeviceId > 32767) problems.Add("Device ID는 0~32767입니다");
        if (Link.T3 is < 1 or > 600) problems.Add("T3는 1~600초입니다");
        if (string.IsNullOrWhiteSpace(Link.IpAddress)) problems.Add("IP를 넣으세요");

        void Unique(string what, IEnumerable<uint> ids)
        {
            foreach (var same in ids.GroupBy(id => id).Where(g => g.Count() > 1)) problems.Add($"{what} {same.Key}: 여러 번 있습니다");
        }
        Unique("VID", Variables.Select(v => v.Vid));
        Unique("RPTID", Reports.Select(r => r.Rptid));
        Unique("CEID", Events.Select(e => e.Ceid));
        problems.AddRange(Variables.Select(v => v.Problem()).OfType<string>());
        // 표에 없는 번호와 잘못 쓴 번호
        void Known(string owner, string text, string what, Func<uint, bool> isKnown, bool needed)
        {
            try
            {
                var ids = Ids(text);
                if (ids.Count == 0 && needed) problems.Add($"{owner}: {what}를 넣으세요");
                if (ids.Where(id => !isKnown(id)).Distinct().ToList() is { Count: > 0 } unknown) problems.Add($"{owner}: 표에 없는 {what} {string.Join(", ", unknown)}");
            }
            catch (FormatException ex) { problems.Add($"{owner}: {ex.Message}"); }
        }
        var vids = Variables.Select(v => v.Vid).ToHashSet();
        var rptids = Reports.Select(r => r.Rptid).ToHashSet();
        foreach (var report in Reports) Known($"RPTID {report.Rptid}", report.Vids, "VID", vids.Contains, needed: true); // VID가 없는 S2F33은 그 리포트를 지우라는 뜻이다
        foreach (var item in Events) Known($"CEID {item.Ceid}", item.Rptids, "RPTID", rptids.Contains, needed: false);
        if (problems.Count > 0) return problems;
        try { ReportSetup(); }
        catch (FormatException ex) { problems.Add($"ID 형식 {IdFormat}: {ex.Message}"); } // 예: U1에 넣을 수 없는 CEID
        return problems;
    }

    private Item Id(uint id) => ToId(id, IdFormat);

    /// <summary>번호를 장비의 ID 형식으로. 들어가지 않는 번호면 <see cref="FormatException"/>.</summary>
    public static Item ToId(uint id, SecsFormat format)
    {
        if (format == SecsFormat.A) return A($"{id}");
        try { return Parse($"<{format} {id}>"); }
        catch (FormatException ex) { throw new FormatException($"{id}은(는) {format}에 들어가지 않는 번호입니다", ex); }
    }
}

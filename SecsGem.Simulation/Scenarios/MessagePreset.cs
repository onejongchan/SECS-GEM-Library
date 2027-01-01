using System.Text.Json.Serialization;

namespace SecsGem.Simulation.Scenarios;

/// <summary>
/// 저장해 두고 다시 쓰는 메시지 설정 (메시지 보관함). 항목마다 이름·형식·값을 두고, 값에 {변수}를 쓰면 보낼 때 채운다.
/// 시나리오의 송신 단계는 이 설정을 이름으로 가리킨다 — 설정을 고치면 그 설정을 쓰는 모든 시나리오에 반영된다.
/// </summary>
public sealed class MessagePreset
{
    public string Name { get; set; } = "";

    public string Description { get; set; } = "";

    /// <summary>저장할 때마다 1씩 오른다.</summary>
    public int Version { get; set; }

    public byte Stream { get; set; }

    public byte Function { get; set; }

    /// <summary>W-bit (회신 요청).</summary>
    public bool Wait { get; set; }

    /// <summary>상대의 1차 메시지에 시나리오가 직접 회신하지 않으면 이 설정으로 회신한다 (짝수 Function만). 값의 {1.2}는 받은 메시지의 항목이다.</summary>
    public bool AutoReply { get; set; }

    /// <summary>본문. S1F1처럼 헤더만 있는 메시지는 null.</summary>
    public PresetItem? Body { get; set; }

    /// <summary>예: S2F41 W</summary>
    [JsonIgnore]
    public string Id => $"S{Stream}F{Function}" + (Wait ? " W" : "");

    /// <summary>값의 {이름}을 채워 메시지를 만든다. 값이 틀리면 항목 이름과 경로가 든 <see cref="FormatException"/>.</summary>
    public SecsMessage Build(Func<string, string?> lookup) => new(Stream, Function, Wait, Body?.Build("0", lookup));

    public static MessagePreset From(string name, SecsMessage message) => new()
    {
        Name = name,
        Stream = message.Stream,
        Function = message.Function,
        Wait = message.ReplyExpected,
        Body = message.Item == null ? null : PresetItem.From(message.Item),
    };

    public MessagePreset Clone() => ScenarioJson.Clone(this);

    public override string ToString() => Name;
}

/// <summary>메시지 설정의 항목 하나 (L이면 안에 항목들).</summary>
public sealed class PresetItem
{
    /// <summary>화면에 보일 이름 (예: RCMD, V[3] Kerf 폭).</summary>
    public string Name { get; set; } = "";

    public SecsFormat Format { get; set; }

    /// <summary>L이 아니면 SML에 쓰는 값 그대로: 글자, 또는 공백으로 나눈 숫자(0x 16진수, T/F). {변수}를 쓸 수 있고, 회신이면 {1.2}는 받은 메시지의 항목이다.</summary>
    public string Value { get; set; } = "";

    /// <summary>화면에만 쓰는 단위 (예: mm).</summary>
    public string Unit { get; set; } = "";

    public List<PresetItem> Items { get; set; } = new();

    public static PresetItem From(Item item) => item.Format switch
    {
        SecsFormat.L => new PresetItem { Format = SecsFormat.L, Items = item.Items.Select(From).ToList() },
        SecsFormat.A or SecsFormat.J or SecsFormat.C2 => new PresetItem { Format = item.Format, Value = ScenarioText.ValueText(item) },
        _ => new PresetItem { Format = item.Format, Value = SmlValues(item) },
    };

    internal Item Build(string path, Func<string, string?> lookup)
    {
        if (Format == SecsFormat.L)
            return Item.L(Items.Select((child, i) => child.Build(path == "0" ? $"{i + 1}" : $"{path}.{i + 1}", lookup)));
        try
        {
            var text = ScenarioText.Substitute(Value, lookup);
            return Format switch
            {
                SecsFormat.A => text.Any(c => c > '\xFF') ? throw new FormatException("A에는 1바이트 글자만 넣을 수 있습니다 (한글은 C2)") : Item.A(text),
                SecsFormat.J => Item.J(text),
                SecsFormat.C2 => Item.C2(text),
                _ => Item.Parse($"<{Format} {text}>"),
            };
        }
        catch (FormatException ex)
        {
            throw new FormatException($"항목 {(Name.Length > 0 ? $"'{Name}' " : "")}({path}, {Format}): {ex.Message}", ex);
        }
    }

    // <U4 1 2> -> "1 2", <B 0x10> -> "0x10", <BOOLEAN T> -> "T": Build가 같은 SML로 되돌린다
    private static string SmlValues(Item item)
    {
        var sml = item.ToString();
        int space = sml.IndexOf(' ');
        return space < 0 ? "" : sml[(space + 1)..^1];
    }
}

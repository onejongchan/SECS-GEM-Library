using SecsGem.Simulation.Scenarios;
using static SecsGem.Item;

namespace SecsGem.Simulation.Lots;

/// <summary>호스트가 보낼 명령(S2F41) 하나: 어느 단계의, 어느 Lot이나 Strip, Tray의 것인지.</summary>
public sealed record LotCommand(StepSetting Step, LotRecord Lot, StepRecord Target)
{
    /// <summary>파라미터 값에 {이름}으로 쓸 수 있는 것.</summary>
    public static IReadOnlyList<string> Names(StepScope scope)
    {
        var names = new List<string> { "LOT_ID", "MAGAZINE_ID", "STRIP_COUNT", "STRIP_IDS", "PPID" };
        if (scope == StepScope.Strip) names.Add("STRIP_ID");
        if (scope == StepScope.Tray) names.Add("TRAY_ID");
        return names;
    }

    /// <summary>S2F41 &lt;L RCMD &lt;L &lt;L CPNAME CPVAL&gt;...&gt;&gt;. extraStrips는 STRIP_COUNT를 일부러 틀리게 할 때 더할 수.</summary>
    public SecsMessage Build(string recipe, int extraStrips = 0) => new(2, 41, true, L(A(Step.Rcmd), L(Step.Parameters.Select(p => L(A(p.Name), Value(p, name => name switch
    {
        "LOT_ID" => Lot.LotId,
        "MAGAZINE_ID" => Lot.MagazineId,
        "STRIP_COUNT" => $"{Lot.Strips.Count + extraStrips}",
        "STRIP_IDS" => string.Join(",", Lot.Strips.Select(strip => strip.StripId)),
        "PPID" => recipe,
        _ => Target.Id, // STRIP_ID, TRAY_ID
    }))))));

    /// <summary>
    /// 장비 쪽에서 S2F41을 읽는다: 파라미터 값이 {이름} 하나인 것들의 이름과 받은 값 (L이면 쉼표로 잇는다). 빠진 파라미터가 있으면 null.
    /// </summary>
    public static Dictionary<string, string>? Read(StepSetting step, Item body)
    {
        var values = new Dictionary<string, string>();
        foreach (var parameter in step.Parameters)
        {
            if (body[1].Items.FirstOrDefault(p => ScenarioText.ValueText(p[0]) == parameter.Name)?[1] is not { } sent) return null;
            if (parameter.Value is ['{', .. var name, '}'])
                values[name] = sent.Format == SecsFormat.L ? string.Join(",", sent.Items.Select(ScenarioText.ValueText)) : ScenarioText.ValueText(sent).Trim();
        }
        return values;
    }

    /// <summary>파라미터 하나의 CPVAL. 모르는 {이름}이나 형식에 맞지 않는 값이면 <see cref="FormatException"/>.</summary>
    internal static Item Value(PresetItem parameter, Func<string, string?> lookup) => parameter.Format != SecsFormat.L ? parameter.Build("CPVAL", lookup)
        : L(ScenarioText.Substitute(parameter.Value, lookup).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(A));
}

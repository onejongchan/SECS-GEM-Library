namespace SecsGem.Simulation.Scenarios;

/// <summary>실행 전에 흐름도를 검사한다 (화면의 [검사]). 문제마다 "단계 번호: 설명" 한 줄.</summary>
public static class ScenarioCheck
{
    public static IReadOnlyList<string> Problems(Scenario scenario, Func<string, MessagePreset?> findMessage)
    {
        var problems = new List<string>();
        var steps = scenario.Steps;
        if (steps.Count == 0)
        {
            problems.Add("단계가 없습니다");
            return problems;
        }
        foreach (var same in steps.GroupBy(step => step.Id).Where(group => group.Count() > 1))
            problems.Add($"{same.Key}: 같은 번호의 단계가 {same.Count()}개 있습니다");

        var reached = new HashSet<string>();
        var queue = new Queue<ScenarioStep>(new[] { steps[0] });
        while (queue.TryDequeue(out var step))
        {
            if (!reached.Add(step.Id)) continue;
            foreach (var link in new[] { step.Next, step.Else })
                if (scenario.Find(link) is { } target) queue.Enqueue(target);
        }

        var variables = scenario.Variables.Concat(steps.SelectMany(step => step.Set)).Select(a => a.Variable.Trim()).ToHashSet();
        foreach (var step in steps)
        {
            void Add(string text) => problems.Add($"{step.Id}: {text}");

            // {이름}: 변수, 지금 메시지 항목(받은 메시지가 있는 단계만), 다른 단계 항목 {단계:경로}
            void CheckNames(IEnumerable<string> texts, bool hasMessage)
            {
                foreach (var name in texts.SelectMany(ScenarioText.Names).Distinct())
                {
                    int colon = name.IndexOf(':');
                    if (colon > 0)
                    {
                        if (scenario.Find(name[..colon].Trim()) == null) Add($"{{{name}}}: '{name[..colon]}' 단계가 없습니다");
                    }
                    else if (ScenarioText.IsPath(name))
                    {
                        if (!hasMessage) Add($"{{{name}}}: 이 단계에는 받은 메시지가 없습니다 — 다른 단계의 항목은 {{단계:{name}}}로 씁니다");
                    }
                    else if (!variables.Contains(name)) Add($"{{{name}}} 변수가 없습니다 (시나리오 변수나 변수 설정 단계에 넣으세요)");
                }
            }

            if (!reached.Contains(step.Id)) Add("첫 단계에서 이어지지 않아 실행되지 않습니다");
            foreach (var (link, what) in new[] { (step.Next, step.Kind == StepKind.If ? "참" : "다음"), (step.Else, step.Kind == StepKind.If ? "거짓" : "실패") })
                if (link != null && scenario.Find(link) == null) Add($"{what} 단계 '{link}'가 없습니다");

            var texts = step.Conditions.SelectMany(c => new[] { c.Left, c.Right }).Concat(step.Set.Select(a => a.Value));
            switch (step.Kind)
            {
                case StepKind.Send:
                    var preset = step.Message.Length == 0 ? null : findMessage(step.Message);
                    if (step.Message.Length == 0) Add("보낼 메시지 설정을 고르세요");
                    else if (preset == null) Add($"메시지 설정 '{step.Message}'이(가) 없습니다");
                    else
                    {
                        CheckNames(Values(preset.Body), hasMessage: false);
                        if (preset.Function % 2 == 1 && MessageCatalog.All.FirstOrDefault(spec => spec.Message.Stream == preset.Stream && spec.Message.Function == preset.Function) is { } spec
                            && !spec.IsSentBy(scenario.Role == ScenarioRole.Equipment))
                            Add($"{spec.Message.Name}은(는) 보통 {(scenario.Role == ScenarioRole.Host ? "장비" : "호스트")}가 보내는 메시지입니다");
                    }
                    break;
                case StepKind.Wait:
                    if (!ScenarioText.TryParseName(step.Expect, out byte s, out byte f)) Add("기다릴 메시지를 S6F11처럼 쓰세요");
                    else if (f % 2 == 0 && !steps.Any(o => o.Kind == StepKind.Send && findMessage(o.Message) is { Wait: true } p && p.Stream == s && p.Function + 1 == f))
                        Add($"S{s}F{f}은(는) 회신입니다 — S{s}F{f - 1} W를 보내는 단계가 필요합니다");
                    if (step.Timeout < 0) Add("시간 제한은 0(무제한) 이상이어야 합니다");
                    CheckNames(texts, hasMessage: true);
                    break;
                case StepKind.If:
                    if (step.Conditions.Count == 0) Add("판정 조건이 없습니다");
                    CheckNames(texts, hasMessage: false);
                    break;
                case StepKind.Delay:
                    if (step.Seconds <= 0) Add("지연 시간을 0초보다 크게 정하세요");
                    break;
                case StepKind.SetVariable:
                    if (!step.Set.Any(a => a.Variable.Trim().Length > 0)) Add("값을 넣을 변수가 없습니다");
                    CheckNames(texts, hasMessage: false);
                    break;
            }
        }
        if (!steps.Any(step => step.Kind == StepKind.End)) problems.Add("종료 단계가 없습니다 — 마지막 단계가 끝나면 PASS로 끝납니다");
        return problems;
    }

    private static IEnumerable<string> Values(PresetItem? item) =>
        item == null ? Enumerable.Empty<string>() : item.Items.SelectMany(Values).Prepend(item.Value);
}

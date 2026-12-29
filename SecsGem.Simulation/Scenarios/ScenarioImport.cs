namespace SecsGem.Simulation.Scenarios;

/// <summary>다른 프로젝트의 시나리오를 이 프로젝트의 이름들과 겹치지 않게 맞춘다. 파일을 읽고 쓰는 일은 부르는 쪽이 한다.</summary>
public static class ScenarioImport
{
    /// <summary>
    /// 넣을 시나리오와, 함께 넣을 메시지 설정. 내용이 같은 메시지가 여기 있으면 그것을 쓰고, 이름만 같으면 번호를 붙여 따로 넣는다.
    /// 그쪽에도 없는 메시지는 이름만 남는다 (시나리오 검사가 알려 준다).
    /// </summary>
    /// <param name="theirs">그 프로젝트의 메시지 설정들.</param>
    public static (Scenario Scenario, IReadOnlyList<MessagePreset> Messages) Fit(Scenario scenario, IEnumerable<MessagePreset> theirs, IReadOnlyList<Scenario> scenarios, IReadOnlyList<MessagePreset> messages)
    {
        var copy = scenario.Clone();
        copy.Version = 0;
        copy.Name = Free(copy.Name, scenarios.Select(s => s.Name));
        var added = new List<MessagePreset>();
        foreach (var steps in copy.Steps.Where(step => step.Kind == StepKind.Send).GroupBy(step => step.Message).ToList())
        {
            if (theirs.FirstOrDefault(m => m.Name == steps.Key) is not { } message) continue;
            var known = messages.Concat(added).ToList();
            var used = known.Where(m => Content(m) == Content(message)).OrderByDescending(m => m.Name == message.Name).FirstOrDefault();
            if (used == null)
            {
                used = message.Clone();
                (used.Name, used.Version, used.AutoReply) = (Free(message.Name, known.Select(m => m.Name)), 0, false); // 자동 회신을 켤지는 여기서 정한다
                added.Add(used);
            }
            foreach (var step in steps) step.Message = used.Name;
        }
        return (copy, added);
    }

    // 보내는 내용만 비교한다
    private static string Content(MessagePreset message)
    {
        var copy = message.Clone();
        (copy.Name, copy.Description, copy.Version, copy.AutoReply) = ("", "", 0, false);
        return ScenarioJson.Serialize(copy);
    }

    private static string Free(string name, IEnumerable<string> taken)
    {
        var names = taken.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var free = name.Trim();
        for (int i = 2; names.Contains(free); i++) free = $"{name.Trim()} ({i})";
        return free;
    }
}

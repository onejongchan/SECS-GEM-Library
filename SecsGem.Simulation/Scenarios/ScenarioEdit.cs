namespace SecsGem.Simulation.Scenarios;

/// <summary>
/// 흐름도 편집: 단계를 넣고, 옮기고, 지우면서 앞뒤의 선을 이어 주고, 번호를 흐름 순서대로 다시 매긴다.
/// 화면의 [단계 추가], 붙여넣기, 끌어서 옮기기, 삭제가 모두 이 규칙을 쓴다.
/// </summary>
public static class ScenarioEdit
{
    /// <summary>고른 단계 뒤에(isElse면 실패·거짓 쪽에) 넣는다. 종료 단계를 골랐으면 그 앞에, 고른 단계가 없으면 성공 경로의 끝에 넣는다.</summary>
    public static void Add(Scenario scenario, ScenarioStep step, ScenarioStep? selected, bool isElse = false)
    {
        selected ??= Follow(scenario, scenario.Steps.FirstOrDefault(), new()).LastOrDefault();
        if (selected is { Kind: StepKind.End }) InsertBefore(scenario, step, selected);
        else Insert(scenario, step, selected, isElse);
    }

    /// <summary>from에서 나가는 선(isElse면 실패·거짓 쪽) 위에 넣는다. from이 null이면 첫 단계 앞. 그 선이 가던 단계는 새 단계 뒤로 잇는다.</summary>
    public static void Insert(Scenario scenario, ScenarioStep step, ScenarioStep? from, bool isElse)
    {
        var target = Target(scenario, from, isElse);
        Enter(scenario, step);
        Put(scenario, step, new[] { (from, isElse) }, target, onElse: isElse && step is { Kind: StepKind.If, Else: null });
    }

    /// <summary>target으로 가던 선을 모두 새 단계로 돌리고 target은 그 뒤로 잇는다.</summary>
    public static void InsertBefore(Scenario scenario, ScenarioStep step, ScenarioStep target)
    {
        var lines = LinesTo(scenario, target);
        bool failing = target is { Kind: StepKind.End, Result: EndResult.Fail } || lines.Count > 0 && lines.All(line => line.IsElse);
        Enter(scenario, step);
        Put(scenario, step, lines, target, onElse: failing && step is { Kind: StepKind.If, Else: null });
    }

    /// <summary>
    /// 지운다. 이 단계로 오던 선은 이 단계의 다음 단계로 잇는다 (실패·거짓 쪽에서 IF로 오던 선은 넣을 때처럼 그 IF의 거짓 쪽으로).
    /// 이 단계의 항목을 읽던 {번호:경로}는 {?이름:경로}가 된다: 그 번호를 다른 단계가 받아도 엉뚱한 값을 읽지 않고, 다시 붙여넣으면 되살아난다.
    /// </summary>
    public static void Remove(Scenario scenario, ScenarioStep step)
    {
        Reroute(scenario, step, () => scenario.Steps.Remove(step));
        foreach (var s in scenario.Steps) Rename(s, id => id == step.Id ? "?" + step.Key : id);
    }

    /// <summary>그 선 위로 옮길 수 있는가. 종료 단계, 제자리, 옮기면 첫 단계에서 끊기는 곳(자기가 데리고 가는 가지 안, 이어지지 않은 단계 뒤)은 안 된다.</summary>
    public static bool CanMove(Scenario scenario, ScenarioStep step, ScenarioStep? from, bool isElse)
    {
        if (step.Kind == StepKind.End || from == step || Target(scenario, from, isElse) == step) return false;
        return from == null || StaysLinked(scenario, step, from);
    }

    /// <summary>단계를 빼서 그 선 위로 옮긴다. IF의 다른 쪽 가지와 실패 쪽 선은 그대로 데리고 간다. 옮길 수 없는 자리면 아무 일도 하지 않는다.</summary>
    public static void Move(Scenario scenario, ScenarioStep step, ScenarioStep? from, bool isElse)
    {
        if (!CanMove(scenario, step, from, isElse)) return;
        bool onElse = EntersOnElse(scenario, step);
        Reroute(scenario, step, () => Put(scenario, step, new[] { (from, isElse) }, Target(scenario, from, isElse), onElse));
    }

    /// <summary>한 칸 위로(앞 단계의 앞) 또는 아래로(다음 단계의 뒤) 옮긴다. 옮길 곳이 없으면 false.</summary>
    public static bool MoveBy(Scenario scenario, ScenarioStep step, bool up)
    {
        if (step.Kind == StepKind.End) return false;
        if (!up)
        {
            if (Target(scenario, step, false) is not { } next || next.Kind == StepKind.End || !CanMove(scenario, step, next, false)) return false;
            Move(scenario, step, next, false);
            return true;
        }
        if (scenario.Steps.Find(s => s != step && s.Next == step.Id && StaysLinked(scenario, step, s)) is not { } previous) return false;
        bool onElse = EntersOnElse(scenario, step);
        Reroute(scenario, step, () => Put(scenario, step, LinesTo(scenario, previous).Where(line => line.From != step).ToList(), previous, onElse));
        return true;
    }

    /// <summary>복사해 둘 사본. 실패·거짓 쪽 단계와 {번호:경로}는 번호가 바뀌어도 찾게 ?이름으로 적어 둔다.</summary>
    public static ScenarioStep Copy(Scenario scenario, ScenarioStep step)
    {
        var copy = ScenarioJson.Clone(step);
        copy.Origin = step.Key;
        copy.Next = null;
        Rename(copy, id => scenario.Find(id) is { } target ? "?" + target.Key : id);
        return copy;
    }

    /// <summary>사본에서 넣을 단계를 만든다. 다른 시나리오에 넣을 때는 원래 시나리오의 단계를 가리키던 것을 지운다 (우연히 이름이 같은 단계를 가리키지 않게).</summary>
    public static ScenarioStep Paste(ScenarioStep copy, bool sameScenario)
    {
        var step = ScenarioJson.Clone(copy);
        if (sameScenario) return step;
        step.Origin = "";
        Rename(step, _ => "?");
        return step;
    }

    /// <summary>
    /// 번호를 흐름 순서대로 다시 매기고(성공 경로를 끝까지, 그다음 실패·거짓 가지를 나온 순서대로) 선과 {번호:경로}도 함께 고친다. 단계 목록도 그 순서가 된다.
    /// 메시지 설정이 단계 번호를 쓰면 그대로 둔다: 설정은 다른 시나리오와 함께 쓰므로 여기서 고칠 수 없다.
    /// </summary>
    public static void Renumber(Scenario scenario, Func<string, MessagePreset?> findMessage)
    {
        if (scenario.Steps.Any(step => step.Kind == StepKind.Send
            && ScenarioCheck.Values(findMessage(step.Message)?.Body).SelectMany(ScenarioText.Names).Any(name => name.IndexOf(':') > 0))) return;
        var order = new List<ScenarioStep>();
        var seen = new HashSet<ScenarioStep>();
        foreach (var root in scenario.Steps) // 첫 단계부터. 이어지지 않은 단계는 그 뒤
        {
            var heads = new Queue<ScenarioStep>(new[] { root });
            while (heads.TryDequeue(out var head))
                foreach (var step in Follow(scenario, head, seen))
                {
                    order.Add(step);
                    if (scenario.Find(step.Else) is { } branch) heads.Enqueue(branch);
                }
        }
        var ids = new Dictionary<string, string>();
        for (int i = 0; i < order.Count; i++) ids.TryAdd(order[i].Id, $"{i + 1:00}");
        foreach (var step in order) Rename(step, id => ids.GetValueOrDefault(id) ?? (id.StartsWith('?') ? id : "?" + id));
        for (int i = 0; i < order.Count; i++)
        {
            var (step, id) = (order[i], $"{i + 1:00}");
            step.Origin = step.Key == id ? "" : step.Key; // 제 번호로 돌아왔으면 다시 비운다: 넣었다가 지운 시나리오는 처음과 같다
            step.Id = id;
        }
        scenario.Steps.Clear();
        scenario.Steps.AddRange(order);
    }

    // 다음(성공·참) 선을 따라간다. 되돌아가는 선이 있어도 한 바퀴만
    private static IEnumerable<ScenarioStep> Follow(Scenario scenario, ScenarioStep? step, HashSet<ScenarioStep> seen)
    {
        for (; step != null && seen.Add(step); step = scenario.Find(step.Next)) yield return step;
    }

    private static ScenarioStep? Target(Scenario scenario, ScenarioStep? from, bool isElse) =>
        from == null ? scenario.Steps.FirstOrDefault() : scenario.Find(isElse ? from.Else : from.Next);

    // 이 단계로 오는 선들. 첫 단계면 시작(From = null)도
    private static List<(ScenarioStep? From, bool IsElse)> LinesTo(Scenario scenario, ScenarioStep step) => scenario.Steps
        .SelectMany(from => new[] { (From: (ScenarioStep?)from, IsElse: false), (From: from, IsElse: true) }).Prepend((From: null, IsElse: false))
        .Where(line => Target(scenario, line.From, line.IsElse) == step).ToList();

    // 실패·거짓 쪽에서만 들어오는 IF: 거짓 쪽이 이어지는 쪽이고 참 쪽이 데리고 다니는 가지다
    private static bool EntersOnElse(Scenario scenario, ScenarioStep step) =>
        step.Kind == StepKind.If && LinesTo(scenario, step) is { Count: > 0 } lines && lines.All(line => line.IsElse);

    // step을 from 뒤로 옮겨도 첫 단계에서 이어지는가: step을 빼도 from에 닿아야 한다. 이미 끊겨 있는 step은 자기가 데리고 가는 가지만 아니면 된다
    private static bool StaysLinked(Scenario scenario, ScenarioStep step, ScenarioStep from)
    {
        static string?[] Both(ScenarioStep s) => new[] { s.Next, s.Else };
        bool onElse = EntersOnElse(scenario, step);
        return scenario.Reach(Both).Contains(step)
            ? scenario.Reach(s => s == step ? new[] { onElse ? s.Else : s.Next } : Both(s)).Contains(from)
            : Target(scenario, step, !onElse) is not { } branch || !scenario.Reach(Both, branch).Contains(from);
    }

    private static void Link(Scenario scenario, ScenarioStep? from, bool isElse, ScenarioStep? to)
    {
        if (from == null)
        {
            if (to == null) return;
            scenario.Steps.Remove(to);
            scenario.Steps.Insert(0, to);
        }
        else if (isElse) from.Else = to?.Id;
        else from.Next = to?.Id;
    }

    // lines가 모두 step으로 오고, step에서는 target으로 간다 (onElse면 거짓 쪽으로)
    private static void Put(Scenario scenario, ScenarioStep step, IReadOnlyList<(ScenarioStep? From, bool IsElse)> lines, ScenarioStep? target, bool onElse)
    {
        foreach (var (from, isElse) in lines) Link(scenario, from, isElse, step);
        if (step.Kind == StepKind.End) return;
        if (target == null && !onElse && lines.Any(line => line.IsElse))
        {
            // 빈 실패 쪽은 FAIL이지만 넣은 단계의 뒤가 비면 PASS로 끝난다
            target = new ScenarioStep { Kind = StepKind.End, Result = EndResult.Fail };
            Enter(scenario, target);
        }
        Link(scenario, step, onElse, target);
    }

    // 들어오던 선을 모두 step의 다음으로 이어 step을 흐름에서 뺀 뒤 put을 한다
    private static void Reroute(Scenario scenario, ScenarioStep step, Action put)
    {
        var lines = LinesTo(scenario, step).Where(line => line.From != step).ToList();
        foreach (var (from, isElse) in lines)
        {
            var rest = Target(scenario, step, isElse && step.Kind == StepKind.If);
            Link(scenario, from, isElse, rest == step ? null : rest);
        }
        put();
        foreach (var (from, isElse) in lines)
            if (from != null && Target(scenario, from, isElse) == from) Link(scenario, from, isElse, null); // 둘이 돌던 반복에서 하나를 빼면 혼자 쉬지 않고 돈다
    }

    // 쓰지 않는 번호를 주어 목록에 넣고, 이 시나리오에 있는 단계의 ?이름을 번호로 바꾼다
    private static void Enter(Scenario scenario, ScenarioStep step)
    {
        if (step.Origin.Length == 0 || scenario.Steps.Any(s => s.Key == step.Origin)) step.Origin = Guid.NewGuid().ToString("N")[..8];
        int last = scenario.Steps.Select(s => int.TryParse(s.Id, out int n) ? n : 0).DefaultIfEmpty().Max();
        step.Id = $"{last + 1:00}";
        scenario.Steps.Add(step);
        foreach (var s in scenario.Steps) Rename(s, id => id.StartsWith('?') && scenario.Steps.Find(o => o.Key == id[1..]) is { } found ? found.Id : id);
        if (step.Else?.StartsWith('?') == true) step.Else = null;
    }

    // 단계가 가리키는 번호들(선, 조건과 변수의 {번호:경로})을 바꾼다
    private static void Rename(ScenarioStep step, Func<string, string> map)
    {
        step.Next = step.Next == null ? null : map(step.Next);
        step.Else = step.Else == null ? null : map(step.Else);
        foreach (var c in step.Conditions) (c.Left, c.Right) = (ScenarioText.RenameSteps(c.Left, map), ScenarioText.RenameSteps(c.Right, map));
        foreach (var a in step.Set) a.Value = ScenarioText.RenameSteps(a.Value, map);
    }
}

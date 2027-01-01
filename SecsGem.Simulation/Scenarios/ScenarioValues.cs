namespace SecsGem.Simulation.Scenarios;

/// <summary>
/// {이름}의 값을 찾고 조건을 판정한다: 변수 {LotId}, 지금 단계 메시지의 항목 {3.1.2}, 다른 단계 메시지의 항목 {03:3.1.2}, 메시지에 든 맵의 값 {1.1.2.1.2.Good}.
/// 실행기와 화면의 [이전 실행값으로 확인]이 함께 쓴다.
/// </summary>
/// <param name="Current">지금 단계가 받은 메시지. 회신을 보내는 단계면 회신할 메시지.</param>
/// <param name="Variable">변수의 값. 없으면 null.</param>
/// <param name="StepMessage">그 번호의 단계가 받은(보낸) 메시지. 없으면 null.</param>
public sealed record ScenarioValues(SecsMessage? Current, Func<string, string?> Variable, Func<string, SecsMessage?> StepMessage)
{
    /// <summary>{이름}의 값. 없으면 null.</summary>
    public string? Lookup(string name) => Locate(name) is { } at
        ? ScenarioText.Find(at.Message?.Item, at.Path) is { } item ? ScenarioText.ValueText(item) : null
        : Variable(name);

    /// <summary>조건 하나를 판정한다. 값을 못 구하면 거짓이고 Note가 그 이유다.</summary>
    public Judgement Judge(Condition condition)
    {
        var judgement = new Judgement { Condition = condition.ToString(), Left = condition.Left, Op = condition.Op, Expected = condition.Right };
        try
        {
            judgement.Actual = ScenarioText.Substitute(condition.Left, Lookup);
            judgement.Expected = ScenarioText.Substitute(condition.Right, Lookup);
            (judgement.Passed, judgement.Note) = ScenarioText.Compare(judgement.Actual, condition.Op, judgement.Expected);
            if (condition.Left.Trim() is ['{', .. var name, '}'] && Locate(name.Trim()) is { } at) judgement.Code = ReplyCode.Describe(at.Message, at.Path);
            if (judgement.Code.Length > 0) judgement.Note = "";
        }
        catch (FormatException ex) { judgement.Note = ex.Message; }
        return judgement;
    }

    // 이름이 메시지 항목이면 그 메시지와 경로. 변수면 null
    private (SecsMessage? Message, string Path)? Locate(string name)
    {
        int colon = name.IndexOf(':');
        if (colon > 0) return (StepMessage(name[..colon].Trim()), name[(colon + 1)..].Trim());
        return ScenarioText.IsPath(name) ? (Current, name) : null;
    }
}

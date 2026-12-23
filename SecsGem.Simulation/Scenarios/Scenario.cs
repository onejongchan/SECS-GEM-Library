using System.Text.Json.Serialization;

namespace SecsGem.Simulation.Scenarios;

/// <summary>시나리오를 실행하는 쪽. Host는 보통 Active로 접속하고, Equipment는 Passive로 접속을 기다린다.</summary>
public enum ScenarioRole
{
    Host,
    Equipment,
}

/// <summary>흐름도 단계의 종류.</summary>
public enum StepKind
{
    /// <summary>메시지 설정 하나를 보낸다. 짝수 Function(SxF0 포함)이면 받은 1차 메시지에 대한 회신으로 보낸다.</summary>
    Send,

    /// <summary>메시지를 기다린다. 짝수 Function이면 앞에서 보낸 W 메시지의 회신을, 홀수면 상대가 먼저 보내는 메시지를 기다린다.</summary>
    Wait,

    /// <summary>조건을 판정해 참이면 Next, 거짓이면 Else로 간다.</summary>
    If,

    /// <summary>정해진 시간만큼 쉰다.</summary>
    Delay,

    /// <summary>변수에 값을 넣는다.</summary>
    SetVariable,

    /// <summary>실행을 PASS나 FAIL로 끝낸다.</summary>
    End,
}

public enum CompareOp
{
    Equal,
    NotEqual,
    Greater,
    GreaterOrEqual,
    Less,
    LessOrEqual,

    /// <summary>글자가 들어 있는가.</summary>
    Contains,
}

public enum EndResult
{
    Pass,
    Fail,
}

/// <summary>
/// 시나리오: 단계들을 Next(성공·참)와 Else(실패·거짓·시간 초과)로 이은 흐름도. 첫 단계부터 실행한다.
/// 글자 값의 {이름}은 실행할 때 채운다 — 변수 {LotId}, 지금 단계 메시지의 항목 {3.1.2}, 다른 단계 메시지의 항목 {03:3.1.2}.
/// 항목 경로는 1부터 세는 L 안의 순서이고 {0}은 본문 전체다 (본문이 L이 아니면 {1}도 본문).
/// </summary>
public sealed class Scenario
{
    public string Name { get; set; } = "";

    public string Description { get; set; } = "";

    /// <summary>저장할 때마다 1씩 오른다. 실행 이력에 같이 남는다.</summary>
    public int Version { get; set; }

    public ScenarioRole Role { get; set; }

    /// <summary>변수와 처음 값.</summary>
    public List<Assignment> Variables { get; set; } = new();

    /// <summary>첫 단계가 시작 단계다.</summary>
    public List<ScenarioStep> Steps { get; set; } = new();

    public ScenarioStep? Find(string? id) => id == null ? null : Steps.Find(step => step.Id == id);

    /// <summary>다른 버전의 시나리오에 있는 이 단계와 같은 단계 (사이에 단계를 넣어 번호가 밀려도 찾는다).</summary>
    public ScenarioStep? Same(ScenarioStep step) => Steps.Find(s => s.Key == step.Key);

    // start(없으면 첫 단계)부터 links가 주는 선을 따라가 닿는 단계들
    internal HashSet<ScenarioStep> Reach(Func<ScenarioStep, IEnumerable<string?>> links, ScenarioStep? start = null)
    {
        var reached = new HashSet<ScenarioStep>();
        var queue = new Queue<ScenarioStep>(start == null ? Steps.Take(1) : new[] { start });
        while (queue.TryDequeue(out var step))
            if (reached.Add(step))
                foreach (var link in links(step))
                    if (Find(link) is { } next) queue.Enqueue(next);
        return reached;
    }

    public Scenario Clone() => ScenarioJson.Clone(this);
}

/// <summary>흐름도의 단계 하나. 종류마다 쓰는 속성이 다르다 (나머지는 비워 둔다).</summary>
public sealed class ScenarioStep
{
    /// <summary>단계 번호 (예: "05"). 시나리오 안에서 겹치지 않는다. 단계를 넣거나 옮기면 흐름 순서대로 다시 매긴다 (<see cref="ScenarioEdit.Renumber"/>).</summary>
    public string Id { get; set; } = "";

    /// <summary>번호가 바뀌어도 같은 단계임을 알아보는 이름. 비어 있으면 번호가 그 이름이다.</summary>
    public string Origin { get; set; } = "";

    [JsonIgnore]
    public string Key => Origin.Length > 0 ? Origin : Id;

    public StepKind Kind { get; set; }

    /// <summary>흐름도에 보일 설명 (예: Kerf 폭 범위 확인).</summary>
    public string Title { get; set; } = "";

    /// <summary>성공·참일 때 갈 단계. 없으면 여기서 PASS로 끝난다.</summary>
    public string? Next { get; set; }

    /// <summary>실패·거짓·시간 초과일 때 갈 단계. 없으면 여기서 FAIL로 끝난다.</summary>
    public string? Else { get; set; }

    /// <summary>이 단계를 실행하기 전에 멈춘다.</summary>
    public bool Breakpoint { get; set; }

    /// <summary>Send: 보낼 메시지 설정의 이름.</summary>
    public string Message { get; set; } = "";

    /// <summary>Wait: 기다릴 메시지 (예: S6F11).</summary>
    public string Expect { get; set; } = "";

    /// <summary>Wait: 기다리는 최대 시간(초). 0이면 회신은 T3까지, 1차 메시지는 끝없이 기다린다.</summary>
    public double Timeout { get; set; }

    /// <summary>Delay: 쉬는 시간(초).</summary>
    public double Seconds { get; set; }

    /// <summary>
    /// Wait: 받은 1차 메시지는 조건에 맞는 것만 받는다 (나머지는 다른 단계 몫). 회신은 조건에 안 맞으면 실패다.
    /// If: 판정할 조건.
    /// </summary>
    public List<Condition> Conditions { get; set; } = new();

    /// <summary>true면 조건 하나만 맞아도 된다 (OR). false면 모두 맞아야 한다 (AND).</summary>
    public bool Any { get; set; }

    /// <summary>Wait·SetVariable: 변수에 넣을 값. 값이 '='로 시작하면 사칙연산으로 계산한다 (예: = {Count} + 1).</summary>
    public List<Assignment> Set { get; set; } = new();

    /// <summary>End: PASS 또는 FAIL.</summary>
    public EndResult Result { get; set; }
}

/// <summary>비교 조건 하나. 둘 다 숫자면 숫자로, 아니면 글자로 비교한다.</summary>
public sealed class Condition
{
    /// <summary>비교할 값 (예: {KerfWidth}, {2}, {03:3.1.2.3}).</summary>
    public string Left { get; set; } = "";

    public CompareOp Op { get; set; }

    /// <summary>기준값 (예: 0.050, {Limit}).</summary>
    public string Right { get; set; } = "";

    public override string ToString() => $"{Left} {ScenarioText.Symbol(Op)} {Right}";
}

/// <summary>변수 이름과 값.</summary>
public sealed class Assignment
{
    public string Variable { get; set; } = "";

    public string Value { get; set; } = "";

    public override string ToString() => $"{Variable} = {Value}";
}

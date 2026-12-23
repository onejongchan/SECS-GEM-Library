namespace SecsGem.Simulation.Scenarios;

public enum RunOutcome
{
    Running,
    Passed,
    Failed,
    Stopped,
}

public enum StepOutcome
{
    Running,

    /// <summary>성공·참 — Next로 갔다.</summary>
    Passed,

    /// <summary>실패·거짓·시간 초과 — Else로 갔다.</summary>
    Branched,

    /// <summary>실패했는데 갈 곳이 없거나 FAIL 종료 — 실행이 여기서 실패로 끝났다.</summary>
    Failed,
}

/// <summary>시나리오 실행 한 번의 기록 (실행 이력). 실행한 시나리오와 메시지 설정, 시작 변수값도 같이 남겨 나중에 비교·재실행한다.</summary>
public sealed class RunRecord
{
    /// <summary>예: RUN-025 (저장할 때 정한다).</summary>
    public string Id { get; set; } = "";

    public string Scenario { get; set; } = "";

    public int ScenarioVersion { get; set; }

    public ScenarioRole Role { get; set; }

    public DateTime Started { get; set; }

    public double Seconds { get; set; }

    public RunOutcome Outcome { get; set; }

    /// <summary>한 줄 결과 (예: 05 Kerf 폭 범위 확인: 거짓 — ...).</summary>
    public string Summary { get; set; } = "";

    /// <summary>문제 단계: FAIL로 끝났을 때 마지막으로 실패·거짓 경로를 탄 단계.</summary>
    public string? ProblemStep { get; set; }

    /// <summary>시작할 때 변수값 (다시 실행할 때 입력값으로 불러온다).</summary>
    public List<Assignment> Inputs { get; set; } = new();

    /// <summary>끝났을 때 변수값.</summary>
    public List<Assignment> Variables { get; set; } = new();

    /// <summary>실행한 순서대로 (반복하면 같은 단계가 여러 번).</summary>
    public List<StepResult> Steps { get; set; } = new();

    public List<CommEntry> Log { get; set; } = new();

    /// <summary>실행한 그대로의 시나리오.</summary>
    public Scenario? Snapshot { get; set; }

    /// <summary>실행에 쓴 메시지 설정.</summary>
    public List<MessagePreset> Messages { get; set; } = new();

    /// <summary>그 단계를 마지막으로 실행한 결과.</summary>
    public StepResult? Last(string stepId) => Steps.FindLast(step => step.StepId == stepId);
}

/// <summary>단계를 한 번 실행한 결과.</summary>
public sealed class StepResult
{
    public string StepId { get; set; } = "";

    public StepKind Kind { get; set; }

    public StepOutcome Outcome { get; set; }

    /// <summary>무엇을 했고 왜 그 길로 갔는지 (예: 10초 동안 S6F11 수신 없음).</summary>
    public string Detail { get; set; } = "";

    public DateTime Started { get; set; }

    public double Seconds { get; set; }

    /// <summary>이 단계가 보내거나 받은 메시지 SML.</summary>
    public string Message { get; set; } = "";

    public List<Judgement> Judgements { get; set; } = new();

    /// <summary>이 단계에서 변수에 넣은 값.</summary>
    public List<Assignment> Values { get; set; } = new();
}

/// <summary>조건 하나의 판정 근거: 기준값, 실제값, 결과, 차이.</summary>
public sealed class Judgement
{
    /// <summary>조건 그대로 (예: {KerfWidth} &lt;= 0.050).</summary>
    public string Condition { get; set; } = "";

    public string Left { get; set; } = "";

    public CompareOp Op { get; set; }

    public string Actual { get; set; } = "";

    public string Expected { get; set; } = "";

    public bool Passed { get; set; }

    /// <summary>틀렸을 때 얼마나 벗어났는지, 또는 값을 못 구한 이유.</summary>
    public string Note { get; set; } = "";
}

/// <summary>통신 로그 한 줄.</summary>
public sealed class CommEntry
{
    public DateTime Time { get; set; }

    /// <summary>이 메시지를 다룬 단계 (받은 메시지는 기다리던 단계가 가져가면 그 단계로 바뀐다).</summary>
    public string StepId { get; set; } = "";

    public bool Sent { get; set; }

    /// <summary>예: S2F41 W</summary>
    public string Message { get; set; } = "";

    /// <summary>값 요약.</summary>
    public string Data { get; set; } = "";

    /// <summary>예: 송신, 회신 수신, 수신 — 자동 회신, T3 초과.</summary>
    public string Result { get; set; } = "";

    public string Sml { get; set; } = "";
}

public enum RunEvent
{
    StepStarted,
    StepFinished,
    LogAdded,
    LogChanged,
    VariableChanged,
    Paused,
    Resumed,
}

/// <summary>실행 중 알림. 화면은 이것으로 흐름도·로그·변수를 갱신한다.</summary>
public sealed record RunUpdate(RunEvent Event, StepResult? Step = null, CommEntry? Entry = null, Assignment? Variable = null, string? StepId = null);

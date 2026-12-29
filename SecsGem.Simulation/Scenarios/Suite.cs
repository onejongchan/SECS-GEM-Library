using System.Diagnostics;
using System.Text.Json.Serialization;

namespace SecsGem.Simulation.Scenarios;

/// <summary>연속 실행: 시나리오 여러 개를 정한 순서대로 돌리고 결과를 하나로 모은다 (고객사 점검표, 반복 시험).</summary>
public sealed class Suite
{
    public string Name { get; set; } = "";

    public string Description { get; set; } = "";

    public List<SuiteItem> Items { get; set; } = new();

    /// <summary>목록 전체를 몇 번 되풀이하는가.</summary>
    public int Repeat { get; set; } = 1;

    /// <summary>시나리오 하나가 끝나고 다음 것을 시작하기까지 쉬는 시간(초). 장비가 앞의 일을 마칠 틈이 필요할 때 쓴다.</summary>
    public double Interval { get; set; }

    /// <summary>PASS가 아닌 시나리오가 나오면 거기서 끝낸다. 아니면 남은 것도 실행한다.</summary>
    public bool StopOnFailure { get; set; }

    /// <summary>실행하기 전에 고칠 것, 한 줄에 하나. role은 지금 연결의 역할.</summary>
    public IReadOnlyList<string> Problems(ScenarioRole role, Func<string, Scenario?> findScenario, Func<string, MessagePreset?> findMessage)
    {
        if (Items.Count == 0) return new[] { "실행할 시나리오가 없습니다" };
        var problems = new List<string>();
        for (int i = 0; i < Items.Count; i++)
        {
            var item = Items[i];
            string at = $"{i + 1} {item.Scenario}";
            if (findScenario(item.Scenario) is not { } scenario)
            {
                problems.Add($"{at}: 시나리오가 없습니다");
                continue;
            }
            if (scenario.Role != role) problems.Add($"{at}: {scenario.Role} 역할의 시나리오인데 지금 연결은 {role} 역할입니다");
            problems.AddRange(item.Inputs.Where(input => !scenario.Variables.Any(v => v.Variable.Trim() == input.Variable.Trim()))
                .Select(input => $"{at}: {input.Variable} 변수가 시나리오에 없습니다"));
            problems.AddRange(ScenarioCheck.Problems(scenario, findMessage).Select(problem => $"{at}: {problem}"));
        }
        return problems;
    }

    /// <summary>
    /// 차례로 실행해 record에 결과를 더한다. 시나리오는 시작할 때의 것을 끝까지 쓰고, 단계의 멈춤 표시는 지나친다.
    /// 부른 쪽의 스레드에서 이어지므로 화면은 changed에서 바로 그려도 된다.
    /// </summary>
    /// <param name="run">시나리오 하나를 처음 값(inputs)을 바꿔 실행한다. stop이 오면 그 실행도 멈춰야 한다.</param>
    /// <param name="changed">결과 하나가 더해졌거나(Running) 끝났다.</param>
    public async Task RunAsync(SuiteRecord record, Func<string, Scenario?> findScenario, Func<Scenario, IReadOnlyList<Assignment>, Task<RunRecord>> run,
        Action<SuiteResult> changed, CancellationToken stop = default)
    {
        var watch = Stopwatch.StartNew();
        var plan = Items.Select(item => (item.Scenario, item.Inputs, Found: findScenario(item.Scenario)?.Clone())).ToList();
        foreach (var step in plan.SelectMany(item => item.Found?.Steps ?? new())) step.Breakpoint = false; // 이어 줄 사람이 없다
        var rounds = Enumerable.Range(1, Math.Max(Repeat, 1)).SelectMany(round => plan.Select(item => (Round: round, Item: item)));
        foreach (var (round, item) in rounds)
        {
            if (record.Results.Count > 0 && Interval > 0)
                try { await Task.Delay(TimeSpan.FromSeconds(Interval), stop); }
                catch (OperationCanceledException) { }
            if (stop.IsCancellationRequested) break;
            var result = new SuiteResult { Round = round, Scenario = item.Scenario, Started = DateTime.Now };
            record.Results.Add(result);
            changed(result);
            if (item.Found != null) result.Set(await run(item.Found, item.Inputs));
            else (result.Outcome, result.Summary) = (RunOutcome.Failed, "시나리오가 없습니다");
            changed(result);
            if (result.Outcome == RunOutcome.Stopped || StopOnFailure && result.Outcome != RunOutcome.Passed) break;
        }
        record.Seconds = watch.Elapsed.TotalSeconds;
        record.Outcome = stop.IsCancellationRequested || record.Results.Any(r => r.Outcome == RunOutcome.Stopped) ? RunOutcome.Stopped
            : record.Results.Count > 0 && record.Results.All(r => r.Outcome == RunOutcome.Passed) ? RunOutcome.Passed : RunOutcome.Failed;
    }
}

/// <summary>연속 실행의 한 줄: 시나리오와, 여기서만 다르게 쓸 처음 값.</summary>
public sealed class SuiteItem
{
    public string Scenario { get; set; } = "";

    /// <summary>없는 변수는 시나리오에 정한 처음 값을 쓴다.</summary>
    public List<Assignment> Inputs { get; set; } = new();
}

/// <summary>연속 실행 한 번의 결과. 시나리오마다의 자세한 기록은 실행 이력(<see cref="RunRecord"/>)에 있다.</summary>
public sealed class SuiteRecord
{
    /// <summary>예: SUITERUN-003 (저장할 때 정한다).</summary>
    public string Id { get; set; } = "";

    public string Suite { get; set; } = "";

    public ScenarioRole Role { get; set; }

    /// <summary>연결 설정 (예: Active 192.168.0.10:5000, Device ID 0).</summary>
    public string Link { get; set; } = "";

    /// <summary>S1F14로 받은 장비의 모델과 소프트웨어 버전. 모르면 빈 글자.</summary>
    public string Equipment { get; set; } = "";

    public DateTime Started { get; set; }

    public double Seconds { get; set; }

    public RunOutcome Outcome { get; set; }

    /// <summary>실행한 순서대로.</summary>
    public List<SuiteResult> Results { get; set; } = new();

    [JsonIgnore]
    public string Summary => $"{Results.Count}개 중 {Results.Count(r => r.Outcome == RunOutcome.Passed)}개 PASS";
}

/// <summary>연속 실행에서 시나리오 하나의 결과.</summary>
public sealed class SuiteResult
{
    /// <summary>몇 번째 되풀이인가 (1부터).</summary>
    public int Round { get; set; }

    public string Scenario { get; set; } = "";

    /// <summary>실행 이력의 번호 (RUN-###).</summary>
    public string Run { get; set; } = "";

    public DateTime Started { get; set; }

    public double Seconds { get; set; }

    public RunOutcome Outcome { get; set; }

    public string? ProblemStep { get; set; }

    public string Summary { get; set; } = "";

    internal void Set(RunRecord run) =>
        (Run, Seconds, Outcome, ProblemStep, Summary) = (run.Id, run.Seconds, run.Outcome, run.ProblemStep, run.Summary);
}

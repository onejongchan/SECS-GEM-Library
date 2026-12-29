using SecsGem.Simulation;
using SecsGem.Simulation.Scenarios;

namespace SecsGem.Tests;

// 연속 실행과 GEM 기본 점검
internal sealed partial class Checks
{
    public async Task Suites()
    {
        await using var pair = new ScenarioPair(this);
        Check(await WaitUntil(() => pair.Virtual.IsCommunicating), "connected");
        var messages = GemCheck.Messages().ToDictionary(message => message.Name);
        var scenarios = GemCheck.Scenarios().ToDictionary(scenario => scenario.Name);
        var suite = GemCheck.Suite();
        MessagePreset? Message(string name) => messages.GetValueOrDefault(name);
        Scenario? Find(string name) => scenarios.GetValueOrDefault(name);
        async Task<SuiteRecord> Run(Suite suite, Action<SuiteResult>? changed = null, CancellationToken stop = default)
        {
            var record = new SuiteRecord();
            await suite.RunAsync(record, Find, (scenario, inputs) => pair.RunHost(scenario, Message, inputs), changed ?? (_ => { }), stop);
            return record;
        }

        var problems = suite.Problems(ScenarioRole.Host, Find, Message);
        Check(suite.Items.Count == 13 && problems.Count == 0, $"the basic GEM check has {suite.Items.Count} scenarios and nothing to correct ({string.Join(" / ", problems)})");
        var used = scenarios.Values.SelectMany(s => s.Steps).Where(s => s.Kind == StepKind.Send).Select(s => s.Message).ToHashSet();
        Check(used.SetEquals(messages.Keys), $"every message of it is used ({string.Join(", ", messages.Keys.Except(used))})");
        var states = new List<RunOutcome>();
        var record = await Run(suite, result => states.Add(result.Outcome));
        Check(record is { Outcome: RunOutcome.Passed, Summary: "13개 중 13개 PASS" }, $"the virtual equipment passes it without knowing any ID ({string.Join(" / ", record.Results.Where(r => r.Outcome != RunOutcome.Passed).Select(r => $"{r.Scenario}: {r.Summary}"))})");
        Check(states.Count == 26 && states.Chunk(2).All(pair => pair.SequenceEqual(new[] { RunOutcome.Running, RunOutcome.Passed })), "each result is shown when it starts and when it ends");
        record = await Run(suite);
        Check(record.Outcome == RunOutcome.Passed, "and again: the check leaves no report behind");

        scenarios["A"] = new Scenario { Name = "A", Variables = { Var("Want", "2"), Var("Have", "1") }, Steps = { If("01", null, null, Cond("{Have}", CompareOp.Equal, "{Want}")) } };
        scenarios["B"] = new Scenario { Name = "B", Steps = { new() { Id = "01", Kind = StepKind.Delay, Seconds = 0.05, Breakpoint = true } } };
        var mixed = new Suite { Items = { new() { Scenario = "A" }, new() { Scenario = "A", Inputs = { Var("Have", "2") } }, new() { Scenario = "none" }, new() { Scenario = "B" } }, Repeat = 2 };
        record = await Run(mixed, result => { if (result is { Round: 1, Scenario: "B" }) scenarios.Remove("B"); });
        string Results(SuiteRecord r) => $"{r.Outcome}: " + string.Join(" ", r.Results.Select(x => $"{x.Round}{x.Scenario}:{x.Outcome}"));
        Check(Results(record) == "Failed: 1A:Failed 1A:Passed 1none:Failed 1B:Passed 2A:Failed 2A:Passed 2none:Failed 2B:Passed" && record.Results[0] is { ProblemStep: "01" } && record.Results[2].Summary == "시나리오가 없습니다",
              $"start values per line, a missing scenario fails, all of it twice, with the scenarios of the start and past their breakpoints ({Results(record)})");
        (mixed.StopOnFailure, mixed.Interval) = (true, 0.2);
        mixed.Items.RemoveAt(0);
        record = await Run(mixed);
        Check(Results(record) == "Failed: 1A:Passed 1none:Failed" && record.Seconds >= 0.19, $"stops at the first failure when asked to, and rests in between ({Results(record)}, {record.Seconds:0.00}s)");
        using var stop = new CancellationTokenSource();
        suite.Interval = 60;
        record = await Run(suite, result => { if (result.Outcome == RunOutcome.Passed) stop.CancelAfter(50); }, stop.Token);
        Check(record.Outcome == RunOutcome.Stopped && record.Results.Count == 1 && record.Seconds < 10, "stopping starts no further scenario, and need not wait for the rest to be over");

        scenarios["E"] = new Scenario { Name = "E", Role = ScenarioRole.Equipment, Steps = { End("01", EndResult.Pass) } };
        var wrong = new Suite { Items = { new() { Scenario = "A", Inputs = { Var("Lot", "1") } }, new() { Scenario = "none" }, new() { Scenario = "E" } } }.Problems(ScenarioRole.Host, Find, Message);
        Check(wrong.Count == 4 && wrong[0] == "1 A: Lot 변수가 시나리오에 없습니다" && wrong[1].StartsWith("1 A: 종료 단계가") && wrong[2] == "2 none: 시나리오가 없습니다" && wrong[3].StartsWith("3 E: Equipment 역할"),
              $"what to correct is told before the start ({string.Join(" / ", wrong)})");

        var saved = ScenarioJson.Clone(mixed);
        Check(saved is { Repeat: 2, Interval: 0.2, StopOnFailure: true, Items.Count: 3 } && saved.Items[0].Inputs[0].Value == "2" && ScenarioJson.Clone(new Suite()).Repeat == 1, "a batch survives saving");
    }
}

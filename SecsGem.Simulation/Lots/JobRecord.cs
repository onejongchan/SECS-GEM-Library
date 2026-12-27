using System.Text.Json.Serialization;
using SecsGem.Simulation.Scenarios;

namespace SecsGem.Simulation.Lots;

public enum LotState
{
    /// <summary>장비가 이 Lot을 알려 오기를 기다린다.</summary>
    Waiting,

    /// <summary>시작하는 데 필요한 명령(S2F41)을 보내는 중.</summary>
    Registering,

    /// <summary>명령을 장비가 모두 받아들였고 시작을 기다린다.</summary>
    Registered,

    Running,

    /// <summary>수량이 맞지 않아 Lot의 끝을 기다린다.</summary>
    Held,

    Done,
}

/// <summary>Job을 한 번 실행한 기록. 실행하는 동안 채워지고, 끝나면 그대로 저장한다.</summary>
public sealed class JobRecord
{
    /// <summary>예: JOBRUN-012 (저장할 때 정한다).</summary>
    public string Id { get; set; } = "";

    public string Job { get; set; } = "";

    public DateTime Started { get; set; }

    public double Seconds { get; set; }

    public RunOutcome Outcome { get; set; }

    /// <summary>한 줄 결과.</summary>
    public string Summary { get; set; } = "";

    /// <summary>모든 Strip의 처음 Map. Map이 없는 흐름이면 비어 있다.</summary>
    public StripMap Map { get; set; } = new();

    /// <summary>실행할 때 쓴 장비 구성. 나중에 구성을 고쳐도 이 기록은 그때의 단계로 보인다.</summary>
    public LineProfile Line { get; set; } = new();

    public List<LotRecord> Lots { get; set; } = new();

    public List<LineProblem> Problems { get; set; } = new();

    public List<LineEntry> Log { get; set; } = new();

    /// <summary>Strip이 기다리는 다음 단계. 시작하지 않았거나 다 끝났으면 null.</summary>
    public StepSetting? Next(StripRecord strip)
    {
        var steps = StripSteps();
        int last = steps.FindLastIndex(step => strip.Steps.ContainsKey(step.Id));
        return last < 0 || last == steps.Count - 1 ? null : steps[last + 1];
    }

    /// <summary>이 장비의 마지막 단계나 그 뒤 단계까지 온 Strip 수. Strip마다 하는 일이 없는 장비면 null.</summary>
    public int? Finished(LotRecord lot, string equipment)
    {
        var steps = StripSteps();
        int last = steps.FindLastIndex(step => step.Equipment == equipment);
        return last < 0 ? null : lot.Strips.Count(strip => steps.Skip(last).Any(step => strip.Steps.ContainsKey(step.Id)));
    }

    /// <summary>이 Lot이 지금 무엇을 기다리는지.</summary>
    public string Waiting(LotRecord lot)
    {
        if (lot.Note.Length > 0 || lot.State == LotState.Done) return lot.Note;
        var used = Line.Used.ToList();
        var left = used.Where(step => step.Scope == StepScope.Lot && !lot.Has(step)).ToList();
        if (lot.State == LotState.Held) return $"수량 확인, {left.FirstOrDefault()?.Title} 대기";
        // Strip마다 다음 단계. 장비마다 다른 Strip을 다루면 여럿이 나온다
        var next = lot.Strips.Select(strip => (strip.StripId, Step: Next(strip)!)).Where(x => x.Step != null).GroupBy(x => x.Step.Equipment).Select(g => g.First()).Select(x =>
        {
            // 그 앞에 Lot 단계가 있으면(예: 모두 넣고 나서 시작하는 오븐) 남은 Strip이나 그 단계를 기다린다
            if (left.Find(step => step.Equipment == x.Step.Equipment && used.IndexOf(step) < used.IndexOf(x.Step)) is not { } gate) return $"{x.StripId} {x.Step.Title}";
            var before = used.Take(used.IndexOf(gate)).LastOrDefault(step => step.Scope == StepScope.Strip && step.Equipment == gate.Equipment);
            return before == null || lot.Strips.All(strip => strip.Has(before)) ? gate.Title : $"다음 {Line.Strip}";
        }).Distinct().ToList();
        if (next.Count > 0) return string.Join(", ", next) + " 대기";
        bool inner = used.Any(step => step.Scope != StepScope.Lot);
        if (left.Count > 0 && (!inner || used.IndexOf(left[0]) < used.FindIndex(step => step.Scope != StepScope.Lot)))
            return lot.Steps.Count == 0 && left[0].Message == StepMessage.Command ? "앞 Lot 대기" : $"{left[0].Title} 대기"; // 명령으로 시작하는 흐름은 Lot을 하나씩 차례로 시작한다
        if (inner && lot.Strips.Any(strip => strip.Steps.Count == 0)) return $"다음 {Line.Strip} 대기";
        if (lot.Trays.Find(tray => tray.Ended == null) is { } open && used.FindLast(step => step.Scope == StepScope.Tray) is { } end) return $"{open.TrayId} {end.Title} 대기";
        return left.Count > 0 ? $"{left[0].Title} 대기" : "";
    }

    private List<StepSetting> StripSteps() => Line.Used.Where(step => step.Scope == StepScope.Strip).ToList();
}

/// <summary>단계를 지나는 것: Lot, Strip, Tray.</summary>
public abstract class StepRecord
{
    [JsonIgnore] public abstract string Id { get; }

    /// <summary>단계(<see cref="StepSetting.Id"/>)가 온 시각.</summary>
    public Dictionary<string, DateTime> Steps { get; set; } = new();

    /// <summary>뒤 단계가 먼저 와서 빠진 것으로 본 단계와, 작업자가 건너뛴 단계.</summary>
    public List<string> Missed { get; set; } = new();

    /// <summary>왔거나, 빠진 것으로 보고 넘어간 단계인가.</summary>
    public bool Has(StepSetting step) => Steps.ContainsKey(step.Id) || Missed.Contains(step.Id);
}

/// <summary>Lot 하나의 진행. 다른 Lot이 같이 돌아도 섞이지 않게 상태를 모두 여기에 둔다.</summary>
public sealed class LotRecord : StepRecord
{
    [JsonIgnore] public override string Id => LotId;

    public string LotId { get; set; } = "";

    public string MagazineId { get; set; } = "";

    public LotState State { get; set; }

    /// <summary>상태에 덧붙일 말 (예: 명령을 다시 보낼 때를 기다린다).</summary>
    public string Note { get; set; } = "";

    public List<StripRecord> Strips { get; set; } = new();

    public List<TrayRecord> Trays { get; set; } = new();

    /// <summary>Lot 단계의 이벤트에 실려 온 양품 수. Strip과 Tray에서 센 것이 없을 때만 쓴다.</summary>
    public int ReportedOk { get; set; }

    /// <summary>Lot 단계의 이벤트에 실려 온 불량 수.</summary>
    public int ReportedNg { get; set; }

    /// <summary>처리할 Unit 수 (Strip마다 <see cref="StripRecord.Handed"/>의 합).</summary>
    [JsonIgnore] public int Handed => Strips.Sum(strip => strip.Handed);

    /// <summary>양품 수: OK Tray에 담긴 수, Tray가 없으면 Strip에서 센 수, 그것도 없으면 장비가 보고한 수.</summary>
    [JsonIgnore] public int Ok => Trays.Count > 0 ? Trays.Where(tray => !tray.IsNg).Sum(tray => tray.Count) : IsCounted ? Strips.Sum(strip => strip.Ok ?? strip.SortedOk) : ReportedOk;

    /// <summary>불량 수.</summary>
    [JsonIgnore] public int Ng => Trays.Count > 0 ? Trays.Where(tray => tray.IsNg).Sum(tray => tray.Count) : IsCounted ? Strips.Sum(strip => strip.Ng ?? strip.SortedNg) : ReportedNg;

    /// <summary>Strip이나 Tray에서 센 수량이 있는가.</summary>
    [JsonIgnore] public bool IsCounted => Trays.Count > 0 || Strips.Any(strip => strip.Ok != null || strip.SortedOk + strip.SortedNg > 0);
}

public sealed class StripRecord : StepRecord
{
    [JsonIgnore] public override string Id => StripId;

    public string StripId { get; set; } = "";

    /// <summary>장비가 올린 Map들 (Map Upload 단계의 <see cref="StepSetting.Id"/>마다 하나).</summary>
    public Dictionary<string, StripMap> Maps { get; set; } = new();

    /// <summary>처리할 Unit 수: 나눠 담기 전에 올라온 마지막 Map의 Unit, 없으면 처음 Map의 Unit.</summary>
    public int Handed { get; set; }

    /// <summary>마지막 Map의 양품 수, Map이 없으면 Strip 단계의 이벤트에 실려 온 양품 수.</summary>
    public int? Ok { get; set; }

    /// <summary>마지막 Map의 불량 수, Map이 없으면 Strip 단계의 이벤트에 실려 온 불량 수.</summary>
    public int? Ng { get; set; }

    /// <summary>Unit 단계로 보고된 OK Unit 수.</summary>
    public int SortedOk { get; set; }

    /// <summary>Unit 단계로 보고된 NG Unit 수.</summary>
    public int SortedNg { get; set; }

    /// <summary>2026-12-25까지의 기록에서 읽는다. 지금은 <see cref="Maps"/>에 둔다.</summary>
    public StripMap? SawMap { set => Read("SawMapUpload", value); }

    /// <inheritdoc cref="SawMap"/>
    public StripMap? ResultMap { set => Read("ResultMapUpload", value); }

    private void Read(string step, StripMap? map)
    {
        if (map != null) Maps[step] = map;
    }
}

public sealed class TrayRecord : StepRecord
{
    [JsonIgnore] public override string Id => TrayId;

    public string TrayId { get; set; } = "";

    public bool IsNg { get; set; }

    public DateTime Mounted { get; set; }

    /// <summary>마지막 Tray 단계가 온 시각. 아직 쓰는 중이면 null.</summary>
    public DateTime? Ended { get; set; }

    public StripMap? Map { get; set; }

    /// <summary>Tray 단계의 이벤트에 실려 온 수량.</summary>
    public int? Reported { get; set; }

    /// <summary>Unit 단계로 보고된 수.</summary>
    public int Sorted { get; set; }

    /// <summary>담긴 Unit 수: Tray Map, 없으면 이벤트에 실려 온 수량, 없으면 Unit 단계로 보고된 수.</summary>
    [JsonIgnore] public int Count => Map?.Units ?? Reported ?? Sorted;
}

/// <summary>흐름과 다른 점 하나.</summary>
public sealed class LineProblem
{
    public DateTime Time { get; set; }

    public string LotId { get; set; } = "";

    /// <summary>Strip, Tray, Magazine의 ID.</summary>
    public string Target { get; set; } = "";

    /// <summary>알아챈 단계 (예: SAW Map Upload).</summary>
    public string Step { get; set; } = "";

    public string Text { get; set; } = "";
}

/// <summary>주고받은 메시지 한 쌍 (1차 메시지와 회신).</summary>
public sealed class LineEntry
{
    public DateTime Time { get; set; }

    /// <summary>장비 이름.</summary>
    public string Equipment { get; set; } = "";

    /// <summary>호스트가 보낸 메시지인가.</summary>
    public bool FromHost { get; set; }

    /// <summary>예: S6F11</summary>
    public string Message { get; set; } = "";

    /// <summary>예: S6F12 ACKC6 0 (수락)</summary>
    public string Reply { get; set; } = "";

    /// <summary>흐름의 어느 단계인지. 흐름에 없는 메시지면 그 이름 (예: CEID 3).</summary>
    public string Step { get; set; } = "";

    /// <summary>Unit마다 한 번 오는 단계인가 (기록에서 거를 때 쓴다).</summary>
    public bool OfUnit { get; set; }

    public string LotId { get; set; } = "";

    /// <summary>Strip, Tray, Magazine의 ID.</summary>
    public string Target { get; set; } = "";

    /// <summary>실려 온 값 요약.</summary>
    public string Data { get; set; } = "";

    /// <summary>흐름과 다른 점. 없으면 빈 글자.</summary>
    public string Problem { get; set; } = "";

    /// <summary>두 메시지의 SML.</summary>
    public string Sml { get; set; } = "";
}

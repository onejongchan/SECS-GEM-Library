using System.Globalization;
using System.Net;
using System.Text.Json.Serialization;
using SecsGem.Simulation.Lots;
using SecsGem.Simulation.Scenarios;

namespace SecsGem.Simulation;

/// <summary>장비의 Control State (E30). 숫자는 SV ControlState의 값이다.</summary>
public enum ControlState : byte
{
    EquipmentOffline = 1,

    /// <summary>S1F1을 보내고 호스트의 S1F2를 기다린다. 통신이 확립되기 전이면 확립된 다음에 보낸다.</summary>
    AttemptOnline = 2,

    HostOffline = 3,
    OnlineLocal = 4,
    OnlineRemote = 5,
}

/// <summary>변수의 쓰임: 가상 장비가 스스로 채우는 값과, 보고 움직이는 값. 이름은 E30의 변수 이름과 같다.</summary>
public enum VariableUse
{
    /// <summary>명령의 단계나 화면에서 넣은 값이 그대로 있다.</summary>
    None,

    Clock,
    ControlState,
    AlarmsEnabled,
    AlarmsSet,
    EventsEnabled,

    /// <summary>다른 변수(<see cref="VariableModel.Of"/>)의 값. 예: 설정 온도를 따라가는 온도.</summary>
    OtherValue,

    /// <summary>다른 변수(<see cref="VariableModel.Of"/>)가 바뀌기 전의 값. 예: PreviousProcessState.</summary>
    PreviousValue,

    /// <summary>고른 레시피의 PPID.</summary>
    PPExecName,

    /// <summary>마지막으로 바뀐 레시피의 PPID.</summary>
    PPChangeName,

    /// <summary>1 = 생성, 2 = 수정, 3 = 삭제.</summary>
    PPChangeStatus,

    /// <summary>마지막으로 발생하거나 해제된 알람.</summary>
    AlarmId,

    /// <summary>시각의 형식: 0 = YYMMDDhhmmss, 1 = YYYYMMDDhhmmsscc, 2 = ISO 8601. 없으면 1.</summary>
    TimeFormat,

    /// <summary>통신이 확립될 때까지 S1F13을 다시 보내는 간격(초). 없으면 10.</summary>
    EstablishCommunicationsTimeout,
}

/// <summary>SV, DV, EC 하나.</summary>
public sealed class VariableModel
{
    public IdKind Kind { get; set; }

    public uint Vid { get; set; }

    public string Name { get; set; } = "";

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)] public SecsFormat Format { get; set; } = SecsFormat.A;

    /// <summary>처음 값: 글자나 숫자, 여러 개면 빈칸으로 나눈다. 형식이 L이면 SML. 비우면 0이나 빈 글자.</summary>
    public string Value { get; set; } = "";

    public string Units { get; set; } = "";

    /// <summary>EC가 받는 범위. 비우면 형식에 들어가는 값은 다 받는다.</summary>
    public string Min { get; set; } = "";

    public string Max { get; set; } = "";

    /// <summary>EC의 기본값(ECDEF). 비우면 처음 값.</summary>
    public string Default { get; set; } = "";

    public VariableUse Use { get; set; }

    /// <summary>쓰임이 다른 변수를 볼 때 그 VID.</summary>
    public uint Of { get; set; }

    /// <summary>읽을 때마다 이만큼 위아래로 흔들린다. 0이면 그대로.</summary>
    public double Swing { get; set; }

    /// <summary>이름, 없으면 VID.</summary>
    [JsonIgnore] public string Label => Name.Length > 0 ? Name : $"VID {Vid}";

    [JsonIgnore] public bool IsNumber => IsNumeric(Format);

    /// <summary>가상 장비가 읽을 때마다 스스로 만드는 값. 넣을 수 없다.</summary>
    [JsonIgnore] public bool IsComputed => Use is VariableUse.Clock or VariableUse.ControlState or VariableUse.AlarmsEnabled or VariableUse.AlarmsSet or VariableUse.EventsEnabled
        or VariableUse.OtherValue or VariableUse.PreviousValue;

    /// <summary>글자로 쓴 값을 이 형식의 아이템으로 만든다. 맞지 않으면 <see cref="FormatException"/>.</summary>
    public Item ToItem(string text)
    {
        try
        {
            if (Format != SecsFormat.L) return new VariableSetting { Format = Format }.ToItem(text);
            if (string.IsNullOrWhiteSpace(text)) return Item.L();
            if (Item.Parse(text) is { Format: SecsFormat.L } list) return list;
        }
        catch (FormatException ex) when (Format is SecsFormat.A or SecsFormat.J or SecsFormat.C2) { throw new FormatException(ex.InnerException?.Message ?? ex.Message, ex); }
        catch (FormatException) { }
        throw new FormatException(Format == SecsFormat.L ? $"'{text}': 형식이 L이면 <L <U4 1>>처럼 SML로 씁니다" : $"'{text}'은(는) {Format} 값이 아닙니다");
    }

    /// <summary>이 형식으로 바꾼 값. 숫자끼리는 형식이 달라도 들어가는 값이면 된다. 바꿀 수 없으면 null.</summary>
    public Item? Convert(Item value)
    {
        if (value.Format == Format) return value;
        if (!IsNumber || !IsNumeric(value.Format)) return null;
        try { return ToItem(ScenarioText.ValueText(value)); }
        catch (FormatException) { return null; }
    }

    /// <summary>이 값으로 바꿀 수 있으면 이 형식의 아이템, 형식이 다르거나 범위 밖이면 null.</summary>
    public Item? Accept(Item value)
    {
        bool IsInside(double number) => !(Number(Min) > number) && !(Number(Max) < number) && !double.IsNaN(number);
        return Convert(value) is { } item && (!IsNumber || item.GetValues<double>().All(IsInside)) ? item : null;
    }

    private static bool IsNumeric(SecsFormat format) => format is not (SecsFormat.L or SecsFormat.A or SecsFormat.J or SecsFormat.C2 or SecsFormat.Boolean);

    internal static double? Number(string text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : null;
}

/// <summary>이벤트가 저절로 나는 때.</summary>
public enum EventTrigger
{
    /// <summary>명령의 단계나 화면에서 보낼 때만.</summary>
    None,

    EquipmentOffline,
    HostOffline,
    OnlineLocal,
    OnlineRemote,
    AlarmSet,
    AlarmCleared,

    /// <summary>레시피가 생기거나 바뀌거나 지워졌을 때.</summary>
    RecipeChanged,

    /// <summary>변수(<see cref="EventModel.Of"/>)의 값이 바뀌었을 때.</summary>
    ValueChanged,
}

/// <summary>수집 이벤트 하나 (CEID).</summary>
public sealed class EventModel
{
    public uint Ceid { get; set; }

    public string Name { get; set; } = "";

    public EventTrigger When { get; set; }

    /// <summary>알람이면 그 ALID(0이면 어느 알람이든), 값이면 그 VID.</summary>
    public uint Of { get; set; }

    /// <summary>호스트가 S2F33과 S2F35로 정하기 전에 싣는 리포트. 예: 1, 2</summary>
    public string Rptids { get; set; } = "";

    /// <summary>딸린 VID (S1F24). 비우면 처음 리포트의 VID.</summary>
    public string Vids { get; set; } = "";

    /// <summary>호스트가 S2F37로 켜기 전에는 보고하지 않는다.</summary>
    public bool Off { get; set; }
}

/// <summary>알람 하나 (ALID).</summary>
public sealed class AlarmModel
{
    public uint Alid { get; set; }

    /// <summary>ALTX.</summary>
    public string Text { get; set; } = "";

    /// <summary>ALCD의 분류 (E5): 1 인명 안전, 2 장비 안전, 3 공정 파라미터 경고, 4 공정 파라미터 오류, 5 복구 불가 오류, 6 장비 상태 경고, 7 주의, 8 데이터 이상.</summary>
    public byte Category { get; set; }

    /// <summary>호스트가 S5F3으로 켜기 전에는 보고하지 않는다.</summary>
    public bool Off { get; set; }
}

/// <summary>레시피 하나.</summary>
public sealed class RecipeModel
{
    public string Ppid { get; set; } = "";

    /// <summary>PPBODY: 글자(A)이거나, &lt;로 시작하면 SML. 예: &lt;B 0x01 0x02&gt;</summary>
    public string Body { get; set; } = "";

    public Item ToItem() => Body.TrimStart().StartsWith('<') ? VirtualEquipment.ProgramBody(Item.Parse(Body)) : new VariableModel { Name = Ppid }.ToItem(Body);
}

/// <summary>원격 명령이 장비에 하는 일. 할 수 있는 때가 아니면 HCACK 2나 5로 거절한다.</summary>
public enum CommandEffect
{
    /// <summary>단계만 한다. 언제든 된다.</summary>
    None,

    /// <summary>작업을 시작한다: 단계가 끝날 때까지 작업 중이고, 작업은 한 번에 하나다.</summary>
    Start,

    /// <summary>작업을 멈춘다: 기다리는 시간이 흐르지 않는다.</summary>
    Pause,

    Resume,

    /// <summary>작업을 그만둔다: 남은 단계를 하지 않는다.</summary>
    Stop,

    /// <summary>레시피를 고른다. 작업 중에는 안 된다.</summary>
    SelectRecipe,
}

/// <summary>명령을 받고 하는 일 하나의 종류.</summary>
public enum EquipmentAction
{
    /// <summary>Value초 기다린다.</summary>
    Wait,

    /// <summary>변수(Target)에 Value를 넣는다.</summary>
    Set,

    /// <summary>이벤트(Target)를 보고한다.</summary>
    Report,

    SetAlarm,
    ClearAlarm,

    /// <summary>Target번째 단계로 돌아가서 모두 Value번 한다. 비우면 그만둘 때까지.</summary>
    Repeat,

    /// <summary>Value에 SML로 적은 1차 메시지(S14F1 등)를 보내고 회신을 기다린다. 뒤의 단계에서 {2.1}은 그 회신의 항목이다.</summary>
    Send,
}

/// <summary>
/// 명령을 받고 하는 일 하나. Value에는 {LOTID}처럼 명령의 파라미터나 {10}, {WaferCount}처럼 변수의 값을 쓸 수 있고, {8:0.00}이면 그 모양의 숫자가 되며, =로 시작하면 계산한다 (예: ={10}+1).
/// {2.1}처럼 점이 있는 번호는 앞에서 보낸 메시지의 회신의 항목이다 (예: S14F2의 OBJACK).
/// </summary>
public sealed class EquipmentStep
{
    public EquipmentAction Action { get; set; }

    /// <summary>VID, CEID, ALID, 또는 돌아갈 단계의 번호.</summary>
    public uint Target { get; set; }

    public string Value { get; set; } = "";
}

/// <summary>원격 명령 하나 (S2F41, S2F49의 RCMD).</summary>
public sealed class CommandModel
{
    public string Name { get; set; } = "";

    /// <summary>받는 CPNAME들. 다른 이름이 오면 HCACK 3으로 거절한다. 비우면 무엇이 와도 된다. 예: LOTID, PPID</summary>
    public string Params { get; set; } = "";

    public CommandEffect Effect { get; set; }

    /// <summary>레시피를 정하는 CPNAME. 시작 명령이면 이것이 왔을 때 그 레시피로 시작하고, 장비에 없는 레시피면 HCACK 3으로 거절한다. 예: PPID</summary>
    public string RecipeParam { get; set; } = "";

    /// <summary>정해진 HCACK. 0과 4면 수락하고, 다른 번호면 늘 그 번호로 거절한다. 비우면 스스로 정한다: 바로 끝나면 0, 시간이 걸리면 4.</summary>
    public string Hcack { get; set; } = "";

    public List<EquipmentStep> Steps { get; set; } = new();

    internal IReadOnlyList<string> Names => Params.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>이 메시지에는 정해진 회신을 한다: 고객사만의 메시지에 답하거나, 거절과 무응답에 호스트가 어떻게 하는지 볼 때.</summary>
public sealed class ReplyRule
{
    /// <summary>쓰지 않는다.</summary>
    public bool Off { get; set; }

    /// <summary>받은 메시지. 예: S3F17</summary>
    public string Message { get; set; } = "";

    /// <summary>보낼 회신 (SML). 비우면 회신하지 않는다. S9F7처럼 본문 없는 S9는 받은 메시지의 헤더를 싣는다.</summary>
    public string Reply { get; set; } = "";

    /// <summary>회신하기 전에 기다리는 시간(초).</summary>
    public double Delay { get; set; }

    /// <summary>회신으로 쓸 수 없는 까닭. 없으면 null.</summary>
    internal string? Problem()
    {
        if (!ScenarioText.TryParseName(Message, out byte stream, out byte function) || function % 2 == 0) return $"받은 메시지 '{Message}'은(는) S3F17처럼 씁니다";
        if (Delay is < 0 or > 3600) return $"{Message}: 기다리는 시간은 0~3600초입니다";
        if (string.IsNullOrWhiteSpace(Reply)) return null;
        try
        {
            var reply = CommLog.ReadMessage(Reply);
            return reply.Stream == 9 || reply.Stream == stream && (reply.Function == function + 1 || reply.Function == 0) ? null : $"{Message}의 회신은 S{stream}F{function + 1}, S{stream}F0이나 S9입니다 ({reply.Name})";
        }
        catch (FormatException ex) { return $"{Message}의 회신: {ex.Message}"; }
    }
}

/// <summary>
/// 가상 장비 하나: 연결과, 장비 사양서에 있는 것(SV, DV, EC, 리포트, 이벤트, 알람, 원격 명령, 레시피)과, 그 움직임.
/// <see cref="VirtualEquipment"/>가 이대로 움직인다. 넘겨준 뒤에는 고치지 않고, 고친 것은 새로 만들어 <see cref="VirtualEquipment.Load"/>로 바꾼다.
/// </summary>
public sealed class EquipmentModel
{
    public string Name { get; set; } = "";

    /// <summary>MDLN과 SOFTREV (S1F2, S1F13, S1F14).</summary>
    public string Mdln { get; set; } = "";

    public string SoftRev { get; set; } = "";

    /// <summary>장비 쪽에서 본 연결: 보통 Passive로 호스트의 접속을 기다린다.</summary>
    public LinkSettings Link { get; set; } = new() { Mode = HsmsMode.Passive, IpAddress = "0.0.0.0" };

    /// <summary>보내는 VID, RPTID, CEID, ALID의 형식. 받는 것은 어느 정수 형식이든 된다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)] public SecsFormat IdFormat { get; set; } = SecsFormat.U4;

    /// <summary>전원을 켰을 때의 Control State.</summary>
    public ControlState Start { get; set; } = ControlState.OnlineRemote;

    /// <summary>S1F13으로 통신이 확립되기 전에도 회신한다. E30은 S1F13 말고는 SxF0으로 거절한다.</summary>
    public bool AnswersEarly { get; set; }

    /// <summary>본문이 틀린 메시지를 S9F7 대신 SxF0으로 거절한다.</summary>
    public bool AbortsBadBody { get; set; }

    /// <summary>시험용 오브젝트(Carrier, Substrate, ControlJob)로 S14F1~F12에 회신한다.</summary>
    public bool HasObjects { get; set; }

    public List<VariableModel> Variables { get; set; } = new();

    public List<ReportSetting> Reports { get; set; } = new();

    public List<EventModel> Events { get; set; } = new();

    public List<AlarmModel> Alarms { get; set; } = new();

    public List<CommandModel> Commands { get; set; } = new();

    public List<RecipeModel> Recipes { get; set; } = new();

    public List<ReplyRule> Replies { get; set; } = new();

    /// <summary>시뮬레이터와 회귀 테스트의 장비. ID와 값은 README에도 있다.</summary>
    public static EquipmentModel Simulator()
    {
        static VariableModel Sv(uint vid, string name, SecsFormat format, VariableUse use = VariableUse.None, string value = "", string units = "") =>
            new() { Kind = IdKind.SV, Vid = vid, Name = name, Format = format, Use = use, Value = value, Units = units };
        static VariableModel Dv(uint vid, string name, SecsFormat format, VariableUse use) => new() { Kind = IdKind.DV, Vid = vid, Name = name, Format = format, Use = use };
        static VariableModel Ec(uint vid, string name, SecsFormat format, int min, int max, int value, string units, VariableUse use = VariableUse.None) =>
            new() { Kind = IdKind.EC, Vid = vid, Name = name, Format = format, Min = $"{min}", Max = $"{max}", Value = $"{value}", Units = units, Use = use };
        static EventModel Ce(uint ceid, string name, EventTrigger when = EventTrigger.None, string vids = "") => new() { Ceid = ceid, Name = name, When = when, Vids = vids };
        static EquipmentStep Set(uint vid, string value) => new() { Action = EquipmentAction.Set, Target = vid, Value = value };
        static EquipmentStep Report(uint ceid) => new() { Action = EquipmentAction.Report, Target = ceid };
        const string Idle = "1", Executing = "2", Paused = "3"; // ProcessState

        return new EquipmentModel
        {
            Mdln = "SIMULATOR",
            SoftRev = "1.0",
            AnswersEarly = true,
            AbortsBadBody = true,
            HasObjects = true,
            Variables =
            {
                Sv(1, "Clock", SecsFormat.A, VariableUse.Clock),
                Sv(2, "ControlState", SecsFormat.U1, VariableUse.ControlState),
                Sv(3, "ProcessState", SecsFormat.U1, value: Idle),
                Sv(4, "PPExecName", SecsFormat.A, VariableUse.PPExecName, "PP001"),
                Sv(5, "AlarmsEnabled", SecsFormat.L, VariableUse.AlarmsEnabled),
                Sv(6, "AlarmsSet", SecsFormat.L, VariableUse.AlarmsSet),
                Sv(7, "EventsEnabled", SecsFormat.L, VariableUse.EventsEnabled),
                new() { Vid = 8, Name = "ChamberTemperature", Format = SecsFormat.F4, Units = "degC", Use = VariableUse.OtherValue, Of = 202, Swing = 0.5 },
                Sv(9, "ChamberPressure", SecsFormat.F4, value: "760", units: "Torr"),
                Sv(10, "WaferCount", SecsFormat.U4),
                Dv(100, "PPChangeName", SecsFormat.A, VariableUse.PPChangeName),
                Dv(101, "PPChangeStatus", SecsFormat.U1, VariableUse.PPChangeStatus),
                Dv(102, "AlarmID", SecsFormat.U4, VariableUse.AlarmId),
                Ec(200, "TimeFormat", SecsFormat.U1, 0, 1, 1, "", VariableUse.TimeFormat),
                Ec(201, "EstablishCommunicationsTimeout", SecsFormat.U2, 1, 120, 10, "s", VariableUse.EstablishCommunicationsTimeout),
                Ec(202, "TemperatureSetpoint", SecsFormat.F4, 0, 400, 25, "degC"),
                Ec(203, "ProcessTime", SecsFormat.U4, 1, 3600, 5, "s"),
            },
            Events =
            {
                Ce(300, "ControlStateRemote", EventTrigger.OnlineRemote), Ce(310, "ProcessStarted"), Ce(311, "ProcessPaused"), Ce(312, "ProcessResumed"),
                Ce(313, "ProcessStopped"), Ce(314, "ProcessAborted"), Ce(315, "ProcessCompleted"), Ce(320, "PPSelected"),
                Ce(321, "ProcessProgramChanged", EventTrigger.RecipeChanged, "100, 101"), Ce(330, "AlarmSet", EventTrigger.AlarmSet, "102"), Ce(331, "AlarmCleared", EventTrigger.AlarmCleared, "102"),
            },
            Alarms = { new() { Alid = 1, Text = "Chamber temperature high", Category = 4 }, new() { Alid = 2, Text = "Vacuum pump failure", Category = 5 }, new() { Alid = 3, Text = "Door open", Category = 1 } },
            Commands =
            {
                new()
                {
                    Name = "START", Effect = CommandEffect.Start,
                    Steps = { Set(3, Executing), Set(9, "0.05"), Report(310), new() { Action = EquipmentAction.Wait, Value = "{203}" }, Set(10, "={10}+1"), Set(3, Idle), Set(9, "760"), Report(315) },
                },
                new() { Name = "PAUSE", Effect = CommandEffect.Pause, Steps = { Set(3, Paused), Report(311) } },
                new() { Name = "RESUME", Effect = CommandEffect.Resume, Steps = { Set(3, Executing), Report(312) } },
                new() { Name = "STOP", Effect = CommandEffect.Stop, Steps = { Set(3, Idle), Set(9, "760"), Report(313) } },
                new() { Name = "ABORT", Effect = CommandEffect.Stop, Steps = { Set(3, Idle), Set(9, "760"), Report(314) } },
                new() { Name = "PP-SELECT", Effect = CommandEffect.SelectRecipe, Params = "PPID", RecipeParam = "PPID", Steps = { Report(320) } },
            },
            Recipes = { new() { Ppid = "PP001", Body = "STEP1 TEMP=25 TIME=60;STEP2 TEMP=30 TIME=120" }, new() { Ppid = "PP002", Body = "<B 0x01 0x02 0x03 0x04>" } },
        };
    }

    /// <summary>빈 장비: 시각과 Control State만 있다.</summary>
    public static EquipmentModel Blank() => new()
    {
        Mdln = "EQUIPMENT",
        SoftRev = "1.0",
        Variables = { new() { Vid = 1, Name = "Clock", Use = VariableUse.Clock }, new() { Vid = 2, Name = "ControlState", Format = SecsFormat.U1, Use = VariableUse.ControlState } },
    };

    /// <summary>처음 보는 사람이 그대로 켜서 호스트의 견본 시나리오를 돌려 볼 수 있는 장비.</summary>
    public static EquipmentModel Sample()
    {
        var model = Simulator();
        (model.Name, model.Mdln, model.AnswersEarly, model.AbortsBadBody) = ("견본", "SAMPLE", false, false);
        model.Variables.RemoveAll(v => v.Vid == 203);
        model.Variables.InsertRange(model.Variables.FindIndex(v => v.Kind == IdKind.DV), new VariableModel[]
        {
            new() { Vid = 11, Name = "PreviousProcessState", Format = SecsFormat.U1, Use = VariableUse.PreviousValue, Of = 3, Value = "1" },
            new() { Vid = 12, Name = "LotID" },
        });
        model.Variables.InsertRange(model.Variables.FindIndex(v => v.Kind == IdKind.EC), new VariableModel[]
        {
            new() { Kind = IdKind.DV, Vid = 110, Name = "KerfChannel", Format = SecsFormat.U1, Value = "1" },
            new() { Kind = IdKind.DV, Vid = 111, Name = "KerfSpindle", Value = "Z1" },
            new() { Kind = IdKind.DV, Vid = 112, Name = "KerfWidth", Format = SecsFormat.F8, Value = "0.046", Units = "mm", Swing = 0.003 },
        });
        model.Variables.Add(new() { Kind = IdKind.EC, Vid = 203, Name = "ProcessTime", Format = SecsFormat.U4, Min = "1", Max = "3600", Value = "3", Units = "s" });
        model.Reports.Add(new() { Rptid = 101, Name = "Kerf", Vids = "110, 111, 112" });
        model.Reports.Add(new() { Rptid = 102, Name = "Alarm", Vids = "102" });
        model.Reports.Add(new() { Rptid = 103, Name = "Process", Vids = "3, 4, 12" });
        foreach (var item in model.Events)
        {
            if (item.When is EventTrigger.AlarmSet or EventTrigger.AlarmCleared) (item.Rptids, item.Vids) = ("102", "");
            else if (item.Ceid is >= 310 and < 320) item.Rptids = "103";
        }
        model.Events.Insert(0, new() { Ceid = 8, Name = "KerfCheckEnd", Rptids = "101" });
        model.Recipes.Add(new() { Ppid = "SAW_01", Body = "BLADE=Z1 FEED=30 SPEED=30000" });
        var start = model.Commands[0];
        (start.Params, start.RecipeParam, start.Hcack) = ("LOTID, PPID", "PPID", "0");
        start.Steps.Insert(0, new() { Action = EquipmentAction.Set, Target = 12, Value = "{LOTID}" });
        int wait = start.Steps.FindIndex(s => s.Action == EquipmentAction.Wait);
        start.Steps.InsertRange(wait, new EquipmentStep[] { new() { Action = EquipmentAction.Wait, Value = "1" }, new() { Action = EquipmentAction.Report, Target = 8 } });
        return model;
    }

    /// <summary>
    /// 장비 구성에 적힌 장비를 대신하는 가상 장비: 거기 있는 VID, 리포트, 이벤트, 명령만 안다. 장비 구성에 고칠 것이 없어야 한다.
    /// 호스트가 접속하는 장비면 기다리고, 호스트가 기다리는 장비면 접속한다.
    /// </summary>
    public static EquipmentModel From(EquipmentSetting setting, LineProfile line)
    {
        bool connects = setting.Link.Mode == HsmsMode.Passive;
        string ip = setting.Link.IpAddress.Trim();
        return new EquipmentModel
        {
            Name = setting.Name,
            Mdln = new string(setting.Name.Where(c => c is >= ' ' and <= '~').Take(20).ToArray()),
            SoftRev = "1.0",
            Link = new()
            {
                Mode = connects ? HsmsMode.Active : HsmsMode.Passive,
                IpAddress = !connects ? "0.0.0.0" : ip == "0.0.0.0" ? "127.0.0.1" : ip,
                Port = setting.Link.Port, DeviceId = setting.Link.DeviceId, T3 = setting.Link.T3,
            },
            IdFormat = setting.IdFormat,
            Start = ControlState.AttemptOnline,
            Variables = setting.Variables.Select(v => new VariableModel { Vid = v.Vid, Name = v.Name, Format = v.Format, Value = v.Role == ValueRole.None ? v.Value : "" }).ToList(),
            Reports = ScenarioJson.Clone(setting.Reports),
            Events = setting.Events.Select(e => new EventModel { Ceid = e.Ceid, Name = e.Name, Rptids = e.Rptids, Off = e.Off }).ToList(),
            Alarms = { new() { Alid = 1, Text = "Door open", Category = 2 }, new() { Alid = 2, Text = "Equipment error", Category = 4 }, new() { Alid = 3, Text = "Material empty", Category = 6 } },
            Commands = line.Used.Where(s => s.Message == StepMessage.Command && s.Equipment == setting.Name).GroupBy(s => s.Rcmd)
                .Select(g => new CommandModel { Name = g.Key, Params = string.Join(", ", g.SelectMany(s => s.Parameters).Select(p => p.Name).Distinct()) }).ToList(),
        };
    }

    /// <summary>
    /// 표(장비에서 받은 목록의 CSV, 사양서의 엑셀 표)의 줄을 넣는다. 있는 ID면 표에 있는 칸만 바꾸고, 없으면 끝에 더한다. 넣은 줄의 수를 돌려준다.
    /// 이름이 E30의 변수 이름(Clock, ControlState 등)이면 쓰임도 정한다. 값의 형식을 모르면 값을 보고 정한다.
    /// </summary>
    public int Add(IEnumerable<IdRow> rows)
    {
        int count = 0;
        var (variables, events, alarms) = (Variables.ToLookup(v => v.Vid), Events.ToLookup(e => e.Ceid), Alarms.ToLookup(a => a.Alid));
        var (newVariables, newEvents, newAlarms) = (new Dictionary<uint, VariableModel>(), new Dictionary<uint, EventModel>(), new Dictionary<uint, AlarmModel>());
        foreach (var row in rows)
        {
            if (!uint.TryParse(row.Id.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out uint id)) continue;
            count++;
            static T Get<T>(ILookup<uint, T> own, Dictionary<uint, T> added, List<T> all, uint id, Func<T> make) where T : class
            {
                if ((own[id].FirstOrDefault() ?? added.GetValueOrDefault(id)) is { } there) return there;
                all.Add(added[id] = make());
                return added[id];
            }
            switch (row.Kind)
            {
                case IdKind.CE:
                    var item = Get(events, newEvents, Events, id, () => new EventModel { Ceid = id });
                    (item.Name, item.Vids) = (row.Name ?? item.Name, row.Vids ?? item.Vids);
                    break;
                case IdKind.Alarm:
                    var alarm = Get(alarms, newAlarms, Alarms, id, () => new AlarmModel { Alid = id, Category = 7 });
                    alarm.Text = row.Name ?? alarm.Text;
                    break;
                default:
                    var variable = Get(variables, newVariables, Variables, id, () => new VariableModel { Kind = row.Kind, Vid = id, Use = UseOf(row.Name), Format = Guess(row.Value ?? row.Expected ?? row.Default) });
                    (variable.Kind, variable.Name, variable.Units) = (row.Kind, row.Name ?? variable.Name, row.Units ?? variable.Units);
                    (variable.Min, variable.Max, variable.Default) = (row.Min ?? variable.Min, row.Max ?? variable.Max, row.Default ?? variable.Default);
                    variable.Format = IdList.ToFormat(row.Format) ?? variable.Format;
                    if (variable.Use == VariableUse.None) variable.Value = row.Value ?? (ScenarioText.TryNumber(row.Expected ?? "", out _) ? row.Expected : null) ?? row.Default ?? variable.Value;
                    break;
            }
        }
        return count;

        static SecsFormat Guess(string? value) => value == null || !ScenarioText.TryNumber(value, out decimal number) ? SecsFormat.A
            : number != decimal.Truncate(number) ? SecsFormat.F4 : number < 0 ? SecsFormat.I4 : number > uint.MaxValue ? SecsFormat.A : SecsFormat.U4;
    }

    /// <summary>E30의 변수 이름이면 그 쓰임. 빈칸, 밑줄, 대소문자는 보지 않는다.</summary>
    public static VariableUse UseOf(string? name)
    {
        string plain = new((name ?? "").Where(char.IsAsciiLetter).ToArray());
        return Enum.TryParse(plain, ignoreCase: true, out VariableUse use) && use is not (VariableUse.OtherValue or VariableUse.PreviousValue) ? use : VariableUse.None;
    }

    /// <summary>켜기 전에 고칠 것. 비었으면 쓸 수 있다.</summary>
    public IReadOnlyList<string> Problems()
    {
        // 연결, 겹치는 VID와 RPTID와 CEID, 값, 리포트와 이벤트에 쓴 번호, ID 형식은 장비 설정과 같다
        var problems = new EquipmentSetting
        {
            Name = Name, Link = Link, IdFormat = IdFormat, Reports = Reports,
            Variables = Variables.Select(v => new VariableSetting { Vid = v.Vid, Name = v.Name, Format = v.Format }).ToList(), // 값은 아래에서 본다
            Events = Events.Select(e => new EventSetting { Ceid = e.Ceid, Name = e.Name, Rptids = e.Rptids }).ToList(),
        }.Problems().ToList();
        if (!IPAddress.TryParse(Link.IpAddress, out _) && Link.IpAddress.Length > 0) problems.Add($"IP '{Link.IpAddress}'은(는) 127.0.0.1처럼 씁니다");
        foreach (var (what, text) in new[] { ("MDLN", Mdln), ("SOFTREV", SoftRev) })
            if (text.Length > 20 || text.Any(c => c is < ' ' or > '~')) problems.Add($"{what}은 영문과 숫자 20자까지입니다");

        void Unique<T>(string what, IEnumerable<T> keys)
        {
            foreach (var same in keys.GroupBy(key => key).Where(g => g.Count() > 1)) problems.Add($"{what} {same.Key}: 여러 번 있습니다");
        }
        Unique("ALID", Alarms.Select(a => a.Alid));
        Unique("RCMD", Commands.Select(c => c.Name));
        Unique("PPID", Recipes.Select(r => r.Ppid));

        var vids = Variables.ToLookup(v => v.Vid);
        var ceids = Events.Select(e => e.Ceid).ToHashSet();
        var alids = Alarms.Select(a => a.Alid).ToHashSet();
        foreach (var variable in Variables) if (Problem(variable, vids) is { } problem) problems.Add(problem);
        foreach (var same in Variables.Where(v => v.Use != VariableUse.None && !v.IsComputed).GroupBy(v => v.Use).Where(g => g.Count() > 1))
            problems.Add($"VID {string.Join(", ", same.Select(v => v.Vid))}: 쓰임이 같은 변수가 여러 개입니다");
        foreach (var item in Events)
        {
            string label = $"CEID {item.Ceid}";
            if (item.When == EventTrigger.ValueChanged && !vids.Contains(item.Of)) problems.Add($"{label}: 어느 변수가 바뀔 때인지 VID를 넣으세요");
            else if (item.When == EventTrigger.ValueChanged && vids[item.Of].First() is { IsComputed: true, Use: not VariableUse.ControlState }) problems.Add($"{label}: VID {item.Of}은(는) 읽을 때마다 만드는 값이라 바뀌는 때를 알 수 없습니다");
            if (item.When is EventTrigger.AlarmSet or EventTrigger.AlarmCleared && item.Of != 0 && !alids.Contains(item.Of)) problems.Add($"{label}: 표에 없는 ALID {item.Of}");
            try
            {
                if (EquipmentSetting.Ids(item.Vids).Where(id => !vids.Contains(id)).ToList() is { Count: > 0 } unknown) problems.Add($"{label}: 표에 없는 딸린 VID {string.Join(", ", unknown)}");
            }
            catch (FormatException ex) { problems.Add($"{label}: {ex.Message}"); }
        }
        foreach (var command in Commands) problems.AddRange(Problems(command, vids, ceids, alids).Select(problem => $"RCMD {command.Name}: {problem}"));
        foreach (var recipe in Recipes)
        {
            if (recipe.Ppid.Length == 0) problems.Add("PPID가 빈 레시피가 있습니다");
            try { recipe.ToItem(); }
            catch (FormatException ex) { problems.Add($"PPID {recipe.Ppid}: {ex.Message}"); }
        }
        problems.AddRange(Replies.Where(rule => !rule.Off).Select(rule => rule.Problem()).OfType<string>());
        try { foreach (uint alid in alids) EquipmentSetting.ToId(alid, IdFormat); }
        catch (FormatException ex) { problems.Add($"ID 형식 {IdFormat}: {ex.Message}"); }
        return problems;
    }

    private static string? Problem(VariableModel variable, ILookup<uint, VariableModel> all)
    {
        string label = $"VID {variable.Vid}";
        if (variable.Kind is not (IdKind.SV or IdKind.DV or IdKind.EC)) return $"{label}: 종류는 SV, DV, EC 가운데 하나입니다";
        if (variable.Swing < 0 || variable.Swing > 0 && !variable.IsNumber) return $"{label}: 흔들림은 숫자 형식에만 넣습니다";
        string? format = variable.Use switch
        {
            VariableUse.Clock when variable.Format != SecsFormat.A => "A",
            VariableUse.AlarmsEnabled or VariableUse.AlarmsSet or VariableUse.EventsEnabled when variable.Format != SecsFormat.L => "L",
            VariableUse.ControlState or VariableUse.PPChangeStatus or VariableUse.AlarmId or VariableUse.TimeFormat or VariableUse.EstablishCommunicationsTimeout when !variable.IsNumber && variable.Format != SecsFormat.A => "U1이나 U4",
            VariableUse.PPExecName or VariableUse.PPChangeName when variable.Format != SecsFormat.A => "A",
            _ => null,
        };
        if (format != null) return $"{label}: 이 쓰임의 형식은 {format}입니다";
        if (variable.Use is VariableUse.OtherValue or VariableUse.PreviousValue)
        {
            if (all[variable.Of].FirstOrDefault() is not { } other) return $"{label}: 어느 변수의 값인지 VID를 넣으세요";
            if (other.Use is VariableUse.OtherValue or VariableUse.PreviousValue) return $"{label}: VID {other.Vid}도 다른 변수의 값입니다. 그것이 보는 VID {other.Of}을(를) 넣으세요";
        }
        try
        {
            variable.ToItem(variable.Value);
            if (variable.Kind != IdKind.EC) return null;
            foreach (string limit in new[] { variable.Min, variable.Max })
            {
                if (limit.Length > 0 && !variable.IsNumber) return $"{label}: 최소와 최대는 숫자 형식에만 넣습니다";
                if (limit.Length > 0) variable.ToItem(limit);
            }
            foreach (string value in new[] { variable.Value, variable.Default })
                if (value.Length > 0 && variable.Accept(variable.ToItem(value)) == null) return $"{label}: {value}이(가) 최소와 최대 사이에 없습니다";
            return null;
        }
        catch (FormatException ex) { return $"{label}: {ex.Message}"; }
    }

    /// <summary>단계의 값에 쓴 이름이 회신의 항목인가. 점이 없는 번호는 VID다.</summary>
    internal static bool IsReplyItem(string name) => name.Contains('.') && ScenarioText.IsPath(name);

    private static IEnumerable<string> Problems(CommandModel command, ILookup<uint, VariableModel> vids, IReadOnlySet<uint> ceids, IReadOnlySet<uint> alids)
    {
        if (string.IsNullOrWhiteSpace(command.Name)) yield return "이름을 넣으세요";
        if (command.Hcack.Length > 0 && !byte.TryParse(command.Hcack, NumberStyles.None, CultureInfo.InvariantCulture, out _)) yield return $"HCACK '{command.Hcack}'은(는) 0~255의 번호입니다";
        if (command.Effect == CommandEffect.SelectRecipe && command.RecipeParam.Length == 0) yield return "레시피를 고르는 명령이면 레시피의 CPNAME을 넣으세요 (예: PPID)";
        if (command.RecipeParam.Length > 0 && command.Params.Length > 0 && !command.Names.Contains(command.RecipeParam)) yield return $"받는 CPNAME에 {command.RecipeParam}이(가) 없습니다";
        for (int i = 0; i < command.Steps.Count; i++)
        {
            var step = command.Steps[i];
            string? problem = step.Action switch
            {
                EquipmentAction.Set when !vids.Contains(step.Target) => $"표에 없는 VID {step.Target}",
                EquipmentAction.Set when vids[step.Target].First().IsComputed => $"VID {step.Target}은(는) 스스로 채우는 값이라 넣을 수 없습니다",
                EquipmentAction.Report when !ceids.Contains(step.Target) => $"표에 없는 CEID {step.Target}",
                EquipmentAction.SetAlarm or EquipmentAction.ClearAlarm when !alids.Contains(step.Target) => $"표에 없는 ALID {step.Target}",
                EquipmentAction.Repeat when step.Target < 1 || step.Target > i => "앞에 있는 단계의 번호를 넣으세요",
                EquipmentAction.Repeat when step.Value.Length == 0 && command.Steps.Take(i).Skip((int)step.Target - 1).All(s => s.Action != EquipmentAction.Wait) => "끝없이 되풀이하려면 그 사이에 기다리는 단계가 있어야 합니다",
                EquipmentAction.Wait when step.Value.Length == 0 => "기다릴 시간(초)을 넣으세요",
                EquipmentAction.Send => WrongMessage(step.Value),
                _ => null,
            };
            // 값에 쓴 이름: 받는 CPNAME이나 변수. 받는 이름을 정하지 않은 명령이면 무엇이든 올 수 있다
            if (problem == null && step.Action is not (EquipmentAction.Report or EquipmentAction.SetAlarm or EquipmentAction.ClearAlarm))
                foreach (string name in ScenarioText.Names(step.Value).Select(name => name.Split(':')[0].Trim()))
                    if (IsReplyItem(name)) problem ??= command.Steps.Take(i).Any(s => s.Action == EquipmentAction.Send) ? null : $"{{{name}}}: 앞에 메시지를 보내는 단계가 없습니다";
                    else if (command.Params.Length > 0 && !command.Names.Contains(name) && !(uint.TryParse(name, out uint vid) ? vids.Contains(vid) : vids.Any(v => v.First().Name == name)))
                        problem = $"{{{name}}}이라는 CPNAME이나 변수가 없습니다";
            if (problem == null && step.Action != EquipmentAction.Send && step.Value.Length > 0 && !step.Value.Contains('{')) problem = Wrong(step, vids);
            if (problem != null) yield return $"{i + 1}단계: {problem}";
        }

        static string? WrongMessage(string sml)
        {
            if (sml.Trim().Length == 0) return "보낼 메시지를 SML로 넣으세요 (예: S14F1 W <L ...>)";
            try { return CommLog.ReadMessage(ScenarioText.Substitute(sml, name => "0".PadLeft(name.Length + 2))) is { Function: var function } && function % 2 == 0 ? $"F{function}은(는) 회신입니다. 1차 메시지를 넣으세요" : null; }
            catch (FormatException ex) { return ex.Message; }
        }

        static string? Wrong(EquipmentStep step, ILookup<uint, VariableModel> vids)
        {
            try
            {
                string text = ScenarioText.Compute(step.Value);
                if (step.Action == EquipmentAction.Set) vids[step.Target].First().ToItem(text);
                else if (step.Action is EquipmentAction.Wait or EquipmentAction.Repeat && !(VariableModel.Number(text) >= 0)) return $"'{step.Value}'은(는) 0 이상의 숫자입니다";
                return null;
            }
            catch (FormatException ex) { return ex.Message; }
        }
    }
}

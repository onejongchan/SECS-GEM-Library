using static SecsGem.SecsFormat;

namespace SecsGem.Simulation.Scenarios;

/// <summary>
/// GEM 기본 점검: 장비의 ID를 몰라도 돌릴 수 있는 시나리오와 그 메시지. SVID와 CEID가 필요하면 장비가 알려 준 목록의 첫 번째 것을 쓴다.
/// 공정과 레시피는 건드리지 않는다. 장비가 지원하지 않는 기능은 FAIL로 남으므로, 고객사가 쓰지 않는 기능이면 연속 실행에서 뺀다.
/// </summary>
public static class GemCheck
{
    public const string Name = "GEM 기본 점검";

    /// <summary>아래 시나리오를 차례로 돌리는 연속 실행.</summary>
    public static Suite Suite() => new()
    {
        Name = Name,
        Description = "장비의 ID를 몰라도 되는 점검입니다. 장비가 지원하지 않는 기능은 빼고 쓰세요.",
        Items = Scenarios().Select(scenario => new SuiteItem { Scenario = scenario.Name }).ToList(),
    };

    public static IEnumerable<MessagePreset> Messages()
    {
        yield return Preset("S1F1 장비 확인", "장비가 모델(MDLN)과 소프트웨어 버전(SOFTREV)으로 답한다.", 1, 1, null);
        yield return Preset("S1F3 모든 SV 값", "SVID 목록을 비우면 모든 SV.", 1, 3, List("SVID 목록 (비우면 전부)"));
        yield return Preset("S1F11 SV 목록", "SV의 번호, 이름, 단위. SVID 목록을 비우면 전부.", 1, 11, List("SVID 목록 (비우면 전부)"));
        yield return Preset("S1F13 통신 확립 요청", "E30 Establish Communications. 호스트가 보낼 때는 빈 L.", 1, 13, List(""));
        yield return Preset("S1F17 온라인 요청", "ONLINE 전환 요청. ONLACK 0 = 수락, 2 = 이미 ONLINE.", 1, 17, null);
        yield return Preset("S1F21 DV 목록", "DV의 번호, 이름, 단위. VID 목록을 비우면 전부.", 1, 21, List("VID 목록 (비우면 전부)"));
        yield return Preset("S1F23 이벤트 목록", "이벤트의 번호와 이름, 딸린 VID. CEID 목록을 비우면 전부.", 1, 23, List("CEID 목록 (비우면 전부)"));
        yield return Preset("S1F99 없는 메시지", "표준에 없는 메시지. 장비는 S9F5로 거절해야 한다.", 1, 99, null);
        yield return Preset("S2F13 모든 EC 값", "ECID 목록을 비우면 모든 EC.", 2, 13, List("ECID 목록 (비우면 전부)"));
        yield return Preset("S2F17 시각 요청", "장비의 시각을 묻는다.", 2, 17, null);
        yield return Preset("S2F23 트레이스 한 번", "SV 하나를 1초 뒤에 한 번 보고하게 한다 (S6F1).", 2, 23,
            List("", Val(U4, "TRID", "{Trid}"), Val(A, "DSPER 주기 (hhmmss)", "000001"), Val(U4, "TOTSMP 횟수", "1"), Val(U4, "REPGSZ 묶음", "1"), List("SVID 목록", Val(U4, "SVID", "{Svid}"))));
        yield return Preset("S2F25 루프백", "장비가 같은 데이터로 답한다.", 2, 25, Val(B, "ABS", "0x01 0x02 0x03"));
        yield return Preset("S2F29 EC 목록", "EC의 번호, 이름, 최소, 최대, 기본값, 단위. ECID 목록을 비우면 전부.", 2, 29, List("ECID 목록 (비우면 전부)"));
        yield return Preset("S2F33 리포트 하나 삭제", "VID 목록을 비우면 그 리포트와 이벤트 연결을 지운다.", 2, 33,
            List("", Val(U4, "DATAID", "1"), List("리포트 목록", List("리포트", Val(U4, "RPTID", "{Rptid}"), List("VID 목록 (비우면 삭제)")))));
        yield return Preset("S2F33 리포트 하나 정의", "SV 하나가 든 리포트.", 2, 33,
            List("", Val(U4, "DATAID", "1"), List("리포트 목록", List("리포트", Val(U4, "RPTID", "{Rptid}"), List("VID 목록", Val(U4, "VID", "{Svid}"))))));
        yield return Preset("S2F35 이벤트 하나에 리포트 연결", "이벤트 하나에 리포트 하나를 붙인다.", 2, 35,
            List("", Val(U4, "DATAID", "1"), List("연결 목록", List("", Val(U4, "CEID", "{Ceid}"), List("RPTID 목록", Val(U4, "RPTID", "{Rptid}"))))));
        yield return Preset("S2F37 이벤트 하나 보고 켜기", "이벤트 하나만 켠다.", 2, 37,
            List("", Val(SecsFormat.Boolean, "CEED", "T"), List("CEID 목록", Val(U4, "CEID", "{Ceid}"))));
        yield return Preset("S2F41 없는 명령", "장비에 없는 명령. HCACK 1 등으로 거절해야 한다.", 2, 41, List("", Val(A, "RCMD", "NO_SUCH_COMMAND"), List("파라미터")));
        yield return Preset("S5F5 알람 목록", "알람의 번호와 글. ALID를 비우면 전부.", 5, 5, Val(U4, "ALID (비우면 전부)", ""));
        yield return Preset("S5F7 켜진 알람 목록", "보고가 켜진 알람.", 5, 7, null);
        yield return Preset("S7F19 레시피 목록", "장비에 있는 PPID.", 7, 19, null);
        yield return Preset("S10F3 단말에 글 표시", "장비 화면에 글을 보인다. TID 0은 주 단말.", 10, 3, List("", Val(B, "TID", "0"), Val(A, "TEXT", "HOST TEST")));
    }

    public static IEnumerable<Scenario> Scenarios()
    {
        yield return Chain("01 통신 확립", "S1F13으로 통신을 확립하고 S1F1로 장비를 확인한다.",
            Send("S1F13 통신 확립 요청"), Wait("S1F14", "COMMACK 0 확인", Cond("{1}", CompareOp.Equal, "0")),
            Send("S1F1 장비 확인"), Wait("S1F2", "모델과 버전", Cond("{1}", CompareOp.NotEqual, "")));
        yield return Chain("02 온라인 전환", "ON-LINE을 요청한다. 이미 ON-LINE이어도 된다.",
            Send("S1F17 온라인 요청"), Wait("S1F18", "ONLACK 0 또는 2", Cond("{0}", CompareOp.Equal, "0"), Cond("{0}", CompareOp.Equal, "2")));
        yield return Chain("03 SV", "SV의 목록과 값을 읽는다.",
            Send("S1F11 SV 목록"), Wait("S1F12", "SV 목록").Keep("Svid", "{1.1}"), Send("S1F3 모든 SV 값"), Wait("S1F4", "SV 값"));
        yield return Chain("04 EC", "EC의 목록과 값을 읽는다.",
            Send("S2F29 EC 목록"), Wait("S2F30", "EC 목록").Keep("Ecid", "{1.1}"), Send("S2F13 모든 EC 값"), Wait("S2F14", "EC 값"));
        yield return Chain("05 이벤트와 DV 목록", "이벤트와 DV의 이름을 읽는다. DV는 하나도 없어도 된다.",
            Send("S1F23 이벤트 목록"), Wait("S1F24", "이벤트 목록").Keep("Ceid", "{1.1}"), Send("S1F21 DV 목록"), Wait("S1F22", "DV 목록"));
        yield return Chain("06 리포트와 이벤트 연결", "첫 번째 SV로 리포트를 만들어 첫 번째 이벤트에 붙이고 보고를 켠 뒤, 그 리포트를 지운다. 장비의 ID 형식이 U4가 아니면 메시지의 형식을 고친다.",
            Send("S1F11 SV 목록"), Wait("S1F12", "SV 하나 고르기").Keep("Svid", "{1.1}"),
            Send("S1F23 이벤트 목록"), Wait("S1F24", "이벤트 하나 고르기").Keep("Ceid", "{1.1}"),
            Send("S2F33 리포트 하나 삭제"), Wait("S2F34", "지난번에 남은 것이 있으면 지움"),
            Send("S2F33 리포트 하나 정의"), Wait("S2F34", "DRACK 0 확인", Cond("{0}", CompareOp.Equal, "0")),
            Send("S2F35 이벤트 하나에 리포트 연결"), Wait("S2F36", "LRACK 0 또는 3 (이미 다른 리포트가 붙음)", Cond("{0}", CompareOp.Equal, "0"), Cond("{0}", CompareOp.Equal, "3")),
            Send("S2F37 이벤트 하나 보고 켜기"), Wait("S2F38", "ERACK 0 확인", Cond("{0}", CompareOp.Equal, "0")),
            Send("S2F33 리포트 하나 삭제"), Wait("S2F34", "DRACK 0 확인", Cond("{0}", CompareOp.Equal, "0"))).With("Rptid", "9001");
        yield return Chain("07 트레이스", "첫 번째 SV를 1초 뒤에 한 번 보고하게 하고 S6F1을 기다린다.",
            Send("S1F11 SV 목록"), Wait("S1F12", "SV 하나 고르기").Keep("Svid", "{1.1}"),
            Send("S2F23 트레이스 한 번"), Wait("S2F24", "TIAACK 0 확인", Cond("{0}", CompareOp.Equal, "0")),
            Wait("S6F1", "트레이스 보고", Cond("{1}", CompareOp.Equal, "{Trid}")).Within(10)).With("Trid", "9001");
        yield return Chain("08 알람 목록", "알람의 목록과 보고가 켜진 알람을 읽는다.",
            Send("S5F5 알람 목록"), Wait("S5F6", "알람 목록").Keep("Alid", "{1.2}"), Send("S5F7 켜진 알람 목록"), Wait("S5F8", "켜진 알람"));
        yield return Chain("09 레시피 목록", "레시피가 하나는 있어야 한다.",
            Send("S7F19 레시피 목록"), Wait("S7F20", "PPID 목록").Keep("PpId", "{1}"));
        yield return Chain("10 시각과 루프백", "시각을 묻고, 보낸 데이터가 그대로 돌아오는지 본다.",
            Send("S2F17 시각 요청"), Wait("S2F18", "장비의 시각", Cond("{0}", CompareOp.NotEqual, "")),
            Send("S2F25 루프백"), Wait("S2F26", "같은 데이터", Cond("{0}", CompareOp.Equal, "1 2 3")));
        yield return Chain("11 단말 표시", "장비 화면에 HOST TEST가 보인다.",
            Send("S10F3 단말에 글 표시"), Wait("S10F4", "ACKC10 0 확인", Cond("{0}", CompareOp.Equal, "0")));
        yield return Chain("12 없는 명령 거절", "없는 명령을 수락하면 안 된다.",
            Send("S2F41 없는 명령"), Wait("S2F42", "HCACK 0과 4가 아님", Cond("{1}", CompareOp.NotEqual, "0"), Cond("{1}", CompareOp.NotEqual, "4")).All());
        yield return Chain("13 없는 메시지 거절", "모르는 Function은 S9F5로 알려야 한다 (E30 Error Messages).",
            Send("S1F99 없는 메시지"), Wait("S9F5", "모르는 Function 보고").Within(5));
    }

    // 차례로 이어서 PASS로 끝나는 시나리오. 하나라도 틀리면 그 단계에서 FAIL로 끝난다
    private static Scenario Chain(string name, string description, params ScenarioStep[] steps)
    {
        for (int i = 0; i < steps.Length; i++) (steps[i].Id, steps[i].Next) = ($"{i + 1:00}", $"{i + 2:00}");
        return new Scenario
        {
            Name = $"기본 점검 {name}",
            Description = description,
            Steps = steps.Append(new ScenarioStep { Id = $"{steps.Length + 1:00}", Kind = StepKind.End }).ToList(),
        };
    }

    private static ScenarioStep Send(string message) => new() { Kind = StepKind.Send, Message = message };

    private static ScenarioStep Wait(string expect, string title, params Condition[] conditions) =>
        new() { Kind = StepKind.Wait, Expect = expect, Title = title, Conditions = conditions.ToList(), Any = conditions.Length > 1 };

    private static Condition Cond(string left, CompareOp op, string right) => new() { Left = left, Op = op, Right = right };

    private static ScenarioStep All(this ScenarioStep step)
    {
        step.Any = false;
        return step;
    }

    private static ScenarioStep Within(this ScenarioStep step, double seconds)
    {
        step.Timeout = seconds;
        return step;
    }

    // 받은 값을 변수에 넣는다. 목록이 비어 그 값이 없으면 실패다
    private static ScenarioStep Keep(this ScenarioStep step, string variable, string value)
    {
        step.Set.Add(new Assignment { Variable = variable, Value = value });
        return step;
    }

    private static Scenario With(this Scenario scenario, string variable, string value)
    {
        scenario.Variables.Add(new Assignment { Variable = variable, Value = value });
        return scenario;
    }

    private static MessagePreset Preset(string name, string description, byte stream, byte function, PresetItem? body) =>
        new() { Name = name, Description = description, Stream = stream, Function = function, Wait = true, Body = body };

    private static PresetItem List(string name, params PresetItem[] items) => new() { Name = name, Format = L, Items = items.ToList() };

    private static PresetItem Val(SecsFormat format, string name, string value) => new() { Name = name, Format = format, Value = value };
}

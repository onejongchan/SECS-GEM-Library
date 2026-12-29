namespace SecsGem.Simulation.Scenarios;

/// <summary>회신 코드(HCACK, DRACK 등)의 이름, 본문에서의 자리, 값의 뜻 (SEMI E5). 실행 결과와 통신 로그에 숫자와 함께 뜻을 보인다.</summary>
public sealed class ReplyCode
{
    private readonly string[] _meanings; // 값 0부터 차례로. 0은 늘 수락이다

    private ReplyCode(string name, string path, params string[] meanings)
    {
        Name = name;
        Path = path;
        _meanings = meanings;
    }

    public string Name { get; }

    /// <summary>본문에서의 자리 (<see cref="ScenarioText.Find"/>의 경로). S2F42의 HCACK은 "1", 본문이 코드 하나면 "0".</summary>
    public string Path { get; }

    /// <summary>수락을 뜻하는 값들. 0 말고도 이미 ON-LINE(ONLACK 2), 수락하고 끝나면 알림(HCACK 4, ACKC7 6)이 있다.</summary>
    public IReadOnlyList<string> Accepts => Name switch
    {
        "ONLACK" => new[] { "0", "2" },
        "HCACK" => new[] { "0", "4" },
        "ACKC7" => new[] { "0", "6" },
        _ => new[] { "0" },
    };

    /// <summary>이 메시지의 회신 코드. 코드가 없는 메시지(S1F4, S6F11 등)는 null.</summary>
    public static ReplyCode? Of(byte stream, byte function) => (stream, function) switch
    {
        (1, 14) => new("COMMACK", "1", "수락", "거절, 다시 시도"),
        (1, 16) => new("OFLACK", "0", "수락"),
        (1, 18) => new("ONLACK", "0", "수락", "ON-LINE 허용 안 됨", "이미 ON-LINE"),
        (2, 16) => new("EAC", "0", "적용", "없는 ECID", "바쁨", "범위를 벗어난 값"),
        (2, 22) => new("CMDA", "0", "완료", "없는 명령", "지금은 할 수 없음"),
        (2, 24) => new("TIAACK", "0", "시작", "SVID가 너무 많음", "트레이스를 더 시작할 수 없음", "잘못된 주기", "없는 SVID", "잘못된 REPGSZ"),
        (2, 32) => new("TIACK", "0", "적용", "오류, 적용 안 됨"),
        (2, 34) => new("DRACK", "0", "적용", "공간 부족", "형식 오류", "이미 있는 RPTID", "없는 VID"),
        (2, 36) => new("LRACK", "0", "적용", "공간 부족", "형식 오류", "이미 연결된 CEID", "없는 CEID", "없는 RPTID"),
        (2, 38) => new("ERACK", "0", "적용", "없는 CEID"),
        (2, 40) => new("GRANT", "0", "허가", "바쁨, 다시 시도", "공간 부족", "이미 있는 DATAID"),
        (2, 42) or (2, 50) => new("HCACK", "1", "완료", "없는 명령", "지금은 할 수 없음", "잘못된 파라미터", "수락, 끝나면 이벤트", "이미 그 상태", "없는 대상"),
        (2, 44) => new("RSPACK", "1", "수락", "거절"),
        (5, 2) or (5, 4) => new("ACKC5", "0", "수락"),
        (6, 2) or (6, 4) or (6, 10) or (6, 12) or (6, 14) => new("ACKC6", "0", "수락"),
        (6, 6) => new("GRANT6", "0", "허가", "바쁨, 다시 시도", "받지 않음"),
        (6, 24) => new("RSDA", "0", "수락", "바쁨, 다시 시도", "저장된 데이터 없음"),
        (7, 2) => new("PPGNT", "0", "허가", "이미 있는 PPID", "공간 부족", "잘못된 PPID", "바쁨, 다시 시도", "받지 않음"),
        (7, 4) or (7, 18) or (7, 24) => new("ACKC7", "0", "수락", "허용 안 됨", "길이 오류", "매트릭스 초과", "없는 PPID", "지원하지 않는 모드", "수락, 끝나면 알림"),
        (10, 2) or (10, 4) or (10, 6) or (10, 10) => new("ACKC10", "0", "표시함", "표시하지 않음", "없는 단말"),
        (12, 2) => new("SDACK", "0", "수락"),
        (12, 6) => new("GRNT1", "0", "허가", "바쁨, 다시 시도", "공간 부족", "Map이 너무 큼", "이미 있는 ID", "없는 ID", "모르는 Map 형식"),
        (12, 10) => new("MDACK", "0", "수락", "형식 오류", "없는 ID", "중단, 버림"),
        (14, 2) or (14, 4) or (14, 6) or (14, 8) => new("OBJACK", "2.1", "성공", "오류"),
        (14, 10) => new("OBJACK", "3.1", "성공", "오류"),
        (14, 12) => new("OBJACK", "1", "성공", "오류"),
        _ => null,
    };

    /// <summary>받은 회신의 코드와 뜻 (예: HCACK 2 (지금은 할 수 없음)). path를 주면 그 자리가 코드일 때만 쓴다. 코드가 없으면 빈 글자.</summary>
    public static string Describe(SecsMessage? message, string? path = null)
    {
        if (message == null || Of(message.Stream, message.Function) is not { } code || ScenarioText.Find(message.Item, code.Path) is not { } item) return "";
        if (path != null && ScenarioText.Find(message.Item, path) != item) return "";
        return byte.TryParse(ScenarioText.ValueText(item), out byte value) ? $"{code.Name} {value} ({code.Meaning(value)})" : "";
    }

    /// <summary>장비의 오류 보고(Stream 9)와 그 이유 (예: S9F3 (모르는 Stream)). 다른 메시지면 빈 글자.</summary>
    public static string DescribeError(SecsMessage message) => (message.Stream, message.Function) switch
    {
        (9, 1) => "모르는 Device ID",
        (9, 3) => "모르는 Stream",
        (9, 5) => "모르는 Function",
        (9, 7) => "잘못된 데이터",
        (9, 9) => "장비의 T3 초과",
        (9, 11) => "너무 긴 데이터",
        _ => "",
    } is { Length: > 0 } reason ? $"{message.Name} ({reason})" : "";

    private string Meaning(byte value) => value < _meanings.Length ? _meanings[value]
        : Name is "ACKC5" or "ACKC6" or "SDACK" ? "오류, 받지 않음" : "표준에 없는 코드";
}

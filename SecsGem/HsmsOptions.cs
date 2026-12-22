namespace SecsGem;

public enum HsmsMode
{
    /// <summary>상대에게 접속한다 (보통 Host).</summary>
    Active,

    /// <summary>접속을 기다린다 (보통 Equipment).</summary>
    Passive,
}

/// <summary>HSMS 연결 상태 (SEMI E37).</summary>
public enum HsmsState
{
    NotConnected,

    /// <summary>TCP는 연결됐고 아직 Select 전 (NOT SELECTED).</summary>
    Connected,

    /// <summary>Select 완료 — 데이터 메시지를 주고받을 수 있다.</summary>
    Selected,
}

/// <summary>HSMS 연결 설정. 타이머 기본값은 SEMI E37 권장값.</summary>
public sealed class HsmsOptions
{
    public HsmsMode Mode { get; set; }

    /// <summary>Active: 접속할 상대 IP(또는 호스트명). Passive: 열어둘 로컬 IP ("0.0.0.0" = 모든 NIC).</summary>
    public string IpAddress { get; set; } = "0.0.0.0";

    public int Port { get; set; } = 5000;

    /// <summary>Device ID (= HSMS Session ID).</summary>
    public ushort DeviceId { get; set; }

    /// <summary>
    /// 설비(Equipment) 쪽이면 true. 라이브러리 안에서만 알 수 있는 오류를 Stream 9으로 자동 보고한다:
    /// 모르는 Device ID(S9F1), 깨진 데이터(S9F7), 회신 T3 초과(S9F9).
    /// </summary>
    public bool IsEquipment { get; set; }

    /// <summary>T3: 회신 대기 시간.</summary>
    public TimeSpan T3 { get; set; } = TimeSpan.FromSeconds(45);

    /// <summary>T5: 재접속 간격 (Active).</summary>
    public TimeSpan T5 { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>T6: Select/Linktest 응답 대기 시간.</summary>
    public TimeSpan T6 { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>T7: TCP 접속 후 Select.req를 기다리는 시간 (Passive).</summary>
    public TimeSpan T7 { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>T8: 한 메시지를 받는 도중 바이트 사이 최대 간격.</summary>
    public TimeSpan T8 { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Linktest.req 보내는 주기. 0이면 보내지 않는다 (받은 Linktest.req에는 항상 응답한다).
    /// 상대가 전원 차단 등으로 비정상 종료해도 끊김을 알아채려면 켜둔다 — Passive는 연결을 하나만 받으므로 특히 중요.
    /// </summary>
    public TimeSpan LinktestInterval { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>받을 수 있는 최대 메시지 크기(바이트, 헤더 포함). 넘으면 연결을 끊는다.</summary>
    public int MaxMessageLength { get; set; } = 16 * 1024 * 1024;
}

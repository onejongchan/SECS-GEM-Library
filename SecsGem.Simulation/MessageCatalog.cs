using SecsGem.Simulation.Scenarios;

namespace SecsGem.Simulation;

/// <summary>메시지를 보내는 쪽.</summary>
public enum MessageDirection
{
    HostToEquipment,
    EquipmentToHost,
    Both,
}

/// <summary>표준 메시지 하나(SEMI E5). 템플릿의 ID·이름은 가상 장비(<see cref="VirtualEquipment"/>)에 있는 값이다.</summary>
public sealed class MessageSpec
{
    internal MessageSpec(MessageDirection direction, string name, string description, string sml)
    {
        Direction = direction;
        Name = name;
        Description = description;
        Message = SecsMessage.Parse(sml); // 템플릿 오타는 처음 쓸 때 바로 드러난다 (회귀 테스트가 전부 보낸다)
    }

    public MessageDirection Direction { get; }

    /// <summary>표준 이름. 예: Current EPPD Request</summary>
    public string Name { get; }

    /// <summary>무엇을 하고 무엇으로 회신받는지.</summary>
    public string Description { get; }

    public SecsMessage Message { get; }

    /// <summary>보낼 메시지 SML (보기 좋게 줄을 나눈 것).</summary>
    public string Sml => Message.ToString();

    /// <summary>예: S7F19 W</summary>
    public string Id => Message.ReplyExpected ? Message.Name + " W" : Message.Name;

    /// <summary>예: S7  Process Program Management</summary>
    public string StreamTitle => $"S{Message.Stream}  {MessageCatalog.StreamName(Message.Stream)}";

    /// <summary>이 역할이 보내는 메시지인가.</summary>
    public bool IsSentBy(bool equipment) => Direction == MessageDirection.Both || (Direction == MessageDirection.EquipmentToHost) == equipment;

    public override string ToString() => $"{Id}  {Name}";
}

/// <summary>
/// 시뮬레이터가 아는 표준 메시지(SEMI E5 / E30 GEM). 스트림·펑션 시험은 이 목록 한 곳에서 한다 —
/// 시뮬레이터 화면의 메시지 목록과 회귀 테스트의 "카탈로그 전체 보내기"가 모두 이 목록을 쓴다.
/// SECS-GEM_Host의 Templates 창도 호스트가 보내는 메시지를 이 목록에서 보여 준다.
/// 새 메시지는 여기에 한 줄 넣고, 가상 장비(또는 가상 호스트)에 회신을 만든다.
/// </summary>
public static class MessageCatalog
{
    private const string MapId = "STRIP-000001";

    /// <summary>1차 메시지들.</summary>
    public static IReadOnlyList<MessageSpec> All { get; } = new[]
    {
        // S1 Equipment Status
        Both("Are You There Request", "통신 확인. 장비는 <L MDLN SOFTREV>, 호스트는 빈 <L>로 회신한다. → S1F2", "S1F1 W"),
        Host("Selected Equipment Status Request", "상태 변수(SV) 값. 빈 <L>이면 전체, 모르는 SVID 자리는 빈 <L>. → S1F4 <L SV...>", "S1F3 W <L <U4 2> <U4 3> <U4 4> <U4 8>>"),
        Host("Status Variable Namelist Request", "SV 이름과 단위. 빈 <L>이면 전체. → S1F12 <L <L SVID SVNAME UNITS>...>", "S1F11 W <L>"),
        Host("Establish Communications Request", "통신 확립(호스트는 빈 <L>). → S1F14 <L COMMACK <L MDLN SOFTREV>>, COMMACK 0 = 수락", "S1F13 W <L>"),
        Equipment("Establish Communications Request", "통신 확립(장비는 <L MDLN SOFTREV>). 가상 장비는 연결되면 알아서 보낸다. → S1F14 <L COMMACK <L>>", """S1F13 W <L <A "SIMULATOR"> <A "1.0">>"""),
        Host("Request OFF-LINE", "호스트 오프라인 요청. → S1F16 OFLACK 0. 그 뒤 장비는 S1F13·S1F17 말고는 SxF0(중단)으로 회신한다.", "S1F15 W"),
        Host("Request ON-LINE", "온라인 요청. → S1F18 ONLACK 0 = 수락, 2 = 이미 온라인", "S1F17 W"),
        Host("Data Variable Namelist Request", "데이터 변수(DV) 이름과 단위. 빈 <L>이면 전체. → S1F22", "S1F21 W <L>"),
        Host("Collection Event Namelist Request", "수집 이벤트(CE) 이름과 그 이벤트에서 유효한 DV. 빈 <L>이면 전체. → S1F24", "S1F23 W <L>"),

        // S2 Equipment Control and Diagnostics
        Host("Equipment Constant Request", "장비 상수(EC) 값. 빈 <L>이면 전체. → S2F14 <L ECV...>", "S2F13 W <L <U4 202> <U4 203>>"),
        Host("New Equipment Constant Send", "EC 변경(모두 맞을 때만 적용). → S2F16 EAC 0 = 적용, 1 = 없는 ECID, 3 = 범위 밖", "S2F15 W <L <L <U4 202> <F4 30>>>"),
        Both("Date and Time Request", "시계. → S2F18 TIME (장비는 EC 200 TimeFormat: 0 = YYMMDDhhmmss, 1 = YYYYMMDDhhmmsscc)", "S2F17 W"),
        Host("Trace Initialize Send", "트레이스: TRID, 주기 DSPER(hhmmss 또는 hhmmsscc), 샘플 수 TOTSMP(0 = 중지), 묶음 REPGSZ, SVID들. 장비가 주기마다 S6F1로 보낸다. → S2F24 TIAACK 0 = 시작, 3 = 잘못된 주기, 4 = 없는 SVID", """S2F23 W <L <U4 1> <A "000001"> <U4 5> <U4 1> <L <U4 8> <U4 9>>>"""),
        Host("Loopback Diagnostic Request", "받은 바이트를 그대로 돌려준다. → S2F26 ABS", "S2F25 W <B 0x01 0x02 0x03>"),
        Host("Equipment Constant Namelist Request", "EC 이름·최소·최대·기본값·단위. 빈 <L>이면 전체. → S2F30", "S2F29 W <L>"),
        Host("Date and Time Set Request", "장비 시계 설정(16자리 또는 12자리). → S2F32 TIACK 0 = 적용, 1 = 형식 오류", """S2F31 W <A "2026010112000000">"""),
        Host("Define Report", "리포트 정의 <L DATAID <L <L RPTID <L VID...>>...>>. 리포트 목록이 비면 전부 삭제, VID 목록이 비면 그 리포트 삭제. → S2F34 DRACK 0 = 적용, 3 = 이미 있는 RPTID, 4 = 없는 VID", "S2F33 W <L <U4 1> <L <L <U4 1> <L <U4 3> <U4 4> <U4 10>>>>>"),
        Host("Link Event Report", "이벤트에 리포트 연결 <L DATAID <L <L CEID <L RPTID...>>...>>. RPTID 목록이 비면 연결 해제. → S2F36 LRACK 0 = 적용, 3 = 이미 연결됨, 4 = 없는 CEID, 5 = 없는 RPTID", "S2F35 W <L <U4 1> <L <L <U4 310> <L <U4 1>>> <L <U4 315> <L <U4 1>>>>>"),
        Host("Enable/Disable Event Report", "이벤트 보고 켜기(T)/끄기(F). CEID 목록이 비면 전체. → S2F38 ERACK 0 = 적용, 1 = 없는 CEID", "S2F37 W <L <BOOLEAN T> <L>>"),
        Host("Host Command Send", "원격 명령 START, STOP, PAUSE, RESUME, ABORT, PP-SELECT(파라미터 PPID). → S2F42 HCACK 0 = 완료, 1 = 없는 명령, 2 = 지금은 불가, 3 = 파라미터 오류, 4 = 수락(끝나면 이벤트), 5 = 이미 그 상태", """S2F41 W <L <A "START"> <L>>"""),
        Host("Enhanced Remote Command", "확장 원격 명령 <L DATAID OBJSPEC RCMD <L <L CPNAME CEPVAL>...>>. 명령과 회신 코드는 S2F41과 같다. → S2F50", """S2F49 W <L <U4 0> <A ""> <A "PP-SELECT"> <L <L <A "PPID"> <A "PP002">>>>"""),

        // S5 Exception (Alarm) Reporting
        Equipment("Alarm Report Send", "알람 보고 <L ALCD ALID ALTX>. ALCD 0x80 = 발생, 아래 비트 = 분류. 가상 장비는 [알람 발생/해제]로 보낸다. → S5F2 ACKC5", """S5F1 W <L <B 0x84> <U4 1> <A "Chamber temperature high">>"""),
        Host("Enable/Disable Alarm Send", "알람 보고 켜기(ALED 0x80)/끄기(0x00). ALID를 비우면(<U4>) 전체. → S5F4 ACKC5 0 = 적용, 1 = 없는 ALID", "S5F3 W <L <B 0x80> <U4 1>>"),
        Host("List Alarms Request", "알람 목록. ALID를 비우면 전체. → S5F6 <L <L ALCD ALID ALTX>...>", "S5F5 W <U4>"),
        Host("List Enabled Alarm Request", "보고가 켜진 알람 목록. → S5F8", "S5F7 W"),

        // S6 Data Collection
        Equipment("Trace Data Send", "트레이스 데이터 <L TRID SMPLN STIME <L SV...>>. 가상 장비는 S2F23으로 시작한 트레이스를 주기마다 보낸다. → S6F2 ACKC6", """S6F1 W <L <U4 1> <U4 1> <A "2026010112000000"> <L <F4 25> <F4 760>>>"""),
        Equipment("Event Report Send", "이벤트 보고 <L DATAID CEID <L <L RPTID <L V...>>...>>. 가상 장비는 상태가 바뀔 때와 [이벤트 보고]로 보낸다. → S6F12 ACKC6", """S6F11 W <L <U4 1> <U4 310> <L <L <U4 1> <L <U1 2> <A "PP001"> <U4 0>>>>>"""),
        Host("Event Report Request", "이벤트 하나의 리포트를 지금 값으로. → S6F16 (S6F11과 같은 구조)", "S6F15 W <U4 310>"),
        Host("Individual Report Request", "리포트 하나의 값. → S6F20 <L V...>", "S6F19 W <U4 1>"),

        // S7 Process Program Management
        Both("Process Program Load Inquire", "PP를 보내도 되는지 <L PPID LENGTH>. → S7F2 PPGNT 0 = 허가, 1 = 이미 있음, 2 = 공간 부족, 3 = 잘못된 PPID", """S7F1 W <L <A "PP003"> <U4 64>>"""),
        Both("Process Program Send", "PP 저장 <L PPID PPBODY>. PPBODY는 B(레시피 파일 그대로, 가장 흔함)·A·I/U 배열이고(SEMI E5), 그 밖의 형식은 S7F0으로 거절한다. → S7F4 ACKC7 0 = 수락, 1 = 실행 중이라 불가, 2 = 길이 오류", """S7F3 W <L <A "PP003"> <B 0x10 0x20 0x30 0x40>>"""),
        Both("Process Program Request", "PP 요청. → S7F6 <L PPID PPBODY>(저장한 형식 그대로), 없으면 빈 <L>", """S7F5 W <A "PP001">"""),
        Host("Delete Process Program Send", "PP 삭제. 목록이 비면 전부. → S7F18 ACKC7 0 = 삭제, 4 = 없는 PPID", """S7F17 W <L <A "PP003">>"""),
        Host("Current EPPD Request", "장비에 있는 PP 목록. → S7F20 <L PPID...>", "S7F19 W"),
        Host("Formatted Process Program Send", "형식 PP 저장 <L PPID MDLN SOFTREV <L <L CCODE <L PPARM...>>...>>. → S7F24 ACKC7", """S7F23 W <L <A "FPP001"> <A "SIMULATOR"> <A "1.0"> <L <L <U2 1> <L <A "TEMP"> <F4 25>>> <L <U2 2> <L <U4 60>>>>>"""),
        Host("Formatted Process Program Request", "형식 PP 요청. → S7F26 (S7F23과 같은 구조), 없으면 빈 <L>", """S7F25 W <A "FPP001">"""),

        // S10 Terminal Services
        Equipment("Terminal Request", "장비 → 호스트 터미널 메시지 <L TID TEXT>. → S10F2 ACKC10 0 = 표시함", """S10F1 W <L <B 0> <A "Operator call">>"""),
        Host("Terminal Display, Single", "호스트 → 장비 터미널 메시지 한 줄(TID 0·1). → S10F4 ACKC10 0 = 표시함, 2 = 없는 터미널", """S10F3 W <L <B 0> <A "Hello from host">>"""),
        Host("Terminal Display, Multi-Block", "여러 줄 <L TID <L TEXT...>>. → S10F6 ACKC10", """S10F5 W <L <B 0> <L <A "Line 1"> <A "Line 2">>>"""),
        Host("Broadcast", "모든 터미널에 표시. → S10F10 ACKC10", """S10F9 W <A "Broadcast message">"""),

        // S12 Wafer Mapping (Strip·Tray Map). 가상 호스트는 받은 Map을 두었다가 돌려준다. Map의 형식은 Type 2(배열)
        Equipment("Map Set-up Data Send", "올릴 Map의 크기 <L MID IDTYP FNLOC FFROT ORLOC RPSEL <L REFP...> DUTMS XDIES YDIES ROWCT COLCT NULBC PRDCT PRAXI>. → S12F2 SDACK 0 = 수락", """S12F1 W <L <A "STRIP-001"> <B 0> <U2 0> <U2 0> <B 2> <U1 0> <L> <A ""> <U2 0> <U2 0> <U2 2> <U2 4> <A "."> <U4 8> <B 0>>"""),
        Equipment("Map Set-up Data Request", "받을 Map의 크기 <L MID IDTYP MAPFT FNLOC FFROT ORLOC PRAXI BCEQU NULBC>. → S12F4 <L MID IDTYP FNLOC ORLOC RPSEL <L REFP...> DUTMS XDIES YDIES ROWCT COLCT PRDCT BCEQU NULBC MLCL>, 없으면 빈 <L>", """S12F3 W <L <A "STRIP-001"> <B 0> <B 1> <U2 0> <U2 0> <B 2> <B 0> <A ""> <A ".">>"""),
        Equipment("Map Transmit Inquire", "Map을 올려도 되는지 <L MID IDTYP MAPFT MLCL>, MAPFT 1 = 배열. → S12F6 GRNT1 0 = 허가, 1 = 바쁨, 5 = 없는 ID, 6 = 모르는 형식", """S12F5 W <L <A "STRIP-001"> <B 0> <B 1> <U4 34>>"""),
        Equipment("Map Data Send Type 2", "Map 올리기 <L MID IDTYP STRP BINLT>. BINLT는 S12F1의 ROWCT x COLCT칸을 한 줄로 이은 Bin 코드다. → S12F10 MDACK 0 = 수락, 1 = 형식 오류, 2 = 없는 ID", """S12F9 W <L <A "STRIP-001"> <B 0> <I2 0 0> <A "111111X1">>"""),
        Equipment("Map Data Request Type 2", "Map 받기 <L MID IDTYP>. → S12F16 <L MID IDTYP STRP BINLT>, 없으면 빈 <L>", """S12F15 W <L <A "STRIP-001"> <B 0>>"""),

        // S14 Object Services (E39). StripMap은 맵을 주고받는 오브젝트다 (G84): MapData 속성에 E142나 G85 XML을 싣는다
        Equipment("GetAttr Request, StripMap", "맵 요청 <L OBJSPEC OBJTYPE <L OBJID...> <L <L ATTRID ATTRDATA ATTRRELN>...> <L ATTRID...>>. OBJID는 Strip ID, ATTRID MapData는 맵 XML. 가상 호스트에는 S14F3으로 올린 맵이 있다. → S14F2 <L <L <L OBJID <L <L ATTRID ATTRDATA>...>>...> <L OBJACK <L <L ERRCODE ERRTEXT>...>>>, 없는 맵이면 OBJACK 1", $"""S14F1 W <L <A ""> <A "StripMap"> <L <A "{MapId}">> <L <L <A "SubstrateType"> <A "Strip"> <U1 0>>> <L <A "MapData">>>"""),
        Equipment("SetAttr Request, StripMap", "맵 올리기 <L OBJSPEC OBJTYPE <L OBJID...> <L <L ATTRID ATTRDATA>...>>. 가상 호스트는 받은 맵을 두었다가 S14F1에 돌려준다. → S14F4 (S14F2와 같은 구조)", $"""S14F3 W <L <A ""> <A "StripMap"> <L <A "{MapId}">> <L <L <A "MapData"> <A "{MapXml(MapFormat.E142, "Integer2", MapId)}">>>>"""),
        Host("GetAttr Request", "오브젝트 속성 <L OBJSPEC OBJTYPE <L OBJID...> <L <L ATTRID ATTRDATA ATTRRELN>...> <L ATTRID...>>. OBJSPEC \"\" = 장비, OBJID·ATTRID 목록이 비면 전체. 종류: Carrier, Substrate, ControlJob. → S14F2 <L <L <L OBJID <L <L ATTRID ATTRDATA>...>>...> <L OBJACK <L <L ERRCODE ERRTEXT>...>>>", """S14F1 W <L <A ""> <A "Carrier"> <L> <L> <L <A "Capacity"> <A "SubstrateCount"> <A "Usage">>>"""),
        Host("SetAttr Request", "속성 변경 <L OBJSPEC OBJTYPE <L OBJID...> <L <L ATTRID ATTRDATA>...>>. 읽기 전용이면 ERRCODE 5. → S14F4", """S14F3 W <L <A ""> <A "Carrier"> <L <A "CARRIER-01">> <L <L <A "Usage"> <A "TEST">>>>"""),
        Host("GetType Request", "오브젝트 종류 목록. → S14F6 <L <L OBJTYPE...> <L OBJACK <L errors>>>", """S14F5 W <A "">"""),
        Host("GetAttrName Request", "종류별 속성 이름. 종류 목록이 비면 전체. → S14F8", """S14F7 W <L <A ""> <L>>"""),
        Host("Create Object Request", "오브젝트 생성 <L OBJSPEC OBJTYPE <L <L ATTRID ATTRDATA>...>>. ControlJob만, ObjID 필수. → S14F10 <L OBJSPEC <L attrs> <L OBJACK <L errors>>>, ERRCODE 11 = 이미 있는 ID", """S14F9 W <L <A ""> <A "ControlJob"> <L <L <A "ObjID"> <A "CJ-001">> <L <A "ProcessOrderMgmt"> <U1 1>>>>"""),
        Host("Delete Object Request", "오브젝트 삭제 <L OBJSPEC <L>>, OBJSPEC = 종류:ID. → S14F12 <L OBJACK <L errors>>, ERRCODE 3 = 없는 오브젝트", """S14F11 W <L <A "ControlJob:CJ-001"> <L>>"""),
    };

    /// <summary>
    /// 메시지 설정을 만들 때 고르는 회신. {3.1}은 받은 메시지의 항목(물은 ID)이라, 자동 회신과 시나리오의 회신 단계에서 그 ID로 채워진다.
    /// 다른 회신은 프로그램이 알아서 하므로 여기 두지 않는다.
    /// </summary>
    public static IReadOnlyList<MessageSpec> Replies { get; } = new[]
    {
        Host("GetAttr Data, StripMap E142", "맵 보내기, S14F1의 회신. MapData의 XML은 SEMI E142 형식이다", MapReply(MapXml(MapFormat.E142, "Integer2", "{3.1}"))),
        Host("GetAttr Data, StripMap G85", "맵 보내기, S14F1의 회신. MapData의 XML은 SEMI G85 형식이다", MapReply(MapXml(MapFormat.G85, "Ascii", "{3.1}"))),
        Host("GetAttr Data, 없는 맵", "S14F1의 회신. OBJACK 1 = 오류, ERRCODE 3 = 없는 오브젝트", """S14F2 <L <L> <L <U1 1> <L <L <U4 3> <A "Unknown StripMap {3.1}">>>>>"""),
        Host("SetAttr Data, StripMap", "올린 맵을 받았다는 S14F3의 회신. OBJACK 0 = 성공, 1 = 오류", """S14F4 <L <L <L <A "{3.1}"> <L>>> <L <U1 0> <L>>>"""),
    };

    /// <summary>이 메시지의 보기. 회신이면 표준 요청에 답한 것이다. 목록에 없으면 null.</summary>
    /// <param name="fromEquipment">장비가 보내는 메시지인가. S14F1처럼 양쪽이 보내면 본문이 다르다.</param>
    public static SecsMessage? Sample(byte stream, byte function, bool fromEquipment)
    {
        SecsMessage? Find(IEnumerable<MessageSpec> specs, int f, bool equipment) => specs.Where(spec => spec.Message.Stream == stream && spec.Message.Function == f).OrderByDescending(spec => spec.IsSentBy(equipment)).FirstOrDefault()?.Message;
        if (function % 2 == 1) return Find(All, function, fromEquipment);
        if (Find(Replies.Where(spec => spec.IsSentBy(fromEquipment)), function, fromEquipment) is not { } reply) return null;
        var request = Find(All, function - 1, !fromEquipment)?.Item;
        return MessagePreset.From("", reply).Build(path => ScenarioText.Find(request, path) is { } item ? ScenarioText.ValueText(item) : null);
    }

    private static string MapXml(MapFormat format, string binType, string id) => SubstrateMap.Create(format, binType, "Strip", id, 5, 20).ToString();

    private static string MapReply(string xml) => $$"""S14F2 <L <L <L <A "{3.1}"> <L <L <A "MapData"> <A "{{xml}}">>>>> <L <U1 0> <L>>>""";

    public static string StreamName(byte stream) => stream switch
    {
        1 => "Equipment Status",
        2 => "Equipment Control and Diagnostics",
        5 => "Exception (Alarm) Reporting",
        6 => "Data Collection",
        7 => "Process Program Management",
        10 => "Terminal Services",
        12 => "Wafer Mapping",
        14 => "Object Services",
        _ => "",
    };

    private static MessageSpec Host(string name, string description, string sml) => new(MessageDirection.HostToEquipment, name, description, sml);

    private static MessageSpec Equipment(string name, string description, string sml) => new(MessageDirection.EquipmentToHost, name, description, sml);

    private static MessageSpec Both(string name, string description, string sml) => new(MessageDirection.Both, name, description, sml);
}

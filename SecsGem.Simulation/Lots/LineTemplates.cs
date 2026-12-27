using SecsGem.Simulation.Scenarios;

namespace SecsGem.Simulation.Lots;

/// <summary>새 장비 구성의 견본. 번호와 이름은 장비 사양서대로 고쳐 쓴다.</summary>
public static class LineTemplates
{
    public static IReadOnlyList<Func<LineProfile>> All { get; } = new Func<LineProfile>[] { SawVision, Single, Empty };

    /// <summary>장비 둘: SAW가 자르고 VISION이 검사해서 OK Tray와 NG Tray로 나눠 담는다.</summary>
    public static LineProfile SawVision()
    {
        var saw = new EquipmentSetting
        {
            Name = "SAW",
            Link = { Port = 5001 },
            Variables = { MagazineId(), LotId(), StripId() },
            Reports = { Report(1, "Magazine", "3001"), Report(2, "Lot", "3002"), Report(3, "Strip", "3002, 3003") },
        };
        var vision = new EquipmentSetting
        {
            Name = "VISION",
            Link = { Port = 5002 },
            Variables =
            {
                LotId(),
                StripId(),
                Variable(3004, "TRAY_ID", SecsFormat.A, ValueRole.TrayId),
                Variable(3005, "TRAY_TYPE", SecsFormat.A, ValueRole.TrayType),
                Variable(3006, "UNIT_NO", SecsFormat.U4, ValueRole.UnitNo),
                Variable(3007, "RESULT", SecsFormat.A, ValueRole.Result),
                Variable(3008, "POCKET_NO", SecsFormat.U4, ValueRole.PocketNo),
                Variable(3009, "UNIT_COUNT", SecsFormat.U4, ValueRole.UnitCount),
                OkCount(),
                NgCount(),
            },
            Reports =
            {
                Report(2, "Lot", "3002"),
                Report(3, "Strip", "3002, 3003"),
                Report(4, "Tray", "3002, 3004, 3005"),
                Report(5, "Unit", "3006, 3007, 3004, 3008"),
                Report(6, "Tray 수량", "3009"),
                Report(7, "Lot 수량", "3010, 3011"),
            },
        };
        PresetItem[] Lot() => new[]
        {
            Parameter("LOT_ID", "{LOT_ID}"),
            Parameter("STRIP_COUNT", "{STRIP_COUNT}", SecsFormat.U2),
            Parameter("STRIP_IDS", "{STRIP_IDS}"),
        };
        return new LineProfile
        {
            Name = "SAW + VISION",
            Equipments = { saw, vision },
            Steps =
            {
                Event("MagazineIdRead", saw, "Magazine ID Read", StepScope.Lot, 1001, "1"),
                Command("RegisterVision", vision, "Vision Lot 등록", "LOT_REGISTER", Lot()), // 뒤 장비부터: SAW가 받아들이면 두 장비 모두 등록된 것이다
                Command("RegisterSaw", saw, "SAW Lot 등록", "LOT_REGISTER", Lot()),
                Event("LotStart", saw, "Lot Start", StepScope.Lot, 1002, "2"),
                Event("StripIdRead", saw, "Strip ID Read", StepScope.Strip, 1101, "3"),
                Event("StripWorkStart", saw, "Strip Work Start", StepScope.Strip, 1102, "3"),
                Map("StripMapDownload", saw, "Strip Map Download", StepMessage.MapDownload),
                Event("SawStart", saw, "SAW Start", StepScope.Strip, 1103, "3"),
                Event("SawEnd", saw, "SAW End", StepScope.Strip, 1104, "3", 5),
                Map("SawMapUpload", saw, "SAW Map Upload", StepMessage.MapUpload),
                Event("VisionStripIdRead", vision, "Vision Strip ID Read", StepScope.Strip, 2101, "3"),
                Map("SawMapDownload", vision, "SAW Map Download", StepMessage.MapDownload),
                Event("TrayIdRead", vision, "Tray ID Read", StepScope.Tray, 2201, "4"),
                Event("PickPlaceStart", vision, "Vision P&P Start", StepScope.Strip, 2102, "3"),
                Event("UnitSorted", vision, "Unit Sorted", StepScope.Unit, 2103, "3, 5", 0.1),
                Event("PickPlaceEnd", vision, "Vision P&P End", StepScope.Strip, 2104, "3"),
                Map("ResultMapUpload", vision, "검사 결과 Map Upload", StepMessage.MapUpload),
                Event("StripEnd", vision, "Strip End", StepScope.Strip, 2105, "3"),
                Map("TrayMapUpload", vision, "Tray Map Upload", StepMessage.MapUpload, StepScope.Tray),
                Event("TrayEnd", vision, "Tray End", StepScope.Tray, 2202, "4, 6"),
                Event("LotEnd", vision, "Lot End", StepScope.Lot, 2001, "2, 7"),
            },
        };
    }

    /// <summary>장비 하나: Recipe를 고르고(PP-SELECT) 시작(START)하면 Strip마다 시작과 끝을 보고한다. Map과 Tray는 없다.</summary>
    public static LineProfile Single()
    {
        var equipment = new EquipmentSetting
        {
            Name = "EQP",
            Link = { Port = 5003 },
            Variables = { MagazineId(), LotId(), StripId(), OkCount(), NgCount(), new() { Vid = 3012, Name = "TEMPERATURE", Format = SecsFormat.F4, Value = "25.0" } },
            Reports = { Report(1, "Magazine", "3001"), Report(2, "Lot", "3002"), Report(3, "Strip", "3002, 3003"), Report(4, "수량", "3010, 3011"), Report(5, "공정 값", "3012") },
        };
        return new LineProfile
        {
            Name = "장비 하나",
            Equipments = { equipment },
            Steps =
            {
                Event("MagazineIdRead", equipment, "Magazine ID Read", StepScope.Lot, 1001, "1"),
                Command("RecipeSelect", equipment, "Recipe 선택", "PP-SELECT", Parameter("PPID", "{PPID}")),
                Command("LotStartCommand", equipment, "Lot 시작 명령", "START", Parameter("LOTID", "{LOT_ID}")),
                Event("LotStart", equipment, "Lot Start", StepScope.Lot, 1002, "2"),
                Event("StripStart", equipment, "Strip Start", StepScope.Strip, 1101, "3"),
                Event("StripEnd", equipment, "Strip End", StepScope.Strip, 1102, "3, 4, 5", 3),
                Event("LotEnd", equipment, "Lot End", StepScope.Lot, 1003, "2, 4"),
            },
        };
    }

    /// <summary>장비 하나만 있고 표와 단계는 비어 있다.</summary>
    public static LineProfile Empty() => new() { Name = "빈 구성", Equipments = { new() { Name = "EQP" } } };

    // ---------- 도우미 ----------

    private static VariableSetting Variable(uint vid, string name, SecsFormat format, ValueRole role) => new() { Vid = vid, Name = name, Format = format, Role = role };

    private static VariableSetting MagazineId() => Variable(3001, "MAGAZINE_ID", SecsFormat.A, ValueRole.MagazineId);

    private static VariableSetting LotId() => Variable(3002, "LOT_ID", SecsFormat.A, ValueRole.LotId);

    private static VariableSetting StripId() => Variable(3003, "STRIP_ID", SecsFormat.A, ValueRole.StripId);

    private static VariableSetting OkCount() => Variable(3010, "OK_COUNT", SecsFormat.U4, ValueRole.OkCount);

    private static VariableSetting NgCount() => Variable(3011, "NG_COUNT", SecsFormat.U4, ValueRole.NgCount);

    private static ReportSetting Report(uint rptid, string name, string vids) => new() { Rptid = rptid, Name = name, Vids = vids };

    private static PresetItem Parameter(string name, string value, SecsFormat format = SecsFormat.A) => new() { Name = name, Format = format, Value = value };

    // 단계와, 장비의 이벤트 표에 넣을 그 이벤트
    private static StepSetting Event(string id, EquipmentSetting equipment, string title, StepScope scope, uint ceid, string rptids, double seconds = 0)
    {
        equipment.Events.Add(new() { Ceid = ceid, Name = title, Rptids = rptids });
        return new() { Id = id, Equipment = equipment.Name, Title = title, Scope = scope, Ceid = ceid, Seconds = seconds };
    }

    private static StepSetting Command(string id, EquipmentSetting equipment, string title, string rcmd, params PresetItem[] parameters) =>
        new() { Id = id, Equipment = equipment.Name, Title = title, Message = StepMessage.Command, Rcmd = rcmd, Parameters = parameters.ToList() };

    private static StepSetting Map(string id, EquipmentSetting equipment, string title, StepMessage message, StepScope scope = StepScope.Strip) =>
        new() { Id = id, Equipment = equipment.Name, Title = title, Message = message, Scope = scope };
}

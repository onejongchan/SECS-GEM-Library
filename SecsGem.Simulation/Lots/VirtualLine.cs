using SecsGem.Simulation.Scenarios;

namespace SecsGem.Simulation.Lots;

/// <summary>가상 장비가 호스트와 주고받는 길. 연결이 끊겼으면 다시 연결될 때까지 기다렸다가 보낸다.</summary>
public interface IEquipmentPort
{
    /// <summary>단계의 이벤트(S6F11)를 보고하고 회신을 기다린다. 값은 쓰임마다 하나씩 다 주고, 리포트에 실리는 것만 골라 쓴다.</summary>
    Task ReportAsync(StepSetting step, IReadOnlyDictionary<ValueRole, string> values, CancellationToken stop);

    /// <summary>1차 메시지를 보내고 회신을 기다린다. 회신을 못 받으면 null.</summary>
    Task<SecsMessage?> SendAsync(SecsMessage message, CancellationToken stop);
}

/// <summary>가상 장비의 속도와 크기.</summary>
public class VirtualLineSettings
{
    /// <summary>빠르기. 단계마다 정한 시간을 이것으로 나눈다: 10이면 열 배 빠르다.</summary>
    public double Speed { get; set; } = 1;

    /// <summary>불량률(%). 양품과 불량을 가르는 장비(Map을 올리거나 수량을 보고하는 장비)들이 고르게 나눠 낸다.</summary>
    public double NgPercent { get; set; } = 5;

    public int TrayRows { get; set; } = 8;

    public int TrayColumns { get; set; } = 10;

    /// <summary>장비 하나에 함께 있을 수 있는 Lot 수. 넘으면 Lot 명령을 HCACK 2로 거절한다.</summary>
    public int MaxLots { get; set; } = 2;
}

/// <summary>가상 장비가 일부러 틀리게 해서 호스트가 알아채는지 본다. 한 번 쓰고 저절로 풀린다. 단계를 빠뜨리는 것은 <see cref="VirtualLine.SkipStep"/>.</summary>
public enum LineFault
{
    None,

    /// <summary>Strip ID를 잘못 읽었다가 다시 읽는다.</summary>
    MisreadStrip,

    /// <summary>Unit 하나를 떨어뜨린다: 수량이 맞지 않아 Lot이 보류된다.</summary>
    LoseUnit,

    /// <summary>NG Unit을 OK Tray에 담는다.</summary>
    WrongTray,
}

/// <summary>가상 장비에 있는 Lot 하나.</summary>
public sealed class VirtualLot
{
    public string LotId { get; internal set; } = "";

    public string MagazineId { get; internal set; } = "";

    public IReadOnlyList<string> StripIds { get; internal set; } = Array.Empty<string>();

    /// <summary>장비마다 끝낸 Strip 수.</summary>
    public Dictionary<string, int> Done { get; } = new();

    public int Ok { get; internal set; }

    public int Ng { get; internal set; }

    /// <summary>받은 명령: 장비, 단계, 그리고 Strip이나 Tray의 ID (Lot 명령이면 빈 글자).</summary>
    internal HashSet<(string Equipment, string Step, string Target)> Commands { get; } = new();

    /// <summary>끝내고 나간 장비.</summary>
    internal HashSet<string> Left { get; } = new();

    /// <summary>Strip마다 지금 상태.</summary>
    internal Dictionary<string, StripMap> Maps { get; } = new();

    /// <summary>처음 Map. 모르면 null.</summary>
    internal StripMap? Map { get; set; }

    /// <summary>나눠 담을 Unit 수.</summary>
    internal int Handed { get; set; }

    /// <summary>Tray에 담은 Unit 수.</summary>
    internal int Placed { get; set; }

    /// <summary>장비마다 가른 양품과 불량 수.</summary>
    internal Dictionary<string, (int Ok, int Ng)> Counts { get; } = new();
}

/// <summary>
/// 가상 장비들. 장비 구성의 단계 목록을 그대로 따라 하며, 장비마다 호스트에 따로 연결한다(<see cref="IEquipmentPort"/>). Strip은 앞 장비에서 뒤 장비로 넘긴다.
/// 첫 장비는 앞 Lot을 다루는 동안 다음 Magazine을 읽어 명령까지 받아 두고, 앞 Lot의 마지막 Strip을 넘기면 바로 다음 Lot을 시작한다. 그때 뒤 장비는 아직 앞 Lot을 다룬다.
/// 일부 장비만 가상으로 둘 수도 있다: 실제 장비의 자리에는 길(port)을 주지 않는다.
/// </summary>
public sealed class VirtualLine
{
    private const int InboxSize = 2; // 장비 사이에 놓을 수 있는 Strip 수. 차면 앞 장비가 기다린다

    private readonly object _gate = new();
    private readonly LineProfile _line;
    private readonly VirtualLineSettings _settings;
    private readonly IReadOnlyList<Job> _jobs;
    private readonly List<Station> _stations; // Strip이 지나는 순서
    private readonly Queue<string> _magazines = new();
    private readonly List<VirtualLot> _lots = new();
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private LineFault _fault;
    private string _skipStep = "";
    private int _trays;

    /// <param name="line">장비 구성. <see cref="LineProfile.Problems"/>가 비어 있어야 한다.</param>
    /// <param name="ports">가상으로 돌릴 장비의 길 (장비 이름마다).</param>
    /// <param name="settings">속도와 크기. 도는 중에 바꿔도 된다.</param>
    /// <param name="jobs">Magazine에 무엇이 들었는지 찾아볼 Job들. 명령에 Strip ID가 없는 장비에 필요하다.</param>
    public VirtualLine(LineProfile line, IReadOnlyDictionary<string, IEquipmentPort> ports, VirtualLineSettings settings, IReadOnlyList<Job>? jobs = null)
    {
        _line = line;
        _settings = settings;
        _jobs = jobs ?? Array.Empty<Job>();
        _stations = line.Route().Select(name => new Station(line, name, ports.GetValueOrDefault(name))).ToList();
        for (int i = 1; i < _stations.Count; i++) (_stations[i - 1].Next, _stations[i].Previous) = (_stations[i], _stations[i - 1]);
        // Magazine은 첫 가상 장비에 넣는다. 그 앞이 실제 장비이고 Lot을 명령으로 받으면, Strip이 도착할 때마다 HandOver로 알린다
        if (_stations.Find(s => s.Port != null) is { } first)
            first.IsEntry = first.Previous == null || !first.Steps.Any(s => s is { Message: StepMessage.Command, Scope: StepScope.Lot } && s.Parameters.Any(p => p.Value.Contains("{LOT_ID}")));
    }

    /// <summary>거절된 Map을 다시 보내거나 받을 때까지 기다리는 시간.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(2);

    public LineFault Fault
    {
        get { lock (_gate) return _fault; }
        set { lock (_gate) _fault = value; }
    }

    /// <summary>한 번 빠뜨릴 단계(<see cref="StepSetting.Id"/>). 없으면 빈 글자.</summary>
    public string SkipStep
    {
        get { lock (_gate) return _skipStep; }
        set { lock (_gate) _skipStep = value; }
    }

    /// <summary>수량이 맞지 않는 Lot이 있어서 <see cref="Release"/>를 기다리는가.</summary>
    public bool IsHeld
    {
        get { lock (_gate) return _stations.Any(s => s.IsHeld); }
    }

    /// <summary>지금 하는 일 한 마디. 예: LOT-001 STRIP-003 SAW End, MAG-002 SAW Lot 등록 대기</summary>
    public string Status(string equipment)
    {
        lock (_gate)
        {
            if (_stations.Find(s => s.Name == equipment) is not { } s) return "단계 없음";
            return string.Join(", ", new[] { s.Status, s.LoadingStatus }.Where(t => t.Length > 0)) is { Length: > 0 } status ? status : s.IsEntry ? $"{_line.Magazine} 대기" : $"{_line.Strip} 대기";
        }
    }

    /// <summary>Lot들의 진행을 잠근 채로 읽는다 (들어온 순서).</summary>
    public void Read(Action<IReadOnlyList<VirtualLot>> read)
    {
        lock (_gate) read(_lots);
    }

    /// <summary>Magazine을 넣을 가상 장비가 있는가. 앞의 실제 장비에서 Strip을 넘겨받기만 하는 라인이면 false.</summary>
    public bool CanLoad => _stations.Any(s => s is { Port: not null, IsEntry: true });

    /// <summary>첫 장비에 Magazine을 넣는다.</summary>
    public void Load(string magazineId)
    {
        lock (_gate)
        {
            _magazines.Enqueue(magazineId);
            Pulse();
        }
    }

    /// <summary>앞 장비가 실제 장비라 Strip이 도착한 것을 작업자가 알려야 하는 장비인가.</summary>
    public bool NeedsHandOver(string equipment) => _stations.Find(s => s.Name == equipment) is { Port: not null, IsEntry: false, Previous.Port: null };

    /// <summary>앞의 실제 장비에서 다음 Strip이 도착했다. 등록된 Strip이 더 없거나 놓을 자리가 없으면 false.</summary>
    public bool HandOver(string equipment)
    {
        lock (_gate)
        {
            if (_stations.Find(s => s.Name == equipment) is not { } s || s.Inbox.Count >= InboxSize) return false;
            if (s.Lots.Find(l => s.Arrived.GetValueOrDefault(l) < l.StripIds.Count) is not { } lot) return false;
            int at = s.Arrived.GetValueOrDefault(lot);
            s.Arrived[lot] = at + 1;
            s.Inbox.Enqueue((lot, lot.StripIds[at]));
            Pulse();
            return true;
        }
    }

    /// <summary>작업자가 수량을 확인했다: 보류한 Lot을 끝낸다.</summary>
    public void Release()
    {
        lock (_gate)
        {
            foreach (var s in _stations) s.IsHeld = false;
            Pulse();
        }
    }

    /// <summary>S2F41을 받았다. 돌려주는 값은 HCACK: 0 받음, 1 모르는 명령, 2 지금은 할 수 없음, 3 파라미터가 틀림, 5 이미 받음.</summary>
    public byte Command(string equipment, Item body)
    {
        string rcmd = ScenarioText.ValueText(body[0]).Trim();
        lock (_gate)
        {
            byte hcack = 1;
            if (_stations.Find(s => s.Name == equipment) is { } s)
                foreach (var step in s.Steps.Where(step => step.Message == StepMessage.Command && step.Rcmd == rcmd))
                    if ((hcack = Command(s, step, body)) != 5) break; // 같은 명령을 쓰는 단계가 여럿이면 아직 받지 않은 단계
            if (hcack == 0) Pulse();
            return hcack;
        }
    }

    /// <summary>멈출 때까지 장비를 돌린다. 멈추면 <see cref="OperationCanceledException"/>.</summary>
    public async Task RunAsync(CancellationToken stop)
    {
        var loops = _stations.Where(s => s.Port != null).Select(s => Task.Run(() => RunAsync(s, stop), stop)).Append(Task.Delay(Timeout.Infinite, stop)).ToList();
        await (await Task.WhenAny(loops).ConfigureAwait(false)).ConfigureAwait(false); // 끝이 없는 반복이라, 먼저 끝난 것은 멈췄거나 실패했다
    }

    // ---------- 명령 (_gate 안에서) ----------

    private byte Command(Station s, StepSetting step, Item body)
    {
        if (LotCommand.Read(step, body) is not { } values) return 3;
        string lotId = values.GetValueOrDefault("LOT_ID", "");
        var strips = values.GetValueOrDefault("STRIP_IDS", "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        bool hasCount = int.TryParse(values.GetValueOrDefault("STRIP_COUNT"), out int count);
        if (values.ContainsKey("LOT_ID") && lotId.Length == 0 || values.ContainsKey("STRIP_IDS") && (strips.Length == 0 || hasCount && strips.Length != count)) return 3;
        var open = _lots.Where(l => !l.Left.Contains(s.Name)).ToList();
        if (step.Scope == StepScope.Strip)
        {
            // ID가 없으면 이 명령을 아직 받지 않은 첫 Strip
            var (owner, strip) = open.SelectMany(l => l.StripIds.Select(id => (l, id))).FirstOrDefault(x => values.TryGetValue("STRIP_ID", out string? id) ? x.id == id : !x.l.Commands.Contains((s.Name, step.Id, x.id)));
            return owner == null ? (byte)2 : owner.Commands.Add((s.Name, step.Id, strip)) ? (byte)0 : (byte)5;
        }
        if (step.Scope == StepScope.Tray)
        {
            string tray = values.GetValueOrDefault("TRAY_ID", s.Tray);
            return s.Lot == null || tray.Length == 0 ? (byte)2 : s.Lot.Commands.Add((s.Name, step.Id, tray)) ? (byte)0 : (byte)5;
        }

        var key = (s.Name, step.Id, "");
        bool loading = s.IsEntry && s.Preload.Contains(step); // 지금 넣은 Magazine을 시작하는 명령
        var known = lotId.Length > 0 ? open.FindLast(l => l.LotId == lotId) : loading ? s.Loading : open.Find(l => !l.Commands.Contains(key));
        if (known?.Commands.Contains(key) == true) return 5;
        var lot = loading ? s.Loading : known ?? s.Lots.Find(l => l.LotId.Length == 0 && !l.Commands.Contains(key)); // LOT_ID 없이 먼저 받은 명령이 있으면 그 Lot이다
        if (loading && lot == null) return 2;
        if (hasCount && strips.Length == 0 && (known ?? lot)?.StripIds.Count is > 0 and var loaded && loaded != count) return 3;
        if ((lot == null || !s.Lots.Contains(lot)) && s.Lots.Count >= _settings.MaxLots) return 2;
        if (lot == null) _lots.Add(lot = new VirtualLot());
        else if (known != null && known != lot) Merge(known, lot);
        if (lotId.Length > 0) lot.LotId = lotId;
        var found = Find(l => l.LotId == lot.LotId);
        if (strips.Length > 0) lot.StripIds = strips;
        else if (lot.StripIds.Count == 0) lot.StripIds = found.Strips;
        lot.Map ??= found.Map;
        if (!s.Lots.Contains(lot)) s.Lots.Add(lot);
        lot.Commands.Add(key);
        return 0;
    }

    // 뒤 장비가 먼저 등록받은 Lot(known)이 지금 넣은 Magazine(loaded)의 것이다: 하나로 합친다
    private void Merge(VirtualLot known, VirtualLot loaded)
    {
        if (loaded.StripIds.Count == 0) loaded.StripIds = known.StripIds;
        loaded.Commands.UnionWith(known.Commands);
        foreach (var s in _stations)
            if (s.Lots.IndexOf(known) is >= 0 and var at) s.Lots[at] = loaded;
        _lots.Remove(known);
    }

    // 호스트의 Job에서 찾은 Lot의 내용
    private (string LotId, IReadOnlyList<string> Strips, StripMap? Map) Find(Func<Lot, bool> isIt)
    {
        foreach (var job in _jobs)
        {
            if (job.Lots.Find(l => isIt(l)) is not { } lot) continue;
            try { return (lot.LotId, lot.StripIds, job.Map.Trim().Length == 0 ? null : StripMap.Parse(job.Map)); }
            catch (FormatException) { return (lot.LotId, lot.StripIds, null); }
        }
        return ("", Array.Empty<string>(), null);
    }

    // ---------- 장비 하나 ----------

    private async Task RunAsync(Station s, CancellationToken stop)
    {
        Task<VirtualLot>? next = null;
        while (true)
        {
            Say(s, "");
            var lot = await (next ?? ArriveAsync(s, stop)).ConfigureAwait(false);
            foreach (var step in s.Start) await DoAsync(s, lot, step, "", stop).ConfigureAwait(false);
            next = s.IsEntry ? ArriveAsync(s, stop) : null; // 이 Lot을 다루는 동안 다음 Magazine을 읽고 명령까지 받아 둔다
            await ProcessAsync(s, lot, stop).ConfigureAwait(false);
            lock (_gate)
            {
                lot.Left.Add(s.Name);
                s.Lots.Remove(lot);
                s.Worked.Clear();
            }
        }
    }

    // 다음 Lot이 올 때까지 기다렸다가, 시작하기 전에 할 일을 한다
    private async Task<VirtualLot> ArriveAsync(Station s, CancellationToken stop)
    {
        await Until(() => s.IsEntry ? _magazines.Count > 0 : s.Inbox.Count > 0, stop).ConfigureAwait(false);
        VirtualLot lot;
        lock (_gate)
        {
            if (s.IsEntry)
            {
                string magazine = _magazines.Dequeue();
                var found = Find(l => l.MagazineId == magazine);
                _lots.Add(lot = new VirtualLot { LotId = found.LotId, MagazineId = magazine, StripIds = found.Strips, Map = found.Map });
                if (found.LotId.Length > 0 && _lots.Find(l => l.LotId == found.LotId && l.MagazineId.Length == 0) is { } known) Merge(known, lot);
            }
            else lot = s.Inbox.Peek().Lot;
            s.Loading = lot;
        }
        if (!s.HasStrips) // Strip마다 하는 일이 없는 장비: 모두 받고 나서 시작한다
            for (int n = 0; n < lot.StripIds.Count; n++) await ReceiveAsync(s, lot, n, stop).ConfigureAwait(false);
        foreach (var step in s.Preload) await DoAsync(s, lot, step, "", stop).ConfigureAwait(false);
        lock (_gate)
        {
            (s.Loading, s.LoadingStatus) = (null, "");
            if (!s.Lots.Contains(lot)) s.Lots.Add(lot);
            // 호스트도 Job도 알려 주지 않으면 장비가 읽은 것으로 지어낸다
            if (lot.LotId.Length == 0) lot.LotId = lot.MagazineId;
            if (lot.StripIds.Count == 0) lot.StripIds = Enumerable.Range(1, 5).Select(n => $"{lot.LotId}-{n:00}").ToArray();
        }
        return lot;
    }

    private async Task ProcessAsync(Station s, VirtualLot lot, CancellationToken stop)
    {
        int first = s.Body.FindIndex(part => part.OfStrip), last = s.Body.FindLastIndex(part => part.OfStrip);
        if (!s.HasStrips)
        {
            foreach (string strip in lot.StripIds) await WorkAsync(s, lot, strip, stop).ConfigureAwait(false);
            await CloseAllAsync(s, lot, stop).ConfigureAwait(false);
        }
        for (int part = 0; part < s.Body.Count; part++)
        {
            var (ofStrip, steps) = s.Body[part];
            if (!ofStrip)
            {
                foreach (var step in steps) await DoAsync(s, lot, step, "", stop).ConfigureAwait(false);
                continue;
            }
            for (int n = 0; n < lot.StripIds.Count; n++)
            {
                string strip = part == first ? await ReceiveAsync(s, lot, n, stop).ConfigureAwait(false) : lot.StripIds[n];
                await StripAsync(s, lot, strip, steps, part == last, stop).ConfigureAwait(false);
                if (part == last) await PassAsync(s, lot, strip, stop).ConfigureAwait(false);
            }
            if (part == last) await CloseAllAsync(s, lot, stop).ConfigureAwait(false);
        }
        if (!s.HasStrips) foreach (string strip in lot.StripIds) await PassAsync(s, lot, strip, stop).ConfigureAwait(false);
    }

    private async Task<string> ReceiveAsync(Station s, VirtualLot lot, int index, CancellationToken stop)
    {
        if (s.IsEntry) return lot.StripIds[index];
        Say(s, "");
        await Until(() => s.Inbox.Count > 0, stop).ConfigureAwait(false);
        lock (_gate)
        {
            string strip = s.Inbox.Dequeue().Strip;
            Pulse();
            return strip;
        }
    }

    private async Task PassAsync(Station s, VirtualLot lot, string strip, CancellationToken stop)
    {
        lock (_gate) lot.Done[s.Name] = lot.Done.GetValueOrDefault(s.Name) + 1;
        if (s.Next is not { Port: not null } next) return; // 마지막이거나, 다음이 실제 장비다
        Say(s, $"{lot.LotId} {strip} {next.Name}에 인계");
        await Until(() => next.Inbox.Count < InboxSize, stop).ConfigureAwait(false);
        lock (_gate)
        {
            next.Inbox.Enqueue((lot, strip));
            Pulse();
        }
    }

    private async Task StripAsync(Station s, VirtualLot lot, string strip, IReadOnlyList<StepSetting> steps, bool isLast, CancellationToken stop)
    {
        lock (_gate) s.Lot = lot;
        if (steps.FirstOrDefault(step => step.Scope == StepScope.Strip && _line.Carries(step, ValueRole.StripId)) is { } read && Take(LineFault.MisreadStrip))
        {
            string misread = strip[..^1] + "?"; // 호스트에 Map이 없으니 다시 읽는다
            await DoAsync(s, lot, read, misread, stop).ConfigureAwait(false);
            if (steps.Any(step => step.Message == StepMessage.MapDownload)) await TryDownloadAsync(s.Port!, misread, stop).ConfigureAwait(false);
        }
        foreach (var step in steps)
        {
            if (step.Scope == StepScope.Tray) await MountAllAsync(s, lot, stop).ConfigureAwait(false);
            else if (step.Scope == StepScope.Unit || s.IsResult(step)) await WorkAsync(s, lot, strip, stop).ConfigureAwait(false);
            if (step.Scope == StepScope.Strip) await DoAsync(s, lot, step, strip, stop).ConfigureAwait(false);
        }
        if (isLast) await WorkAsync(s, lot, strip, stop).ConfigureAwait(false);
    }

    // Unit마다 검사하고, Tray가 있으면 나눠 담는다. Strip 하나에 한 번만 한다
    private async Task WorkAsync(Station s, VirtualLot lot, string strip, CancellationToken stop)
    {
        if (!s.Inspects || !s.Worked.Add(strip)) return;
        await MountAllAsync(s, lot, stop).ConfigureAwait(false);
        var inspectors = _stations.Where(x => x.Inspects).ToList();
        StripMap map;
        lock (_gate)
        {
            map = MapOf(lot, strip);
            if (s.HasTrays) lot.Handed += map.Units;
        }
        var result = map.Rows.Select(row => row.ToCharArray()).ToArray();
        int unit = 0;
        for (int row = 0; row < map.RowCount; row++)
        {
            for (int column = 0; column < map.ColumnCount; column++)
            {
                if (result[row][column] == StripMap.Empty) continue;
                unit++;
                bool ok = s.Good.Contains(result[row][column]);
                if (ok && Random.Shared.NextDouble() * 100 * inspectors.Count < _settings.NgPercent) (ok, result[row][column]) = (false, s == inspectors[^1] ? 'X' : 'C');
                if (!s.HasTrays && s.Units.Count == 0)
                {
                    Count(s, lot, ok);
                    continue;
                }
                bool lost = Take(LineFault.LoseUnit);
                Tray? tray = null;
                int pocket = 0;
                if (s.HasTrays && !lost)
                {
                    int at = ok || Take(LineFault.WrongTray) ? 0 : 1;
                    if (s.Trays[at]!.IsFull)
                    {
                        await CloseAsync(s, lot, at, stop).ConfigureAwait(false);
                        await MountAsync(s, lot, at, stop).ConfigureAwait(false);
                    }
                    tray = s.Trays[at]!;
                    pocket = tray.Place(result[row][column]);
                    lock (_gate) lot.Placed++;
                }
                if (lost) continue;
                Count(s, lot, ok);
                foreach (var step in s.Units) await DoAsync(s, lot, step, strip, stop, tray, (unit, map.Units, ok, pocket)).ConfigureAwait(false);
            }
        }
        lock (_gate) lot.Maps[strip] = new StripMap(result.Select(row => new string(row)));
    }

    private void Count(Station s, VirtualLot lot, bool ok)
    {
        lock (_gate)
        {
            var (oks, ngs) = lot.Counts.GetValueOrDefault(s.Name);
            lot.Counts[s.Name] = ok ? (++oks, ngs) : (oks, ++ngs);
            (lot.Ok, lot.Ng) = (oks, ngs); // 뒤 장비가 센 것이 마지막에 남는다
        }
    }

    // ---------- Tray: OK와 NG를 하나씩 쓴다. Lot이 끝날 때 마감하므로 Lot끼리 섞이지 않는다 ----------

    private async Task MountAllAsync(Station s, VirtualLot lot, CancellationToken stop)
    {
        for (int at = 0; s.HasTrays && at < s.Trays.Length; at++)
            if (s.Trays[at] == null) await MountAsync(s, lot, at, stop).ConfigureAwait(false);
    }

    private async Task MountAsync(Station s, VirtualLot lot, int at, CancellationToken stop)
    {
        var tray = s.Trays[at] = new Tray($"TRAY-{Interlocked.Increment(ref _trays):0000}", at == 0 ? "OK" : "NG", _settings.TrayRows, _settings.TrayColumns);
        lock (_gate) s.Tray = tray.Id;
        foreach (var step in s.Mount) await DoAsync(s, lot, step, "", stop, tray).ConfigureAwait(false);
    }

    private async Task CloseAsync(Station s, VirtualLot lot, int at, CancellationToken stop)
    {
        lock (_gate) s.Tray = s.Trays[at]!.Id;
        foreach (var step in s.Close) await DoAsync(s, lot, step, "", stop, s.Trays[at]).ConfigureAwait(false);
        s.Trays[at] = null;
    }

    private async Task CloseAllAsync(Station s, VirtualLot lot, CancellationToken stop)
    {
        for (int at = 0; at < s.Trays.Length; at++)
            if (s.Trays[at] != null) await CloseAsync(s, lot, at, stop).ConfigureAwait(false);
        lock (_gate)
        {
            // 넘겨받은 수량과 담은 수량이 다르면 작업자가 확인할 때까지 Lot을 끝내지 않는다
            if (!s.HasTrays || lot.Handed == lot.Placed) return;
            (s.IsHeld, s.Status) = (true, $"{lot.LotId} 보류: 인계 {lot.Handed}, {_line.Tray} 합계 {lot.Placed}");
        }
        await Until(() => !s.IsHeld, stop).ConfigureAwait(false);
    }

    // ---------- 단계 하나 ----------

    private async Task DoAsync(Station s, VirtualLot lot, StepSetting step, string strip, CancellationToken stop, Tray? tray = null, (int No, int Of, bool Ok, int Pocket)? unit = null)
    {
        string target = tray != null && unit == null ? tray.Id : strip;
        Say(s, $"{(lot.LotId.Length > 0 ? lot.LotId : lot.MagazineId)} {target}".Trim() + $" {step.Title}" + (unit is { } u ? $" {u.No}/{u.Of}" : ""), lot);
        if (step.Seconds > 0) await Task.Delay(TimeSpan.FromSeconds(step.Seconds / Math.Max(_settings.Speed, 0.01)), stop).ConfigureAwait(false);
        lock (_gate)
        {
            if (_skipStep == step.Id && step.Message != StepMessage.Command)
            {
                _skipStep = "";
                return;
            }
        }
        switch (step.Message)
        {
            case StepMessage.Event:
                await s.Port!.ReportAsync(step, Values(s, lot, strip, tray, unit), stop).ConfigureAwait(false);
                break;
            case StepMessage.Command:
                Say(s, $"{(lot.LotId.Length > 0 ? lot.LotId : lot.MagazineId)} {target}".Trim() + $" {step.Title} 대기", lot);
                await Until(() => lot.Commands.Contains((s.Name, step.Id, target)), stop).ConfigureAwait(false);
                break;
            case StepMessage.MapDownload:
                var (map, good) = await DownloadAsync(s, lot, strip, stop).ConfigureAwait(false);
                lock (_gate) (lot.Maps[strip], s.Good) = (map, good);
                break;
            default:
                StripMap sent;
                lock (_gate) sent = tray?.ToMap() ?? MapOf(lot, strip);
                await UploadAsync(s, lot, target, sent, stop).ConfigureAwait(false);
                break;
        }
    }

    // 수량은 이벤트에 실린 것의 수량이다: Tray면 담긴 Unit, Strip이면 그 Strip, Lot이면 이 장비가 지금까지 가른 것
    private Dictionary<ValueRole, string> Values(Station s, VirtualLot lot, string strip, Tray? tray, (int No, int Of, bool Ok, int Pocket)? unit)
    {
        lock (_gate)
        {
            var map = tray?.ToMap() ?? (strip.Length > 0 ? MapOf(lot, strip) : null);
            var (ok, ng) = map != null ? (map.Good(_line.GoodCodes), map.Units - map.Good(_line.GoodCodes)) : lot.Counts.GetValueOrDefault(s.Name);
            return new()
            {
                [ValueRole.LotId] = lot.LotId,
                [ValueRole.MagazineId] = lot.MagazineId,
                [ValueRole.StripId] = strip,
                [ValueRole.UnitNo] = $"{unit?.No}",
                [ValueRole.Result] = unit == null ? "" : unit.Value.Ok ? "OK" : "NG",
                [ValueRole.TrayId] = tray?.Id ?? "",
                [ValueRole.TrayType] = tray?.Type ?? "",
                [ValueRole.PocketNo] = $"{unit?.Pocket}",
                [ValueRole.UnitCount] = $"{ok + ng}",
                [ValueRole.OkCount] = $"{ok}",
                [ValueRole.NgCount] = $"{ng}",
            };
        }
    }

    // shortcut: 호스트도 Job도 Map을 알려 주지 않으면 양품 10개짜리로 본다. 크기를 정해야 하면 VirtualLineSettings에 더한다
    private StripMap MapOf(VirtualLot lot, string strip) => lot.Maps.GetValueOrDefault(strip) ?? lot.Map ?? new StripMap(new[] { new string(_line.GoodCodes[0], 10) });

    // ---------- Map ----------

    // S12F3/4 → S12F15/16. 받을 때까지 다시 묻는다
    private async Task<(StripMap Map, string Good)> DownloadAsync(Station s, VirtualLot lot, string mid, CancellationToken stop)
    {
        while (true)
        {
            if (await TryDownloadAsync(s.Port!, mid, stop).ConfigureAwait(false) is { } received) return received;
            Say(s, $"{mid} Map을 받지 못함, 다시 요청", lot);
            await Task.Delay(RetryDelay, stop).ConfigureAwait(false);
        }
    }

    private static async Task<(StripMap Map, string Good)?> TryDownloadAsync(IEquipmentPort port, string mid, CancellationToken stop)
    {
        var setup = await port.SendAsync(StripMap.SetupRequest(mid), stop).ConfigureAwait(false);
        if (setup is not { Function: 4, Item: { Format: SecsFormat.L, Count: 15 } size }) return null;
        var data = await port.SendAsync(StripMap.DataRequest(mid), stop).ConfigureAwait(false);
        if (data is not { Function: 16, Item: { Format: SecsFormat.L, Count: 4 } bins }) return null;
        try { return (StripMap.FromReply(size, bins), StripMap.GoodOf(size)); }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException or ArgumentException or OverflowException or InvalidCastException) { return null; }
    }

    // S12F1/2 → S12F5/6 → S12F9/10. 거절되면 처음부터 다시 올린다
    private async Task UploadAsync(Station s, VirtualLot lot, string mid, StripMap map, CancellationToken stop)
    {
        var messages = new[] { map.SetupSend(mid), map.TransmitInquire(mid), map.DataSend(mid) };
        for (int i = 0; i < messages.Length; i++)
        {
            var reply = await s.Port!.SendAsync(messages[i], stop).ConfigureAwait(false);
            if (reply?.Item is { Format: SecsFormat.B, Count: 1 } code && code.GetValue<byte>() == 0) continue;
            Say(s, $"{mid} Map 올리기 거절({reply?.Name ?? "회신 없음"}), 다시 시도", lot);
            await Task.Delay(RetryDelay, stop).ConfigureAwait(false);
            i = -1;
        }
    }

    // ---------- 도우미 ----------

    // 조건이 맞을 때까지 기다린다. 조건은 _gate 안에서 보고, 상태를 바꾼 쪽이 Pulse로 깨운다
    private async Task Until(Func<bool> isMet, CancellationToken stop)
    {
        while (true)
        {
            Task changed;
            lock (_gate)
            {
                if (isMet()) return;
                changed = _changed.Task;
            }
            await changed.WaitAsync(stop).ConfigureAwait(false);
        }
    }

    // _gate 안에서
    private void Pulse()
    {
        _changed.TrySetResult();
        _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private bool Take(LineFault fault)
    {
        lock (_gate)
        {
            if (_fault != fault) return false;
            _fault = LineFault.None;
            return true;
        }
    }

    // lot이 아직 들어오는 중이면 하던 일과 따로 보인다
    private void Say(Station s, string status, VirtualLot? lot = null)
    {
        lock (_gate)
        {
            if (lot != null && lot == s.Loading) s.LoadingStatus = status;
            else s.Status = status;
        }
    }

    private sealed class Station
    {
        private readonly HashSet<StepSetting> _results;

        public Station(LineProfile line, string name, IEquipmentPort? port)
        {
            (Name, Port, Good) = (name, port, line.GoodCodes);
            Steps = line.Used.Where(s => s.Equipment == name).ToList();
            Mount = LotTracker.Mounts(line).Where(s => s.Equipment == name).ToList();
            Close = Steps.Where(s => s.Scope == StepScope.Tray && !Mount.Contains(s)).ToList();
            Units = Steps.Where(s => s.Scope == StepScope.Unit).ToList();
            HasTrays = Mount.Count + Close.Count > 0;
            _results = Steps.Where(s => s is { Message: StepMessage.MapUpload, Scope: StepScope.Strip } || line.Carries(s, ValueRole.OkCount) || line.Carries(s, ValueRole.NgCount)).ToHashSet();
            Inspects = HasTrays || Units.Count + _results.Count > 0;

            // 시작하기 전의 Lot 단계 가운데 마지막 명령까지는 앞 Lot을 다루는 동안 미리 한다. 명령이 없으면 마지막 하나(보통 Lot Start)만 남기고 미리 한다
            int inner = Steps.FindIndex(s => s.Scope != StepScope.Lot);
            int command = Steps.FindLastIndex(inner < 0 ? Steps.Count - 1 : Math.Max(inner - 1, 0), s => s.Message == StepMessage.Command && s.Scope == StepScope.Lot);
            int preload = command >= 0 ? command + 1 : Math.Max(inner - 1, 0), lead = Math.Max(inner, preload);
            Preload = Steps.Take(preload).ToList();
            Start = Steps.Take(lead).Skip(preload).ToList();
            foreach (var step in Steps.Skip(lead).Where(s => s.Scope != StepScope.Tray || s == Mount.FirstOrDefault()))
            {
                bool ofStrip = step.Scope != StepScope.Lot;
                if (Body.Count == 0 || Body[^1].OfStrip != ofStrip) Body.Add((ofStrip, new()));
                Body[^1].Steps.Add(step);
            }
            HasStrips = Body.Any(part => part.OfStrip);
        }

        public string Name { get; }

        /// <summary>실제 장비면 null.</summary>
        public IEquipmentPort? Port { get; }

        public List<StepSetting> Steps { get; }

        /// <summary>Lot이 오면 앞 Lot이 끝나기 전에 미리 하는 단계.</summary>
        public List<StepSetting> Preload { get; }

        /// <summary>Lot을 시작할 때의 단계.</summary>
        public List<StepSetting> Start { get; }

        /// <summary>그 뒤의 단계들: 모든 Strip이 한 번씩 지나는 묶음과, 그 사이의 Lot 단계 묶음.</summary>
        public List<(bool OfStrip, List<StepSetting> Steps)> Body { get; } = new();

        /// <summary>Strip마다 하는 일이 있는가. 없으면 Lot을 한꺼번에 다룬다.</summary>
        public bool HasStrips { get; }

        public List<StepSetting> Units { get; }

        /// <summary>Tray를 걸 때와 마감할 때의 단계.</summary>
        public List<StepSetting> Mount { get; }

        /// <inheritdoc cref="Mount"/>
        public List<StepSetting> Close { get; }

        public bool HasTrays { get; }

        /// <summary>양품과 불량을 가르는 장비인가.</summary>
        public bool Inspects { get; }

        /// <summary>Magazine을 넣는 장비인가. 아니면 앞 장비에서 Strip을 받는다.</summary>
        public bool IsEntry { get; set; }

        public Station? Previous { get; set; }

        public Station? Next { get; set; }

        public string Good { get; set; }

        /// <summary>앞 장비가 넘긴 Strip들.</summary>
        public Queue<(VirtualLot Lot, string Strip)> Inbox { get; } = new();

        /// <summary>명령을 받았거나 들어온, 아직 끝내지 않은 Lot들.</summary>
        public List<VirtualLot> Lots { get; } = new();

        /// <summary>들어오는 중인 Lot.</summary>
        public VirtualLot? Loading { get; set; }

        /// <summary>지금 다루는 Lot.</summary>
        public VirtualLot? Lot { get; set; }

        /// <summary>지금 걸거나 마감하는 Tray의 ID.</summary>
        public string Tray { get; set; } = "";

        /// <summary>실제 장비에서 도착했다고 알린 Strip 수.</summary>
        public Dictionary<VirtualLot, int> Arrived { get; } = new();

        /// <summary>이 Lot에서 Unit을 다 다룬 Strip들.</summary>
        public HashSet<string> Worked { get; } = new();

        /// <summary>쓰고 있는 OK Tray와 NG Tray.</summary>
        public Tray?[] Trays { get; } = new Tray?[2];

        public bool IsHeld { get; set; }

        public string Status { get; set; } = "";

        public string LoadingStatus { get; set; } = "";

        /// <summary>양품과 불량을 가른 뒤에야 할 수 있는 단계인가.</summary>
        public bool IsResult(StepSetting step) => _results.Contains(step);
    }

    private sealed class Tray
    {
        private readonly char[] _pockets;
        private readonly int _columns;
        private int _count;

        public Tray(string id, string type, int rows, int columns)
        {
            (Id, Type, _columns) = (id, type, columns);
            _pockets = Enumerable.Repeat(StripMap.Empty, rows * columns).ToArray();
        }

        public string Id { get; }

        public string Type { get; }

        public bool IsFull => _count == _pockets.Length;

        /// <summary>다음 빈 포켓에 담는다. 돌려주는 값은 1부터 센 포켓 번호.</summary>
        public int Place(char code)
        {
            _pockets[_count] = code;
            return ++_count;
        }

        public StripMap ToMap() => new(_pockets.Chunk(_columns).Select(row => new string(row)));
    }
}

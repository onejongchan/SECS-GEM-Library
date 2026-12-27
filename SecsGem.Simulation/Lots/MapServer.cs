using static SecsGem.Item;

namespace SecsGem.Simulation.Lots;

/// <summary>
/// 호스트 쪽 Stream 12 (Type 2, 배열): 장비가 Map을 올리고(S12F1 → F5 → F9) 받아 가는(S12F3 → F15) 순서와 형식을 맡는다.
/// 앞서 받은 S12F1·S12F3을 기억하므로 장비 연결마다 하나씩 쓴다. Map을 어디에 두는지는 쓰는 쪽이 정한다.
/// </summary>
public sealed class MapServer
{
    private readonly string _good;
    private readonly Func<string, bool> _isKnown;
    private readonly Func<string, StripMap?> _load;
    private readonly Action<string, StripMap> _save;
    private readonly Dictionary<string, Item> _setups = new(); // 올릴 Map의 S12F1 본문
    private readonly HashSet<string> _granted = new(); // S12F5를 허가한 Map
    private readonly Dictionary<string, Item> _requests = new(); // 받아 갈 Map의 S12F3 본문

    /// <param name="good">양품 코드 (S12F4의 BCEQU).</param>
    /// <param name="isKnown">이 ID의 Map을 받아도 되는지.</param>
    /// <param name="load">장비에 줄 Map. 없으면 null.</param>
    /// <param name="save">장비가 올린 Map.</param>
    public MapServer(string good, Func<string, bool> isKnown, Func<string, StripMap?> load, Action<string, StripMap> save)
    {
        _good = good;
        _isKnown = isKnown;
        _load = load;
        _save = save;
    }

    /// <summary>회신. 다루지 않는 메시지면 null. 거절하거나 순서가 틀렸으면 problem에 이유를 쓴다. 본문 구조가 틀리면 예외가 난다.</summary>
    public SecsMessage? Answer(SecsMessage m, out string problem)
    {
        problem = "";
        if (m.Stream != 12 || m.Function is not (1 or 3 or 5 or 9 or 15)) return null;
        var body = m.Item ?? L();
        string mid = StripMap.MidOf(body);
        switch (m.Function)
        {
            case 1:
                _ = body[14]; // 항목이 모자라면 S12F9에서가 아니라 여기서 틀렸다고 한다
                _setups[mid] = body;
                _granted.Remove(mid);
                return Reply(2, B(0)); // SDACK 0
            case 3:
                if (body[2].GetValue<byte>() != 1) problem = $"MAPFT {body[2].GetValue<byte>()}: Type 2(배열, MAPFT 1)만 지원";
                _requests[mid] = body;
                return _load(mid) is { } setup ? setup.SetupReply(body, _good) : Reply(4, L()); // 줄 Map이 없으면 빈 L
            case 5:
                if (!_isKnown(mid)) return Reply(6, B(5)); // GRNT1 5: 없는 ID
                if (body[2].GetValue<byte>() != 1)
                {
                    problem = $"MAPFT {body[2].GetValue<byte>()}: Type 2(배열, MAPFT 1)만 지원";
                    return Reply(6, B(6)); // GRNT1 6: 모르는 Map 형식
                }
                if (!_setups.ContainsKey(mid)) problem = "S12F1/2 없이 S12F5 수신";
                _granted.Add(mid);
                return Reply(6, B(0));
            case 9:
                if (!_isKnown(mid)) return Reply(10, B(2)); // MDACK 2: 맞는 ID 없음
                if (!_setups.Remove(mid, out var sent))
                {
                    problem = "S12F1/2 없이 S12F9 수신: Map 크기(ROWCT, COLCT)를 알 수 없음";
                    return Reply(10, B(1)); // MDACK 1: 형식 오류
                }
                if (!_granted.Remove(mid)) problem = "S12F5/6 없이 S12F9 수신";
                try { _save(mid, StripMap.FromSend(sent, body)); }
                catch (FormatException ex)
                {
                    problem = $"Map 크기 불일치: {ex.Message}";
                    return Reply(10, B(1));
                }
                return Reply(10, B(0));
            default:
                if (!_requests.Remove(mid, out var asked)) problem = "S12F3/4 없이 S12F15 수신";
                return _load(mid) is { } map ? map.DataReply(body, asked) : Reply(16, L());
        }
    }

    private static SecsMessage Reply(byte function, Item body) => new(12, function, false, body);
}

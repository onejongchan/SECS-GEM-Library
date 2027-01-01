using log4net;
using SecsGem.Simulation.Scenarios;

namespace SecsGem.Simulation;

/// <summary>
/// 호스트가 두는 오브젝트 (SEMI E39). 맵은 StripMap 오브젝트의 MapData 속성이다 (G84).
/// 장비가 S14F3으로 올린 속성을 메모리에 두었다가 S14F1로 물으면 그대로 준다. 모르는 ID면 OBJACK 1, ERRCODE 3이다.
/// </summary>
public sealed class ObjectStore
{
    private static readonly ILog Log = LogManager.GetLogger(typeof(ObjectStore));

    private readonly Dictionary<(string Type, string Id), Dictionary<string, Item>> _objects = new();

    /// <summary>S14F2나 S14F4. 본문 구조가 틀리면 S14F0, 다루지 않는 메시지면 null.</summary>
    public SecsMessage? Answer(SecsMessage message)
    {
        lock (_objects) return VirtualEquipment.Answer(message, Respond, Log);
    }

    internal Item? Respond(SecsMessage m)
    {
        if (m.Stream != 14 || m.Function is not (1 or 3)) return null;
        var body = m.Item ?? Item.L();
        string type = body[1].GetString();
        var found = new List<Item>();
        var errors = new List<Item>();
        // S14F3이면 [3]은 넣을 속성들. S14F1이면 [3]은 찾는 조건, [4]는 물은 속성의 이름들 (비면 전부)
        // shortcut: 찾는 조건은 보지 않는다. 맵은 ID로 묻고, 조건은 종류가 Strip이라는 확인뿐이다
        var sent = m.Function == 3 ? body[3].Items.Select(a => (Name: a[0].GetString(), Value: a[1])).ToArray() : null;
        var names = m.Function == 1 ? body[4].Items.Select(a => a.GetString()).ToArray() : Array.Empty<string>();
        foreach (var id in body[2].Items)
        {
            var key = (type, ScenarioText.ValueText(id));
            if (!_objects.TryGetValue(key, out var stored))
            {
                if (sent == null)
                {
                    errors.Add(VirtualEquipment.Error(3, $"Unknown {type} {key.Item2}"));
                    continue;
                }
                _objects[key] = stored = new();
            }
            foreach (var (name, value) in sent ?? Array.Empty<(string, Item)>()) stored[name] = value;
            foreach (string name in names.Where(name => !stored.ContainsKey(name))) errors.Add(VirtualEquipment.Error(4, $"Unknown attribute {name}"));
            var asked = sent?.Select(a => a.Name) ?? (names.Length > 0 ? names.Where(stored.ContainsKey) : stored.Keys);
            found.Add(Item.L(id, Item.L(asked.Select(name => Item.L(Item.A(name), stored[name])))));
        }
        return Item.L(Item.L(found), VirtualEquipment.ObjectAck(errors));
    }
}

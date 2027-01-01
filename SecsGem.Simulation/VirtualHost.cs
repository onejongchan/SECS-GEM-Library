using System.Globalization;
using log4net;
using SecsGem.Simulation.Lots;

namespace SecsGem.Simulation;

/// <summary>
/// 가상 호스트: 장비가 먼저 보내는 표준 메시지에 회신한다 — S1F1, S1F13, S2F17, S5F1, S6F1, S6F11, S7F1·F3·F5, S10F1, S12F1·F3·F5·F9·F15, S14F1·F3.
/// 장비가 올린 PP(S7F3)와 Map(S12F9, S14F3)은 메모리에 두었다가 S7F5, S12F15, S14F1로 돌려준다.
/// </summary>
public sealed class VirtualHost
{
    private static readonly ILog Log = LogManager.GetLogger(typeof(VirtualHost));

    private readonly Dictionary<string, Item> _programs = new();
    private readonly Dictionary<string, StripMap> _stored = new();
    private readonly MapServer _maps;
    private readonly ObjectStore _objects = new();

    public VirtualHost() => _maps = new MapServer("1", _ => true, _stored.GetValueOrDefault, (mid, map) => _stored[mid] = map);

    /// <summary>받은 1차 메시지에 회신한다. 모르는 메시지면 false — 호출한 쪽이 직접 회신한다. 본문 형식이 틀리면 SxF0.</summary>
    public async Task<bool> HandleAsync(PrimaryMessageEventArgs e)
    {
        SecsMessage? reply;
        lock (_programs) reply = VirtualEquipment.Answer(e.Message, Respond, Log);
        if (reply == null) return false;
        if (e.Message.ReplyExpected) await e.ReplyAsync(reply).ConfigureAwait(false);
        return true;
    }

    private Item? Respond(SecsMessage m)
    {
        var body = m.Item ?? Item.L();
        switch (m.Stream, m.Function)
        {
            case (1, 1): return Item.L(); // 호스트의 S1F2는 빈 <L>
            case (1, 13): return Item.L(Item.B(0), Item.L()); // COMMACK 0
            case (2, 17): return Item.A(DateTime.Now.ToString("yyyyMMddHHmmssff", CultureInfo.InvariantCulture));
            case (5, 1) or (6, 1) or (6, 11) or (7, 1): return Item.B(0); // ACKC5·ACKC6·PPGNT 0
            case (7, 3):
                _programs[body[0].GetString()] = VirtualEquipment.ProgramBody(body[1]);
                return Item.B(0); // ACKC7 0
            case (7, 5):
                string ppid = body.GetString();
                return _programs.TryGetValue(ppid, out var program) ? Item.L(Item.A(ppid), program) : Item.L();
            case (10, 1):
                Log.Debug($"터미널 {body[0].GetValue<byte>()}: {body[1].GetString()}");
                return Item.B(0); // ACKC10 0
            case (12, _): return _maps.Answer(m, out _)?.Item;
            case (14, _): return _objects.Respond(m);
            default: return null;
        }
    }
}

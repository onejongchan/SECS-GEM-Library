// SecsGem 셀프 테스트 (회귀 테스트). 콘솔(SecsGem.SelfTest)과 시뮬레이터의 회귀 테스트 탭이 같은 검사를 돌린다.
// HSMS 바이트 검사는 라이브러리 인코더를 쓰지 않고 SEMI E37 그대로 손으로 만든 프레임과 비교한다 —
// 같은 코드끼리만 통신시키면 양쪽이 똑같이 틀려도 통과하기 때문.
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace SecsGem.Tests;

/// <summary>셀프 테스트 섹션 하나. 섹션끼리는 독립이라 하나만 돌려도 된다.</summary>
public sealed class SelfTest
{
    /// <summary>모든 섹션. 새 검사는 아래 Checks에 메서드를 만들고 여기에 한 줄 추가하면 콘솔과 시뮬레이터 양쪽에 나온다.</summary>
    public static IReadOnlyList<SelfTest> All { get; } = new SelfTest[]
    {
        new("SECS-II format bytes", c => c.FormatBytes()),
        new("SECS-II decode", c => c.Decode()),
        new("SML parser", c => c.SmlParser()),
        new("HSMS: host <-> equipment, raw frames", c => c.Loopback()),
        new("HSMS: active side -> hand-written equipment", c => c.ActiveSide()),
    };

    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1); // 회귀로 멈춘 섹션이 있어도 다음 섹션은 돈다

    private readonly Func<Checks, Task> _run;

    private SelfTest(string name, Func<Checks, Task> run)
    {
        Name = name;
        _run = run;
    }

    public string Name { get; }

    /// <summary>검사마다 report(통과 여부, 검사 이름)를 부른다. 예상 못 한 예외와 시간 초과도 실패 하나로 보고한다.</summary>
    public async Task RunAsync(Action<bool, string> report)
    {
        try { await _run(new Checks(report)).WaitAsync(Timeout).ConfigureAwait(false); }
        catch (Exception ex) { report(false, $"stopped by {ex.GetType().Name}: {ex.Message}"); }
    }
}

internal sealed class Checks
{
    // 모든 포맷이 들어간 아이템 (빈 값, 경곗값, 중첩 포함)
    private static readonly Item AllFormats = Item.L(
        Item.L(), Item.A("Hello"), Item.A(""), Item.J("x"), Item.B(0, 255), Item.Boolean(true, false),
        Item.I1(-128, 127), Item.I2(short.MinValue), Item.I4(int.MinValue, 0), Item.I8(long.MaxValue),
        Item.U1(), Item.U2(ushort.MaxValue), Item.U4(uint.MaxValue), Item.U8(ulong.MaxValue),
        Item.F4(1.5f, -0.25f), Item.F8(Math.PI), Item.L(Item.L(Item.U4(7))));

    private readonly Action<bool, string> _report;

    public Checks(Action<bool, string> report) => _report = report;

    private void Check(bool ok, string name) => _report(ok, name);

    private Exception? Throws<T>(Action action, string name) where T : Exception
    {
        try { action(); Check(false, $"{name} (no exception)"); return null; }
        catch (Exception ex) { Check(ex is T, $"{name} ({ex.GetType().Name})"); return ex; }
    }

    // 처리기(async void)에서 난 예외가 프로세스를 죽이지 않고 실패 하나로 보이게
    private void OnPrimary(HsmsConnection connection, Func<PrimaryMessageEventArgs, Task> handle) =>
        connection.PrimaryMessageReceived += async (_, e) =>
        {
            try { await handle(e); }
            catch (Exception ex) { Check(false, $"{e.Message.Name} handler threw {ex.GetType().Name}: {ex.Message}"); }
        };

    // SEMI E5: 포맷 바이트 = 8진 포맷 코드 << 2 | 길이 바이트 수
    public Task FormatBytes()
    {
        foreach (var (item, hex) in new (Item, string)[]
        {
            (Item.L(), "0100"),
            (Item.L(Item.U1(1)), "0101A50101"),
            (Item.B(1), "210101"),
            (Item.Boolean(true), "250101"),
            (Item.A("AB"), "41024142"),
            (Item.J("A"), "450141"),
            (Item.I8(-1), "6108FFFFFFFFFFFFFFFF"),
            (Item.I1(-1), "6501FF"),
            (Item.I2(-2), "6902FFFE"),
            (Item.I4(-1), "7104FFFFFFFF"),
            (Item.F8(1), "81083FF0000000000000"),
            (Item.F4(1), "91043F800000"),
            (Item.U8(1), "A1080000000000000001"),
            (Item.U1(255), "A501FF"),
            (Item.U2(0x1234), "A9021234"),
            (Item.U4(1), "B10400000001"),
        })
            Check(Hex(Enc(item)) == hex, $"{item.Format,-7} -> {hex}");
        Check(Hex(Enc(Item.B(new byte[255])))[..4] == "21FF", "255 bytes -> 1 length byte");
        Check(Hex(Enc(Item.B(new byte[256])))[..6] == "220100", "256 bytes -> 2 length bytes");
        Check(Hex(Enc(Item.B(new byte[65536])))[..8] == "23010000", "65536 bytes -> 3 length bytes");
        Throws<SecsException>(() => Enc(Item.B(new byte[0x1000000])), "16 MB item is refused on encode");
        return Task.CompletedTask;
    }

    public Task Decode()
    {
        var decoded = Item.Decode(Enc(AllFormats));
        Check(Hex(Enc(decoded)) == Hex(Enc(AllFormats)) && decoded.ToString() == AllFormats.ToString(), "every format survives encode -> decode");
        Check(decoded[1].GetString() == "Hello" && decoded[13].GetValue<ulong>() == ulong.MaxValue
              && decoded[15].GetValue<double>() == Math.PI && decoded[16][0][0].GetValue<uint>() == 7, "decoded values");
        Check(Hex(Enc(Item.Decode(Convert.FromHexString("4102B0A1")))) == "4102B0A1", "non-ASCII bytes in <A> survive a round trip");
        Check(Item.U2(7).GetValue<uint>() == 7 && Item.U1(1, 2).GetValues<long>().SequenceEqual(new long[] { 1, 2 }), "numbers convert across formats (U2 -> uint)");
        Throws<OverflowException>(() => Item.U4(uint.MaxValue).GetValue<int>(), "U4 -> int out of range throws");
        Throws<OverflowException>(() => Item.I1(-1).GetValue<byte>(), "I1 -> byte negative throws");
        Throws<InvalidOperationException>(() => Item.A("x").GetValue<int>(), "<A> has no numbers");
        Throws<InvalidOperationException>(() => _ = Item.U4(1).Items, "<U4> has no children");
        foreach (var (hex, name) in new[]
        {
            ("410541", "truncated data"),
            ("03FFFFFF", "list count larger than the message"),
            ("40", "missing length bytes"),
            ("B103000001", "U4 data not a multiple of 4"),
            ("490100", "unknown format code"),
            ("01000100", "extra bytes after the item"),
        })
            Throws<SecsException>(() => Item.Decode(Convert.FromHexString(hex)), $"rejects {name}");
        Throws<SecsException>(() => Item.Decode(Enumerable.Repeat((byte)0x01, 200_000).ToArray()), "rejects 100k-deep nesting (no stack overflow)");
        var sml = new SecsMessage(1, 3, true, Item.L(Item.U4(1001), Item.A("ID"))).ToString().ReplaceLineEndings("\n");
        Check(sml == "S1F3 W\n<L [2]\n  <U4 1001>\n  <A \"ID\">\n>." && new SecsMessage(1, 1, true).ToString() == "S1F1 W.", "SML text");
        return Task.CompletedTask;
    }

    public Task SmlParser()
    {
        Check(Hex(Enc(Item.Parse(AllFormats.ToString()))) == Hex(Enc(AllFormats)), "every format survives ToString -> Parse");
        var tricky = Item.A("say \"hi\"\r\n\0é");
        Check(tricky.ToString() == "<A \"say \" 0x22 \"hi\" 0x22 0x0D 0x0A 0x00 \"é\">" && Item.Parse(tricky.ToString()).GetString() == tricky.GetString(),
              "quotes and control characters are written as 0x.. codes and read back");
        foreach (var message in new[] { new SecsMessage(1, 3, true, AllFormats), new SecsMessage(1, 1, true), new SecsMessage(127, 254, false) })
            Check(SecsMessage.Parse(message.ToString()).ToString() == message.ToString(), $"{message.Name} survives ToString -> Parse");
        Check(Item.Parse("<l <u2 0x10 7> <Boolean TRUE f 0> <A \"a\" 0x0D \"b\"> <B> <F4 -1.5e2> <I1 0xFF>>").ToString()
              == Item.L(Item.U2(16, 7), Item.Boolean(true, false, false), Item.A("a\rb"), Item.B(), Item.F4(-150), Item.I1(-1)).ToString(),
              "lenient item: any case, no [n], 0x hex, TRUE/f/0, character codes");
        Check(SecsMessage.Parse("s6f11 w <L>").ToString() == new SecsMessage(6, 11, true, Item.L()).ToString(), "lenient message: lower case, no '.'");
        Check(Throws<FormatException>(() => Item.Parse("<L\n  <X 1>>"), "rejects unknown format <X>")?.Message.StartsWith("SML line 2, column 4:") == true,
              "error names line and column");
        foreach (var (text, name) in new[]
        {
            ("<U1 256>", "U1 out of range"),
            ("<U4 1.5>", "fraction in U4"),
            ("<L [2] <U1 1>>", "[2] with one child"),
            ("<L <A \"x\">", "missing '>'"),
            ("<A \"x>", "unclosed string"),
            ("<A \"한\">", "character wider than one byte"),
            ("<U1 1> <U1 2>", "two items"),
            (string.Concat(Enumerable.Repeat("<L ", 100_000)), "100k-deep nesting (no stack overflow)"),
        })
            Throws<FormatException>(() => Item.Parse(text), $"rejects {name}");
        foreach (var text in new[] { "S1X3", "S128F1", "S1F256", "S1F3 W W", "<U1 1>" })
            Throws<FormatException>(() => SecsMessage.Parse(text), $"rejects message '{text}'");
        return Task.CompletedTask;
    }

    // 라이브러리끼리 통신시킨 뒤, 같은 설비에 손으로 만든 프레임을 보낸다
    public async Task Loopback()
    {
        int port = FreePort();
        await using var equipment = new HsmsConnection(new HsmsOptions
        {
            Mode = HsmsMode.Passive, IpAddress = "127.0.0.1", Port = port, DeviceId = 1, IsEquipment = true,
            T3 = TimeSpan.FromSeconds(1), T7 = TimeSpan.FromMilliseconds(500), T8 = TimeSpan.FromMilliseconds(500),
        });
        OnPrimary(equipment, async e =>
        {
            if (e.Message.Name == "S1F1") await e.ReplyAsync(new SecsMessage(1, 2, false, Item.L(Item.A("MDLN"), Item.A("1.0"))));
            else if (e.Message.Name != "S1F3") await equipment.SendAsync(new SecsMessage(9, 5, false, Item.B(e.Header))); // S1F3은 일부러 무응답
        });
        var hostInbox = new ConcurrentQueue<SecsMessage>();
        var hostStates = new ConcurrentQueue<HsmsState>();
        await using var host = new HsmsConnection(new HsmsOptions
        {
            Mode = HsmsMode.Active, IpAddress = "127.0.0.1", Port = port, DeviceId = 1, T3 = TimeSpan.FromSeconds(1),
            T5 = TimeSpan.FromMilliseconds(200), T6 = TimeSpan.FromMilliseconds(500), LinktestInterval = TimeSpan.FromMilliseconds(200),
        });
        host.StateChanged += (_, state) => hostStates.Enqueue(state);
        OnPrimary(host, async e =>
        {
            hostInbox.Enqueue(e.Message);
            if (e.Message.Name == "S6F11") await e.ReplyAsync(new SecsMessage(6, 12, false, Item.B(0))); // S5F1은 일부러 무응답
        });

        equipment.Start();
        host.Start();
        Check(await WaitUntil(() => host.State == HsmsState.Selected && equipment.State == HsmsState.Selected), "both sides reach Selected");
        var s1f2 = await host.SendAsync(new SecsMessage(1, 1, true));
        Check(s1f2?.Name == "S1F2" && s1f2.Item![0].GetString() == "MDLN", "host S1F1 W -> equipment S1F2");
        var s6f12 = await equipment.SendAsync(new SecsMessage(6, 11, true, Item.L(Item.U4(1), Item.U4(100), Item.L())));
        Check(s6f12?.Item?.GetValue<byte>() == 0, "equipment S6F11 W -> host S6F12");
        var watch = Stopwatch.StartNew();
        Check(await TimesOut(host.SendAsync(new SecsMessage(1, 3, true, Item.L()))) && watch.ElapsedMilliseconds >= 900, "no reply -> TimeoutException after T3");
        Check(await TimesOut(equipment.SendAsync(new SecsMessage(5, 1, true, Item.L(Item.B(0x80), Item.U4(1), Item.A("ALARM"))))), "equipment T3 timeout");
        Check(await WaitUntil(() => hostInbox.Any(m => m.Name == "S9F9" && Hex(m.Item!.GetValues<byte>().AsSpan(2, 2)) == "8501")), "equipment reports its T3 timeout as S9F9 <SHEAD of S5F1 W>");
        var unknown = host.SendAsync(new SecsMessage(7, 99, true));
        Check(await WaitUntil(() => hostInbox.Any(m => m.Name == "S9F5" && m.Item!.GetValues<byte>()[3] == 99)), "handler answers unknown S7F99 with S9F5 <MHEAD>");
        await TimesOut(unknown);
        using (var extra = await Connect(port))
            Check(await IsClosed(extra), "a second connection is dropped (HSMS-SS: one at a time)");
        Check(host.State == HsmsState.Selected, "linktest every 200 ms kept the link");
        await host.StopAsync();
        Check(await WaitUntil(() => equipment.State == HsmsState.NotConnected), "host Stop -> equipment NotConnected");
        Check(hostStates.SequenceEqual(new[] { HsmsState.Connected, HsmsState.Selected, HsmsState.NotConnected }), "StateChanged: Connected, Selected, NotConnected");

        using (var raw = await Connect(port))
        {
            await raw.SendAsync(Frame(0xFFFF, 0, 0, 1, 11));
            Check(Hex(await ReadFrame(raw)) == "0000000AFFFF000000020000000B", "Select.req -> Select.rsp(0)");
            await raw.SendAsync(Frame(0xFFFF, 0, 0, 5, 12));
            Check(Hex(await ReadFrame(raw)) == "0000000AFFFF000000060000000C", "Linktest.req -> Linktest.rsp");
            await raw.SendAsync(Frame(0xFFFF, 0, 0, 3, 13));
            Check(Hex(await ReadFrame(raw)) == "0000000AFFFF030100070000000D", "Deselect.req (not in HSMS-SS) -> Reject.req(1)");
            await raw.SendAsync(Frame(1, 0x81, 1, 0, 14));
            Check(Hex((await ReadFrame(raw)).AsSpan(4, 10)) == "0001010200000000000E", "S1F1 W -> S1F2 echoes session ID and system bytes");
            await raw.SendAsync(Frame(2, 0x81, 1, 0, 15));
            var s9f1 = await ReadFrame(raw);
            Check(Hex(s9f1.AsSpan(4, 4)) == "00010901" && Hex(s9f1.AsSpan(14)) == "210A0002810100000000000F", "wrong device ID -> S9F1 <MHEAD>");
            await raw.SendAsync(Frame(1, 0x81, 1, 0, 16, 0x41, 0x05, 0x41));
            var s9f7 = await ReadFrame(raw);
            Check(Hex(s9f7.AsSpan(4, 4)) == "00010907" && Hex(s9f7.AsSpan(14)) == "210A00018101000000000010", "broken body -> S9F7 <MHEAD>");
            await raw.SendAsync(Frame(0xFFFF, 0, 0, 9, 17));
            Check(await IsClosed(raw), "Separate.req -> connection closed");
        }
        await WaitUntil(() => equipment.State == HsmsState.NotConnected);
        using (var raw = await Connect(port))
        {
            await raw.SendAsync(Frame(1, 0x81, 1, 0, 21));
            Check(Hex(await ReadFrame(raw)) == "0000000A00010004000700000015", "data before Select -> Reject.req(4)");
            await raw.SendAsync(Frame(0xFFFF, 0, 0, 1, 22));
            await ReadFrame(raw);
            await raw.SendAsync(Frame(1, 0x81, 1, 0, 23).AsMemory(0, 9)); // 메시지 절반만 보내고 멈춘다
            watch.Restart();
            Check(await IsClosed(raw) && watch.ElapsedMilliseconds >= 400, "stalled message -> closed after T8");
        }
        await WaitUntil(() => equipment.State == HsmsState.NotConnected);
        using (var idle = await Connect(port))
        {
            watch.Restart();
            Check(await IsClosed(idle) && watch.ElapsedMilliseconds >= 400, "no Select.req -> closed after T7");
        }
        await WaitUntil(() => equipment.State == HsmsState.NotConnected);
        host.Start();
        Check(await WaitUntil(() => host.State == HsmsState.Selected && equipment.State == HsmsState.Selected), "host restarts and selects again");
        Check((await host.SendAsync(new SecsMessage(1, 1, true)))?.Name == "S1F2", "messages flow after reconnect");
        await host.StopAsync();
    }

    // Active 쪽 바이트를 손으로 만든 설비로 확인한다
    public async Task ActiveSide()
    {
        var fake = new TcpListener(IPAddress.Loopback, 0);
        fake.Start();
        try
        {
            await using var host = new HsmsConnection(new HsmsOptions
            {
                Mode = HsmsMode.Active, IpAddress = "127.0.0.1", Port = ((IPEndPoint)fake.LocalEndpoint).Port, DeviceId = 1,
                T5 = TimeSpan.FromMilliseconds(200), T6 = TimeSpan.FromMilliseconds(500), LinktestInterval = TimeSpan.FromMilliseconds(200),
            });
            host.Start();
            var watch = new Stopwatch();
            using (var eq = await Accept(fake))
            {
                var select = await ReadFrame(eq);
                Check(Hex(select) == "0000000AFFFF00000001" + Hex(select.AsSpan(10)), "Select.req: length 10, session 0xFFFF, SType 1");
                await eq.SendAsync(Response(select, 2));
                Check(await WaitUntil(() => host.State == HsmsState.Selected), "Select.rsp(0) -> Selected");
                var linktest = await ReadFrame(eq);
                Check(linktest[9] == 5, "Linktest.req every LinktestInterval");
                await eq.SendAsync(Response(linktest, 6));
                Check((await ReadFrame(eq))[9] == 5, "Linktest.rsp accepted -> next Linktest.req");
                watch.Restart();
                Check(await IsClosed(eq) && watch.ElapsedMilliseconds >= 400, "no Linktest.rsp -> disconnect after T6");
            }
            using (var eq = await Accept(fake))
            {
                Check(true, "reconnects after T5");
                await eq.SendAsync(Response(await ReadFrame(eq), 2));
                await WaitUntil(() => host.State == HsmsState.Selected);
                var stopping = host.StopAsync();
                byte[] frame;
                do frame = await ReadFrame(eq); while (frame[9] == 5); // 진행 중이던 Linktest.req는 건너뛴다
                Check(frame[9] == 9, "Stop sends Separate.req");
                await stopping;
            }
        }
        finally
        {
            fake.Stop();
        }
    }

    private static byte[] Enc(Item item)
    {
        using var output = new MemoryStream();
        item.Encode(output);
        return output.ToArray();
    }

    private static string Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexString(bytes);

    // SEMI E37 프레임: 길이 4 + Session ID 2 + Byte2 + Byte3 + PType(0) + SType + System Bytes 4 + 본문
    private static byte[] Frame(ushort session, byte byte2, byte byte3, byte stype, uint systemBytes, params byte[] body)
    {
        var frame = new byte[14 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)(10 + body.Length));
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4), session);
        frame[6] = byte2;
        frame[7] = byte3;
        frame[9] = stype;
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(10), systemBytes);
        body.CopyTo(frame, 14);
        return frame;
    }

    private static byte[] Response(byte[] request, byte stype) =>
        Frame(BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(4)), 0, 0, stype, BinaryPrimitives.ReadUInt32BigEndian(request.AsSpan(10)));

    private static async Task<byte[]> ReadFrame(Socket socket)
    {
        var length = new byte[4];
        await ReadExactly(socket, length);
        var frame = new byte[4 + BinaryPrimitives.ReadUInt32BigEndian(length)];
        length.CopyTo(frame, 0);
        await ReadExactly(socket, frame.AsMemory(4));
        return frame;
    }

    private static async Task ReadExactly(Socket socket, Memory<byte> buffer)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!buffer.IsEmpty)
        {
            int read = await socket.ReceiveAsync(buffer, SocketFlags.None, timeout.Token);
            if (read == 0) throw new IOException("closed by peer");
            buffer = buffer[read..];
        }
    }

    private static async Task<bool> IsClosed(Socket socket)
    {
        var buffer = new byte[1024];
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            while (await socket.ReceiveAsync(buffer.AsMemory(), SocketFlags.None, timeout.Token) > 0) { }
            return true;
        }
        catch (SocketException) { return true; } // RST도 닫힌 것
        catch (OperationCanceledException) { return false; }
    }

    private static async Task<bool> TimesOut(Task task)
    {
        try { await task; return false; }
        catch (TimeoutException) { return true; }
    }

    private static async Task<bool> WaitUntil(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(5)) return false;
            await Task.Delay(20);
        }
        return true;
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task<Socket> Connect(int port)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        await socket.ConnectAsync(IPAddress.Loopback, port);
        return socket;
    }

    private static Task<Socket> Accept(TcpListener listener) => listener.AcceptSocketAsync().WaitAsync(TimeSpan.FromSeconds(3));
}

using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using log4net;

namespace SecsGem;

/// <summary>
/// HSMS-SS(SEMI E37.1) 연결 하나. Host와 Equipment(Client)가 같은 클래스를 쓰고, 역할은 <see cref="HsmsOptions"/>로 정한다.
/// 끊기면 Active는 T5 뒤 다시 접속하고 Passive는 다음 접속을 기다린다.
/// 이벤트는 백그라운드 스레드에서 발생 순서대로 하나씩 호출된다 (WPF UI 갱신은 Dispatcher로).
/// 로그는 log4net 로거 "SecsGem.HsmsConnection" — 주고받은 메시지의 SML은 DEBUG 레벨.
/// </summary>
public sealed class HsmsConnection : IAsyncDisposable
{
    private static readonly ILog Log = LogManager.GetLogger(typeof(HsmsConnection));

    // 응답을 기다리는 트랜잭션(데이터 회신, Select/Linktest 응답). 키는 System Bytes.
    private readonly ConcurrentDictionary<uint, TaskCompletionSource<Received>> _pending = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1); // 여러 스레드가 동시에 보내도 프레임이 섞이지 않게
    private Channel<Action> _events = Channel.CreateUnbounded<Action>();
    private CancellationTokenSource? _stopCts;
    private Task _runTask = Task.CompletedTask;
    private Task _dispatchTask = Task.CompletedTask;
    private volatile Session? _session;
    private string _name = "";
    private int _state;
    private int _systemBytes;

    public HsmsConnection(HsmsOptions options) => Options = options ?? throw new ArgumentNullException(nameof(options));

    public HsmsOptions Options { get; }

    public HsmsState State => (HsmsState)Volatile.Read(ref _state);

    /// <summary>연결 상태가 바뀌었을 때.</summary>
    public event EventHandler<HsmsState>? StateChanged;

    /// <summary>상대가 보낸 1차 메시지. W-bit면 <see cref="PrimaryMessageEventArgs.ReplyAsync"/>로 회신한다 — 안 하면 상대는 T3 타임아웃.</summary>
    public event EventHandler<PrimaryMessageEventArgs>? PrimaryMessageReceived;

    /// <summary>연결을 시작한다. Passive는 여기서 포트를 열기 때문에 포트가 사용 중이면 바로 예외가 난다.</summary>
    public void Start()
    {
        if (_stopCts != null) throw new InvalidOperationException("Already started");
        if (Options.Port is < 1 or > 65535) throw new ArgumentException($"Port {Options.Port} is out of range", nameof(Options));
        if (Options.T3 <= TimeSpan.Zero || Options.T5 < TimeSpan.Zero || Options.T6 <= TimeSpan.Zero || Options.T7 <= TimeSpan.Zero || Options.T8 <= TimeSpan.Zero)
            throw new ArgumentException("T3, T6, T7, T8 must be positive and T5 must not be negative", nameof(Options));

        _name = $"[{Options.Mode} {Options.IpAddress}:{Options.Port}]";
        TcpListener? listener = null;
        if (Options.Mode == HsmsMode.Passive)
        {
            listener = new TcpListener(IPAddress.Parse(Options.IpAddress), Options.Port);
            listener.Start();
        }
        var cts = new CancellationTokenSource();
        _events = Channel.CreateUnbounded<Action>(new UnboundedChannelOptions { SingleReader = true });
        var events = _events.Reader;
        _dispatchTask = Task.Run(() => DispatchAsync(events));
        _runTask = Task.Run(() => listener == null ? ActiveLoopAsync(cts.Token) : PassiveLoopAsync(listener, cts.Token));
        _stopCts = cts;
        Log.Info($"{_name} started");
    }

    /// <summary>Selected 상태면 Separate.req를 보내고 연결을 닫는다. 이후 다시 <see cref="Start"/>할 수 있다.</summary>
    public async Task StopAsync()
    {
        var cts = Interlocked.Exchange(ref _stopCts, null);
        if (cts == null) return;
        if (_session is { } session && State == HsmsState.Selected)
        {
            try { await SendFrameAsync(session, Encode(Header.Control(SType.SeparateReq, NextSystemBytes()), null)).ConfigureAwait(false); }
            catch (SecsException) { } // 이미 끊겼으면 보낼 곳도 없다
        }
        cts.Cancel();
        try { await _runTask.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        _events.Writer.TryComplete(); // 마지막 NotConnected 이벤트까지 전달한 뒤 끝난다
        await _dispatchTask.ConfigureAwait(false);
        cts.Dispose();
        Log.Info($"{_name} stopped");
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    /// <summary>
    /// 1차 메시지를 보낸다. W-bit면 회신을 T3까지 기다려 돌려주고, 아니면 null을 돌려준다.
    /// T3 초과는 <see cref="TimeoutException"/>, 미연결·끊김·거절은 <see cref="SecsException"/>.
    /// 설비가 회신 대신 S9 오류 보고를 보내면 T3를 기다리지 않고 바로 끝난다 (<see cref="SecsException.ErrorReport"/>).
    /// </summary>
    public async Task<SecsMessage?> SendAsync(SecsMessage message, CancellationToken cancellationToken = default)
    {
        var session = _session;
        if (session == null || State != HsmsState.Selected) throw new SecsException($"Cannot send {message.Name}: not selected");
        var header = new Header(Options.DeviceId, (byte)(message.Stream | (message.ReplyExpected ? 0x80 : 0)), message.Function, SType.Data, NextSystemBytes());
        var reply = message.ReplyExpected ? Register(header.SystemBytes) : null;
        try
        {
            var frame = Encode(header, message.Item);
            LogMessage("SEND", header, message);
            await SendFrameAsync(session, frame).ConfigureAwait(false);
            if (reply == null) return null;
            var received = await reply.Task.WaitAsync(Options.T3, cancellationToken).ConfigureAwait(false);
            return received.Message ?? throw new SecsException($"Unexpected {received.Header.SType} for {message.Name}");
        }
        catch (TimeoutException)
        {
            if (Options.IsEquipment) _ = TrySendS9Async(9, header); // S9F9 Transaction Timer Timeout
            throw new TimeoutException($"T3 timeout: no reply to {message.Name} (SystemBytes={header.SystemBytes})");
        }
        finally
        {
            if (reply != null) _pending.TryRemove(header.SystemBytes, out _);
        }
    }

    private async Task ActiveLoopAsync(CancellationToken ct)
    {
        while (true)
        {
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(Options.IpAddress, Options.Port, ct);
            }
            catch (Exception ex)
            {
                socket.Dispose();
                if (ex is OperationCanceledException) throw;
                Log.Info($"{_name} connect failed: {ex.Message}");
                await Task.Delay(Options.T5, ct);
                continue;
            }
            await RunSessionAsync(socket, ct);
            await Task.Delay(Options.T5, ct); // T5: 끊긴 직후 상대를 재접속으로 두드리지 않는다
        }
    }

    private async Task PassiveLoopAsync(TcpListener listener, CancellationToken ct)
    {
        Task session = Task.CompletedTask;
        try
        {
            while (true)
            {
                Socket socket;
                try { socket = await listener.AcceptSocketAsync(ct); }
                catch (SocketException ex)
                {
                    Log.Warn($"{_name} accept failed: {ex.Message}");
                    continue;
                }
                if (!session.IsCompleted)
                {
                    // HSMS-SS는 연결 하나만 허용 — 지금 세션을 지키고 새 접속을 끊는다
                    Log.Warn($"{_name} refused {socket.RemoteEndPoint}: already connected");
                    socket.Dispose();
                    continue;
                }
                socket.NoDelay = true;
                session = RunSessionAsync(socket, ct);
            }
        }
        finally
        {
            listener.Stop();
            await session;
        }
    }

    // TCP 연결 하나의 수명. 예외를 밖으로 던지지 않는다.
    private async Task RunSessionAsync(Socket socket, CancellationToken stopToken)
    {
        var session = new Session(socket);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stopToken);
        _session = session;
        Log.Info($"{_name} TCP connected: {socket.RemoteEndPoint}");
        SetState(HsmsState.Connected);
        var receive = ReceiveLoopAsync(session, cts.Token);
        var supervise = SuperviseAsync(session, cts.Token);
        var first = await Task.WhenAny(receive, supervise);
        cts.Cancel();
        socket.Dispose(); // 진행 중인 송수신도 함께 끝낸다
        try { await first; }
        catch (OperationCanceledException) when (stopToken.IsCancellationRequested) { }
        catch (Exception ex) { Log.Warn($"{_name} disconnected: {ex.Message}"); }
        try { await Task.WhenAll(receive, supervise); }
        catch { } // 남은 하나는 위의 취소로 끝난 것뿐
        _session = null;
        foreach (var systemBytes in _pending.Keys)
            if (_pending.TryRemove(systemBytes, out var waiter)) waiter.TrySetException(new SecsException("Connection closed"));
        SetState(HsmsState.NotConnected);
    }

    // Select 절차와 Linktest. 세션이 살아있는 동안 끝나지 않는다 (끝나면 세션 종료로 본다).
    private async Task SuperviseAsync(Session session, CancellationToken ct)
    {
        if (Options.Mode == HsmsMode.Active)
        {
            var response = await ControlAsync(session, SType.SelectReq, ct);
            if (response.Byte3 != 0) throw new SecsException($"Select rejected by peer (status {response.Byte3})");
        }
        else
        {
            try { await session.Selected.Task.WaitAsync(Options.T7, ct); }
            catch (TimeoutException) { throw new SecsException("T7 timeout: no Select.req"); }
        }
        if (Options.LinktestInterval <= TimeSpan.Zero)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return;
        }
        while (true)
        {
            await Task.Delay(Options.LinktestInterval, ct);
            await ControlAsync(session, SType.LinktestReq, ct);
        }
    }

    private async Task ReceiveLoopAsync(Session session, CancellationToken ct)
    {
        while (true)
        {
            var frame = await ReadFrameAsync(session.Socket, ct);
            var header = Header.Read(frame);
            if (header.PType != 0)
            {
                await RejectAsync(session, header, header.PType, 2); // PType not supported
                continue;
            }
            switch (header.SType)
            {
                case SType.Data:
                    await OnDataAsync(session, header, frame.AsMemory(10));
                    break;
                case SType.SelectReq:
                    bool alreadySelected = State == HsmsState.Selected;
                    await SendFrameAsync(session, Encode(header.Response(SType.SelectRsp, alreadySelected ? (byte)1 : (byte)0), null));
                    if (!alreadySelected) Select(session);
                    break;
                case SType.LinktestReq:
                    await SendFrameAsync(session, Encode(header.Response(SType.LinktestRsp, 0), null));
                    break;
                case SType.SelectRsp or SType.DeselectRsp or SType.LinktestRsp:
                    if (!_pending.TryRemove(header.SystemBytes, out var waiter))
                    {
                        await RejectAsync(session, header, (byte)header.SType, 3); // transaction not open
                        break;
                    }
                    // 바로 뒤에 붙어 온 데이터 메시지도 Selected로 받도록, 다음 프레임을 읽기 전에 상태를 바꾼다
                    if (header.SType == SType.SelectRsp && header.Byte3 == 0) Select(session);
                    waiter.TrySetResult(new Received(header, null));
                    break;
                case SType.RejectReq:
                    Log.Warn($"{_name} Reject.req received: reason {header.Byte3}, SystemBytes={header.SystemBytes}");
                    if (_pending.TryRemove(header.SystemBytes, out var rejected))
                        rejected.TrySetException(new SecsException($"Rejected by peer (reason {header.Byte3})"));
                    break;
                case SType.SeparateReq:
                    Log.Info($"{_name} Separate.req received");
                    return;
                default:
                    await RejectAsync(session, header, (byte)header.SType, 1); // SType not supported (HSMS-SS엔 Deselect가 없다)
                    break;
            }
        }
    }

    private async Task OnDataAsync(Session session, Header header, ReadOnlyMemory<byte> body)
    {
        if (State != HsmsState.Selected)
        {
            await RejectAsync(session, header, 0, 4); // entity not selected
            return;
        }
        if (Options.IsEquipment && header.SessionId != Options.DeviceId)
        {
            await TrySendS9Async(1, header); // S9F1 Unrecognized Device ID
            return;
        }
        bool isReply = header.Byte3 % 2 == 0; // 짝수 Function(거절용 F0 포함)은 2차 메시지
        SecsMessage message;
        try
        {
            message = new SecsMessage((byte)(header.Byte2 & 0x7F), header.Byte3, (header.Byte2 & 0x80) != 0, body.IsEmpty ? null : Item.Decode(body.Span));
        }
        catch (SecsException ex)
        {
            Log.Warn($"{_name} illegal data in S{header.Byte2 & 0x7F}F{header.Byte3}: {ex.Message}");
            if (isReply && _pending.TryRemove(header.SystemBytes, out var broken)) broken.TrySetException(ex);
            if (Options.IsEquipment) await TrySendS9Async(7, header); // S9F7 Illegal Data
            return;
        }
        LogMessage("RECV", header, message);
        if (isReply)
        {
            if (_pending.TryRemove(header.SystemBytes, out var waiter)) waiter.TrySetResult(new Received(header, message));
            else Log.Warn($"{_name} unexpected reply {message.Name} (SystemBytes={header.SystemBytes}), maybe after T3");
            return;
        }
        var args = new PrimaryMessageEventArgs(message, header.ToBytes(), reply => SendReplyAsync(session, header, reply));
        Enqueue(() => PrimaryMessageReceived?.Invoke(this, args));
        if (message is { Stream: 9, Function: 1 or 3 or 5 or 7 or 11, Item: { Format: SecsFormat.B, Count: 10 } }) FailReported(message);
    }

    // S9F1·F3·F5·F7·F11은 설비가 처리하지 못한 메시지의 헤더(MHEAD)를 담는다. 그 메시지의 회신은 오지 않는다.
    // S9F9와 회신(짝수 Function)에 대한 보고는 설비가 연 트랜잭션 이야기라, System Bytes가 같아도 이쪽 대기와 상관없다.
    private void FailReported(SecsMessage report)
    {
        var sent = Header.Read(report.Item!.GetValues<byte>());
        if (sent.Byte3 % 2 == 1 && _pending.TryRemove(sent.SystemBytes, out var waiter))
            waiter.TrySetException(new SecsException($"S{sent.Byte2 & 0x7F}F{sent.Byte3} answered with {report.Name}") { ErrorReport = report });
    }

    private async Task<Header> ControlAsync(Session session, SType request, CancellationToken ct)
    {
        var header = Header.Control(request, NextSystemBytes());
        var response = Register(header.SystemBytes);
        try
        {
            await SendFrameAsync(session, Encode(header, null));
            var received = await response.Task.WaitAsync(Options.T6, ct);
            if (received.Header.SType != request + 1) throw new SecsException($"Unexpected {received.Header.SType} for {request}");
            return received.Header;
        }
        catch (TimeoutException)
        {
            throw new SecsException($"T6 timeout: no response to {request}");
        }
        finally
        {
            _pending.TryRemove(header.SystemBytes, out _);
        }
    }

    private async Task SendReplyAsync(Session session, Header primary, SecsMessage reply)
    {
        if (_session != session) throw new SecsException($"Cannot send {reply.Name}: the connection was reset after the primary arrived");
        var header = new Header(primary.SessionId, reply.Stream, reply.Function, SType.Data, primary.SystemBytes);
        LogMessage("SEND", header, reply);
        await SendFrameAsync(session, Encode(header, reply.Item)).ConfigureAwait(false);
    }

    // 설비 전용 Stream 9 오류 보고. 본문은 문제가 된 메시지의 헤더 10바이트(MHEAD/SHEAD).
    private async Task TrySendS9Async(byte function, Header offending)
    {
        try { await SendAsync(new SecsMessage(9, function, false, Item.B(offending.ToBytes()))).ConfigureAwait(false); }
        catch (SecsException ex) { Log.Warn($"{_name} S9F{function} not sent: {ex.Message}"); }
    }

    private Task RejectAsync(Session session, Header rejected, byte byte2, byte reason)
    {
        Log.Warn($"{_name} Reject.req sent: reason {reason}, SType={rejected.SType}, SystemBytes={rejected.SystemBytes}");
        return SendFrameAsync(session, Encode(new Header(rejected.SessionId, byte2, reason, SType.RejectReq, rejected.SystemBytes), null));
    }

    private async Task SendFrameAsync(Session session, byte[] frame)
    {
        await _sendLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await session.Socket.SendAsync(frame, SocketFlags.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            throw new SecsException("Send failed: connection lost", ex);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    // 메시지 하나를 읽어 헤더+본문을 돌려준다 (앞의 4바이트 길이는 뺀다)
    private async Task<byte[]> ReadFrameAsync(Socket socket, CancellationToken ct)
    {
        var prefix = new byte[4];
        // 새 메시지의 첫 바이트를 기다리는 건 유휴 시간이라 T8을 걸지 않는다
        int read = await socket.ReceiveAsync(prefix.AsMemory(), SocketFlags.None, ct);
        if (read == 0) throw new SecsException("Connection closed by peer");
        using var t8 = CancellationTokenSource.CreateLinkedTokenSource(ct);
        await ReceiveExactlyAsync(socket, prefix.AsMemory(read), t8, ct);
        uint length = BinaryPrimitives.ReadUInt32BigEndian(prefix);
        if (length < 10 || length > Options.MaxMessageLength) throw new SecsException($"Invalid message length {length}");
        var frame = new byte[length];
        await ReceiveExactlyAsync(socket, frame, t8, ct);
        return frame;
    }

    private async Task ReceiveExactlyAsync(Socket socket, Memory<byte> buffer, CancellationTokenSource t8, CancellationToken ct)
    {
        while (!buffer.IsEmpty)
        {
            t8.CancelAfter(Options.T8);
            int read;
            try { read = await socket.ReceiveAsync(buffer, SocketFlags.None, t8.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new SecsException("T8 timeout: message stalled"); }
            if (read == 0) throw new SecsException("Connection closed by peer in the middle of a message");
            buffer = buffer[read..];
        }
    }

    private static byte[] Encode(Header header, Item? item)
    {
        using var output = new MemoryStream();
        Span<byte> head = stackalloc byte[14];
        header.Write(head[4..]);
        output.Write(head);
        item?.Encode(output);
        var frame = output.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)(frame.Length - 4));
        return frame;
    }

    private TaskCompletionSource<Received> Register(uint systemBytes)
    {
        // 기다리는 쪽 코드가 수신 루프 스레드에서 바로 돌지 않게 한다
        var waiter = new TaskCompletionSource<Received>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[systemBytes] = waiter;
        return waiter;
    }

    private uint NextSystemBytes() => (uint)Interlocked.Increment(ref _systemBytes);

    private void Select(Session session)
    {
        SetState(HsmsState.Selected);
        session.Selected.TrySetResult();
    }

    private void SetState(HsmsState state)
    {
        if (Interlocked.Exchange(ref _state, (int)state) == (int)state) return;
        Log.Info($"{_name} {state}");
        Enqueue(() => StateChanged?.Invoke(this, state));
    }

    // 이벤트 처리기가 느리거나 막혀도(.Result 등) 수신 루프는 계속 돈다 — 그래서 회신 대기가 교착되지 않는다
    private void Enqueue(Action raise) => _events.Writer.TryWrite(raise);

    private async Task DispatchAsync(ChannelReader<Action> events)
    {
        await foreach (var raise in events.ReadAllAsync())
        {
            try { raise(); }
            catch (Exception ex) { Log.Error($"{_name} event handler threw", ex); }
        }
    }

    private void LogMessage(string direction, Header header, SecsMessage message)
    {
        if (Log.IsDebugEnabled) Log.Debug($"{_name} {direction} SystemBytes={header.SystemBytes}{Environment.NewLine}{message}");
    }

    private sealed class Session
    {
        public Session(Socket socket) => Socket = socket;

        public Socket Socket { get; }

        public TaskCompletionSource Selected { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly record struct Received(Header Header, SecsMessage? Message);

    private enum SType : byte
    {
        Data = 0,
        SelectReq = 1,
        SelectRsp = 2,
        DeselectReq = 3,
        DeselectRsp = 4,
        LinktestReq = 5,
        LinktestRsp = 6,
        RejectReq = 7,
        SeparateReq = 9,
    }

    // HSMS 헤더 10바이트 (E37): Session ID 2, Byte2, Byte3, PType, SType, System Bytes 4
    private readonly record struct Header(ushort SessionId, byte Byte2, byte Byte3, SType SType, uint SystemBytes, byte PType = 0)
    {
        // HSMS-SS 제어 메시지의 Session ID는 0xFFFF
        public static Header Control(SType type, uint systemBytes) => new(0xFFFF, 0, 0, type, systemBytes);

        public static Header Read(ReadOnlySpan<byte> b) =>
            new(BinaryPrimitives.ReadUInt16BigEndian(b), b[2], b[3], (SType)b[5], BinaryPrimitives.ReadUInt32BigEndian(b[6..]), b[4]);

        public Header Response(SType type, byte status) => new(SessionId, 0, status, type, SystemBytes);

        public void Write(Span<byte> b)
        {
            BinaryPrimitives.WriteUInt16BigEndian(b, SessionId);
            b[2] = Byte2;
            b[3] = Byte3;
            b[4] = PType;
            b[5] = (byte)SType;
            BinaryPrimitives.WriteUInt32BigEndian(b[6..], SystemBytes);
        }

        public byte[] ToBytes()
        {
            var bytes = new byte[10];
            Write(bytes);
            return bytes;
        }
    }
}

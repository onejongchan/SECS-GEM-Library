namespace SecsGem;

/// <summary>상대가 보낸 1차 메시지.</summary>
public sealed class PrimaryMessageEventArgs : EventArgs
{
    private readonly Func<SecsMessage, Task> _sendReply;
    private int _replied;

    internal PrimaryMessageEventArgs(SecsMessage message, byte[] header, Func<SecsMessage, Task> sendReply)
    {
        Message = message;
        Header = header;
        _sendReply = sendReply;
    }

    public SecsMessage Message { get; }

    /// <summary>받은 HSMS 헤더 10바이트. 설비가 모르는 메시지에 S9F3/S9F5를 보낼 때 본문으로 쓴다: <c>Item.B(e.Header)</c></summary>
    public byte[] Header { get; }

    /// <summary>회신을 보낸다 (같은 Stream, Function+1 또는 거절용 0). 한 번만 가능.</summary>
    public Task ReplyAsync(SecsMessage reply)
    {
        if (!Message.ReplyExpected) throw new InvalidOperationException($"{Message.Name} has no W-bit, so it takes no reply");
        if (reply.Stream != Message.Stream || (reply.Function != Message.Function + 1 && reply.Function != 0))
            throw new ArgumentException($"{reply.Name} is not a reply to {Message.Name}", nameof(reply));
        if (Interlocked.Exchange(ref _replied, 1) != 0) throw new InvalidOperationException($"{Message.Name} was already replied");
        return _sendReply(reply);
    }
}

namespace SecsGem;

/// <summary>SECS-II 데이터 오류, 미연결·연결 끊김, 상대의 거절(Reject) 같은 프로토콜 오류. T3 초과는 <see cref="TimeoutException"/>.</summary>
public sealed class SecsException : Exception
{
    public SecsException(string message, Exception? innerException = null) : base(message, innerException) { }

    /// <summary>설비가 회신 대신 보낸 오류 보고 (S9F1, F3, F5, F7, F11). 다른 오류면 null.</summary>
    public SecsMessage? ErrorReport { get; init; }
}

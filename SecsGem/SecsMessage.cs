using System.Text;

namespace SecsGem;

/// <summary>SECS-II 메시지 SxFy. 예: <c>new SecsMessage(1, 3, true, Item.L(Item.U4(1001)))</c></summary>
public sealed class SecsMessage
{
    public SecsMessage(byte stream, byte function, bool replyExpected, Item? item = null)
    {
        if (stream > 127) throw new ArgumentOutOfRangeException(nameof(stream), stream, "Stream must be 0..127");
        Stream = stream;
        Function = function;
        ReplyExpected = replyExpected;
        Item = item;
    }

    public byte Stream { get; }

    public byte Function { get; }

    /// <summary>W-bit. true면 상대가 회신(Function+1)해야 한다.</summary>
    public bool ReplyExpected { get; }

    /// <summary>본문. S1F1처럼 헤더만 있는 메시지는 null.</summary>
    public Item? Item { get; }

    /// <summary>"S1F3" 형식 이름.</summary>
    public string Name => $"S{Stream}F{Function}";

    /// <summary>
    /// SML 텍스트를 읽는다. 예: <c>SecsMessage.Parse("S1F3 W &lt;L &lt;U4 1001&gt;&gt;.")</c> — 끝의 '.'은 생략할 수 있고 W는 S1F3W처럼 붙여도 된다.
    /// 틀리면 줄·칸 번호가 든 <see cref="FormatException"/>.
    /// </summary>
    public static SecsMessage Parse(string sml) => SmlReader.ReadMessage(sml);

    /// <summary>SML 텍스트. <see cref="Parse"/>로 그대로 되돌릴 수 있다.</summary>
    public override string ToString()
    {
        var sml = new StringBuilder(Name);
        if (ReplyExpected) sml.Append(" W");
        if (Item != null) Item.AppendSml(sml.AppendLine(), 0);
        return sml.Append('.').ToString();
    }
}

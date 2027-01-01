using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace SecsGem;

/// <summary>
/// SECS-II 데이터 아이템 (SEMI E5). 만든 뒤에는 바뀌지 않는다.
/// 예: <c>Item.L(Item.U4(1001), Item.A("LOT01"))</c>
/// </summary>
public sealed class Item
{
    private const int MaxLength = 0xFFFFFF; // 길이 바이트 최대 3개
    internal const int MaxDepth = 64;       // 깨진/악의적인 데이터의 깊은 L 중첩으로 스택 오버플로(프로세스 종료)가 나지 않게

    // A/J는 1바이트 = 1글자. Latin1은 모든 바이트를 손실 없이 왕복시키므로 규격 밖 바이트(한글 등)가 와도 깨지지 않는다.
    private static readonly Encoding Text = Encoding.Latin1;

    private readonly object _value; // L: Item[], A/J: string, C2: 문자 집합 코드 2바이트 + 글자 바이트, 그 외: 포맷에 맞는 기본형 배열

    private Item(SecsFormat format, object value)
    {
        Format = format;
        _value = value ?? throw new ArgumentNullException(nameof(value));
    }

    public SecsFormat Format { get; }

    /// <summary>L: 자식 수, A/J: 글자 수, C2: 바이트 수(문자 집합 코드 2바이트 포함), 그 외: 값 개수.</summary>
    public int Count => _value is string text ? text.Length : ((Array)_value).Length;

    /// <summary>L의 자식들.</summary>
    public IReadOnlyList<Item> Items => _value as Item[] ?? throw new InvalidOperationException($"{Format} item is not a list");

    public Item this[int index] => Items[index];

    /// <summary>A/J 문자열, C2는 문자 집합대로 읽은 글자. C2의 문자 집합을 읽을 수 없으면 <see cref="InvalidOperationException"/>.</summary>
    public string GetString() => _value switch
    {
        string text => text,
        byte[] bytes when Format == SecsFormat.C2 => C2Text(bytes)
            ?? throw new InvalidOperationException($"C2 character set {(bytes.Length < 2 ? "is missing" : $"{bytes[0] << 8 | bytes[1]} is not supported")}"),
        _ => throw new InvalidOperationException($"{Format} item is not text"),
    };

    /// <summary>
    /// 값 배열(복사본). 숫자형끼리는 포맷이 달라도 변환한다 — 같은 ID를 설비마다 U2/U4 등 다른 포맷으로 보내기 때문.
    /// 범위를 넘으면 <see cref="OverflowException"/>.
    /// </summary>
    public T[] GetValues<T>() where T : struct
    {
        if (_value is not Array source || Format is SecsFormat.L or SecsFormat.C2)
            throw new InvalidOperationException($"{Format} item has no {typeof(T).Name} values");
        // GetType 비교: CLR에선 uint[]가 int[]로도 캐스트돼서 'is T[]'로는 부호 변환 오류를 못 잡는다
        if (source.GetType() == typeof(T[])) return (T[])source.Clone();
        var values = new T[source.Length];
        for (int i = 0; i < values.Length; i++)
            values[i] = (T)Convert.ChangeType(source.GetValue(i)!, typeof(T), CultureInfo.InvariantCulture);
        return values;
    }

    /// <summary>첫 번째 값. 예: <c>item.GetValue&lt;uint&gt;()</c></summary>
    public T GetValue<T>() where T : struct
    {
        var values = GetValues<T>();
        return values.Length > 0 ? values[0] : throw new InvalidOperationException($"{Format} item is empty");
    }

    public static Item L(params Item[] items) => new(SecsFormat.L, items.ToArray());
    public static Item L(IEnumerable<Item> items) => new(SecsFormat.L, items.ToArray());
    public static Item A(string value) => new(SecsFormat.A, value);
    public static Item J(string value) => new(SecsFormat.J, value);

    /// <summary>C2: 1바이트에 안 들어가는 글자(한글 등). UCS-2(문자 집합 코드 1)로 보낸다.</summary>
    public static Item C2(string value) => new(SecsFormat.C2, C2Bytes(value));

    /// <summary>C2 바이트 그대로 (문자 집합 코드 2바이트 + 글자 바이트). 디코더와 SML 파서용.</summary>
    internal static Item C2Raw(byte[] bytes) => new(SecsFormat.C2, bytes);

    public static Item B(params byte[] values) => new(SecsFormat.B, values);
    public static Item Boolean(params bool[] values) => new(SecsFormat.Boolean, values);
    public static Item I1(params sbyte[] values) => new(SecsFormat.I1, values);
    public static Item I2(params short[] values) => new(SecsFormat.I2, values);
    public static Item I4(params int[] values) => new(SecsFormat.I4, values);
    public static Item I8(params long[] values) => new(SecsFormat.I8, values);
    public static Item U1(params byte[] values) => new(SecsFormat.U1, values);
    public static Item U2(params ushort[] values) => new(SecsFormat.U2, values);
    public static Item U4(params uint[] values) => new(SecsFormat.U4, values);
    public static Item U8(params ulong[] values) => new(SecsFormat.U8, values);
    public static Item F4(params float[] values) => new(SecsFormat.F4, values);
    public static Item F8(params double[] values) => new(SecsFormat.F8, values);

    /// <summary>
    /// SML 텍스트를 읽는다. 예: <c>Item.Parse("&lt;L &lt;U4 1001&gt; &lt;A \"LOT01\"&gt;&gt;")</c>.
    /// 틀리면 줄·칸 번호가 든 <see cref="FormatException"/>.
    /// </summary>
    public static Item Parse(string sml) => SmlReader.ReadItem(sml);

    /// <summary>SML 텍스트. <see cref="Parse"/>로 그대로 되돌릴 수 있다.</summary>
    public override string ToString()
    {
        var sml = new StringBuilder();
        AppendSml(sml, 0);
        return sml.ToString();
    }

    internal void AppendSml(StringBuilder sml, int indent)
    {
        sml.Append(' ', indent).Append('<').Append(Format.ToString().ToUpperInvariant());
        switch (Format)
        {
            case SecsFormat.L:
                var items = (Item[])_value;
                sml.Append(" [").Append(items.Length).Append(']');
                foreach (var item in items) item.AppendSml(sml.AppendLine(), indent + 2);
                if (items.Length > 0) sml.AppendLine().Append(' ', indent);
                break;
            case SecsFormat.A or SecsFormat.J:
                AppendText(sml, (string)_value);
                break;
            // C2는 Parse가 같은 바이트로 되돌릴 수 있을 때만 "글자"로 쓴다 (UCS-2, 따옴표·제어 문자 없음). 아니면 바이트 그대로.
            case SecsFormat.C2 when C2Text((byte[])_value) is { } text && !text.Any(c => c == '"' || char.IsControl(c))
                                    && C2Bytes(text).AsSpan().SequenceEqual((byte[])_value):
                sml.Append(" \"").Append(text).Append('"');
                break;
            case SecsFormat.B or SecsFormat.C2:
                foreach (var b in (byte[])_value) sml.Append(" 0x").Append(b.ToString("X2"));
                break;
            case SecsFormat.Boolean:
                foreach (var flag in (bool[])_value) sml.Append(flag ? " T" : " F");
                break;
            default:
                foreach (var value in (Array)_value) sml.Append(' ').Append(Convert.ToString(value, CultureInfo.InvariantCulture));
                break;
        }
        sml.Append('>');
    }

    // 따옴표와 제어 문자(줄바꿈 등)는 따옴표 밖에 0x0D처럼 쓴다 — 로그 줄이 안 깨지고 Parse로 그대로 돌아온다.
    // XML(맵 데이터 등)은 따옴표가 많아 그렇게 쓰면 읽을 수 없으므로, 글자 수를 적고 그대로 쓴다 (이것도 Parse로 돌아온다)
    private static void AppendText(StringBuilder sml, string text)
    {
        if (SmlReader.IsXml(text))
        {
            sml.Append(" [").Append(text.Length).Append("] \"").Append(text).Append('"');
            return;
        }
        if (text.Length == 0) sml.Append(" \"\"");
        bool quoted = false;
        foreach (char c in text)
        {
            bool code = c == '"' || char.IsControl(c);
            if (quoted && code) sml.Append('"');
            else if (!quoted && !code) sml.Append(" \"");
            quoted = !code;
            if (code) sml.Append(" 0x").Append(((int)c).ToString("X2"));
            else sml.Append(c);
        }
        if (quoted) sml.Append('"');
    }

    internal void Encode(Stream output)
    {
        switch (Format)
        {
            case SecsFormat.L:
                var items = (Item[])_value;
                WriteHeader(output, items.Length);
                foreach (var item in items) item.Encode(output);
                break;
            case SecsFormat.A or SecsFormat.J:
                var text = Format == SecsFormat.A ? Text.GetBytes((string)_value) : ToJis8((string)_value);
                WriteHeader(output, text.Length);
                output.Write(text);
                break;
            case SecsFormat.B or SecsFormat.U1 or SecsFormat.C2:
                var bytes = (byte[])_value;
                WriteHeader(output, bytes.Length);
                output.Write(bytes);
                break;
            case SecsFormat.Boolean: WriteAll(output, (bool[])_value, 1, (d, v) => d[0] = v ? (byte)1 : (byte)0); break;
            case SecsFormat.I1: WriteAll(output, (sbyte[])_value, 1, (d, v) => d[0] = (byte)v); break;
            case SecsFormat.I2: WriteAll(output, (short[])_value, 2, BinaryPrimitives.WriteInt16BigEndian); break;
            case SecsFormat.I4: WriteAll(output, (int[])_value, 4, BinaryPrimitives.WriteInt32BigEndian); break;
            case SecsFormat.I8: WriteAll(output, (long[])_value, 8, BinaryPrimitives.WriteInt64BigEndian); break;
            case SecsFormat.U2: WriteAll(output, (ushort[])_value, 2, BinaryPrimitives.WriteUInt16BigEndian); break;
            case SecsFormat.U4: WriteAll(output, (uint[])_value, 4, BinaryPrimitives.WriteUInt32BigEndian); break;
            case SecsFormat.U8: WriteAll(output, (ulong[])_value, 8, BinaryPrimitives.WriteUInt64BigEndian); break;
            case SecsFormat.F4: WriteAll(output, (float[])_value, 4, BinaryPrimitives.WriteSingleBigEndian); break;
            case SecsFormat.F8: WriteAll(output, (double[])_value, 8, BinaryPrimitives.WriteDoubleBigEndian); break;
        }
    }

    /// <summary>SECS-II 바이트에서 아이템 하나를 읽는다. 형식이 틀리면 <see cref="SecsException"/>.</summary>
    internal static Item Decode(ReadOnlySpan<byte> data)
    {
        int position = 0;
        var item = Decode(data, ref position, 0);
        if (position != data.Length) throw new SecsException($"{data.Length - position} extra bytes after the item");
        return item;
    }

    private static Item Decode(ReadOnlySpan<byte> data, ref int position, int depth)
    {
        if (depth > MaxDepth) throw new SecsException($"List nesting deeper than {MaxDepth}");
        if (position >= data.Length) throw new SecsException("Item is truncated");
        int formatByte = data[position++];
        int lengthBytes = formatByte & 0x03;
        if (lengthBytes == 0 || data.Length - position < lengthBytes) throw new SecsException($"Invalid item header 0x{formatByte:X2}");
        int length = 0;
        for (int i = 0; i < lengthBytes; i++) length = length << 8 | data[position++];
        var format = (SecsFormat)(formatByte >> 2);

        if (format == SecsFormat.L)
        {
            // 자식은 최소 2바이트 — 터무니없는 개수로 거대한 배열을 잡기 전에 거른다
            if (length > (data.Length - position) / 2) throw new SecsException("Item is truncated");
            var items = new Item[length];
            for (int i = 0; i < length; i++) items[i] = Decode(data, ref position, depth + 1);
            return new Item(format, items);
        }

        if (length > data.Length - position) throw new SecsException("Item is truncated");
        var bytes = data.Slice(position, length);
        position += length;
        return format switch
        {
            SecsFormat.A => new Item(format, Text.GetString(bytes)),
            SecsFormat.J => new Item(format, FromJis8(bytes)),
            SecsFormat.B or SecsFormat.U1 or SecsFormat.C2 => new Item(format, bytes.ToArray()),
            SecsFormat.Boolean => new Item(format, Array.ConvertAll(bytes.ToArray(), b => b != 0)),
            SecsFormat.I1 => new Item(format, Array.ConvertAll(bytes.ToArray(), b => (sbyte)b)),
            SecsFormat.I2 => new Item(format, ReadAll(bytes, format, 2, BinaryPrimitives.ReadInt16BigEndian)),
            SecsFormat.I4 => new Item(format, ReadAll(bytes, format, 4, BinaryPrimitives.ReadInt32BigEndian)),
            SecsFormat.I8 => new Item(format, ReadAll(bytes, format, 8, BinaryPrimitives.ReadInt64BigEndian)),
            SecsFormat.U2 => new Item(format, ReadAll(bytes, format, 2, BinaryPrimitives.ReadUInt16BigEndian)),
            SecsFormat.U4 => new Item(format, ReadAll(bytes, format, 4, BinaryPrimitives.ReadUInt32BigEndian)),
            SecsFormat.U8 => new Item(format, ReadAll(bytes, format, 8, BinaryPrimitives.ReadUInt64BigEndian)),
            SecsFormat.F4 => new Item(format, ReadAll(bytes, format, 4, BinaryPrimitives.ReadSingleBigEndian)),
            SecsFormat.F8 => new Item(format, ReadAll(bytes, format, 8, BinaryPrimitives.ReadDoubleBigEndian)),
            _ => throw new SecsException($"Unknown item format 0x{formatByte:X2}"),
        };
    }

    // JIS-8(JIS X 0201): 0xA1~0xDF는 반각 가타카나 U+FF61~U+FF9F, 그 밖의 바이트는 1:1이라 어떤 바이트도 잃지 않는다
    private static string FromJis8(ReadOnlySpan<byte> bytes)
    {
        var chars = new char[bytes.Length];
        for (int i = 0; i < bytes.Length; i++) chars[i] = bytes[i] is >= 0xA1 and <= 0xDF ? (char)(bytes[i] + 0xFEC0) : (char)bytes[i];
        return new string(chars);
    }

    private static byte[] ToJis8(string text) =>
        text.Select(c => c is >= '\uFF61' and <= '\uFF9F' ? (byte)(c - 0xFEC0) : c <= '\xFF' ? (byte)c : (byte)'?').ToArray();

    private static byte[] C2Bytes(string text) => new byte[] { 0, 1 }.Concat(Encoding.BigEndianUnicode.GetBytes(text)).ToArray();

    // C2 문자 집합 코드: 1 UCS-2, 2 UTF-8, 3 ASCII, 4 ISO 8859-1. 바이트가 아예 없으면 빈 글자.
    // shortcut: 그 밖의 문자 집합(Shift-JIS, EUC-KR 등)은 글자로 못 읽고 16진수로만 보인다, 쓰는 설비가 생기면 코드 페이지를 더한다
    private static string? C2Text(byte[] bytes)
    {
        if (bytes.Length < 2) return bytes.Length == 0 ? "" : null;
        Encoding? encoding = (bytes[0] << 8 | bytes[1]) switch
        {
            1 => Encoding.BigEndianUnicode,
            2 => Encoding.UTF8,
            3 => Encoding.ASCII,
            4 => Encoding.Latin1,
            _ => null,
        };
        return encoding?.GetString(bytes, 2, bytes.Length - 2);
    }

    private delegate void SpanWriter<T>(Span<byte> destination, T value);

    private delegate T SpanReader<T>(ReadOnlySpan<byte> source);

    private void WriteHeader(Stream output, long length)
    {
        if (length > MaxLength) throw new SecsException($"{Format} item length {length} exceeds the SECS-II maximum {MaxLength}");
        int lengthBytes = length <= 0xFF ? 1 : length <= 0xFFFF ? 2 : 3;
        output.WriteByte((byte)((int)Format << 2 | lengthBytes));
        for (int i = lengthBytes - 1; i >= 0; i--) output.WriteByte((byte)(length >> 8 * i));
    }

    private void WriteAll<T>(Stream output, T[] values, int size, SpanWriter<T> write)
    {
        WriteHeader(output, (long)values.Length * size);
        Span<byte> buffer = stackalloc byte[8];
        foreach (var value in values)
        {
            write(buffer, value);
            output.Write(buffer[..size]);
        }
    }

    private static T[] ReadAll<T>(ReadOnlySpan<byte> data, SecsFormat format, int size, SpanReader<T> read)
    {
        if (data.Length % size != 0) throw new SecsException($"{format} data length {data.Length} is not a multiple of {size}");
        var values = new T[data.Length / size];
        for (int i = 0; i < values.Length; i++) values[i] = read(data.Slice(i * size, size));
        return values;
    }
}

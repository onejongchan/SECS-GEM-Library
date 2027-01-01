using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace SecsGem;

/// <summary>
/// SML 텍스트를 <see cref="Item"/>/<see cref="SecsMessage"/>로 읽는다. ToString()이 쓰는 형식에 더해
/// 다른 도구에서 흔한 변형도 받는다: 대소문자, [n] 생략, 0x 16진수, TRUE/FALSE, BL 같은 형식 이름, S1F3W,
/// 개수 뒤에서 바로 닫고 자식을 그 뒤에 쓰는 목록(&lt;L [2]&gt;), 따옴표를 그대로 쓴 글자(&lt;A [n] "..."&gt;나 XML).
/// </summary>
internal sealed class SmlReader
{
    // SML의 이름과, 다른 도구가 쓰는 이름. 정확한 이름만: Enum.TryParse는 "8"이나 "A,B"도 받아서 엉뚱한 포맷이 된다
    internal static readonly Dictionary<string, SecsFormat> Formats = Enum.GetValues<SecsFormat>().SelectMany(format => new[] { $"{format}", format switch
    {
        SecsFormat.L => "LIST",
        SecsFormat.A => "ASCII",
        SecsFormat.J => "JIS8",
        SecsFormat.C2 => "UNICODE",
        SecsFormat.B => "BINARY",
        SecsFormat.Boolean => "BOOL",
        SecsFormat.F4 or SecsFormat.F8 => "FLOAT" + $"{format}"[1..],
        SecsFormat.I1 or SecsFormat.I2 or SecsFormat.I4 or SecsFormat.I8 => "INT" + $"{format}"[1..],
        _ => "UINT" + $"{format}"[1..],
    } }.Select(name => (name, format))).Append((name: "BL", format: SecsFormat.Boolean)).ToDictionary(x => x.name, x => x.format, StringComparer.OrdinalIgnoreCase);

    private static readonly Regex XmlStart = new(@"\G\s*(?:(?:<\?.*?\?>|<!--.*?-->|<!DOCTYPE[^>]*>)\s*)*<(?=(?<root>[\w:][\w.:-]*)[\s/>])", RegexOptions.Singleline | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex TextEnd = new(@"\G.\s*(?:>|/\*)", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly string _text;
    private readonly int _start;
    private int _pos;

    private SmlReader(string text, int start = 0) => (_text, _start, _pos) = (text, start, start);

    public static Item ReadItem(string sml)
    {
        ArgumentNullException.ThrowIfNull(sml);
        var reader = new SmlReader(sml);
        var item = reader.ParseItem(0);
        reader.ExpectEnd();
        return item;
    }

    public static SecsMessage ReadMessage(string sml)
    {
        ArgumentNullException.ThrowIfNull(sml);
        sml = sml.TrimEnd();
        var reader = new SmlReader(sml.EndsWith('.') ? sml[..^1] : sml); // 끝의 '.'은 메시지 끝 표시 (생략 가능)
        reader.Next();
        int at = reader._pos;
        var name = reader.Word();
        var match = Regex.Match(name, "^S([0-9]{1,3})F([0-9]{1,3})(W?)$", RegexOptions.IgnoreCase);
        if (!match.Success || !byte.TryParse(match.Groups[1].ValueSpan, out var stream) || stream > 127
            || !byte.TryParse(match.Groups[2].ValueSpan, out var function))
            throw reader.Error(at, $"expected a message name like S1F3 (stream 0-127, function 0-255), found '{name}'");
        bool replyExpected = match.Groups[3].Length > 0;
        if (!replyExpected && (replyExpected = reader.Next() is 'W' or 'w')) reader._pos++;
        if (reader.Next() == '_') reader._pos++; // 이름과 본문 사이에 밑줄 한 줄을 두는 로그가 있다
        var item = reader.AtEnd() ? null : reader.ParseItem(0);
        reader.ExpectEnd();
        return new SecsMessage(stream, function, replyExpected, item);
    }

    /// <summary>로그의 pos에 있는 글자 항목의 글자 ('&gt;'까지 읽는다). SML로 읽히지 않으면 null이고 pos는 그대로다.</summary>
    internal static string? ReadText(string log, SecsFormat format, int count, ref int pos)
    {
        var reader = new SmlReader(log, pos);
        try
        {
            var text = reader.Text(format, count);
            reader.Expect('>');
            pos = reader._pos;
            return text;
        }
        catch (FormatException) { return null; }
    }

    private Item ParseItem(int depth)
    {
        if (depth > Item.MaxDepth) throw Error(_pos, $"lists nested deeper than {Item.MaxDepth}");
        Expect('<');
        int at = _pos;
        var name = Word();
        if (!Formats.TryGetValue(name, out var format)) throw Error(at, $"unknown item format '{name}'");
        int countAt = Next() == '[' ? _pos : -1;
        int count = -1;
        if (countAt >= 0)
        {
            _pos++;
            var (text, textAt) = Value();
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out count)) throw Error(textAt, $"'{text}' is not a count");
            Expect(']');
        }

        Item item;
        if (format == SecsFormat.L)
        {
            var items = new List<Item>();
            // 개수 뒤에서 바로 닫는 로그가 있다: <L [2]>면 그다음 두 항목이 자식이고, 따로 닫지 않는다
            if (count > 0 && Next() == '>')
            {
                _pos++;
                while (items.Count < count && Next() == '<') items.Add(ParseItem(depth + 1));
                return items.Count == count ? Item.L(items) : throw Error(countAt, $"[{count}] but {items.Count} found");
            }
            while (Next() == '<') items.Add(ParseItem(depth + 1));
            item = Item.L(items);
        }
        // C2는 따옴표로 시작하면 글자(UCS-2로 보냄), 아니면 아래에서 바이트 그대로(문자 집합 코드 포함)
        else if (format is SecsFormat.A or SecsFormat.J || format == SecsFormat.C2 && Next() == '"')
        {
            var text = Text(format, count);
            Expect('>');
            // 글자의 개수는 견주지 않는다: 어디까지인지는 따옴표로 알고, 글자만 고치고 개수는 그대로 둔 SML이 흔하다
            return format switch
            {
                SecsFormat.A => Item.A(text),
                SecsFormat.J => Item.J(text),
                _ => Item.C2(text),
            };
        }
        else
        {
            var values = new List<(string Text, int At)>();
            while (!AtEnd() && _text[_pos] != '>') values.Add(Value());
            item = format switch
            {
                SecsFormat.B => Item.B(Numbers<byte>(values, format)),
                SecsFormat.C2 => Item.C2Raw(Numbers<byte>(values, format)),
                SecsFormat.Boolean => Item.Boolean(values.Select(value => value.Text.ToUpperInvariant() switch
                {
                    "T" or "TRUE" => true,
                    "F" or "FALSE" => false,
                    _ => Number<byte>(value, format) != 0,
                }).ToArray()),
                SecsFormat.I1 => Item.I1(Numbers<sbyte>(values, format)),
                SecsFormat.I2 => Item.I2(Numbers<short>(values, format)),
                SecsFormat.I4 => Item.I4(Numbers<int>(values, format)),
                SecsFormat.I8 => Item.I8(Numbers<long>(values, format)),
                SecsFormat.U1 => Item.U1(Numbers<byte>(values, format)),
                SecsFormat.U2 => Item.U2(Numbers<ushort>(values, format)),
                SecsFormat.U4 => Item.U4(Numbers<uint>(values, format)),
                SecsFormat.U8 => Item.U8(Numbers<ulong>(values, format)),
                SecsFormat.F4 => Item.F4(Numbers<float>(values, format)),
                SecsFormat.F8 => Item.F8(Numbers<double>(values, format)),
                _ => throw new UnreachableException(),
            };
        }
        Expect('>');
        if (countAt >= 0 && count != item.Count) throw Error(countAt, $"[{count}] but {item.Count} found");
        return item;
    }

    private T[] Numbers<T>(List<(string Text, int At)> values, SecsFormat format) where T : struct, INumberBase<T> =>
        values.Select(value => Number<T>(value, format)).ToArray();

    // 정수는 10진수 또는 0x16진수(부호 있는 형식은 2의 보수: <I1 0xFF> = -1), 실수는 1.5, -1e3, NaN
    private T Number<T>((string Text, int At) value, SecsFormat format) where T : struct, INumberBase<T>
    {
        var text = value.Text.AsSpan();
        bool real = format is SecsFormat.F4 or SecsFormat.F8;
        T number;
        bool ok = !real && text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? T.TryParse(text[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out number)
            : T.TryParse(text, real ? NumberStyles.Float : NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out number);
        return ok ? number : throw Error(value.At, $"'{value.Text}' is not a valid {format} value");
    }

    // "따옴표 문자열"과 0x0D 같은 문자 코드를 이어 붙인다
    private string Text(SecsFormat format, int count)
    {
        int start = _pos, pieces = 0;
        bool glued = false; // Rows="4"처럼 따옴표에 바로 붙은 숫자는 문자 코드가 아닐 것이다
        var text = new StringBuilder();
        FormatException? wrong = null;
        try
        {
            for (; !AtEnd() && _text[_pos] != '>'; pieces++)
            {
                if (_text[_pos] == '"') text.Append(Quoted(format, _text.IndexOf('"', _pos + 1)));
                else
                {
                    glued |= pieces > 0 && _text[_pos - 1] == '"';
                    text.Append((char)Number<byte>(Value(), format));
                }
            }
        }
        catch (FormatException ex) { wrong = ex; }
        // 글자 안의 따옴표를 그대로 쓴 글자는 조각으로 읽히지 않거나, 이은 길이가 적힌 글자 수와 다르다
        if (wrong != null || (count < 0 ? glued : count != text.Length))
        {
            int end = _pos;
            _pos = start;
            if (Next() == '"' && ClosingQuote(_text, _pos, wrong != null || pieces > 1 ? count : -1) is >= 0 and var close) return Quoted(format, close);
            if (wrong != null) throw wrong;
            _pos = end;
        }
        return text.ToString();
    }

    /// <summary>글자 안의 따옴표를 그대로 쓴 글자의 닫는 따옴표: XML이면 뿌리 요소가 끝난 뒤, 아니면 적힌 글자 수만큼 뒤. 알 수 없으면 -1.</summary>
    internal static int ClosingQuote(string text, int open, int count)
    {
        bool Closes(int at) => at < text.Length && text[at] == text[open] && TextEnd.IsMatch(text, at);
        if (XmlEnd(text, open + 1) is >= 0 and var end)
        {
            while (end < text.Length && char.IsWhiteSpace(text[end])) end++;
            if (Closes(end)) return end;
        }
        return count >= 0 && count < text.Length - open - 1 && Closes(open + 1 + count) ? open + 1 + count : -1;
    }

    /// <summary>따옴표나 줄바꿈이 있는 XML인가. 이런 글자는 SML에 그대로 써도 같은 글자로 읽힌다.</summary>
    internal static bool IsXml(string text) => text.IndexOfAny(new[] { '"', '\r', '\n' }) >= 0 && !text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'))
        && XmlEnd(text, 0) is >= 0 and var end && string.IsNullOrWhiteSpace(text[end..]);

    // start에서 시작하는 XML의 뿌리 요소가 끝난 자리. XML이 아니거나 끝나지 않으면 -1
    private static int XmlEnd(string text, int start)
    {
        var xml = XmlStart.Match(text, start);
        if (!xml.Success) return -1;
        int depth = 0;
        for (var tag = new Regex($@"<(?<end>/?){Regex.Escape(xml.Groups["root"].Value)}(?=[\s/>])[^>]*?(?<empty>/?)>").Match(text, xml.Index + xml.Length - 1); tag.Success; tag = tag.NextMatch())
        {
            if (tag.Groups["end"].Length > 0) depth--;
            else if (tag.Groups["empty"].Length == 0) depth++;
            if (depth <= 0) return tag.Index + tag.Length;
        }
        return -1;
    }

    // A는 1바이트 글자만, J는 거기에 반각 가타카나, C2는 아무 글자나
    private string Quoted(SecsFormat format, int close)
    {
        int open = _pos++;
        if (close < 0) throw Error(open, "the string has no closing '\"'");
        for (int i = _pos; i < close; i++)
            if (!(format == SecsFormat.C2 || _text[i] <= 0xFF || format == SecsFormat.J && _text[i] is >= '\uFF61' and <= '\uFF9F'))
                throw Error(i, $"'{_text[i]}' does not fit in {format} (1 byte per character; write bytes as 0x.. codes, or use C2 for text like 한글)");
        var text = _text[_pos..close];
        _pos = close + 1;
        return text;
    }

    private (string Text, int At) Value()
    {
        int at = _pos;
        var word = Word();
        return word.Length > 0 ? (word, at) : throw Error(at, $"unexpected {Found()}");
    }

    // 공백이나 < > [ ] " 앞까지
    private string Word()
    {
        int start = _pos;
        while (_pos < _text.Length && !char.IsWhiteSpace(_text[_pos]) && "<>[]\"".IndexOf(_text[_pos]) < 0) _pos++;
        return _text[start.._pos];
    }

    // 공백을 건너뛰고 다음 글자를 돌려준다 (끝이면 '\0')
    private char Next()
    {
        while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos])) _pos++;
        return _pos < _text.Length ? _text[_pos] : '\0';
    }

    private bool AtEnd()
    {
        Next();
        return _pos == _text.Length;
    }

    private void Expect(char c)
    {
        if (Next() != c) throw Error(_pos, $"expected '{c}' but found {Found()}");
        _pos++;
    }

    private void ExpectEnd()
    {
        if (!AtEnd()) throw Error(_pos, $"unexpected {Found()} after the end");
    }

    private string Found() => _pos < _text.Length ? $"'{_text[_pos]}'" : "the end of the text";

    private FormatException Error(int position, string message)
    {
        int line = 1, lineStart = _start;
        for (int i = _start; i < position; i++)
            if (_text[i] == '\n') { line++; lineStart = i + 1; }
        return new FormatException($"SML line {line}, column {position - lineStart + 1}: {message}");
    }
}

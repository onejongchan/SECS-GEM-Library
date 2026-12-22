using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace SecsGem;

/// <summary>
/// SML 텍스트를 <see cref="Item"/>/<see cref="SecsMessage"/>로 읽는다. ToString()이 쓰는 형식에 더해
/// 다른 도구에서 흔한 변형(대소문자, [n] 생략, 0x 16진수, TRUE/FALSE)도 받는다.
/// </summary>
internal sealed class SmlReader
{
    // 정확한 이름만: Enum.TryParse는 "8"이나 "A,B"도 받아서 엉뚱한 포맷이 된다
    private static readonly Dictionary<string, SecsFormat> Formats =
        Enum.GetValues<SecsFormat>().ToDictionary(format => format.ToString(), StringComparer.OrdinalIgnoreCase);

    private readonly string _text;
    private int _pos;

    private SmlReader(string text) => _text = text;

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
        var match = Regex.Match(name, "^S([0-9]{1,3})F([0-9]{1,3})$", RegexOptions.IgnoreCase);
        if (!match.Success || !byte.TryParse(match.Groups[1].ValueSpan, out var stream) || stream > 127
            || !byte.TryParse(match.Groups[2].ValueSpan, out var function))
            throw reader.Error(at, $"expected a message name like S1F3 (stream 0-127, function 0-255), found '{name}'");
        bool replyExpected = reader.Next() is 'W' or 'w';
        if (replyExpected) reader._pos++;
        var item = reader.AtEnd() ? null : reader.ParseItem(0);
        reader.ExpectEnd();
        return new SecsMessage(stream, function, replyExpected, item);
    }

    private Item ParseItem(int depth)
    {
        if (depth > Item.MaxDepth) throw Error(_pos, $"lists nested deeper than {Item.MaxDepth}");
        Expect('<');
        int at = _pos;
        var name = Word();
        if (!Formats.TryGetValue(name, out var format)) throw Error(at, $"unknown item format '{name}'");
        int countAt = Next() == '[' ? _pos : -1;
        int count = 0;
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
            while (Next() == '<') items.Add(ParseItem(depth + 1));
            item = Item.L(items);
        }
        // C2는 따옴표로 시작하면 글자(UCS-2로 보냄), 아니면 아래에서 바이트 그대로(문자 집합 코드 포함)
        else if (format is SecsFormat.A or SecsFormat.J || format == SecsFormat.C2 && Next() == '"')
        {
            // "따옴표 문자열"과 0x0D 같은 문자 코드를 이어 붙인다
            var text = new StringBuilder();
            while (!AtEnd() && _text[_pos] != '>')
            {
                if (_text[_pos] == '"') text.Append(Quoted(format));
                else text.Append((char)Number<byte>(Value(), format));
            }
            item = format switch
            {
                SecsFormat.A => Item.A(text.ToString()),
                SecsFormat.J => Item.J(text.ToString()),
                _ => Item.C2(text.ToString()),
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

    // A는 1바이트 글자만, J는 거기에 반각 가타카나, C2는 아무 글자나
    private string Quoted(SecsFormat format)
    {
        int open = _pos++;
        int close = _text.IndexOf('"', _pos);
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
        int line = 1, lineStart = 0;
        for (int i = 0; i < position; i++)
            if (_text[i] == '\n') { line++; lineStart = i + 1; }
        return new FormatException($"SML line {line}, column {position - lineStart + 1}: {message}");
    }
}

using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;

namespace SecsGem.Simulation.Scenarios;

/// <summary>시나리오의 글자 처리: {이름} 채우기, 메시지 항목 경로, 값 비교, 사칙연산.</summary>
public static class ScenarioText
{
    private static readonly Regex Placeholder = new(@"\{([^{}]+)\}", RegexOptions.Compiled);
    private static readonly Regex ItemPath = new(@"^\d+(\.\d+)*$", RegexOptions.Compiled);
    private static readonly Regex MessageName = new(@"^\s*S(\d{1,3})F(\d{1,3})(\s+W)?\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Arithmetic = new(@"^[\d\s.+\-*/()]+$", RegexOptions.Compiled);

    /// <summary>{이름}을 값으로 바꾼다. 값을 모르면(lookup이 null) <see cref="FormatException"/>.</summary>
    public static string Substitute(string text, Func<string, string?> lookup) =>
        Placeholder.Replace(text, match => lookup(match.Groups[1].Value.Trim())
            ?? throw new FormatException($"{match.Value} 값이 없습니다 (변수 이름이나 항목 경로를 확인하세요)"));

    /// <summary>글자에 쓴 {이름}들.</summary>
    public static IEnumerable<string> Names(string text) => Placeholder.Matches(text).Select(match => match.Groups[1].Value.Trim());

    // {03:3.1.2}의 단계 번호를 바꾼다. 나머지 글자는 그대로
    internal static string RenameSteps(string text, Func<string, string> map) => Placeholder.Replace(text, match =>
        match.Value.IndexOf(':') is > 1 and var colon ? "{" + map(match.Value[1..colon].Trim()) + match.Value[colon..] : match.Value);

    /// <summary>"3.1.2"처럼 메시지 항목 경로인가.</summary>
    public static bool IsPath(string name) => ItemPath.IsMatch(name);

    /// <summary>"S6F11"(뒤에 W가 있어도 됨)을 읽는다.</summary>
    public static bool TryParseName(string? text, out byte stream, out byte function)
    {
        stream = function = 0;
        var match = MessageName.Match(text ?? "");
        return match.Success && byte.TryParse(match.Groups[1].Value, out stream) && stream <= 127 && byte.TryParse(match.Groups[2].Value, out function);
    }

    /// <summary>경로의 아이템. "0"은 본문 전체, "3.1.2"는 1부터 센 L 안의 순서. 본문이 L이 아니면 "1"도 본문. 없으면 null.</summary>
    public static Item? Find(Item? root, string path)
    {
        if (root == null || !IsPath(path)) return null;
        if (path == "0") return root;
        if (root.Format != SecsFormat.L) return path == "1" ? root : null;
        var item = root;
        foreach (var part in path.Split('.'))
        {
            if (item.Format != SecsFormat.L || !int.TryParse(part, out int index) || index < 1 || index > item.Count) return null;
            item = item[index - 1];
        }
        return item;
    }

    /// <summary>본문의 모든 항목과 경로 (본문이 L이면 그 안부터, 아니면 "0" 하나).</summary>
    public static IEnumerable<(string Path, Item Item)> Walk(Item? root)
    {
        if (root == null) return Enumerable.Empty<(string, Item)>();
        return root.Format == SecsFormat.L ? Children(root, "") : new[] { ("0", root) };
    }

    /// <summary>
    /// 두 본문에서 다른 항목들과 경로 (한쪽에만 있으면 다른 쪽은 null). 형식만 달라도 다르다.
    /// shortcut: L 안은 순서대로 견주므로 가운데에 항목이 하나 끼면 그 뒤가 모두 다르게 나온다, 그런 비교가 잦으면 첫 항목(ID)으로 짝을 맞춘다
    /// </summary>
    public static IEnumerable<(string Path, Item? Before, Item? After)> Differences(Item? before, Item? after, string path = "0")
    {
        bool IsList(Item? item) => item is null or { Format: SecsFormat.L };
        int count = Math.Max(before?.Count ?? 0, after?.Count ?? 0);
        if (IsList(before) && IsList(after) && count > 0)
        {
            Item? At(Item? list, int i) => i < list?.Count ? list[i] : null;
            for (int i = 0; i < count; i++)
                foreach (var difference in Differences(At(before, i), At(after, i), path == "0" ? $"{i + 1}" : $"{path}.{i + 1}")) yield return difference;
        }
        else if (before?.ToString() != after?.ToString()) yield return (path, before, after);
    }

    /// <summary>판정과 변수에 쓰는 값: A·J·C2는 글자, 숫자(B 포함)는 10진수(여러 개면 공백으로), BOOLEAN은 T/F, L은 한 줄 SML.</summary>
    public static string ValueText(Item item) => item.Format switch
    {
        SecsFormat.L => string.Join(" ", item.ToString().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)),
        SecsFormat.A or SecsFormat.J => item.GetString(),
        SecsFormat.C2 => TextOf(item) ?? item.ToString(),
        SecsFormat.Boolean => string.Join(" ", item.GetValues<bool>().Select(flag => flag ? "T" : "F")),
        SecsFormat.F4 => Join(item.GetValues<float>()),
        SecsFormat.F8 => Join(item.GetValues<double>()),
        _ => Join(item.GetValues<decimal>()), // B, I1~I8, U1~U8: decimal은 모든 정수를 정확히 담는다
    };

    /// <summary>로그 한 줄 요약: 값이 있는 항목을 ", "로 잇는다. 회신 코드와 S9 오류 보고는 뜻을 쓴다.</summary>
    public static string Summary(SecsMessage message)
    {
        if (ReplyCode.DescribeError(message) is { Length: > 0 } error) return error;
        var text = string.Join(", ", Walk(message.Item).Where(x => x.Item.Format != SecsFormat.L)
            .Select(x => ReplyCode.Describe(message, x.Path) is { Length: > 0 } code ? code : ValueText(x.Item)).Where(value => value.Length > 0));
        return text.Length > 80 ? text[..79] + "…" : text;
    }

    public static string Symbol(CompareOp op) => op switch
    {
        CompareOp.Equal => "==",
        CompareOp.NotEqual => "!=",
        CompareOp.Greater => ">",
        CompareOp.GreaterOrEqual => ">=",
        CompareOp.Less => "<",
        CompareOp.LessOrEqual => "<=",
        _ => "포함",
    };

    /// <summary>
    /// 실제값을 기준값과 비교한다. 둘 다 숫자면 숫자로, 아니면 글자로 (T·TRUE, F·FALSE는 같은 값).
    /// 틀리면 Note에 얼마나 벗어났는지 쓴다 (예: 상한보다 0.003 높음).
    /// </summary>
    public static (bool Passed, string Note) Compare(string actual, CompareOp op, string expected)
    {
        if (op == CompareOp.Contains)
            return actual.Contains(expected, StringComparison.Ordinal) ? (true, "") : (false, $"'{expected}'이(가) 없음");
        if (TryNumber(actual, out var a) && TryNumber(expected, out var e))
        {
            bool passed = op switch
            {
                CompareOp.Equal => a == e,
                CompareOp.NotEqual => a != e,
                CompareOp.Greater => a > e,
                CompareOp.GreaterOrEqual => a >= e,
                CompareOp.Less => a < e,
                _ => a <= e,
            };
            if (passed) return (true, "");
            return (false, op switch
            {
                _ when a == e => "기준값과 같음",
                CompareOp.Greater or CompareOp.GreaterOrEqual => $"하한보다 {Text(e - a)} 낮음",
                CompareOp.Less or CompareOp.LessOrEqual => $"상한보다 {Text(a - e)} 높음",
                _ => $"기준값과 {(a > e ? "+" : "")}{Text(a - e)} 차이",
            });
        }
        int order = string.CompareOrdinal(Normalize(actual), Normalize(expected));
        bool same = op switch
        {
            CompareOp.Equal => order == 0,
            CompareOp.NotEqual => order != 0,
            CompareOp.Greater => order > 0,
            CompareOp.GreaterOrEqual => order >= 0,
            CompareOp.Less => order < 0,
            _ => order <= 0,
        };
        return same ? (true, "") : (false, op == CompareOp.NotEqual || order == 0 ? "기준값과 같음" : "값이 다름");
    }

    /// <summary>'='로 시작하면 사칙연산(숫자, + - * / 괄호)으로 계산한다. 아니면 그대로.</summary>
    public static string Compute(string text)
    {
        var trimmed = text.TrimStart();
        if (!trimmed.StartsWith('=')) return text;
        var expression = trimmed[1..].Trim();
        if (!Arithmetic.IsMatch(expression) || !expression.Any(char.IsDigit))
            throw new FormatException($"'{expression}'은(는) 계산할 수 없습니다 (숫자와 + - * / 괄호만 씁니다)");
        try
        {
            return Convert.ToString(new DataTable().Compute(expression, null), CultureInfo.InvariantCulture) ?? "";
        }
        catch (Exception ex) when (ex is EvaluateException or SyntaxErrorException or DivideByZeroException or OverflowException)
        {
            throw new FormatException($"'{expression}' 계산 실패: {ex.Message}", ex);
        }
    }

    public static bool TryNumber(string text, out decimal value) =>
        decimal.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static IEnumerable<(string, Item)> Children(Item list, string path)
    {
        for (int i = 0; i < list.Count; i++)
        {
            string child = path.Length == 0 ? $"{i + 1}" : $"{path}.{i + 1}";
            yield return (child, list[i]);
            if (list[i].Format == SecsFormat.L)
                foreach (var inner in Children(list[i], child)) yield return inner;
        }
    }

    private static string Join<T>(T[] values) where T : IFormattable =>
        string.Join(" ", values.Select(value => value.ToString(null, CultureInfo.InvariantCulture)));

    private static string Text(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Normalize(string text) => text.Trim().ToUpperInvariant() switch
    {
        "TRUE" => "T",
        "FALSE" => "F",
        _ => text,
    };

    private static string? TextOf(Item c2)
    {
        try { return c2.GetString(); }
        catch (InvalidOperationException) { return null; }
    }
}

using System.Collections;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace SecsGem.Simulation.Scenarios;

/// <summary>
/// 시나리오·메시지 설정·실행 기록의 JSON 형식. 사람이 읽고 비교하기 좋게 들여 쓰고, 한글은 그대로, 열거형은 이름으로,
/// 기본값·빈 글자·빈 목록은 쓰지 않는다.
/// </summary>
public static class ScenarioJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        Converters = { new JsonStringEnumConverter() },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { SkipEmpty } },
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    /// <summary>틀린 JSON은 <see cref="JsonException"/>.</summary>
    public static T Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options) ?? throw new JsonException("내용이 없습니다");

    public static T Clone<T>(T value) => Deserialize<T>(Serialize(value));

    // 기본값(0, false, null)은 DefaultIgnoreCondition이, 빈 글자·빈 목록은 여기서 뺀다 — 읽을 때 같은 기본값으로 돌아온다
    private static void SkipEmpty(JsonTypeInfo info)
    {
        foreach (var property in info.Properties)
        {
            if (property.PropertyType == typeof(string))
                property.ShouldSerialize = (_, value) => !string.IsNullOrEmpty((string?)value);
            else if (typeof(ICollection).IsAssignableFrom(property.PropertyType))
                property.ShouldSerialize = (_, value) => value is ICollection { Count: > 0 };
        }
    }
}

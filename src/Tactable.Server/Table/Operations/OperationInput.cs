using System.Text.Json;

namespace Tactable.Server.Table;

internal class OperationError(string message) : Exception(message);
internal sealed class NoChangeError() : OperationError("修正前后没有变化");
internal sealed class PreviewRequiresRoll(string message) : OperationError(message);

internal readonly struct OperationInput(JsonElement data)
{
    public string Text(string key) => OptionalText(key) ?? throw Missing(key);

    public string? OptionalText(string key)
    {
        var value = Property(key);
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return null;
        if (value.ValueKind != JsonValueKind.String || value.GetString()!.Length > 500)
            throw Missing(key);
        return value.GetString();
    }

    public int Int(string key) => OptionalInt(key) ?? throw Missing(key);

    public int? OptionalInt(string key)
    {
        var value = Property(key);
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return null;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var result))
            throw Missing(key);
        return result;
    }

    public long? OptionalLong(string key)
    {
        var value = Property(key);
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return null;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var result))
            throw Missing(key);
        return result;
    }

    public bool Bool(string key) => OptionalBool(key) ?? throw Missing(key);

    public bool? OptionalBool(string key) => Property(key).ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => throw Missing(key)
    };

    public string[]? TextArray(string key)
    {
        var value = Property(key);
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return null;

        return Elements(value, key).Select(item => item.ValueKind == JsonValueKind.String
            ? item.GetString()! : throw Missing(key)).ToArray();
    }

    public JsonElement Property(string key) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty(key, out var value) ? value : default;

    public static JsonElement.ArrayEnumerator Elements(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : throw Missing(key);

    public static OperationError Missing(string key) => new($"字段 {key} 缺失或无效");
}

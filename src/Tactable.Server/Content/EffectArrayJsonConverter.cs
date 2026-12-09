using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tactable.Server.Content;

internal sealed class EffectArrayJsonConverter : JsonConverter<EffectDef[]>
{
    public override EffectDef[] Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
            throw new InvalidDataException("内容包的 effects 必须是数组");

        var effects = new List<EffectDef>();
        var positions = new EffectPositions();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            var effect = document.RootElement;
            var source = Field(effect, "source");
            var label = positions.Next(TextField(source, "kind"), TextField(source, "ref"));
            try
            {
                effects.Add(effect.Deserialize<EffectDef>(options)
                    ?? throw new InvalidDataException($"{label}必须是对象"));
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException($"{label}的字段「{exception.Path}」类型无效", exception);
            }
        }
        return effects.ToArray();
    }

    public override void Write(Utf8JsonWriter writer, EffectDef[] value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value, options);

    private static JsonElement Field(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) ? value : default;

    private static string? TextField(JsonElement item, string name) =>
        Field(item, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
}

internal sealed class EffectPositions
{
    private readonly Dictionary<(string Kind, string Ref), int> positions = [];
    private int packagePosition;

    public string Next(string? kind, string? reference, string? name = null)
    {
        packagePosition++;
        if (string.IsNullOrWhiteSpace(kind) || string.IsNullOrWhiteSpace(reference))
            return $"内容包第 {packagePosition} 条效果";

        var number = positions.GetValueOrDefault((kind, reference)) + 1;
        positions[(kind, reference)] = number;
        var owner = kind switch
        {
            "unit" => "单位",
            "card" => "卡牌",
            _ => "来源"
        };
        var description = name is null || name == reference ? reference : $"{name}（{reference}）";
        return $"{owner}「{description}」第 {number} 条效果";
    }
}

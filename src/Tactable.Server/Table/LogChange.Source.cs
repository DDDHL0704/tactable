using System.Text.Json.Serialization;

namespace Tactable.Server.Table;

public sealed partial record LogChange
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceLabel { get; init; }
}

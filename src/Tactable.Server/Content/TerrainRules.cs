using System.Text.Json.Serialization;

namespace Tactable.Server.Content;

public record TerrainScope
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Seat { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? UnitDefIds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TrackerId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MinValue { get; init; }
}

public sealed record TerrainOverride(int[][] Cells, string Terrain) : TerrainScope
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MovementOnly { get; init; }
}

public sealed record EdgePassage : TerrainScope
{
    // 需要在边两侧各有一个指定定义的公开标记物时，才放行整条边。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? TokenDefIds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Adjacent { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AdjacentGroup { get; init; }

    // 按场上符合条件的棋子判断，整扇门对所有人放行。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OpenForAll { get; init; }

    // 只放行移动和推动。数格、相邻和视线仍被这条边挡住。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MovementOnly { get; init; }
}

internal static partial class PackageValidation
{
    private static void ValidateGeometry(MapDef map, string label)
    {
        Require((map.TerrainOverrides ?? []).All(rule =>
                rule is { Terrain: "." or "~" or "x" or "#", Cells.Length: > 0 }
                && ValidTerrainScope(rule)
                && rule.Cells.All(cell => cell is { Length: 2 } && IsPlayableCell(map, cell[0], cell[1])))
            && map.Edges.All(edge => (edge.PassThrough ?? []).All(rule => rule is not null && ValidTerrainScope(rule)
                && (!rule.OpenForAll || rule.Adjacent && edge.Kind == "door")
                && (rule.AdjacentGroup is null || edge.Kind == "door" && rule.Adjacent && !string.IsNullOrWhiteSpace(rule.AdjacentGroup)))),
            $"{label} 的地形覆盖或通行例外无效");
    }

    private static bool ValidTerrainScope(TerrainScope rule) =>
        rule.Seat is null or "p1" or "p2"
        && (rule.UnitDefIds is null || rule.UnitDefIds.Length > 0 && rule.UnitDefIds.All(id => !string.IsNullOrWhiteSpace(id)))
        && (rule is not EdgePassage edge || edge.TokenDefIds is null
            || edge.TokenDefIds.Length > 0 && edge.TokenDefIds.All(id => !string.IsNullOrWhiteSpace(id)))
        && (rule.TrackerId is null ? rule.MinValue is null : !string.IsNullOrWhiteSpace(rule.TrackerId) && rule.MinValue.HasValue);

    private static void ValidateGeometryReferences(MapDef map, HashSet<string> units, HashSet<string> tokens) =>
        Require((map.TerrainOverrides ?? []).Cast<TerrainScope>()
            .Concat(map.Edges.SelectMany(edge => edge.PassThrough ?? []))
            .All(rule => rule.UnitDefIds?.All(units.Contains) != false
                && (rule is not EdgePassage edge || edge.TokenDefIds?.All(tokens.Contains) != false)),
            $"地图 {map.Id} 的地形规则引用了不存在的单位或标记物");
}

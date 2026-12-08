using Tactable.Server.Content;
using Tactable.Server.Stories;

namespace Tactable.Server.Table;

internal static class DoorLabel
{
    public static string For(MapDef map, string edgeId, StoryDoor? door = null) =>
        Name(door) ?? $"{Position(map, edgeId)}的门";

    public static string For(MapDef map, StoryDoor door) =>
        Name(door) ?? $"{string.Join("、", door.EdgeIds.Select(id => Position(map, id)))}的门";

    private static string? Name(StoryDoor? door)
    {
        var name = ContentName.Display(door?.Name?.Trim() ?? "", door?.NameZh);
        return name.Length == 0 ? null : name;
    }

    private static string Position(MapDef map, string edgeId)
    {
        // 边沿用零基格点坐标，日志里的格子行列从 1 数。
        var comma = edgeId.IndexOf(',');
        var x = int.Parse(edgeId.AsSpan(2, comma - 2));
        var y = int.Parse(edgeId.AsSpan(comma + 1));
        return edgeId[0] == 'v'
            ? x switch
            {
                0 => $"第 {y + 1} 行第 1 列左侧",
                _ when x == map.Width => $"第 {y + 1} 行第 {x} 列右侧",
                _ => $"第 {y + 1} 行第 {x}、{x + 1} 列之间"
            }
            : y switch
            {
                0 => $"第 {x + 1} 列第 1 行上方",
                _ when y == map.Height => $"第 {x + 1} 列第 {y} 行下方",
                _ => $"第 {x + 1} 列第 {y}、{y + 1} 行之间"
            };
    }
}

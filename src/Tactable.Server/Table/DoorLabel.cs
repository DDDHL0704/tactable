using Tactable.Server.Content;
using Tactable.Server.Stories;

namespace Tactable.Server.Table;

internal static class DoorLabel
{
    public static string For(MapDef map, string edgeId, StoryDoor? door = null) =>
        Name(door) ?? $"{Position(map, edgeId)}的门";

    public static string For(MapDef map, StoryDoor door) =>
        Name(door) ?? $"{string.Join("、", door.EdgeIds.Select(id => Position(map, id)))}的门";

    public static string ForLog(RoomState room, BoardState board, StoryDoor door)
    {
        if (Name(door) is { } name)
            return name;

        // 同一扇门可能占多条边，只按当前地图上可见的门编号。
        var groups = DoorObjects.Groups(room, board);
        var ids = board.Map.Edges.Where(edge => edge.Kind == "door")
            .OrderBy(edge => int.Parse(edge.Id.Split(',')[1]))
            .ThenBy(edge => int.Parse(edge.Id.AsSpan(2, edge.Id.IndexOf(',') - 2)))
            .ThenBy(edge => edge.Id, StringComparer.Ordinal)
            .Select(edge => groups.FirstOrDefault(group => group.EdgeIds.Contains(edge.Id))?.Id ?? edge.Id)
            .Distinct().ToArray();
        var index = Array.IndexOf(ids, door.Id);
        return ids.Length > 1 && index >= 0 ? $"从上到下、从左到右第 {index + 1} 扇门" : "门";
    }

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

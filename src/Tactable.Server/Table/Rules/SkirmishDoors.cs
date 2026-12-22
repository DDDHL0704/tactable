using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules;

// 遭遇战场景自己的门组。字段沿用剧本门，几条边算一扇，同一张地图的不同任务可以各配各的。
internal static class SkirmishDoors
{
    internal static StoryDoor[] For(RoomState room, BoardState board) => SkirmishControl.Scenario(room, board)?.Doors ?? [];

    internal static StoryDoor[]? View(RoomState room, BoardState board) => For(room, board) is { Length: > 0 } doors
        ? doors.Where(door => DoorObjects.Find(board, doors, door.Id) is not null)
            .Select(door => DoorObjects.View(board, door)).ToArray()
        : null;

    internal static bool Valid(ScenarioDef scenario, MapDef map, HashSet<string> dice)
    {
        if (scenario.Doors is not { } doors)
            return true;
        var edges = map.Edges.Where(edge => edge.Kind == "door").ToDictionary(edge => edge.Id);
        var used = new HashSet<string>();
        return scenario.Script is null && doors.Length > 0
            && doors.Select(door => door?.Id).Distinct().Count() == doors.Length
            && doors.All(door => !string.IsNullOrWhiteSpace(door?.Id) && door.EdgeIds is { Length: > 0 }
                && door.EdgeIds.All(id => id is not null && edges.ContainsKey(id) && used.Add(id))
                // 门组编号不能借用别的边的编号，否则按边找门会找错。
                && (!edges.ContainsKey(door.Id) || door.EdgeIds.Contains(door.Id))
                && AttackableOptions.Valid(door.Attackable, dice)
                // 没有单独写的项取地图上的初值，各边要一致。
                && (door.Attackable.ValueKind != JsonValueKind.Undefined || door.EdgeIds.All(id =>
                    AttackableOptions.Same(edges[door.EdgeIds[0]].Attackable, edges[id].Attackable)))
                && (door.Locked is not null || door.EdgeIds.Select(id => edges[id].Locked == true).Distinct().Count() == 1)
                && (door.OpenSeats?.All(seat => seat is "p1" or "p2") ?? door.EdgeIds.All(id =>
                    DoorObjects.SameOpeningSeats(edges[door.EdgeIds[0]].OpenSeats, edges[id].OpenSeats))));
    }
}

using System.Text.Json;
using System.Text.Json.Serialization;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed record DoorObject(string InstanceId, int? Health, int Damage, bool Locked)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ObjectAttackRules? AttackRules { get; init; }

    internal bool IsIncapacitated => AttackableOptions.IsIncapacitated(AttackRules, Health, Damage);
}

internal static class DoorObjects
{
    public static StoryDoor[] Groups(RoomState room, BoardState board) =>
        StoryDeploymentCells.CurrentStage(room, board) is { } stage
            ? [.. board.Story!.PlacedDoors.Values, .. StoryMapReveal.VisibleDoors(stage, board.Story)] : SkirmishDoors.For(room, board);

    public static StoryDoor? Find(BoardState board, StoryDoor[] groups, string id)
    {
        var group = groups.FirstOrDefault(door => door.Id == id);
        if (group is not null)
            return !Replaced(board, group) && group.EdgeIds.All(edgeId =>
                board.Map.Edges.Any(edge => edge.Id == edgeId && edge.Kind == "door")) ? group : null;

        return !groups.Any(door => door.EdgeIds.Contains(id))
            && board.Map.Edges.Any(edge => edge.Id == id && edge.Kind == "door") ? new(id, [id]) : null;
    }

    public static bool Replaced(BoardState board, StoryDoor door) =>
        board.Story?.PlacedDoors.Values.Any(placed => placed.Id != door.Id && placed.EdgeIds.Any(door.EdgeIds.Contains)) == true;

    public static void Remove(BoardState board, StoryDoor door)
    {
        board.Map = board.Map with { Edges = board.Map.Edges.Where(edge => !door.EdgeIds.Contains(edge.Id)).ToArray() };
        board.DoorObjects.Remove(door.Id);
        board.Story?.PlacedDoors.Remove(door.Id);
    }

    public static Cell[] Cells(BoardState board, StoryDoor door) =>
        door.EdgeIds.SelectMany(id =>
        {
            var (first, second) = EdgeCells(id);
            return new[] { first, second };
        }).Distinct().Where(cell => PackageValidation.IsPlayableCell(board.Map, cell.X, cell.Y)).ToArray();

    public static (Cell First, Cell Second) EdgeCells(string id)
    {
        var pair = id[2..].Split(',');
        var x = int.Parse(pair[0]);
        var y = int.Parse(pair[1]);
        return (new(x, y), id[0] == 'v' ? new(x - 1, y) : new(x, y - 1));
    }

    public static bool IsOpen(BoardState board, StoryDoor door) =>
        board.Map.Edges.Where(edge => door.EdgeIds.Contains(edge.Id)).All(edge => edge.Open);

    // 门的当前状态双方都看得到，攻击规则只在服务器里用。
    public static StoryDoor View(BoardState board, StoryDoor door)
    {
        var current = board.DoorObjects.GetValueOrDefault(door.Id);
        return door with
        {
            Attackable = default, Locked = current?.Locked == true ? true : null, OpenSeats = OpeningSeats(board, door),
            Health = current?.Health, Damage = current?.Health is not null ? current.Damage : null,
            Incapacitated = current?.IsIncapacitated == true
        };
    }

    public static void Open(BoardState board, StoryDoor door) => board.Map = board.Map with
    {
        Edges = board.Map.Edges.Select(edge => door.EdgeIds.Contains(edge.Id) ? edge with { Open = true } : edge).ToArray()
    };

    public static string[]? OpeningSeats(BoardState board, StoryDoor door) =>
        door.OpenSeats ?? board.Map.Edges.FirstOrDefault(edge => edge.Id == door.EdgeIds[0])?.OpenSeats;

    public static string? OpeningBlockReason(RoomState room, BoardState board, StoryDoor door, string seat, FigureView actor) =>
        OpeningBlockReason(board, door, board.Story is not null && MissionAffiliation.Seat(room.Package, actor) is null
            ? null : seat) ?? EffectRuntime.InteractionBlocked(room, board, actor, "door", door.Id);

    private static string? OpeningBlockReason(BoardState board, StoryDoor door, string? seat)
    {
        // 逐座位的开门规则优先。旧门继续沿用全局锁定状态。
        if (OpeningSeats(board, door) is { } seats)
            return seat is not null && seats.Contains(seat) ? null : "本方不能打开这扇门";
        return board.DoorObjects.GetValueOrDefault(door.Id)?.Locked == true
            ? "门已锁，须按剧本效果解锁" : null;
    }

    public static void RequireManualOpening(RoomState room, BoardState board, StoryDoor door, string seat)
    {
        if (MissionInteractions.For(room, board, "door", door.Id).Any())
            throw new OperationError("请用互动行动开门");
        if (OpeningSeats(board, door) is not null)
            throw new OperationError(OpeningBlockReason(board, door, seat) ?? "请用互动行动开门");
        if (board.DoorObjects.GetValueOrDefault(door.Id)?.Locked == true)
            throw new OperationError("门已锁");
    }

    public static bool SameOpeningSeats(string[]? first, string[]? second) => first is null ? second is null
        : second is not null && first.ToHashSet().SetEquals(second);

    public static void Initialize(BoardState board, StoryDoor[] groups, IEnumerable<string>? keptIds = null)
    {
        var kept = keptIds?.ToHashSet() ?? [];
        var previous = board.DoorObjects.Where(pair => kept.Contains(pair.Key)).ToArray();
        board.DoorObjects.Clear();
        foreach (var (id, door) in previous)
            board.DoorObjects.Add(id, door);

        var edges = board.Map.Edges.Where(edge => edge.Kind == "door").ToDictionary(edge => edge.Id);
        foreach (var group in groups)
        {
            if (!Replaced(board, group) && !board.DoorObjects.ContainsKey(group.Id) && edges.TryGetValue(group.EdgeIds[0], out var edge))
                Add(group.Id, AttackableOptions.Read(group.Attackable, edge.Attackable), group.Locked ?? edge.Locked);
        }
        foreach (var edge in edges.Values.Where(edge => !groups.Any(group => group.EdgeIds.Contains(edge.Id))))
            Add(edge.Id, edge.Attackable, edge.Locked);

        void Add(string id, AttackableDef? attackable, bool? locked) =>
            board.DoorObjects[id] = new(RoomState.NewId(), attackable?.Health, 0, locked == true)
            {
                AttackRules = AttackableOptions.Rules(attackable)
            };
    }

    public static MapDef MapView(BoardState board, StoryDoor[] groups) => board.Map with
    {
        Edges = board.Map.Edges.Select(edge =>
        {
            if (edge.Kind != "door")
                return edge;
            var group = groups.FirstOrDefault(door => door.EdgeIds.Contains(edge.Id));
            var state = group is null ? board.DoorObjects.GetValueOrDefault(edge.Id) : null;
            return edge with
            {
                Attackable = null, Locked = state?.Locked == true ? true : null,
                OpenSeats = group is null ? edge.OpenSeats : null,
                Health = state?.Health, Damage = state?.Health is not null ? state.Damage : null,
                Incapacitated = state?.IsIncapacitated == true
            };
        }).ToArray()
    };
}

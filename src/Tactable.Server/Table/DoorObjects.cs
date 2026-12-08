using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Stories;

namespace Tactable.Server.Table;

internal sealed record DoorObject(string InstanceId, int? Health, int Damage, bool Locked);

internal static class DoorObjects
{
    public static StoryDoor[] Groups(RoomState room, BoardState board) => board.Story is { } story
        ? room.Package.Scenarios.Single(scenario => scenario.Id == room.ScenarioId).Script!
            .FindMapStage(story.MapStageId, board.Map)?.Doors ?? [] : [];

    public static StoryDoor? Find(BoardState board, StoryDoor[] groups, string id)
    {
        var group = groups.FirstOrDefault(door => door.Id == id);
        if (group is not null)
            return group.EdgeIds.All(edgeId => board.Map.Edges.Any(edge => edge.Id == edgeId && edge.Kind == "door"))
                ? group : null;

        return !groups.Any(door => door.EdgeIds.Contains(id))
            && board.Map.Edges.Any(edge => edge.Id == id && edge.Kind == "door") ? new(id, [id]) : null;
    }

    public static bool IsOpen(BoardState board, StoryDoor door) =>
        board.Map.Edges.Where(edge => door.EdgeIds.Contains(edge.Id)).All(edge => edge.Open);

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
            if (!board.DoorObjects.ContainsKey(group.Id) && edges.TryGetValue(group.EdgeIds[0], out var edge))
                Add(group.Id, AttackableOptions.Health(group.Attackable, edge.Attackable?.Health), group.Locked ?? edge.Locked);
        }
        foreach (var edge in edges.Values.Where(edge => !groups.Any(group => group.EdgeIds.Contains(edge.Id))))
            Add(edge.Id, edge.Attackable?.Health, edge.Locked);

        void Add(string id, int? health, bool? locked) =>
            board.DoorObjects[id] = new(RoomState.NewId(), health, 0, locked == true);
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
                Health = state?.Health, Damage = state?.Health is not null ? state.Damage : null
            };
        }).ToArray()
    };
}

internal static class AttackableOptions
{
    public static bool Valid(JsonElement value) => value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
        || value.ValueKind == JsonValueKind.Object && value.TryGetProperty("health", out var health)
            && health.ValueKind == JsonValueKind.Number && health.TryGetInt32(out var amount) && amount > 0;

    public static int? Health(JsonElement value, int? fallback) => value.ValueKind switch
    {
        JsonValueKind.Undefined => fallback,
        JsonValueKind.Null => null,
        _ => value.GetProperty("health").GetInt32()
    };

    public static TokenView Initialize(TokenView token, int? health) =>
        token with { Health = health, Damage = health is null ? null : 0 };
}

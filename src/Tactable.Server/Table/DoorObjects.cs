using System.Text.Json;
using System.Text.Json.Serialization;
using Tactable.Server.Content;
using Tactable.Server.Stories;

namespace Tactable.Server.Table;

internal sealed record DoorObject(string InstanceId, int? Health, int Damage, bool Locked)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ObjectAttackRules? AttackRules { get; init; }
}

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
                Health = state?.Health, Damage = state?.Health is not null ? state.Damage : null
            };
        }).ToArray()
    };
}

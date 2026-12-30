using Tactable.Geometry;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private StoryDoor? OpenEffectDoor(EffectTarget target) => target.Kind == "door"
        && DoorObjects.Find(Board, DoorObjects.Groups(rules.Room, Board), target.Id) is { } door
        && DoorObjects.IsOpen(Board, door) ? door : null;

    private bool CanCloseDoor(EffectTarget target)
    {
        if (OpenEffectDoor(target) is not { } door)
            return false;
        // 先排除无法推离跨门棋子的门，避免扣完行动才发现不能关门。
        return !Board.Figures.Any(figure => StatusDeployment.IsOnMap(figure)
            && ActionEngine.PushPrevented(Board, figure)
            && DoorClosure.SpansDoor(door.EdgeIds.Select(DoorObjects.EdgeCells), MovementFootprint.Of(figure).Cells()));
    }

    private bool CanOpenDoor(EffectTarget target) => ClosedEffectDoor(target) is not null;

    private StoryDoor? ClosedEffectDoor(EffectTarget target) => target.Kind == "door"
        && DoorObjects.Find(Board, DoorObjects.Groups(rules.Room, Board), target.Id) is { } door
        && !DoorObjects.IsOpen(Board, door) ? door : null;

    // 效果直接开门，不看上锁和开门座位。
    private void OpenDoor()
    {
        if (Target(legal: CanOpenDoor, prompt: "选择要打开的门", optional: Read<bool>("optional")) is not { } target
            || ClosedEffectDoor(target) is not { } door)
            return;
        DoorObjects.Open(Board, door);
        rules.Log("door.open", $"{EffectLabel}，打开{DoorLabel.ForLog(rules.Room, Board, door)}",
            changes: [new("door.open", DoorId: door.Id)]);
        state.Changed = true;
    }

    private void CloseDoor()
    {
        if (Target(legal: CanCloseDoor, prompt: "选择要关闭的门") is not { } target
            || OpenEffectDoor(target) is not { } door)
            return;

        var closedMap = Board.Map with
        {
            Edges = Board.Map.Edges.Select(edge => door.EdgeIds.Contains(edge.Id) ? edge with { Open = false } : edge).ToArray()
        };
        var placements = DoorClosure.Plan(rules.Room, Board, closedMap, door.EdgeIds, (figure, options) =>
            Pick($"door.push:{figure.Id}", options, $"为 {GroupDisplay.InSentence(rules.Room, Board, figure, Seat)}选择最近空位",
                choosingSeat: figure.Owner is "p1" or "p2" ? figure.Owner : Seat, figureId: figure.Id));
        if (placements is null)
            return;
        Board.Map = closedMap;
        foreach (var (figure, move) in placements)
            MoveAlongPath(figure, [.. move.Path], push: true);
        rules.Log("door.close", $"关闭{DoorLabel.ForLog(rules.Room, Board, door)}", Audience);
        state.Changed = true;
    }
}

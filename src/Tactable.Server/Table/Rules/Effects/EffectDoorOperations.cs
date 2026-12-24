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
            && SpansDoor(door.EdgeIds.Select(DoorObjects.EdgeCells), MovementFootprint.Of(figure).Cells()));
    }

    private static bool SpansDoor(IEnumerable<(Cell First, Cell Second)> edges, IReadOnlyList<Cell> footprint) =>
        edges.Any(edge => footprint.Contains(edge.First) && footprint.Contains(edge.Second));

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
        rules.Log("door.open", $"{EffectLabel}，打开{DoorLabel.For(Board.Map, door)}");
        state.Changed = true;
    }

    private void CloseDoor()
    {
        if (Target(legal: CanCloseDoor, prompt: "选择要关闭的门") is not { } target
            || OpenEffectDoor(target) is not { } door)
            return;

        var doorEdges = door.EdgeIds.ToDictionary(id => id, DoorObjects.EdgeCells);
        var closedMap = Board.Map with
        {
            Edges = Board.Map.Edges.Select(edge => doorEdges.ContainsKey(edge.Id) ? edge with { Open = false } : edge).ToArray()
        };
        var projected = Board with { Map = closedMap, Figures = [.. Board.Figures] };
        var placements = new List<(FigureView Figure, MovementReach Move)>();
        var straddling = Board.Figures.Where(figure => StatusDeployment.IsOnMap(figure)
            && SpansDoor(doorEdges.Values, MovementFootprint.Of(figure).Cells()));
        foreach (var figure in straddling)
        {
            var movement = ActionEngine.Movement(rules.Room, projected, figure, allowMassivePush: false,
                allowMovementLinks: false, voluntary: false, extraTraversal: CanClearDoorEdge);
            var moves = movement.ClosestPushPaths(canLand: footprint => !SpansDoor(doorEdges.Values, footprint))
                .ToDictionary(move => $"cell:{move.Cell.X}:{move.Cell.Y}");
            if (moves.Count == 0)
                throw new OperationError("跨门的棋子没有可推到的空位");

            var options = moves.Select(item => new ChoiceOptionView(item.Key, CellLabel.For(item.Value.Cell.X, item.Value.Cell.Y))
            {
                Cell = item.Value.Cell
            }).ToArray();
            var selected = Pick($"door.push:{figure.Id}", options, $"为 {GroupDisplay.Figure(Board, figure)} 选择最近空位",
                choosingSeat: figure.Owner is "p1" or "p2" ? figure.Owner : Seat, figureId: figure.Id);
            if (selected is null)
                return;
            var move = moves[selected];
            placements.Add((figure, move));
            projected.Figures[projected.Figures.IndexOf(figure)] = figure with { X = move.Cell.X, Y = move.Cell.Y };
        }

        // 待选可跨座位。收齐落点后一次应用，恢复待选时仍从原盘面重算。
        Board.Map = closedMap;
        foreach (var (figure, move) in placements)
            MoveAlongPath(figure, [.. move.Path], push: true, trackRegions: false);
        rules.Log("door.close", $"关闭{DoorLabel.For(Board.Map, door)}", Audience);
        state.Changed = true;

        // 底座正在跨过的边允许用来脱离门口。完整离开后，路径不能再次穿门。
        bool CanClearDoorEdge(string id, IReadOnlyList<Cell> footprint) =>
            doorEdges.TryGetValue(id, out var edge) && footprint.Contains(edge.First) && footprint.Contains(edge.Second);
    }
}

using Tactable.Geometry;
using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules;

internal static class DoorClosure
{
    internal static bool SpansDoor(IEnumerable<(Cell First, Cell Second)> edges, IReadOnlyList<Cell> footprint) =>
        edges.Any(edge => footprint.Contains(edge.First) && footprint.Contains(edge.Second));

    // 规则参考手册第 11 页。用关闭后的地图找最近落点，收齐所有归属席的选择才改盘面。
    internal static List<(FigureView Figure, MovementReach Move)>? Plan(RoomState room, BoardState board,
        MapDef closedMap, IEnumerable<string> edgeIds, Func<FigureView, ChoiceOptionView[], string?> pick)
    {
        var doorEdges = edgeIds.ToDictionary(id => id, DoorObjects.EdgeCells);
        var projected = board with { Map = closedMap, Figures = [.. board.Figures] };
        var placements = new List<(FigureView Figure, MovementReach Move)>();
        var straddling = board.Figures.Where(figure => StatusDeployment.IsOnMap(figure)
            && SpansDoor(doorEdges.Values, MovementFootprint.Of(figure).Cells()));
        foreach (var figure in straddling)
        {
            if (ActionEngine.PushPrevented(board, figure))
                throw new OperationError("跨门的棋子不能被推动");
            var movement = ActionEngine.Movement(room, projected, figure, allowMassivePush: false,
                allowMovementLinks: false, voluntary: false, extraTraversal: CanClearDoorEdge);
            var moves = movement.ClosestPushPaths(canLand: footprint => !SpansDoor(doorEdges.Values, footprint))
                .ToDictionary(move => $"cell:{move.Cell.X}:{move.Cell.Y}");
            if (moves.Count == 0)
                throw new OperationError("跨门的棋子没有可推到的空位");

            var options = moves.Select(item => new ChoiceOptionView(item.Key, CellLabel.For(item.Value.Cell.X, item.Value.Cell.Y))
            {
                Cell = item.Value.Cell
            }).ToArray();
            var selected = pick(figure, options);
            if (selected is null)
                return null;
            var move = moves[selected];
            placements.Add((figure, move));
            projected.Figures[projected.Figures.IndexOf(figure)] = figure with { X = move.Cell.X, Y = move.Cell.Y };
        }

        return placements;

        // 底座正在跨过的边允许用来脱离门口。完整离开后，路径不能再次穿门。
        bool CanClearDoorEdge(string id, IReadOnlyList<Cell> footprint) =>
            doorEdges.TryGetValue(id, out var edge) && footprint.Contains(edge.First) && footprint.Contains(edge.Second);
    }
}

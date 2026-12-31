using Tactable.Geometry;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

public readonly record struct MovementCost(long Cost, int DifficultExtra, int EnemyExtra);
public readonly record struct MovementStep(int? X, int? Y, int W, int H);

public sealed record MovementView(string FigureId, string Mode, MovementStep[] Path,
    long Cost, int DifficultExtra, int EnemyExtra)
{
    internal static MovementView Place(FigureView from, FigureView to) =>
        new(from.Id, "place", [new(from.X, from.Y, from.W, from.H), new(to.X, to.Y, to.W, to.H)], 0, 0, 0);

    internal static MovementView Travel(FigureView figure, IReadOnlyList<Cell> path, MovementFootprint[]? footprints,
        bool push, MovementEngine? engine)
    {
        var previous = MovementFootprint.Of(figure);
        var steps = new MovementStep[path.Count + 1];
        steps[0] = Step(previous);
        long cost = 0;
        int difficult = 0, enemy = 0;
        for (var i = 0; i < path.Count; i++)
        {
            var next = footprints?[i] ?? previous with { Cell = path[i] };
            // 按格移动、推动和放置不消耗移动点。
            if (engine is not null)
            {
                var entry = engine.Entry(previous, next);
                cost += entry.Cost;
                difficult += entry.DifficultExtra;
                enemy += entry.EnemyExtra;
            }
            steps[i + 1] = Step(next);
            previous = next;
        }
        return new(figure.Id, push ? "push" : "move", steps, cost, difficult, enemy);
    }

    // 插入移动和推动把完整路线与剩余步数存在续走里。费用也只算走过的部分。
    internal MovementView? Walked(RoomState room, int remaining)
    {
        var length = Path.Length - remaining;
        if (length <= 1 || room.Board.Figures.Find(f => f.Id == FigureId) is not { } mover)
            return null;
        if (Cost == 0)
            return this with { Path = Path[..length] };
        var start = Path[0];
        var from = mover with { X = start.X, Y = start.Y, W = start.W, H = start.H };
        var steps = Path[1..length].Select(s => new MovementFootprint(new(s.X!.Value, s.Y!.Value), s.W, s.H)).ToArray();
        return Travel(from, steps.Select(s => s.Cell).ToArray(), steps, Mode == "push",
            ActionEngine.Movement(room, room.Board, from));
    }

    internal static MovementStep Step(MovementFootprint footprint) =>
        new(footprint.Cell.X, footprint.Cell.Y, footprint.W, footprint.H);

    internal string ExtraText()
    {
        List<string> parts = [];
        if (EnemyExtra > 0)
            parts.Add($"穿过敌方 +{EnemyExtra}");
        if (DifficultExtra > 0)
            parts.Add($"困难地形 +{DifficultExtra}");
        return parts.Count == 0 ? "" : $"（{string.Join("，", parts)}）";
    }

    internal string RouteText() => LogLocation.Route(
        new(Path[0].X!.Value, Path[0].Y!.Value), new(Path[^1].X!.Value, Path[^1].Y!.Value));

    internal string CostText() => Cost == 0 ? "" : $"，花费 {Cost} 点{ExtraText()}";
}

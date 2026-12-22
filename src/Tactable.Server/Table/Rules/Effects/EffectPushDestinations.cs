using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    // 任务规定了标记往哪走时，只留最符合的终点。原地已经最好就可以不动。
    private EffectTarget[] PushDestinations(EffectTarget token, EffectTarget[] cells, out bool canStay)
    {
        canStay = true;
        if (ArgText("toward") is { } toward)
        {
            canStay = false;
            if (SpatialAnchor(toward) is not { } goal)
                return [];
            var geometry = Geometry(goal.Figure);
            int? Distance(EffectTarget from) => Points(goal).Min(point => geometry.Distance(from.Point, point));
            var current = Distance(token);
            // 隔着走不通的格子量不出距离，不会往那边走。
            var closer = cells.Select(cell => (Cell: cell, Distance: Distance(cell)))
                .Where(item => item.Distance is { } distance && (current is null || distance < current)).ToArray();
            var shortest = closer.Min(item => item.Distance);
            return [.. closer.Where(item => item.Distance == shortest).Select(item => item.Cell)];
        }
        if (Read<TargetSpec>("mostAdjacent") is { } adjacent)
        {
            var geometry = Geometry(null);
            var figures = Candidates(adjacent, limit: false);
            int Count(EffectTarget from) => figures.Count(figure => geometry.Distance(from.Point, figure.Point) == 1);
            var counts = cells.Select(cell => (Cell: cell, Count: Count(cell))).ToArray();
            var here = Count(token);
            var most = counts.Select(item => item.Count).Append(here).Max();
            canStay = here == most;
            return [.. counts.Where(item => item.Count == most).Select(item => item.Cell)];
        }
        return cells;
    }
}

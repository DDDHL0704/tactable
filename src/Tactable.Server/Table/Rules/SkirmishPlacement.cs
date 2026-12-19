using Tactable.Geometry;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules;

internal sealed record SkirmishPlacement(string Id, FigureView Figure, Cell[] Cells)
{
    private sealed record Slot(string Id, FigureView Figure, Cell Anchor, Cell[] Footprint);

    internal static SkirmishPlacement[] Options(RuleBatchContext rules, FigureView[] figures, Cell[] zone)
    {
        var area = zone.ToHashSet();
        var board = rules.Board;
        var occupied = board.Figures.Where(StatusDeployment.IsOnMap)
            .SelectMany(f => StoryPlacement.Footprint(f, new(f.X!.Value, f.Y!.Value))).ToHashSet();
        IEnumerable<Slot> Slots(FigureView figure, bool rotate)
        {
            var id = figure.Id;
            if (rotate)
            {
                id += "@rotate";
                figure = figure with { W = figure.H, H = figure.W };
            }
            var cells = StoryPlacement.Candidates(rules.Room, board, new(figure.Owner), null, [], figure, deploy: true);
            foreach (var cell in cells)
            {
                var footprint = StoryPlacement.Footprint(figure, cell).ToArray();
                if (!occupied.Overlaps(footprint))
                    yield return new(id, figure, cell, footprint);
            }
        }

        var all = figures.SelectMany(figure => figure.W == figure.H ? Slots(figure, false)
            : Slots(figure, false).Concat(Slots(figure, true))).ToArray();
        var inside = all.Where(slot => slot.Footprint.All(area.Contains)).ToArray();
        IEnumerable<Slot> choices;
        if (inside.Length > 0)
        {
            // 规则参考手册第 11 页。先尽量填满整区，避免一枚小棋子占住大底座的唯一落位。
            var groups = inside.GroupBy(slot => slot.Figure.Id).Select(group => group.ToArray())
                .OrderByDescending(slots => slots[0].Footprint.Length).ThenBy(slots => slots.Length).ToArray();
            area.IntersectWith(inside.SelectMany(slot => slot.Footprint));
            var best = Capacity(groups, area);
            choices = inside.Where(slot => slot.Footprint.Length + Capacity(
                groups.Where(group => group[0].Figure.Id != slot.Figure.Id).ToArray(),
                area.Except(slot.Footprint).ToHashSet()) == best);
        }
        else
        {
            // 放不下整枚底座时按数格规则找最近层。大型棋子从最近的占格算起。
            var distances = TableGeometry.For(board, rules.Room.Package).CellsByDistance(zone)
                .ToDictionary(item => item.Cell, item => item.Distance);
            choices = all.GroupBy(slot => slot.Figure.Id).SelectMany(group =>
            {
                int Distance(Slot slot) => slot.Footprint.Min(cell => distances.GetValueOrDefault(cell, int.MaxValue));
                var nearest = group.Min(Distance);
                return group.Where(slot => nearest < int.MaxValue && Distance(slot) == nearest);
            });
        }
        return choices.GroupBy(slot => slot.Id).Select(group =>
            new SkirmishPlacement(group.Key, group.First().Figure, group.Select(slot => slot.Anchor).ToArray())).ToArray();
    }

    private static int Capacity(Slot[][] groups, HashSet<Cell> free)
    {
        if (groups.Length == 0 || free.Count == 0)
            return 0;
        var first = groups[0];
        var size = first[0].Footprint.Length;
        // 普通单格棋子的合法格相同时，只需比较人数和空格数。
        if (size == 1 && groups.All(group => group.Length == first.Length
            && group.Select(s => s.Anchor).SequenceEqual(first.Select(s => s.Anchor))))
            return Math.Min(groups.Length, first.Count(slot => free.Contains(slot.Anchor)));
        var upper = Math.Min(free.Count, groups.Sum(group => group[0].Footprint.Length));
        var rest = groups[1..];
        var best = 0;
        foreach (var slot in first.Where(slot => slot.Footprint.All(free.Contains)))
        {
            free.ExceptWith(slot.Footprint);
            best = Math.Max(best, size + Capacity(rest, free));
            free.UnionWith(slot.Footprint);
            if (best == upper)
                return best;
        }
        return Math.Max(best, Capacity(rest, free));
    }
}

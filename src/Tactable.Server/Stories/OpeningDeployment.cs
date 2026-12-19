using Tactable.Geometry;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Stories;

internal sealed record OpeningDeployment(Cell[] Origins, bool Split)
{
    internal static OpeningDeployment For(RuleBatchContext rules, bool ally, Func<RuleBatchContext, Cell[]> fallback)
    {
        var scenario = rules.Room.Package.Scenarios.Single(item => item.Id == rules.Room.ScenarioId);
        // 开场动作可能在盟友入场前换图或停用部署点，此时恢复普通部署规则。
        if (scenario.Script?.Setup?.OpeningSplit is not { } plan || ally && !plan.IncludeAllies
            || rules.Board.Story is not { MapStageId: StoryMapStage.Initial } story
            || !plan.RegionIds.All(story.ActiveRegions.Contains))
            return new(fallback(rules), false);

        var regions = scenario.Script.Regions!;
        var points = plan.RegionIds.Select(id =>
        {
            var point = regions.Single(region => region.Id == id).Cells[0];
            return new Cell(point[0], point[1]);
        }).ToArray();
        return new(points, true);
    }

    // 只在整组落位时提交人数差。待选恢复时用已选格重算本组，避免重复计入。
    internal Cell[] Next(RuleBatchContext rules, FigureView[] figures, ref Cell[] selected, int? laterHeroes = null)
    {
        var balance = rules.OpeningDeploymentBalance;
        for (var i = 0; i < figures.Length; i++)
        {
            var remaining = figures.Length - i - 1;
            var previous = selected[..i];
            Cell[] Nearest(Cell[] points, Cell? other = null) => StoryPlacement.NearestDeploymentCells(
                rules.Room, rules.Board, figures[i], points, previous, remaining, other);

            var first = Split ? Nearest([Origins[0]], Origins[1]) : Nearest(Origins);
            var second = Split ? Nearest([Origins[1]], Origins[0]) : [];
            // 允许连续选择同一点，只要剩下的棋子还能把人数差压到一以内。
            var after = remaining + (laterHeroes ?? 0);
            if (Split && balance > after && second.Length > 0)
                first = [];
            if (Split && -balance > after && first.Length > 0)
                second = [];

            var choices = Split ? first.Union(second).ToArray() : first;
            if (i < selected.Length)
            {
                if (!choices.Contains(selected[i]))
                    throw new OperationError("开局部署格已变化");
            }
            else if (choices.Length == 1)
                selected = [.. selected, choices[0]];
            else if (choices.Length == 0)
                throw new OperationError("没有足够的合法开局部署格");
            else
                return choices;

            // 两点的最近格重叠时，优先计入人数少的一侧。
            if (Split)
                balance += first.Contains(selected[i]) && (!second.Contains(selected[i]) || balance <= 0) ? 1 : -1;
        }
        if (Split && laterHeroes.HasValue)
            rules.OpeningDeploymentBalance = balance;
        return [];
    }
}

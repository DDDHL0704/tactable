using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    internal ObjectiveView ObjectiveViewFor(Objective goal, List<ObjectiveCount> counts)
    {
        // 旧包里英雄方的正文也发给主持席。仅在作者明确标为双方已知时补数，
        // 不扩大正文的受众。这里从不查看后续事件会改成什么目标。
        if (goal.PublicCounts is { } declared && (goal.Audience == "all" || goal is { Seat: "p2", Audience: null }))
            foreach (var condition in declared)
                if (CountFor(condition, goal) is { } item)
                    counts.Add(item);

        foreach (var rule in script.Interactions ?? [])
            if (InteractionCount(goal, rule) is { } count)
                counts.Add(count);
        return new(goal.Id, goal.Seat, goal.Audience, goal.Text, goal.TextZh, counts.Count == 0 ? null : [.. counts]);
    }

    internal ObjectiveCount? InteractionCount(Objective goal, StoryInteraction rule)
    {
        if (goal.Audience != "all" && goal is not { Seat: "p2", Audience: null }
            || rule.Target.Ref is not { } reference || !IsObjectiveRule(goal, rule))
            return null;
        // 只有当前目标明确公开了周边限制，才把它从具体动作的缺口提到目标旁。
        if (goal.ProgressKinds?.Contains("nearby") == true && rule.Target.Kind == "figure"
            && board.Figures.Where(f => MissionInteractions.FigureRef(board, f) == reference
                && MissionInteractions.IsOnBoard(f)).ToArray() is [var target] && PublicFigure(target))
            return NearbyCount(rule, BoardActions.OccupiedCells(board, target), true);

        if (rule.Target.Kind != "token" || ObjectToken(reference) is not { FaceUp: true } token
            || !StoryVisibility.CanSeeToken(state, token.Id, null) || !StoryDeploymentCells.OnGround(board, token))
            return null;
        if (goal.ProgressKinds?.Contains("nearby") == true)
            return NearbyCount(rule, [new(token.X, token.Y)], true) is { } nearby
                ? nearby with { TokenIds = [token.Id] } : null;

        var condition = rule.When;
        if (condition is { Type: "all", Conditions: [{ Type: "mapStage" } stage, var areaLimit] } && Matches(stage, null))
            condition = areaLimit;
        if (goal.Audience != "all" || condition is not { Type: "figure", State: "inside" }
            || RegionCount(condition) is not { } count)
            return null;

        // 人数限制的区域与允许行动者站立的位置可以不同。
        int[][]? actorCells = null;
        if (rule.ActorRegionId is { } id)
        {
            var area = Regions.FirstOrDefault(r => r.Id == id);
            if (area is null || area.PrivateLocation || !PublicCells(area.Cells))
                return null;
            actorCells = area.Cells;
        }
        return count with { InteractionId = rule.Id, ActorCells = actorCells, TokenIds = [token.Id] };
    }

    internal ObjectiveCount? NearbyCount(StoryInteraction rule, IReadOnlyList<Cell> origins, bool includeArea)
    {
        if ((rule.NoAdjacent ?? rule.NoNearby?.Figure) is not { Seat: { } side } filter || origins.Count == 0
            || filter != new StoryInteractionFigure(side, null, filter.UnitDefId, filter.Hero, filter.Wounded))
            return null;
        var geometry = TableGeometry.For(board, room.Package);
        var adjacent = rule.NoAdjacent is not null;
        var distance = adjacent ? 1 : rule.NoNearby!.Distance;
        var candidates = board.Figures.Where(f => MissionInteractions.IsOnBoard(f)
            && MissionInteractions.Matches(board, room.Package, f, filter)).ToArray();
        if (!candidates.All(PublicFigure))
            return null;
        var ids = candidates.Where(f => origins.Any(cell => adjacent
                ? geometry.IsAdjacent(MeasureTarget.At(cell), MeasureTarget.ForFigure(f.Id))
                : geometry.IsWithin(MeasureTarget.At(cell), MeasureTarget.ForFigure(f.Id), distance)))
            .Select(f => f.Id).ToArray();
        var label = filter.Hero == true && filter.Wounded == false ? "范围内健康英雄" : adjacent ? "相邻单位" : "范围内单位";
        return new(adjacent ? "adjacentEnemy" : "nearby", label, ids.Length, 0, "lte")
        {
            InteractionId = rule.Id, Seat = side, FigureIds = ids,
            Cells = includeArea ? geometry.CellsWithin(origins, distance).Where(cell => !adjacent || !origins.Contains(cell))
                .Distinct().Select(cell => new[] { cell.X, cell.Y }).ToArray() : null
        };
    }

    internal static bool SupportsPublicCount(StoryCondition c) => c switch
    {
        { Type: "tracker" } or { Type: "token", State: "removed" } => true,
        { Type: "figure", State: "wounded", ByActor: not true } => AllHeroSelector(c),
        { Type: "figure", State: "adjacent", RegionId: not null, ByActor: not true } => AllHeroSelector(c),
        { Type: "figure", State: "deployed", ByActor: not true, Op: not null, Selector: { Seat: not null } s } =>
            s == new FigureSelector(null, null, null, s.Seat, null, null) { OnMap = s.OnMap, WasDeployed = s.WasDeployed },
        { Type: "figure", State: "inside", ByActor: not true, Selector: { } s } =>
            AllHeroSelector(c) || s.Seat is not null
                && s == new FigureSelector(null, null, null, s.Seat, null, "all") { OnMap = true }
                || c.Op is not null && (s.Seat is not null
                && s == new FigureSelector(null, null, null, s.Seat, null, null)
                || s.UnitDefId is not null && s == new FigureSelector(null, null, s.UnitDefId, null, null, null) { OnMap = true }
                || s == new FigureSelector(null, null, null, null, true, null) { OnMap = true, Wounded = false }),
        _ => false
    };

    private ObjectiveCount? CountFor(StoryCondition c, Objective goal, StoryResultDef? result = null)
    {
        switch (c)
        {
            case { Type: "tracker", Id: { } id, Number: { } target, Op: "lte" or "gte" or "eq" }:
                if (board.Trackers.Find(t => t.Id == id) is not { } tracker
                    || !StoryVisibility.CanSeeTracker(room, tracker, null))
                    return null;
                return new("tracker", tracker.Name, EffectRuntime.TrackerValue(board, id), target, c.Op) { TrackerId = id };

            case { Type: "figure", State: "inside" or "adjacent" }:
                return RegionCount(c);

            case { Type: "figure", State: "deployed" } when SupportsPublicCount(c):
                return UnitCount(c, "在场单位");

            case { Type: "token", State: "removed", Refs: { } refs }:
                // 不从暗面或尚未出现的物件推导总数。只列地面上能共同辨认的实例。
                if (!refs.All(r => VisibleToken(r, null)) || GoalTokens(refs, null) is not { } ids)
                    return null;
                return new("removed", $"已{BoardActions.TokenRemovalVerb(c.Reason)}",
                    refs.Distinct().Count(r => Removed(c, r)), c.MinCount ?? 1, "gte") { TokenIds = ids };

            case { Type: "figure", State: "wounded" } when AllHeroes(c):
                return HeroCount(c, "英雄负伤");

            case { Type: "retainedSuccesses", Target.Ref: { } key, Number: { } total, Op: { } op }
                when ObjectToken(key) is { FaceUp: true } token && VisibleToken(key, null):
                return new("retainedSuccesses", "累计成功", RetainedSuccesses(c, token.Id), total, op)
                    { TokenIds = [token.Id] };

            case { Type: "token", State: "checked", Refs: [var reference] } when result is not null
                && ObjectToken(reference) is { FaceUp: true } && ProgressFor(c, goal, result, null) is { } check:
                return new("checked", "通过检定", check.Done, check.Total, "gte");
            default:
                return null;
        }
    }

    private bool PublicCells(int[][] cells) => cells.Length > 0 &&
        cells.All(cell => PackageValidation.IsPlayableCell(board.Map, cell[0], cell[1]));

    private bool PublicFigure(FigureView figure) => StoryVisibility.CanSeeGroup(board, figure.GroupId, null)
        && StoryVisibility.CanSeeFigure(board, figure.Id, null);

    private ObjectiveCount? HeroCount(StoryCondition condition, string label)
    {
        if (!AllHeroes(condition) || FigureStateMatcher(condition) is not { } matches)
            return null;
        var heroes = board.Figures.Where(f => SelectsFigure(condition.Selector!, f) && matches(f))
            .DistinctBy(f => f.GroupId).ToArray();
        if (!heroes.All(PublicFigure) || !state.HeroGroups.All(id => StoryVisibility.CanSeeGroup(board, id, null)))
            return null;
        return new(condition.State!, label, heroes.Length, state.HeroGroups.Count, "gte")
            { FigureIds = heroes.Select(f => f.Id).ToArray() };
    }

    private ObjectiveCount? UnitCount(StoryCondition condition, string label)
    {
        if (FigureStateMatcher(condition) is not { } matches)
            return null;
        // 同一个底座压住多格也只选中一次。阵营、在场、跨界沿用任务本身的判法。
        var selector = condition.Selector!;
        var candidates = board.Figures.Where(f => SelectsFigure(selector, f)).ToArray();
        var figures = candidates.Where(matches).ToArray();
        var all = selector.Match == "all";
        if (all && candidates.Length == 0 || candidates.Any(f => (all || IsDeployed(f)) && !PublicFigure(f)))
            return null;
        return new(condition.State!, label, figures.Length, all ? candidates.Length : condition.Number!.Value,
            all ? "gte" : condition.Op!) { Seat = selector.Seat, FigureIds = figures.Select(f => f.Id).ToArray() };
    }

    private ObjectiveCount? RegionCount(StoryCondition condition)
    {
        if (!SupportsPublicCount(condition))
            return null;
        var region = condition.RegionId is { } id ? Regions.FirstOrDefault(r => r.Id == id) : null;
        if (condition.Refs is { } refs)
        {
            if (!refs.All(r => ObjectToken(r) is { FaceUp: true } token && VisibleToken(r, null)
                && StoryDeploymentCells.OnGround(board, token)))
                return null;
        }
        else if (region is null || region.PrivateLocation)
            return null;
        var cells = PositionCells(condition.RegionId, condition.Refs, condition.Within ?? 0)
            .Select(c => new[] { c.X, c.Y }).ToArray();
        if (!PublicCells(cells))
            return null;

        var count = AllHeroSelector(condition) ? HeroCount(condition, condition.State == "adjacent" ? "区域外相邻英雄" : "区内英雄")
            : UnitCount(condition, condition.Selector!.Heroes == true ? "区内健康英雄" : "区内单位");
        return count is null ? null : count with
            { RegionId = region?.Id, RegionLabel = region?.NameZh ?? region?.Name, Cells = cells };
    }
}

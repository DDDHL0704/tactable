using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Stories;

internal static class MissionInteractions
{
    internal static string ProgressId(string id) => $"mission:{id.Length}:{id}";

    private static StoryInteraction[] Rules(RoomState room, BoardState board) => board.Story is null ? []
        : room.Package.Scenarios.Single(scenario => scenario.Id == room.ScenarioId).Script?.Interactions ?? [];

    internal static StoryInteraction? PublicInteraction(RoomState room, BoardState board, string? id) =>
        id is null ? null : Rules(room, board).FirstOrDefault(rule => rule.Id == id && rule.PublicWhileHidden);

    public static bool PaysOnSelection(RoomState room, BoardState board) =>
        ActionEngine.CurrentFigure(board) is { } actor && TokenEntryCosts.Active(room, board, actor)
            .Any(item => item.Definition.EntryCost!.Attribute is not null)
        || Rules(room, board).Any(rule => rule.MovementPointCost is not null || rule.FirstFreePerActivation
            || rule.Check?.ThreatResponse is not null || rule.Check?.StrainBonus is not null);

    public static bool HasMovementCosts(RoomState room, BoardState board) =>
        Rules(room, board).Any(rule => rule.MovementPointCost is not null);

    public static bool HasFreeInteractions(RoomState room, BoardState board) =>
        Rules(room, board).Any(rule => rule.MovementPointCost == 0 || rule.FirstFreePerActivation);

    public static IEnumerable<StoryInteraction> For(RoomState room, BoardState board, string kind, string? reference,
        string? tokenId = null) => Rules(room, board).Where(rule => rule.Target.Kind == kind
            && (rule.Target.DefId is { } defId
                ? kind == "token" && board.Tokens.Any(token => token.Id == tokenId && token.FaceUp && token.DefId == defId)
                : reference is not null && (rule.Target.Ref == reference || rule.Target.Refs?.Contains(reference) == true)));

    public static IEnumerable<StoryInteraction> ForFigure(RoomState room, BoardState board, FigureView figure) =>
        Rules(room, board).Where(rule => rule.Target.Kind == "figure"
            && (rule.Target.Figure is { } selector
                ? Matches(board, room.Package, figure, selector)
                : FigureRef(board, figure) is { } reference && rule.Target.Ref == reference));

    /// <summary>
    /// 任务会不会理会和这枚标记的互动。剧本没写互动规则，剧情和任务效果也都不等它，互动了什么都不会发生。
    /// 看不到正面的标记只按整个任务判断，名单不能漏出哪一枚是空的。
    /// </summary>
    public static bool Responds(RoomState room, BoardState board, TokenView token, bool knowsFace, string seat)
    {
        var script = room.Package.Scenarios.Single(scenario => scenario.Id == room.ScenarioId).Script;
        var reference = TokenRef(board, token.Id);
        if (!knowsFace && Rules(room, board).Any(rule => rule.Target.Kind == "token"))
            return true;
        return (script?.Events ?? []).Select(item => item.When).Concat((script?.Results ?? []).Select(item => item.When))
                .Any(when => Awaits(when, token, reference, knowsFace, seat))
            || room.Package.Effects?.Any(effect =>
                (effect.Source.Kind == "scenario" && effect.Source.Ref == room.ScenarioId
                    || effect.Source.Kind == "mission" && effect.Source.Ref == room.MissionId)
                && (effect.Timing.Contains(RuleTiming.InteractBefore) || effect.Timing.Contains(RuleTiming.InteractAfter))
                && !Excludes(effect.Conditions, knowsFace ? reference : null, knowsFace)) == true;
    }

    private static bool Awaits(StoryCondition condition, TokenView token, string? reference, bool knowsFace, string seat) =>
        condition.Type is "all" or "any"
            ? condition.Conditions!.Any(item => Awaits(item, token, reference, knowsFace, seat))
            : condition is { Type: "token", State: "interacted", InteractionId: null }
                && (condition.Seat is null || condition.Seat == seat)
                && (!knowsFace || (condition.Refs is null || reference is not null && condition.Refs.Contains(reference))
                    && (condition.DefId is null || condition.DefId == token.DefId));

    // 只排除一眼就能看出不管这枚标记的条件：点了别的标记、等的是门或棋子、要有互动规则或检定结果。
    private static bool Excludes(ConditionExpr? condition, string? reference, bool knowsFace) => condition switch
    {
        { Type: "all", All: { } all } => all.Any(item => Excludes(item, reference, knowsFace)),
        { Type: "any", Any: { } any } => any.All(item => Excludes(item, reference, knowsFace)),
        { Type: "compare", Ref: "interact.ruleId" or "interact.testSuccesses" } => true,
        { Type: "compare", Ref: "interact.targetKind", Operator: "eq", Value: { } kind } => kind.ToString() != "token",
        { Type: "compare", Ref: "interact.targetRef", Operator: "eq" or "in", Value: { } value } => knowsFace
            && !(value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().Any(item => item.ToString() == reference)
                : value.ToString() == reference),
        _ => false
    };

    public static string? TokenRef(BoardState board, string id) => board.Story?.Tokens.GetValueOrDefault(id)?.Ref;

    public static string? FigureRef(BoardState board, FigureView figure) =>
        board.Story?.Groups.FirstOrDefault(group => group.Value == figure.GroupId).Key;

    public static bool Matches(BoardState board, PackageDef package, FigureView figure, StoryInteractionFigure? selector,
        bool allowHero = false) => selector is null
        || (selector.Seat is null || selector.Seat == MissionAffiliation.Seat(package, figure))
        && (selector.GroupRef is null || board.Story?.Groups.GetValueOrDefault(selector.GroupRef) == figure.GroupId)
        && (selector.ReservationIds is null || board.Story is { } story && selector.ReservationIds.Any(id =>
            story.DeploymentReservations.GetValueOrDefault(id)?.Contains(figure.GroupId) == true))
        && (selector.UnitDefId is null || selector.UnitDefId == figure.UnitDefId)
        && (selector.Hero is null || selector.Hero == IsHero(board, figure.GroupId) || allowHero && selector.Hero == true)
        && (selector.Wounded is null || selector.Wounded == figure.IsWounded)
        && (selector.Small is null || selector.Small == (figure.W == 1 && figure.H == 1))
        && (selector.Incapacitated is null || selector.Incapacitated == figure.IsIncapacitated)
        && (selector.Carries is null || CarriesAny(board, figure, selector.Carries))
        && (selector.CarriesNoneOf is null || !CarriesAny(board, figure, selector.CarriesNoneOf))
        && (selector.MarkerCount is null || MatchesMarkerCount(figure, selector.MarkerCount))
        && (selector.Tags is null || selector.Tags.All(EffectRuntime.FigureTags(package, figure).Contains))
        && (selector.TagsAny is null || selector.TagsAny.Any(EffectRuntime.FigureTags(package, figure).Contains));

    private static bool MatchesMarkerCount(FigureView figure, StoryInteractionMarkerCount condition)
    {
        var count = InstanceMarkers.Count(figure.Markers, condition.MarkerId);
        return count >= (condition.Min ?? 0) && count <= (condition.Max ?? int.MaxValue);
    }

    private static bool CarriesAny(BoardState board, FigureView figure, string[] references) =>
        board.Interaction.Carriers.Any(carried => carried.Value == figure.Id
            && TokenRef(board, carried.Key) is { } reference && references.Contains(reference));

    private static bool IsHero(BoardState board, string groupId) => board.Story?.HeroGroups.Contains(groupId) == true
        || board.Groups.Find(group => group.Id == groupId)?.HeroId is not null;

    public static bool IsOnBoard(FigureView figure) => !figure.Defeated && !figure.IsWithdrawn
        && figure.X is not null && figure.Y is not null;

    public static IEnumerable<string> RegionIds(RoomState room, BoardState board) =>
        Rules(room, board).Where(rule => rule.Target.Kind == "region").Select(rule => rule.Target.Ref!).Distinct();

    public static StoryRegion? Region(RoomState room, BoardState board, string id) =>
        StoryDeploymentCells.ResolveRegions(StoryDeploymentCells.CurrentStage(room, board), board)
            .SingleOrDefault(region => region.Id == id);

    public static bool ActorOccupiesRegion(RoomState room, BoardState board, FigureView actor, string regionId)
    {
        var region = StoryDeploymentCells.CurrentStage(room, board)?.Regions?.SingleOrDefault(item => item.Id == regionId);
        return region is not null && StoryMapReveal.IsVisible(region, board.Story)
            && BoardActions.OccupiedCells(board, actor).Any(cell =>
            region.Cells.Any(position => cell.X == position[0] && cell.Y == position[1]));
    }

    public static bool Allows(RoomState room, BoardState board, BoardGeometry geometry, FigureView actor, IReadOnlyList<Cell> cells,
        StoryInteraction rule, bool allowHero = false)
    {
        var actorAllowed = rule.Actors is { } actors
            ? actors.Any(selector => Matches(board, room.Package, actor, selector, allowHero))
            : Matches(board, room.Package, actor, rule.Actor, allowHero);
        if (!actorAllowed
            || rule.RequireSameSpace && !BoardActions.OccupiedCells(board, actor).Any(cells.Contains)
            || rule.When is { } when && !StoryEngine.MatchesBoard(room, board, when))
            return false;
        // 相邻排除同格，范围 1 则包含同格。
        if (rule.NoAdjacent is { } adjacent && board.Figures.Any(figure =>
            IsOnBoard(figure) && Matches(board, room.Package, figure, adjacent)
            && cells.Any(cell => geometry.IsAdjacent(MeasureTarget.At(cell), MeasureTarget.ForFigure(figure.Id)))))
            return false;
        if (rule.NoNearby is not { } nearby)
            return true;
        return !board.Figures.Any(figure => IsOnBoard(figure) && Matches(board, room.Package, figure, nearby.Figure)
            && cells.Any(cell => geometry.IsWithin(MeasureTarget.At(cell), MeasureTarget.ForFigure(figure.Id), nearby.Distance)));
    }
}

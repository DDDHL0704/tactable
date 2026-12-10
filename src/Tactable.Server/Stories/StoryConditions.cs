using Tactable.Geometry;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    private bool Matches(StoryCondition condition, string? timing, bool manual = false, bool includeSignals = true) => condition.Type switch
    {
        "all" => condition.Conditions!.All(item => Matches(item, timing, manual, includeSignals)),
        "any" => condition.Conditions!.Any(item => Matches(item, timing, manual, includeSignals)),
        "not" => !Matches(condition.Condition!, timing, manual, includeSignals),
        "round" => includeSignals && timing == RoundTiming(condition.Timing)
            && (condition.Rounds?.Contains(board.Round) ?? true),
        "timing" => includeSignals && timing == condition.Timing,
        "door" => MatchDoor(condition, includeSignals),
        "token" => MatchToken(condition, includeSignals),
        "figure" => MatchFigures(condition, includeSignals),
        "tracker" => board.Trackers.Find(item => item.Id == condition.Id) is { } tracker
            && Compare(tracker.Value, condition.Op, condition.Number),
        "objectDamage" => MatchObjectDamage(condition),
        "event" => condition.Timing == "now" ? includeSignals && TriggeredThisBatch(condition.EventId!)
            : state.LastTriggered.TryGetValue(condition.EventId!, out var round) && (condition.Timing != "thisRound" || round == board.Round),
        "result" => state.ResultId == condition.ResultId,
        "storybook" => state.StorybookId == condition.StorybookId,
        "mapStage" => state.MapStageId == condition.StageId,
        "manual" => manual,
        _ => false
    };

    private static string RoundTiming(string? timing) => timing switch
    {
        "start" => RuleTiming.RoundStart,
        "statusStart" => RuleTiming.RoundStatus,
        "end" => RuleTiming.RoundEnd,
        _ => throw new InvalidOperationException("未知剧本回合时点")
    };

    private bool MatchDoor(StoryCondition condition, bool includeSignals)
    {
        var doors = Doors.Where(door => condition.DoorId is null || condition.DoorId == door.Id);
        if (condition.DoorId is { } edgeId && !Doors.Any(door => door.EdgeIds.Contains(edgeId))
            && !doors.Any() && CurrentStage.Map.Edges.Any(edge => edge.Id == edgeId && edge.Kind == "door"))
            doors = [new(edgeId, [edgeId])];
        return condition.State switch
        {
            "opened" => includeSignals && doors.Any(door => opened.Contains(door.Id)
                && (condition.Count is null || firstOpenCounts.TryGetValue(door.Id, out var count) && count == condition.Count.Value)),
            "open" => doors.Any(door => DoorOpen(door, board)),
            "closed" => doors.Any(door => !DoorOpen(door, board) && DoorExists(door, board)),
            "removed" => doors.Any(door => !DoorExists(door, board)),
            _ => false
        };
    }

    private bool MatchObjectDamage(StoryCondition condition)
    {
        int? health;
        int damage;
        if (condition.Target is { Kind: "token", Ref: { } reference })
        {
            var token = ObjectToken(reference);
            health = token?.Health;
            damage = token?.Damage ?? 0;
        }
        else
        {
            var door = DoorObjects.Find(board, Doors, condition.Target!.DoorId!);
            var current = door is null ? null : board.DoorObjects.GetValueOrDefault(door.Id);
            health = current?.Health;
            damage = current?.Damage ?? 0;
        }
        return health is not null && Compare(damage, condition.Op, condition.UsesHealth ? health : condition.Number);
    }

    private static bool Compare(int actual, string? op, int? expected) => op switch
    {
        "eq" => actual == expected,
        "gte" => actual >= expected,
        "lte" => actual <= expected,
        _ => false
    };

    private readonly Dictionary<string, int> firstOpenCounts = [];
    private void Opened(string id)
    {
        opened.Add(id);
        if (state.OpenedDoors.Add(id))
            firstOpenCounts.Add(id, state.OpenedDoors.Count);
    }

    private static bool DoorExists(StoryDoor door, BoardState map) =>
        door.EdgeIds.Any(id => map.Map.Edges.Any(edge => edge.Id == id && edge.Kind == "door"));

    private static bool DoorOpen(StoryDoor door, BoardState map) =>
        door.EdgeIds.All(id => map.Map.Edges.Any(edge => edge.Id == id && edge.Kind == "door" && edge.Open));

    private bool MatchToken(StoryCondition condition, bool includeSignals) =>
        condition.Refs!.Distinct().Count(reference => condition.State switch
        {
            "interacted" => includeSignals && interacted is not null && state.Tokens.GetValueOrDefault(interacted)?.Ref == reference
                && (condition.Seat is null || condition.Seat == interactionSeat),
            "pickedUp" => includeSignals && pickedUp is not null && state.Tokens.GetValueOrDefault(pickedUp)?.Ref == reference
                && (condition.Seat is null || condition.Seat == interactionSeat)
                && (condition.Selector is null || board.Figures.Any(figure =>
                    figure.Id == interactingFigureId && SelectsFigure(condition.Selector, figure))),
            "carried" => (condition.ByActor != true || includeSignals) && MatchesCarrier(reference, condition),
            "flipped" => includeSignals && flipped.Any(item => state.Tokens.GetValueOrDefault(item.Key)?.Ref == reference
                && (condition.Seat is null || condition.Seat == item.Value)),
            "removed" => state.RemovedTokens.TryGetValue(reference, out var removal)
                && (condition.Reason is null || condition.Reason == removal.Reason)
                && (condition.Seat is null || condition.Seat == removal.Seat),
            "present" => board.Tokens.Any(token => state.Tokens.GetValueOrDefault(token.Id)?.Ref == reference),
            "faceUp" => board.Tokens.Any(token => token.FaceUp && state.Tokens.GetValueOrDefault(token.Id)?.Ref == reference),
            _ => false
        }) >= (condition.MinCount ?? 1);

    private bool MatchFigures(StoryCondition condition, bool includeSignals)
    {
        var selector = condition.Selector!;
        var figures = board.Figures.Where(figure => SelectsFigure(selector, figure));
        var region = Regions.FirstOrDefault(item => item.Id == condition.RegionId);
        bool Match(FigureView figure) => condition.State switch
        {
            "deployed" => IsDeployed(figure),
            "defeated" => figure.Defeated,
            "wounded" => figure.IsWounded || figure.IsWithdrawn,
            "withdrawn" => figure.IsWithdrawn,
            "inside" => region is not null && InRegion(figure, region),
            "entered" => region is not null && includeSignals && EnteredRegion(figure, region),
            "interacted" => includeSignals && interacted == figure.Id
                && (condition.Seat is null || condition.Seat == interactionSeat),
            _ => false
        };
        if (selector is { Heroes: true, Match: "all" } && condition.State == "wounded")
        {
            // 移除部署组只是桌面操作。全体负伤仍以开场登记的英雄为准。
            return state.HeroGroups.Count > 0
                && state.HeroGroups.IsSubsetOf(figures.Where(Match).Select(figure => figure.GroupId));
        }
        return selector.Match == "all" ? figures.Any() && figures.All(Match) : figures.Any(Match);
    }

    private bool MatchesCarrier(string reference, StoryCondition condition)
    {
        var token = ObjectToken(reference);
        if (token is null || !board.Interaction.Carriers.TryGetValue(token.Id, out var carrierId))
            return false;
        var carrier = board.Figures.Find(figure => figure.Id == carrierId);
        if (carrier is null || !IsDeployed(carrier)
            || condition.Seat is not null && condition.Seat != carrier.Owner
            || condition.ByActor == true && carrierId != interactingFigureId
            || condition.Selector is { } selector && !SelectsFigure(selector, carrier))
            return false;
        if (condition.RegionId is { } regionId
            && (Regions.FirstOrDefault(region => region.Id == regionId) is not { } region || !InRegion(carrier, region)))
            return false;
        if (condition.Nearby is not { } nearby)
            return true;

        var geometry = TableGeometry.For(board, room.Package);
        return board.Figures.Any(figure => figure.Id != carrierId && IsDeployed(figure)
            && MissionInteractions.Matches(board, figure, nearby.Figure)
            && geometry.Distance(MeasureTarget.ForFigure(carrierId), MeasureTarget.ForFigure(figure.Id))
                is { } distance && distance <= nearby.Distance);
    }

    private bool SelectsFigure(FigureSelector selector, FigureView figure) => selector switch
    {
        { GroupRef: { } groupRef } => state.Groups.GetValueOrDefault(groupRef) == figure.GroupId
            && (selector.Index is null || board.Groups.Find(group => group.Id == figure.GroupId)
                ?.FigureIds.ElementAtOrDefault(selector.Index.Value - 1) == figure.Id),
        { Heroes: true } => state.HeroGroups.Contains(figure.GroupId),
        _ => selector.UnitDefId == figure.UnitDefId && (selector.Seat is null || selector.Seat == figure.Owner)
    };

    private bool EnteredRegion(FigureView figure, StoryRegion region)
    {
        if (batch?.RegionMovement is { } movement && movement.MapId == board.Map.Id && movement.FigureId == figure.Id)
        {
            bool Contains(Cell anchor) => region.Cells.Any(cell =>
                cell[0] >= anchor.X && cell[0] < anchor.X + figure.W
                && cell[1] >= anchor.Y && cell[1] < anchor.Y + figure.H);

            var inside = Contains(movement.Start);
            foreach (var step in movement.Steps)
            {
                var next = Contains(step);
                if (!inside && next)
                    return true;
                inside = next;
            }
        }
        return previousFigures is not null && InRegion(figure, region)
            && !InRegion(previousFigures.FirstOrDefault(item => item.Id == figure.Id), region);
    }

    private static bool IsDeployed(FigureView figure) => figure.X is not null && figure.Y is not null
        && !figure.Defeated && !figure.IsWithdrawn;

    private static bool InRegion(FigureView? figure, StoryRegion region) =>
        figure is not null && IsDeployed(figure) && region.Cells.Any(cell =>
            cell[0] >= figure.X && cell[0] < (long)figure.X!.Value + figure.W
            && cell[1] >= figure.Y && cell[1] < (long)figure.Y!.Value + figure.H);
}

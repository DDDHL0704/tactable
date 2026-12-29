using Tactable.Geometry;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    internal static bool MatchesBoard(RoomState room, BoardState board, StoryCondition condition) =>
        new StoryEngine(room, board, room.Seq).Matches(condition, null, includeSignals: false);

    private bool Matches(StoryCondition condition, string? timing, bool manual = false, bool includeSignals = true) => condition.Type switch
    {
        "all" => condition.Conditions!.All(item => Matches(item, timing, manual, includeSignals)),
        "any" => condition.Conditions!.Any(item => Matches(item, timing, manual, includeSignals)),
        "not" => !Matches(condition.Condition!, timing, manual, includeSignals),
        "round" => includeSignals && timing == RoundTiming(condition.Timing)
            && MatchRound(condition),
        "timing" => includeSignals && timing == condition.Timing,
        "moveAction" => includeSignals && timing == RuleTiming.AfterAction && moveGrant is { } grant
            && (condition.Seat is null || grant.Seat == condition.Seat),
        "storySignal" => includeSignals && timing == StoryBatch.SignalTiming
            && storySignal?.Id == condition.Id,
        "door" => MatchDoor(condition, includeSignals),
        "region" => condition.State == "revealed" && condition.RegionId is { } regionId
            && state.RevealedRegions.Contains(regionId),
        "token" => MatchToken(condition, includeSignals),
        "occupied" => Occupied(condition),
        "figure" => MatchFigures(condition, timing, includeSignals),
        "compareFigureCounts" => Compare(FigureCount(condition.Left!), condition.Op, FigureCount(condition.Right!)),
        "tracker" => board.Trackers.Any(item => item.Id == condition.Id)
            && Compare(EffectRuntime.TrackerValue(board, condition.Id!), condition.Op, condition.Number),
        // 结算只认当前实例上尚未用掉的进度，后续检定可能已将它清空。
        "retainedSuccesses" => ObjectToken(condition.Target!.Ref!) is { } token
            && Compare(RetainedSuccesses(condition, token.Id), condition.Op, condition.Number),
        "objectDamage" => MatchObjectDamage(condition),
        "figureDamage" => MatchFigureDamage(condition),
        "event" => condition.Timing == "now" ? includeSignals && TriggeredThisBatch(condition.EventId!, timing)
            : state.LastTriggered.TryGetValue(condition.EventId!, out var round) && (condition.Timing != "thisRound" || round == board.Round),
        "result" => state.ResultId == condition.ResultId,
        "storybook" => state.StorybookId == condition.StorybookId,
        "offsetClear" => OffsetClear(condition.EventId!),
        "mapStage" => state.MapStageId == condition.StageId,
        "manual" => manual,
        _ => false
    };

    private bool MatchRound(StoryCondition condition)
    {
        if (condition.RoundOffset is not { } offset)
            return condition.Rounds?.Contains(board.Round) ?? true;

        return state.LastTriggered.TryGetValue(condition.EventId!, out var eventRound)
            && board.Round - (long)eventRound == offset;
    }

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
            && !doors.Any() && CurrentStage.Map.Edges.Any(edge => edge.Id == edgeId && edge.Kind == "door")
            && !StoryMapReveal.HiddenEdges(CurrentStage, state.RevealedRegions).Contains(edgeId))
            doors = [new(edgeId, [edgeId])];
        return condition.State switch
        {
            "opened" => includeSignals && doors.Any(door => opened.Contains(door.Id)
                && (condition.Count is null || firstOpenCounts.TryGetValue(door.Id, out var count) && count == condition.Count.Value)),
            "interacted" => includeSignals && interactedDoorId is not null
                && (condition.DoorId is null || condition.DoorId == interactedDoorId),
            "open" => doors.Any(door => DoorOpen(door, board)),
            "closed" => doors.Any(door => !DoorOpen(door, board) && DoorExists(door, board)),
            "removed" => doors.Any(door => !DoorExists(door, board)),
            _ => false
        };
    }

    private bool MatchFigureDamage(StoryCondition condition)
    {
        var selector = condition.Selector!;
        var figures = board.Figures.Where(figure => SelectsFigure(selector, figure));
        bool MatchesDamage(FigureView figure) => Compare(figure.Damage, condition.Op, condition.Number);
        return selector.Match == "all"
            ? figures.Any() && figures.All(MatchesDamage)
            : figures.Any(MatchesDamage);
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

    private static bool Compare(long actual, string? op, long? expected) => op switch
    {
        "eq" => actual == expected,
        "gt" => actual > expected,
        "gte" => actual >= expected,
        "lt" => actual < expected,
        "lte" => actual <= expected,
        _ => false
    };

    private readonly Dictionary<string, int> firstOpenCounts = [];
    internal void Opened(string id)
    {
        opened.Add(id);
        if (state.OpenedDoors.Add(id))
            firstOpenCounts.Add(id, state.OpenedDoors.Count);
    }

    private static bool DoorExists(StoryDoor door, BoardState map) =>
        !DoorObjects.Replaced(map, door)
        && door.EdgeIds.Any(id => map.Map.Edges.Any(edge => edge.Id == id && edge.Kind == "door"));

    private static bool DoorOpen(StoryDoor door, BoardState map) =>
        !DoorObjects.Replaced(map, door)
        && door.EdgeIds.All(id => map.Map.Edges.Any(edge => edge.Id == id && edge.Kind == "door" && edge.Open));

    private int RetainedSuccesses(StoryCondition condition, string tokenId) =>
        board.Interaction.RetainedSuccesses.GetValueOrDefault(tokenId)
            ?.GetValueOrDefault(MissionInteractions.ProgressId(condition.Id!)) ?? 0;

    private bool Removed(StoryCondition condition, string reference) =>
        state.RemovedTokens.TryGetValue(reference, out var removal)
        && (condition.Reason is null || condition.Reason == removal.Reason)
        && (condition.Seat is null || condition.Seat == removal.Seat);

    private bool MatchToken(StoryCondition condition, bool includeSignals)
    {
        if (condition.InteractionId is { } rule && rule != TokenInteractionId)
            return false;
        if (condition.State == "entered")
        {
            if (!includeSignals || tokenSteps.Count == 0)
                return false;
            var region = PositionCells(condition.RegionId, null, 0);
            return condition.Refs!.Distinct().Count(reference => tokenSteps.Any(step =>
                step.Ref == reference && !region.Contains(step.From) && region.Contains(step.To))) >= (condition.MinCount ?? 1);
        }
        if (condition.State == "inside")
        {
            var cells = PositionCells(condition.RegionId, null, 0);
            bool Inside(TokenView? token) => token is not null
                && !board.Interaction.Carriers.ContainsKey(token.Id)
                && cells.Contains(new(token.X, token.Y));

            var count = condition.Refs is { } refs
                ? refs.Distinct().Count(reference => Inside(ObjectToken(reference)))
                : board.Tokens.Count(token => token.DefId == condition.DefId && Inside(token));
            return count >= (condition.MinCount ?? 1);
        }

        if (condition.State == "adjacent")
        {
            var geometry = TableGeometry.For(board, room.Package);
            var targets = GroundTokens(condition.AdjacentToRefs!)
                .Select(token => TableGeometry.TokenEndpoint(room, board, token)).ToArray();
            var count = GroundTokens(condition.Refs!).Count(token =>
            {
                var source = TableGeometry.TokenEndpoint(room, board, token);
                return targets.Any(target => geometry.IsAdjacent(source, target));
            });
            return count >= (condition.MinCount ?? 1);
        }

        if (condition.State == "checked")
            return includeSignals && tokenCheck is { } check
                && condition.Refs!.Contains(state.Tokens.GetValueOrDefault(check.TokenId)?.Ref)
                && (condition.Seat is null || condition.Seat == check.Seat)
                && (condition.Passed is null || condition.Passed == check.Passed)
                && (condition.Selector is null || board.Figures.Any(figure =>
                    figure.Id == check.FigureId && SelectsFigure(condition.Selector, figure)));

        // 动态标记按定义筛选，检定进度仍由互动入口按实例编号分别保存。
        if (condition.Refs is null)
            return board.Tokens.Count(token => token.DefId == condition.DefId && (condition.State switch
            {
                "present" => true,
                "faceUp" => token.FaceUp,
                "interacted" => includeSignals && token.Id == interacted
                    && (condition.Seat is null || condition.Seat == interactionSeat)
                    && (condition.Nearby is null || interactingFigureId is { } actorId && MatchNearby(actorId, condition.Nearby, true)),
                _ => false
            })) >= (condition.MinCount ?? 1);

        if (condition.State == "controlled")
        {
            var geometry = TableGeometry.For(board, room.Package);
            return condition.Refs.Distinct().Count(reference => ObjectToken(reference) is { } token
                && TableGeometry.TokenController(room, board, token, geometry) == condition.Seat!) >= (condition.MinCount ?? 1);
        }

        return condition.Refs.Distinct().Count(reference => condition.State switch
        {
            "interacted" => includeSignals && interacted is not null && state.Tokens.GetValueOrDefault(interacted)?.Ref == reference
                && (condition.Seat is null || condition.Seat == interactionSeat)
                && (condition.DefId is null || board.Tokens.Any(token => token.Id == interacted && token.DefId == condition.DefId))
                && (condition.Nearby is null || interactingFigureId is { } actorId && MatchNearby(actorId, condition.Nearby, true)),
            "pickedUp" => includeSignals && pickedUp is not null && state.Tokens.GetValueOrDefault(pickedUp)?.Ref == reference
                && (condition.Seat is null || condition.Seat == interactionSeat)
                && (condition.Selector is null || board.Figures.Any(figure =>
                    figure.Id == interactingFigureId && SelectsFigure(condition.Selector, figure))),
            "carried" => (condition.ByActor != true || includeSignals) && MatchesCarrier(reference, condition),
            "flipped" => includeSignals && flipped.Any(item => state.Tokens.GetValueOrDefault(item.Key)?.Ref == reference
                && (condition.Seat is null || condition.Seat == item.Value)
                && (condition.DefId is null || board.Tokens.Any(token => token.Id == item.Key && token.FaceUp && token.DefId == condition.DefId))),
            "removed" => Removed(condition, reference),
            "attached" => state.Groups.TryGetValue(condition.GroupRef!, out var groupId)
                && state.TokenGroupAttachments.Any(item => item.Value == groupId && state.Tokens[item.Key].Ref == reference),
            "present" => board.Tokens.Any(token => state.Tokens.GetValueOrDefault(token.Id)?.Ref == reference
                && (condition.DefId is null || token.DefId == condition.DefId)),
            "faceUp" => board.Tokens.Any(token => token.FaceUp && state.Tokens.GetValueOrDefault(token.Id)?.Ref == reference
                && (condition.DefId is null || token.DefId == condition.DefId)),
            _ => false
        }) >= (condition.MinCount ?? 1);
    }

    private bool MatchFigures(StoryCondition condition, string? timing, bool includeSignals)
    {
        var selector = condition.Selector!;
        if (!includeSignals && (condition.ByActor == true || condition.State is "entered" or "interacted"))
            return false;
        if (FigureStateMatcher(condition) is not { } match)
            return false;
        if (condition.ByActor == true)
        {
            // 时点信号提供本次行动的棋子。普通互动仍使用进行检定或互动的棋子。
            var actorId = timing switch
            {
                StoryBatch.SignalTiming => storySignal?.FigureId,
                RuleTiming.AfterAction when moveGrant is not null => moveGrant.FigureId,
                _ => tokenCheck?.FigureId ?? interactingFigureId
            };
            return actorId is not null
                && board.Figures.Find(figure => figure.Id == actorId) is { } actor
                && SelectsFigure(selector, actor) && match(actor);
        }
        var figures = board.Figures.Where(figure => SelectsFigure(selector, figure)).ToArray();
        if (selector is { Heroes: true, Match: "all", OnMap: false, WasDeployed: false, Wounded: null, CarryingRef: null, ClaimedRef: null }
            && (condition.State is "wounded" or "inside" or "evacuated" or "heroCardsReleased"
                || condition is { State: "adjacent", RegionId: not null }))
        {
            // 移除部署组只是桌面操作。全体条件仍以开场登记的英雄为准。
            return state.HeroGroups.Count > 0
                && state.HeroGroups.IsSubsetOf(figures.Where(match).Select(figure => figure.GroupId));
        }
        if (condition.Op is not null)
            return Compare(figures.Count(match), condition.Op, condition.Number);
        return selector.Match == "all" ? figures.Length > 0 && figures.All(match) : figures.Any(match);
    }

    private Func<FigureView, bool>? FigureStateMatcher(StoryCondition condition)
    {
        var cells = condition.State switch
        {
            "inside" or "entered" => PositionCells(condition.RegionId, condition.Refs, condition.Within ?? 0),
            "adjacent" when condition.RegionId is not null => PositionCells(condition.RegionId, null, 0),
            _ => []
        };
        if (condition.State is "inside" or "entered" && cells.Count == 0)
            return null;
        var adjacentTargets = condition.State == "adjacent" && condition.Refs is { } refs
            ? GroundTokens(refs).Select(token => TableGeometry.TokenEndpoint(room, board, token)).Distinct().ToArray()
            : [];
        var sightTargets = condition.State == "lineOfSight" && condition.Refs is { } sightRefs
            ? GroundTokens(sightRefs).Select(token => TableGeometry.ObjectSightEndpoint(room, board, token)).Distinct().ToArray()
            : [];
        var geometry = adjacentTargets.Length > 0 || sightTargets.Length > 0 || condition.State == "adjacent" && cells.Count > 0
            ? TableGeometry.For(board, room.Package) : null;
        bool AtPosition(FigureView? figure) => IsAtPosition(figure, cells);
        return figure => condition.State switch
        {
            "deployed" => IsDeployed(figure),
            "defeated" => figure.Defeated,
            "setAside" => board.Groups.Exists(group => group.Id == figure.GroupId && group.SetAside),
            "wounded" => figure.IsWounded || figure.IsWithdrawn,
            "withdrawn" => figure.IsWithdrawn,
            "evacuated" => state.EvacuatedFigures.Contains(figure.Id),
            "heroCardsReleased" => state.ReleasedHeroGroups.Contains(figure.GroupId),
            "inside" => AtPosition(figure)
                && (condition.Selector is not { Heroes: true, Match: "all" } || batch?.CanStopHere(figure) != false),
            "entered" => EnteredPosition(figure, AtPosition),
            "adjacent" when condition.RegionId is not null => geometry is not null && IsDeployed(figure)
                && !AtPosition(figure)
                && cells.Any(cell => geometry.IsAdjacent(MeasureTarget.ForFigure(figure.Id), MeasureTarget.At(cell))),
            "adjacent" => geometry is not null && IsDeployed(figure)
                && adjacentTargets.Any(target => geometry.IsAdjacent(target, MeasureTarget.ForFigure(figure.Id))),
            "lineOfSight" => geometry is not null && IsDeployed(figure)
                && sightTargets.Any(target => geometry.HasSight(target, MeasureTarget.ForFigure(figure.Id))),
            "interacted" => interacted == figure.Id
                && (condition.Seat is null || condition.Seat == interactionSeat),
            _ => false
        };
    }

    private bool MatchesCarrier(string reference, StoryCondition condition)
    {
        var token = ObjectToken(reference);
        if (token is null || !board.Interaction.Carriers.TryGetValue(token.Id, out var carrierId))
            return false;
        var carrier = board.Figures.Find(figure => figure.Id == carrierId);
        if (carrier is null || !IsDeployed(carrier)
            || condition.Seat is not null && condition.Seat != MissionAffiliation.Seat(room.Package, carrier)
            || condition.ByActor == true && carrierId != interactingFigureId
            || condition.Selector is { } selector && !SelectsFigure(selector, carrier))
            return false;
        if (condition.RegionId is { } regionId
            && (Regions.FirstOrDefault(region => region.Id == regionId) is not { } region || !BoardActions.OccupiedCells(board, carrier).Any(cell =>
                region.Cells.Any(position => cell.X == position[0] && cell.Y == position[1]))))
            return false;
        return condition.Nearby is not { } nearby || MatchNearby(carrierId, nearby, false);
    }

    private bool MatchNearby(string figureId, StoryInteractionNearby nearby, bool includeSelf)
    {
        var geometry = TableGeometry.For(board, room.Package);
        return board.Figures.Any(figure => IsDeployed(figure) && MissionInteractions.Matches(board, room.Package, figure, nearby.Figure)
            && (figure.Id == figureId
                ? includeSelf
                : geometry.IsWithin(MeasureTarget.ForFigure(figureId), MeasureTarget.ForFigure(figure.Id), nearby.Distance)));
    }

    private bool SelectsFigure(FigureSelector selector, FigureView figure)
    {
        if (selector.HeroRole is { } role && state.HeroRoles.GetValueOrDefault(role)?.FigureId != figure.Id
            || selector.OnMap && !IsDeployed(figure)
            || selector.WasDeployed && !state.DeployedFigures.Contains(figure.Id) && !IsDeployed(figure)
            || selector.Wounded is { } wounded && figure.IsWounded != wounded
            || selector.Mobile is { } mobile && EffectRuntime.IsMobile(board, figure) != mobile
            || selector.ClaimedRef is { } claimed && state.RemovedTokens.GetValueOrDefault(claimed)?.ClaimantFigureId != figure.Id
            || selector.CarryingRef is { } reference && !board.Tokens.Any(token =>
                state.Tokens.GetValueOrDefault(token.Id)?.Ref == reference
                && board.Interaction.Carriers.GetValueOrDefault(token.Id) == figure.Id))
            return false;

        return selector switch
        {
            { GroupRef: { } groupRef } => state.Groups.GetValueOrDefault(groupRef) == figure.GroupId
                && (selector.Index is null || board.Groups.Find(group => group.Id == figure.GroupId)
                    ?.FigureIds.ElementAtOrDefault(selector.Index.Value - 1) == figure.Id),
            { Heroes: true } => state.HeroGroups.Contains(figure.GroupId),
            _ => (selector.UnitDefId is null || selector.UnitDefId == figure.UnitDefId)
                && (selector.Seat is null || selector.Seat == MissionAffiliation.Seat(room.Package, figure))
        };
    }

    private IEnumerable<TokenView> GroundTokens(string[] refs) =>
        board.Tokens.Where(token => !board.Interaction.Carriers.ContainsKey(token.Id)
            && state.Tokens.GetValueOrDefault(token.Id)?.Ref is { } reference && refs.Contains(reference));

    // 占格不分阵营。带席位的 figure 条件仍只统计该方棋子。
    private bool Occupied(StoryCondition condition)
    {
        var cells = PositionCells(condition.RegionId, condition.Refs, 0);
        return board.Figures.Any(figure => IsAtPosition(figure, cells))
            || cells.Overlaps(TableGeometry.GroundCells(board, room.Package, def => def.CountsAsFigure) ?? []);
    }

    private HashSet<Cell> PositionCells(string? regionId, string[]? refs, int within)
    {
        var origins = refs is not null
            ? GroundTokens(refs).Select(token => new Cell(token.X, token.Y))
            : (Regions.FirstOrDefault(item => item.Id == regionId)?.Cells ?? [])
                .Select(cell => new Cell(cell[0], cell[1]));
        var cells = origins.ToHashSet();
        if (within == 0 || cells.Count == 0)
            return cells;
        cells.UnionWith(TableGeometry.For(board, room.Package).CellsWithin(cells.ToArray(), within));
        return cells;
    }

    // 从棋子完整底座按数格顺序查找。区域不可达时没有距离，不能当作无限远。
    private static int? DistanceToRegion(BoardGeometry geometry, FigureView figure, HashSet<Cell> cells) =>
        geometry.CellsByDistance(MeasureTarget.ForFigure(figure.Id))
            .Where(item => cells.Contains(item.Cell)).Select(item => (int?)item.Distance).FirstOrDefault();

    private bool IsAtPosition(FigureView? figure, HashSet<Cell> cells) => figure is not null && IsDeployed(figure)
        && BoardActions.OccupiedCells(board, figure).Any(cells.Contains);

    // 效果移动可以一次跨过整个区域。记第一次进入的格子，不能拿终点代替。
    private int? enteredStep;

    private bool EnteredPosition(FigureView figure, Func<FigureView?, bool> atPosition)
    {
        if (batch?.RegionMovement is { } movement && movement.MapId == board.Map.Id && movement.FigureId == figure.Id)
        {
            bool Contains(Cell anchor, MovementFootprint? footprint) => atPosition(figure with
            {
                X = anchor.X, Y = anchor.Y, W = footprint?.W ?? figure.W, H = footprint?.H ?? figure.H
            });

            var inside = Contains(movement.Start, movement.StartFootprint);
            for (var index = 0; index < movement.Steps.Length; index++)
            {
                var next = Contains(movement.Steps[index], movement.Footprints?[index]);
                if (!inside && next)
                {
                    if (StoryVisibility.CanSeeFigure(board, figure.Id, null))
                        enteredStep ??= index + 1;
                    return true;
                }
                inside = next;
            }
        }
        return previousFigures is not null && atPosition(figure)
            && !atPosition(previousFigures.FirstOrDefault(item => item.Id == figure.Id));
    }

    private static bool IsDeployed(FigureView figure) => figure.X is not null && figure.Y is not null
        && !figure.Defeated && !figure.IsWithdrawn;

}

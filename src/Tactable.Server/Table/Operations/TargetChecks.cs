using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    // 仅限单目标点查，正常投影和执行不生成诊断。
    private bool explainTarget;
    private TargetReason? interactionFailure;

    internal TargetReason? CheckTarget(FigureView actor, AttackTarget target, TargetReasonRequest request,
        bool explain = true)
    {
        explainTarget = explain;
        return request.Action switch
        {
            "attack" => AttackReason(actor, target, request.WeaponId),
            "interact" => InteractionReason(actor, target),
            _ => EffectRuntime.TargetFailure(room, seat, actor, target, request.EffectId, explain)
        };
    }

    private TargetReason? ActionFailure(FigureView actor, string kind)
    {
        var active = board.Activation!;
        if (ActionEngine.ActionReason(room, board, active, actor, kind) is null)
            return null;
        if (board.ActionState.BlockedActions.Contains(kind))
            return TargetReason.Ineligible;
        if (board.Effects.ActivationLimits.GetValueOrDefault(actor.Id)?.Limits?.TryGetValue(kind, out var max) == true
            && board.ActionState.ActionsByKind.GetValueOrDefault(kind) >= max)
            return new("used");
        if (kind == "attack" && ActionEngine.PaidAttackReason(room, board, actor) is not null)
            return board.ActionState.AttackActionUsed ? new("used") : TargetReason.Ineligible;
        return active.ActionsLeft == 0 || ActionEngine.UnrestrictedActions(board, active) <= 0
            && !board.ActionState.RestrictedActions.Contains(kind)
            ? TargetReason.Short("action", 0, 1) : TargetReason.Ineligible;
    }

    // 沿用实战的底座间距初筛。武器可选时取最大范围，有延伸效果则交给完整判定。
    internal Func<FigureView, int, bool>? MeleeFilter(FigureView actor, AttackTarget target, string? weaponId)
    {
        if (target.Kind != "figure"
            || EffectRuntime.HasTargetPreview(room, board, RuleTiming.AttackTargeting)
            || EffectRuntime.HasTargetPreview(room, board, RuleTiming.AttackTargetCheck, "extendAttackReach"))
            return null;
        var other = board.Figures.Single(f => f.Id == target.Id);
        var scenario = ScenarioAttack(actor);
        AttackDef[] attacks = scenario is null ? CarriedWeapons(actor).Where(w => weaponId is null || w.CardId == weaponId)
            .Select(w => w.Profile.Attack).ToArray() : [];
        if (attacks.Length == 0)
            attacks = [scenario?.Attack ?? AttackFace(actor).Attack];
        if (attacks.Any(a => a.Type != "melee"))
            return null;
        var reach = attacks.Max(a => a.Reach ?? 1);
        return (moved, steps) => !BeyondReach(moved, other, reach + steps);
    }

    private TargetReason? AttackReason(FigureView actor, AttackTarget target, string? weaponId)
    {
        if (target.Kind == "region" || FigureConditionHooks.AttackBlocked(room.Package, board, actor) is not null)
            return TargetReason.Ineligible;
        var action = ActionFailure(actor, "attack");
        if (action is { Code: not "action" })
            return action;
        if (target.Kind == "figure")
        {
            var other = board.Figures.Single(f => f.Id == target.Id);
            if (!IsHostileAttackTarget(actor, other) || !CanBeAttacked(other) || !FigureRules.CanBeTargeted(board, other))
                return TargetReason.Ineligible;
            if (Protector(actor, other.Id, visibleOnly: true) is { } guard)
                return new("protected", ProtectorId: guard.Id);
        }
        var profile = ScenarioAttack(actor);
        AttackWeapon[] weapons = profile is null ? CarriedWeapons(actor).ToArray() : [];
        if (weaponId is not null && !weapons.Any(w => w.CardId == weaponId))
            return TargetReason.Unavailable;
        if (action is not null)
            return action;
        // 换位复核直接走实战的单目标预检，不为最多 32 个格子重复收集遮挡。
        if (!explainTarget)
            return AttackOptions(actor, required: target, weaponSelector: weaponId).Targets.Length > 0
                ? null : TargetReason.Ineligible;

        var map = TableGeometry.For(board, room.Package, actor);
        if (weapons.Length == 0)
            return Assess(profile?.Attack ?? AttackFace(actor).Attack, null);
        TargetReason? first = null;
        foreach (var w in weapons.Where(w => weaponId is null || w.CardId == weaponId))
        {
            var failure = Assess(w.Profile.Attack, w);
            if (failure is null)
                return null;
            if (first is null || !first.PositionRelated && failure.PositionRelated)
                first = failure;
        }
        return first;

        TargetReason? Assess(AttackDef attack, AttackWeapon? weapon)
        {
            var candidate = AvailableAttackTargets(map, actor, attack, figuresOnly: profile?.Unarmed == true,
                weapon: weapon, previewSight: true, required: target).FirstOrDefault();
            if (candidate is null || !HasAttackDice(map, actor, attack, weapon, candidate, null))
                return TargetReason.Ineligible;
            if (candidate.Positions.Length != 0)
                return null;
            var sight = CurrentAttackSight(map, actor, attack, target, weapon, default);
            var reach = MeleeReachForTarget(map, actor, attack, target, weapon);
            if (target.Kind == "door")
            {
                var door = DoorObjects.Find(board, DoorObjects.Groups(room, board), target.Id)!;
                var measure = MeasureDoor(map, actor, door, attack.Type == "ranged", sight);
                return !measure.Los ? new("sight") : measure.Distance is { } d && attack.Type == "melee" && d > reach
                    ? DistanceIssue(d, reach, null) : TargetReason.Ineligible;
            }
            if (candidate.Reason is not (Targeting.OutOfSight or Targeting.NotAdjacent or Targeting.BeyondReach))
                return TargetReason.Ineligible;
            var from = MeasureTarget.ForFigure(actor.Id);
            var token = target.Kind == "token" ? board.Tokens.Find(t => t.Id == target.Id) : null;
            var to = token is null ? MeasureTarget.ForFigure(target.Id) : TableGeometry.ObjectSightEndpoint(room, board, token);
            var geometry = token is null ? map : TokenGeometry(map, actor, token);
            if (candidate.Reason != Targeting.OutOfSight && token is null)
            {
                var distance = geometry.Distance(from, to);
                if (distance is null && BlockingDoor(actor, from, to) is { } doorBlock)
                    return new("doorClosed", Blocker: doorBlock);
                if (BeyondReach(actor, board.Figures.Single(f => f.Id == target.Id), reach))
                    return DistanceIssue(distance, reach, null);
            }
            var obstacle = geometry.SightBlocker(from, to, sight.Origin, sight.IgnoreFigures, token is not null,
                sight.IgnoredFigureIds?.ToHashSet());
            var blocker = DescribeBlock(obstacle);
            if (candidate.Reason == Targeting.OutOfSight)
                return new(blocker?.Kind == "door" ? "doorClosed" : "sight", Blocker: blocker);
            return DistanceIssue(geometry.Distance(from, to), reach, blocker);
        }
    }

    internal TargetBlocker? BlockingDoor(FigureView actor, MeasureTarget from, MeasureTarget to)
    {
        // 没有可数的通路时，单独打开一扇门再量。隔着墙或另有绕路不能归因于这扇门。
        var groups = DoorObjects.Groups(room, board);
        var checkedIds = new HashSet<string>();
        foreach (var edge in board.Map.Edges.Where(e => e.Kind == "door" && !e.Open))
        {
            var door = groups.FirstOrDefault(g => g.EdgeIds.Contains(edge.Id)) ?? new StoryDoor(edge.Id, [edge.Id]);
            if (!checkedIds.Add(door.Id))
                continue;
            var copy = board with { };
            DoorObjects.Open(copy, door);
            if (TableGeometry.For(copy, room.Package, actor).Distance(from, to) is not null)
                return new("door", door.Id, null, null, edge.Id);
        }
        return null;
    }

    internal TargetBlocker? DescribeBlock(SightBlock? obstacle)
    {
        if (obstacle?.EdgeId is { } edge)
        {
            var door = board.Map.Edges.Any(e => e.Id == edge && e.Kind == "door" && !e.Open);
            var id = door ? DoorObjects.Groups(room, board).FirstOrDefault(d => d.EdgeIds.Contains(edge))?.Id ?? edge : null;
            return new(door ? "door" : "wall", id, null, null, edge);
        }
        return obstacle?.Cell is { } cell ? new(obstacle.FigureId is null ? "terrain" : "figure",
            obstacle.FigureId, cell.X, cell.Y, null) : null;
    }

    private static TargetReason DistanceIssue(int? distance, int range, TargetBlocker? blocker) =>
        new(blocker?.Kind == "door" ? "doorClosed" : distance is null && blocker is not null ? "sight" : "distance",
            distance, range, distance is { } d ? Math.Max(0, d - range) : null, Blocker: blocker);

    private TargetReason? InteractionReason(FigureView actor, AttackTarget target)
    {
        if (EffectRuntime.InteractionBlocked(room, board, actor) is not null)
            return TargetReason.Ineligible;
        var options = InteractionOptions(actor, [target], strict: false).ToArray();
        if (target.Kind == "token" && !SeesFace(target.Id))
        {
            // 暗面不能按真实费用、检定或牌面反查种类。只认明示可用的互动。
            return options.Any(o => MissionInteractions.PublicInteraction(room, board, o.Rule.MissionInteractionId) is not null
                && CanSelectInteraction(actor, o)) ? null : TargetReason.Ineligible;
        }
        if (options.Any(o => CanSelectInteraction(actor, o)))
            return null;
        if (options.Length == 0)
            return interactionFailure ?? TargetReason.Ineligible;
        return InteractionShortfall(actor, options[0]);
    }

    private TargetReason InteractionShortfall(FigureView actor, InteractionCandidate option)
    {
        var rule = option.Rule;
        var failure = rule.MovementPointCost is { } cost
            ? TargetReason.Short("movement", board.ActionState.MovementPoints, cost)
            : ActionFailure(actor, "interact") ?? TargetReason.Ineligible;
        return failure with { SourceLabel = rule.MissionInteractionId is not null ? rule.ActionLabel : null };
    }

    private void ExplainRange(BoardGeometry map, FigureView actor, InteractionTarget target, int range,
        InteractionRule? rule)
    {
        var origin = MeasureTarget.ForFigure(actor.Id);
        var end = target.TokenEndpoint ?? target.Cells.Select(c => MeasureTarget.At(c))
            .MinBy(c => map.Distance(origin, c) ?? int.MaxValue);
        var distance = map.Distance(origin, end);
        if (target.Kind == InteractionTargetKind.Door)
            distance++;
        if (range > 0 && target.Kind is InteractionTargetKind.Figure or InteractionTargetKind.Region)
            range = 1;
        var blocker = DescribeBlock(map.SightBlocker(origin, end, ignoreTargetOccupants: true));
        interactionFailure = DistanceIssue(distance, range, blocker) with
        {
            SourceLabel = rule?.MissionInteractionId is not null ? rule.ActionLabel : null
        };
    }
}

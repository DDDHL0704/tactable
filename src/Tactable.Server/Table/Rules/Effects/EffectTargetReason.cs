using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;

namespace Tactable.Server.Table.Rules.Effects;

internal static partial class EffectRuntime
{
    // 付过费的待选不能再按剩余行动校验，也不能建议玩家中途离开去走路。
    internal static TargetReasonView PendingTarget(RoomState room, string seat, long order, FigureView actor,
        PendingChoice choice, TargetReasonRequest request, AttackTarget target)
    {
        if (choice.Data?.Deserialize<EffectContinuation>(Database.Json) is not { } state
            || state.Trigger.Timing != RuleTiming.EffectActivate
            // 刷新后只认本次续答保存的能力。来源不可见时不能靠候选反查。
            || (request.EffectId is { } id ? state.Source.Id != id
                : choice.Source?.For(seat) is null || string.IsNullOrEmpty(state.Source.Id))
            || state.Source.Seat != seat || state.Steps.FirstOrDefault()?.Operation is not { Arguments: { } args } op
            || state.Awaiting is not ("choose" or "target") && !(op.Type == "chooseTargets"
                && state.Awaiting?.StartsWith("chooseTargets:", StringComparison.Ordinal) == true)
            || args.GetValueOrDefault(state.Awaiting == "choose" ? "source" : "target") is not { ValueKind: JsonValueKind.Object } data
            || data.Deserialize<TargetSpec>(Database.Json) is not { } spec)
            return new(order, false, TargetReason.Unavailable);
        // 逐个选人时，上一轮已选的编号已从本轮选项移除。
        if (target.Id != state.SkipOption && choice.Options.Any(o => o.Id == target.Id
            && (request.OptionId is null || request.OptionId == o.Id)))
            return new(order, true, null);
        return new(order, false, PositionFailure(room, seat, actor, target, state.Source, spec) ?? TargetReason.Ineligible);
    }

    private static TargetReason? PositionFailure(RoomState room, string seat, FigureView actor, AttackTarget target,
        ActiveEffect source, TargetSpec spec)
    {
        var board = room.Board;
        if (target.Kind != "figure" || spec.Anchor is not (null or "source.figure")
            || board.Figures.Find(f => f.Id == target.Id) is not { } figure || figure.Id == actor.Id
            || spec.Relation == "ally" && actor.Owner != figure.Owner
            || spec.Relation == "enemy" && actor.Owner == figure.Owner)
            return null;
        var map = TableGeometry.For(board, room.Package, actor);
        var from = MeasureTarget.ForFigure(actor.Id);
        var to = MeasureTarget.ForFigure(target.Id);
        spec = EffectExecution.WithAttachmentRange(room, board, source, spec);
        var actions = new BoardActions(room, board, seat, default);
        var limit = spec.Kind == "adjacent" ? 1 : spec.Range;
        if (limit.HasValue || spec.MinRange.HasValue)
        {
            if (map.Distance(from, to) is not { } distance)
                return actions.BlockingDoor(actor, from, to) is { } door
                    ? new("doorClosed", Blocker: door) : new("distance");
            if (limit is { } range && distance > range)
                return new("distance", distance, range, distance - range);
            if (spec.MinRange is { } minimum && distance < minimum)
                return new("distance", distance, minimum);
            // 瞭望格隔墙能数出一格，但不算相邻，也不能用一格范围选中。
            if (spec.Kind == "adjacent" && !map.IsAdjacent(from, to)
                || spec.Range == 1 && !map.IsWithin(from, to, 1))
                return new("distance");
        }
        if (spec.LineOfSight == true)
        {
            if (BlocksFigureSight(room, board, map, actor, figure))
                return new("sight");
            var sight = ObserverSight(room, board, map, actor, new AttackSight(IgnoreFigures: spec.IgnoreFigures == true), figure);
            if (!sight.CanSee(map, from, to))
            {
                var obstacle = actions.DescribeBlock(map.SightBlocker(from, to, sight.Origin, sight.IgnoreFigures,
                    ignoredFigures: sight.IgnoredFigureIds?.ToHashSet()));
                return new(obstacle?.Kind == "door" ? "doorClosed" : "sight", Blocker: obstacle);
            }
        }
        return null;
    }

    internal static TargetReason? TargetFailure(RoomState room, string seat, FigureView actor, AttackTarget target,
        string? id, bool explain)
    {
        var board = room.Board;
        var rules = new RuleBatchContext(room, board, seat, null, ProjectedHooks, new("target"), preview: true);
        var trigger = ActivationTrigger(rules, null);
        var effect = Discover(rules, trigger, offerActivated: true).FirstOrDefault(e => e.Id == id
            && e.Seat == seat && e.Definition.Mode == "activated" && (e.FigureId is null || e.FigureId == actor.Id));
        if (effect is null)
            return TargetReason.Unavailable;
        var def = effect.Definition;
        var label = !effect.Hidden && def.Source.Kind is "mission" or "scenario"
            && def.Visibility is null or "all" ? def.NameZh ?? def.Name : null;
        if (LimitReached(board, effect) || def.Cost?.CountsAsAttack == true
            && ActionEngine.PaidAttackReason(room, board, actor) is not null && board.ActionState.AttackActionUsed)
            return new("used", SourceLabel: label);
        var actions = EffectExecution.ActionCost(def.Cost);
        var available = Math.Max(0, ActionEngine.UnrestrictedActions(board, board.Activation!));
        if (available < actions)
            return TargetReason.Short("action", available, actions) with { SourceLabel = label };
        var points = def.Cost?.MovementPoints ?? (def.Cost?.ChooseMovementPoints == true ? 1 : 0);
        if (points > board.ActionState.MovementPoints)
            return TargetReason.Short("movement", board.ActionState.MovementPoints, points) with { SourceLabel = label };

        var (ids, disabled) = EffectExecution.OpeningTargets(rules, effect, trigger);
        var enabled = disabled is null && CanActivate(rules, effect, trigger, inserted: false);
        if (enabled && ids is not null && target.Kind == "figure" && ids.Contains(target.Id))
            return null;
        if (enabled && ids is null && def.Choices is not { Length: > 0 } && effect.FigureId == actor.Id)
        {
            var state = new EffectContinuation(effect, trigger, ReadWindow(rules, trigger))
            {
                Steps = [.. def.Operations.Select(op => new EffectStep(op, null))]
            };
            if (new EffectExecution(rules, state).LandingTargets(actor).Contains(target.Id))
                return null;
        }
        // 只解释发动前就看得到的目标。不能靠指定编号提前探查后续分支。
        if (!explain || target.Kind != "figure")
            return TargetReason.Ineligible;
        if (ids is not null && def.Operations is [{ Type: "choose", Arguments: { } args }, ..]
            && args.GetValueOrDefault("source") is { ValueKind: JsonValueKind.Object } source
            && source.Deserialize<TargetSpec>(Database.Json) is { ObjectKind: "figure" } spec
            && PositionFailure(room, seat, actor, target, effect, spec) is { } position)
        {
            // 去掉位置要求后仍不可选（如满血、没有共同目标），不能把原因说成距离不足。
            var state = new EffectContinuation(effect, trigger, ReadWindow(rules, trigger))
            {
                Steps = [.. def.Operations.Select(op => new EffectStep(op, null))]
            };
            if (new EffectExecution(rules, state).EligibleWithoutPosition(spec, target.Id))
                return position with { SourceLabel = label };
        }
        if (def.Operations is [{ Type: "extraAttack" } first, ..]
            && first.Arguments?.ContainsKey("attack") != true && first.Arguments?.ContainsKey("target") != true)
        {
            var reason = new BoardActions(room, board, seat, default).CheckTarget(actor, target, new(actor.Id, "attack", target));
            if (reason?.PositionRelated == true)
                return reason with { SourceLabel = label };
        }
        return TargetReason.Ineligible with { SourceLabel = label };
    }
}

internal sealed partial class EffectExecution
{
    internal bool EligibleWithoutPosition(TargetSpec spec, string id) =>
        ChooseTargetOptions(spec with
        {
            Kind = spec.Kind is "adjacent" or "range" ? "all" : spec.Kind,
            UseAttachmentRange = false, Range = null, MinRange = null, LineOfSight = null
        }, _ => true, Seat)
            .Any(option => option.Id == id);
}

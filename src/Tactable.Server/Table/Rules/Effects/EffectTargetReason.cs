using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;

namespace Tactable.Server.Table.Rules.Effects;

internal static partial class EffectRuntime
{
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

        var (ids, _) = EffectExecution.OpeningTargets(rules, effect, trigger);
        var enabled = CanActivate(rules, effect, trigger, inserted: false);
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
        if (ids is not null && def.Operations.FirstOrDefault()?.Arguments?.TryGetValue("source", out var source) == true
            && source.Deserialize<TargetSpec>(Database.Json) is { Relation: "ally" } spec
            && board.Figures.Any(f => f.Id == target.Id && f.Owner == actor.Owner))
        {
            var map = TableGeometry.For(board, room.Package, actor);
            var from = MeasureTarget.ForFigure(actor.Id);
            var to = MeasureTarget.ForFigure(target.Id);
            if (spec.Range is { } range && map.Distance(from, to) is { } distance && distance > range)
                return new("distance", distance, range, distance - range, SourceLabel: label);
            if (spec.LineOfSight == true && !map.HasSight(from, to))
            {
                var obstacle = new BoardActions(room, board, seat, default).DescribeBlock(map.SightBlocker(from, to));
                return new(obstacle?.Kind == "door" ? "doorClosed" : "sight", SourceLabel: label, Blocker: obstacle);
            }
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

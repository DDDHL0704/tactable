using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;

namespace Tactable.Server.Table.Rules.Effects;

internal static partial class EffectRuntime
{
    internal static LandingEffect[] LandingEffects(RoomState room, string seat, FigureView actor)
    {
        if (room.Package.Effects is not { Length: > 0 })
            return [];
        var rules = new RuleBatchContext(room, room.Board, seat, null, ProjectedHooks, new("landing"), preview: true);
        var trigger = ActivationTrigger(rules, null);
        var result = new List<LandingEffect>();
        foreach (var (effect, option) in ActivationButtons(rules, acting: true))
        {
            if (!option.Enabled || effect.Definition.Choices is { Length: > 0 } || effect.FigureId != actor.Id)
                continue;
            var state = new EffectContinuation(effect, trigger, ReadWindow(rules, trigger))
            {
                Steps = [.. effect.Definition.Operations.Select(op => new EffectStep(op, null))]
            };
            var targets = new EffectExecution(rules, state).LandingTargets(actor);
            if (targets.Length > 0)
                result.Add(new(option.Id, option.Label, targets));
        }
        return [.. result];
    }

    internal static string[] PendingLanding(RoomState room, string seat, FigureView actor, Cell cell, PendingChoice choice)
    {
        if (choice.Data is not { } data || !choice.Options.Any(o => o.Cell == cell))
            return [];
        var rules = new RuleBatchContext(room, room.Board, seat, null, ProjectedHooks, new("landing"), preview: true);
        if (choice.HandlerId == ChoiceHandlerId && data.Deserialize<EffectContinuation>(Database.Json) is
            { Awaiting: "destination" or "placementFootprint" } state && state.Source.FigureId == actor.Id)
            return new EffectExecution(rules, state).LandingTargets(actor, cell);
        if (choice.HandlerId == InsertedAction.HandlerId
            && data.Deserialize<InsertedAction>(Database.Json)?.AttackAfterMove(room, seat) is { } order
            && order.FigureId == actor.Id)
            return EffectExecution.At(rules, actor, new(cell, actor.W, actor.H), order);
        return [];
    }
}

internal sealed partial class EffectExecution
{
    // 只追到第一枪。掷骰、分支、改由别人选择等步骤不能靠预览替玩家决定。
    internal string[] LandingTargets(FigureView actor, Cell? selected = null)
    {
        if (state.Steps.Count == 0 || Seat != actor.Owner)
            return [];
        var step = Step;
        var here = MovementFootprint.Of(actor);
        IEnumerable<MovementFootprint> spots = [here];
        if (step.Operation.Type is "place" or "move")
        {
            if (TargetSpecFor("target")?.Kind != "self" || TargetSpecFor("destination")?.Kind == "random")
                return [];
            var next = state.Steps.Skip(1).FirstOrDefault();
            if (step.Operation.Type == "place")
            {
                if (Read<EffectOp[]>("onPlaced") is [var first, ..])
                    next = new(first, null);
                if (next is null)
                    return [];
                var placements = PlacementOptions(actor);
                spots = state.Selections.TryGetValue("destination", out var id)
                    ? placements.GetValueOrDefault(id) ?? [] : placements.Values.SelectMany(items => items);
            }
            else
            {
                if (next is null || ArgText("mode") == "push" || Arg("occupiedTarget").ValueKind != JsonValueKind.Undefined
                    || TargetSpecFor("destination") is not { Kind: "playerChoice", ObjectKind: "space" } destination)
                    return [];
                // 自愿移动受限时，实战会跳过移动，接下来的攻击仍从原格算。
                var mode = ArgText("mode");
                var canSkip = Read<bool>("optional") || mode == "voluntarySpaces";
                if (TargetCandidates(TargetSpecFor("target"), AllowsEffectMovement).Length > 0
                    && MovementBlock(actor, mode) is null)
                {
                    var moves = MovementDestinations(actor, mode);
                    spots = TargetCandidates(destination, t => moves.ContainsKey(t.Point.Cell))
                        .Select(t => here with { Cell = t.Point.Cell });
                    if (canSkip)
                        spots = spots.Append(here);
                }
                else if (!canSkip || RequiresMovementCandidate)
                    return [];
            }
            step = next;
        }

        if (step == Step && step.Operation.Type == "extraAttack" && TargetSpecFor("attacker")?.Kind == "self"
            && Arg("target").ValueKind != JsonValueKind.Undefined
            && TargetSpecFor("target") is { Kind: not "random" } target)
        {
            if (!TryGetExtraAttackDefinition(out var definition, out _))
                return [];
            var weapon = ResolveAttackWeapon(ArgText("weapon"));
            var excludedWeapon = Reference(ArgText("excludeWeaponRef"));
            var modifiers = AttackModifiersWithSource();
            return TargetCandidates(target, t => CanTargetExtraAttack(actor, t, definition, weapon,
                ArgText("attackType"), excludedWeapon, modifiers)).Select(t => t.Id).ToArray();
        }
        var order = new EffectExecution(rules, state with { Steps = [step] }).LandingOrder(actor);
        if (order is null)
            return [];
        if (order.ActionKind == "moveThenAttack")
            spots = spots.Concat(order.Reach(rules, actor).Select(m => here with { Cell = m.Cell }));
        // 合并各落点时，已经能打到的目标不再重复检查。能力本身排除的目标也始终排除。
        var excluded = new HashSet<string>(order.ExcludedTargets ?? []);
        var targets = new List<string>();
        foreach (var fit in spots.Distinct())
        {
            if (selected is not null && (fit.Cell != selected || fit.W != actor.W || fit.H != actor.H))
                continue;
            foreach (var id in At(rules, actor, fit, order, excluded))
                if (excluded.Add(id))
                    targets.Add(id);
        }
        return [.. targets];
    }

    private InsertedAction? LandingOrder(FigureView actor)
    {
        if (Step.Operation.Type == "insertAction" && ArgText("actionKind") is "attack" or "moveThenAttack"
            && TargetSpecFor("target")?.Kind == "self" && Arg("attackTarget").ValueKind == JsonValueKind.Undefined)
            return InsertedOrder(actor, Arg("points").ValueKind == JsonValueKind.Undefined ? null : Number("points", 1),
                null, Read<AttackDef>("attack"), null);
        if (Step.Operation.Type != "extraAttack" || TargetSpecFor("attacker")?.Kind != "self"
            || Arg("target").ValueKind != JsonValueKind.Undefined || ArgText("attackFrom") is not null
            || !TryGetExtraAttackDefinition(out var attack, out _))
            return null;
        return ExtraOrder(actor, null, attack, ResolveAttackWeapon(ArgText("weapon")), ArgText("attackType"),
            Reference(ArgText("excludeWeaponRef")), AttackModifiersWithSource());
    }

    internal static string[] At(RuleBatchContext rules, FigureView actor, MovementFootprint fit, InsertedAction order,
        IReadOnlySet<string>? excluded = null)
    {
        // 只有本次查询持有这份棋子列表。换掉原底座，避免旧位置遮住视线。
        var figures = rules.Board.Figures;
        var index = figures.IndexOf(actor);
        var placed = actor with { X = fit.Cell.X, Y = fit.Cell.Y, W = fit.W, H = fit.H };
        figures[index] = placed;
        var targets = order.AttackTargets(rules, placed, excluded);
        figures[index] = actor;
        return targets;
    }
}

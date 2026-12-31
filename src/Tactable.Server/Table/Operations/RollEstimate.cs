using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    private static readonly RuleHooks EstimateHooks = new();

    // 只替换当前骰卡和攻击状态，绝不消费原队列。已打出的牌可能仍在等待应用修正。
    private static RuleBatchContext? EstimateContext(RoomState room, BoardState board, RuleBatch pending, RollView roll, string viewer)
    {
        // 加成也可能按附近棋子或携带标记计数，先裁掉该席看不到的对象和正面。
        var current = room with { Board = board };
        var tokens = board.Story is null ? TokenFaces.View(current, viewer) : StoryVisibility.Tokens(current, viewer);
        var copy = board with
        {
            Rolls = [roll],
            Groups = board.Groups.Where(g => StoryVisibility.CanSeeGroup(board, g.Id, viewer)).ToList(),
            Figures = board.Figures.Where(f => StoryVisibility.CanSeeFigure(board, f.Id, viewer)).ToList(),
            Tokens = [.. tokens],
            Effects = board.Effects with { Marks = [.. board.Effects.Marks] }
        };
        var batch = new RuleBatch(pending.Id)
        {
            // 多个防护来源可能共享一次加成，预计也要按现有次数逐个核对。
            SharedAttackMarks = pending.SharedAttackMarks is { } marks ? [.. marks] : null,
            AttackChainUses = pending.AttackChainUses is { } uses ? [.. uses] : null
        };
        ActiveEffect[]? legacy = null;
        foreach (var output in pending.EffectOutputs)
        {
            if (output.TriggerKey != roll.Id && output.AttackId != roll.Id)
                continue;
            if (output.PublicRollValue is { } shared)
            {
                if (!shared && output.Seat != viewer)
                    continue;
            }
            else if (roll.Test is null && EffectOutput.IsRollValue(output.Type))
            {
                // 旧待选按未裁剪的原桌面核对。任何一项无法确认，双方都不做部分预计。
                legacy ??= ScheduledRollSources(current, pending, roll);
                if (!PublicLegacyValue(current, output, legacy))
                    return null;
            }
            else if (output.Source is { } source && source.For(viewer) is null)
                continue;
            batch.EffectOutputs.Add(output);
        }
        return new(room with { Board = copy }, copy, roll.Seat, null, EstimateHooks, batch, preview: true);
    }

    private static ActiveEffect[] ScheduledRollSources(RoomState room, RuleBatch pending, RollView roll)
    {
        var rules = new RuleBatchContext(room, room.Board, roll.Seat, null, EstimateHooks, new(pending.Id), preview: true);
        var data = JsonSerializer.SerializeToElement(ResumeAttack(rules).AttackWindow(), Database.Json);
        // 按当时排队的实例编号核对，不能拿后来出现的同名牌代替。只查来源，不重跑效果。
        var scheduled = pending.Scheduled.Where(k => k.TriggerKey == roll.Id && RuleTiming.IsAttackWindow(k.Timing)
            && k.EffectId.StartsWith(EffectRuntime.IdPrefix, StringComparison.Ordinal))
            .ToLookup(k => k.Timing, k => k.EffectId);
        return scheduled.SelectMany(group => EffectRuntime.Discover(rules, new(group.Key, roll.Id, data, roll.Seat),
                offerActivated: true).Where(source => group.Contains(source.Id)))
            .ToArray();
    }

    private static bool PublicLegacyValue(RoomState room, EffectOutput output, ActiveEffect[] sources)
    {
        if (output.Source is not { } source)
            return false;
        var board = room.Board;
        // 已打出的指令可能已离场，攻击只保留未被取消的公开指令实例。
        if (source.Shown.Kind == "card" && board.Attack!.Commands.Any(command => command.DefId == source.Shown.Id
            && command.FigureId == source.FigureId && command.Seat == output.Seat))
            return true;

        var matches = sources.Where(s => s.Seat == output.Seat && s.FigureId == source.FigureId
            && (source.Shown.Kind == "mission"
                ? s.Scope == RuleHookScope.Mission && source.Shown.Id == room.ScenarioId
                : s.Definition.Source.Kind == source.Shown.Kind && s.Definition.Source.Ref == source.Shown.Id));
        return matches.Any() && matches.All(s => s.PublicRollValue(board));
    }

    internal static RollView ProjectRoll(RoomState room, RuleBatch pending, RollView roll, string viewer)
    {
        if (roll.Test is not null)
            return EstimateTest(room, pending, roll, viewer);
        if (!roll.Automatic || room.Board.Attack is not { Position: not null } attack || roll.Id != attack.Id
            || roll.Steps is null || roll.Target is null || roll.Measure?.Distance is null || attack.Completion is not null)
            return roll;

        if (EstimateContext(room, room.Board, pending, roll, viewer) is not { } rules)
            return roll;
        var actions = ResumeAttack(rules);
        var projected = actions.EstimateAttack(rules, pending, viewer);
        var abilities = actions.SurgeAbilities(roll.Target!.Kind == "figure");
        var result = actions.ResolveAttack(projected, abilities, attack.Purchases);
        actions.UpdateAttackTally(projected, result, abilities);
        var estimate = actions.CurrentAttackRoll;
        // 待选期间不把预计写成已命中的结论。旧页面仍通过 steps 读取按当前骰面计算的小计。
        return roll with
        {
            Steps = estimate.Steps! with { BlockDice = estimate.Tally!.Block - estimate.Modifiers.Block },
            Estimate = estimate.Tally
        };
    }

    private RollView EstimateAttack(RuleBatchContext rules, RuleBatch pending, string viewer)
    {
        var roll = CurrentAttackRoll;
        var data = JsonSerializer.SerializeToElement(AttackWindow(), Database.Json);
        if (roll.Tally is null)
        {
            EffectRuntime.EstimateEffects(rules, pending, viewer, new(RuleTiming.AttackRoll, roll.Id, data, seat));
            if (room.Mode == "skirmish" && CurrentAttack.Position!.Target.Kind == "figure")
                EffectRuntime.EstimateEffects(rules, pending, viewer, new(RuleTiming.AttackBeforeModifiers, roll.Id, data, seat));
            ApplyAttackResultModifiers(rules);
            UpdateAttackRoll(RefreshResultConditions(rules, CurrentAttackRoll));
            EffectRuntime.EstimateEffects(rules, pending, viewer, new(RuleTiming.AttackBeforeSurges, roll.Id, data, seat));
        }
        ApplyAttackResultModifiers(rules);
        if (CurrentAttack.ClosedSurges is null)
            UpdateAttackRoll(RefreshResultConditions(rules, CurrentAttackRoll));
        // 攻防结算还可能减穿透或提高最低距离。保留当前选择，不替玩家花电。
        EffectRuntime.EstimateEffects(rules, pending, viewer, new(RuleTiming.DefenseResolve, roll.Id, data, seat));
        ApplyAttackResultModifiers(rules);
        EffectRuntime.EstimateEffects(rules, pending, viewer, new(RuleTiming.AttackResolve, roll.Id, data, seat));
        ApplyAttackResultModifiers(rules);
        return CurrentAttackRoll;
    }

    private static RollView EstimateTest(RoomState room, RuleBatch pending, RollView roll, string viewer)
    {
        var trigger = pending.Queue.FirstOrDefault(h => h.Trigger.Key == roll.Id
            && h.Trigger.Timing is RuleTiming.TestRoll or RuleTiming.TestResolve)?.Trigger;
        if (trigger is null && pending.Choice is { HandlerId: CheckStrainRerollChoice or CheckRerollDieChoice,
            RollId: var id, Data: { } data } && id == roll.Id)
        {
            var reroll = data.Deserialize<InteractionReroll>(Database.Json)!;
            trigger = new(RuleTiming.TestResolve, roll.Id, JsonSerializer.SerializeToElement(
                new InteractionTestTrigger(roll.Seat, roll.AttackerFigureId!, id, reroll.Selection, reroll.Candidate,
                    reroll.PriorRetained, roll.Test!.AutomaticSuccesses, reroll.Seed, 0, reroll.Action), Database.Json), roll.Seat);
        }
        if (trigger is null)
            return roll;
        if (EstimateContext(room, room.Board, pending, roll, viewer) is not { } rules)
            return roll;
        if (trigger.Timing == RuleTiming.TestRoll)
            EffectRuntime.EstimateEffects(rules, pending, viewer, trigger);
        EffectRuntime.EstimateEffects(rules, pending, viewer, trigger with { Timing = RuleTiming.TestResolve });
        var test = roll.Test!;
        var modifier = checked((test.SuccessModifier ?? 0) + TakeTestSuccessModifiers(rules, roll.Id));
        var actions = new BoardActions(rules.Room, rules.Board, roll.Seat, default);
        var rolled = roll.Dice.Sum(d => actions.Face(d).Surge);
        var total = InteractionEngine.TotalSuccesses(rolled, test.AutomaticSuccesses ?? 0, test.Penalty,
            test.PriorRetained ?? 0, modifier);
        return roll with { Test = test with { Rolled = rolled, Total = total, Passed = total >= test.Required, SuccessModifier = modifier } };
    }
}

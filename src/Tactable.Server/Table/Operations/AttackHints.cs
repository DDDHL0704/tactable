using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    private static bool BeforeSurges(EffectContinuation state) =>
        state.Trigger.Timing is RuleTiming.AttackRoll or RuleTiming.AttackBeforeModifiers or RuleTiming.AttackBeforeSurges;

    internal static int? ChoiceMaxDamage(RuleBatchContext rules, EffectContinuation state, string chooser) =>
        BeforeSurges(state) && state.Window.AttackId is { } id && rules.Board.Attack?.Id == id
            && rules.Board.Rolls.Find(r => r.Id == id) is { } roll
                ? CurrentMaxDamage(rules, chooser, roll) : null;

    internal static ChoiceOptionView WithAttackHint(RuleBatchContext rules, EffectContinuation state, ChoiceOptionView option)
    {
        if (rules.PreviewAttack is not null || rules.Board.Attack is not { Position: { } position } attack
            || state.Window.AttackId != attack.Id || rules.Board.Rolls.Find(r => r.Id == attack.Id) is not { } roll
            || !StoryVisibility.CanSeeRoll(rules.Board, roll, state.Source.Seat))
            return option;

        var early = BeforeSurges(state);
        if (!early && state.Trigger.Timing is not (RuleTiming.AttackResolve or RuleTiming.DefenseResolve))
            return option;

        if (early)
            option = option with { MaxDamage = CurrentMaxDamage(rules, state.Source.Seat, roll) };

        if (state.Source.Seat != attack.Seat)
            return option;
        var actions = new BoardActions(rules.Room, rules.Board, attack.Seat, default,
            attackSourceEffectId: attack.SourceEffectId);
        var operations = state.Source.Definition.Operations;
        bool Visible(AttackTarget target) => target.Kind switch
        {
            "figure" => StoryVisibility.CanSeeFigure(rules.Board, target.Id, attack.Seat),
            "token" => rules.Board.Tokens.Find(t => t.Id == target.Id) is { } token
                && TokenFaces.CanSee(rules.Room, rules.Board, token, attack.Seat),
            _ => true
        };
        if (Grants(operations, "addBlast"))
            option = option with { BlastTargets = actions.BlastTargets(position.Target, position.Cell, 1,
                doorCells: actions.BlastDoorCells(position.Target)).Where(Visible).ToArray() };
        if (Grants(operations, "addCleave"))
            option = option with { CleaveTargets = actions.CleaveCandidates().Select(c => c.Target).Where(Visible).ToArray() };
        return option;
    }

    // 只标能确定整项没有收益的情形。混合收益和可选分支留给玩家判断。
    private string? SurgeWarning(RuleBatchContext context, SurgeAbility ability, ActiveEffect? source, AttackResolution? next)
    {
        var attack = CurrentAttack;
        var effects = ability.Effects;
        var actor = board.Figures.Find(f => f.Id == attack.AttackerId);
        if (actor is null || context.HasExtraAttackHooks)
            return null;
        if (source is not null)
        {
            // 攻击后的脚本要等受伤、状态和响应结清，不能拿出手时的满血或状态判无效。
            if (source.Definition.Operations is not [var op] || source.Definition.Choices is { Length: > 0 }
                || source.Definition.Timing.Contains(RuleTiming.AttackSurgeAfter)
                || source.Definition.Cost is { Strain: not null } or { Damage: not null }
                || op.Arguments is not { } args)
                return null;
            if (op.Type == "addBlast")
                return BlastWarning();
            if (args.GetValueOrDefault("target") is not { ValueKind: JsonValueKind.Object } target)
                return null;
            var id = target.GetProperty("kind").GetString() switch
            {
                "self" => source.FigureId,
                "attacker" => actor.Id,
                "target" when attack.Position!.Target.Kind == "figure" => attack.Position.Target.Id,
                _ => null
            };
            if (board.Figures.Find(f => f.Id == id) is not { } figure || !StoryVisibility.CanSeeFigure(board, figure.Id, seat))
                return null;
            if (op.Type == "recover" && args.GetValueOrDefault("amount") is { ValueKind: JsonValueKind.Number } amount
                && Preview() is { } copy)
            {
                var resource = EffectRuntime.Text(args.GetValueOrDefault("resource"));
                var after = EffectExecution.ApplyRecovery(copy, figure, resource, amount.GetInt32(), source);
                return RecoveryWarning(figure, after, resource);
            }
            if (op.Type == "removeCondition" && Preview() is { } check)
            {
                var condition = EffectRuntime.Text(args.GetValueOrDefault("conditionId"));
                var category = EffectRuntime.Text(args.GetValueOrDefault("category"));
                if (condition is not null ? !FigureDamage.Conditions(check.Board, figure).Any(c => c.Id == condition)
                    : EffectExecution.RemovableConditions(check, figure, category).Length == 0)
                    return "没有可移除的状态";
            }
            return null;
        }
        if (effects.Blast > 0 && effects == new SurgeEffects(Blast: effects.Blast))
            return BlastWarning();
        if ((effects with { RecoverDamage = 0, RecoverStrain = 0 }) == new SurgeEffects()
            && (effects.RecoverDamage > 0 || effects.RecoverStrain > 0) && Preview() is { } preview)
        {
            var after = ApplyAttackRecovery(preview, actor, effects.RecoverDamage, effects.RecoverStrain);
            return RecoveryWarning(actor, after, effects.RecoverDamage == 0 ? "strain"
                : effects.RecoverStrain == 0 ? "damage" : "both");
        }
        return null;

        // 只在本席副本上用结算入口试恢复。英雄自带的恢复可溢出治伤，脚本则按资源类型决定。
        RuleBatchContext? Preview(bool blast = false)
        {
            var visible = board with
            {
                Zones = board.Zones.Select(z => z with
                {
                    Cards = z.Cards.Where(c => EffectExecution.IsCardIdentityVisible(z, c, seat)
                        && (c.AttachedToGroupId is null || StoryVisibility.CanSeeGroup(board, c.AttachedToGroupId, seat))).ToList()
                }).ToList()
            };
            var copy = EstimateContext(room, visible, context.PendingRules, CurrentAttackRoll, seat);
            return copy is null || EffectRuntime.MayRewardSpending(copy, blast) ? null : copy;
        }

        static string? RecoveryWarning(FigureView before, FigureView after, string? resource) =>
            before.Damage != after.Damage || before.Strain != after.Strain ? null : resource switch
            {
                "damage" when before.Damage == 0 => "没有可恢复的伤害",
                "strain" when before.Strain == 0 => "没有可恢复的疲劳",
                "both" or "strainThenDamage" when before.Strain == 0 && before.Damage == 0 => "没有可恢复的伤害或疲劳",
                _ => null
            };

        string? BlastWarning()
        {
            var pos = attack.Position!;
            var doors = BlastDoorCells(pos.Target);
            // 暗面只看公开位置，不能因有无生命、地形或防护而改变按钮顺序。
            if (board.Tokens.Any(t => !t.FaceUp && (board.Story is null || StoryVisibility.CanSeeToken(board.Story, t.Id, seat))
                && (doors is not null ? doors.Contains(new(t.X, t.Y)) : pos.Cell is { } cell
                    && Math.Abs(t.X - cell.X) <= 1 && Math.Abs(t.Y - cell.Y) <= 1)))
                return null;
            var targets = BlastTargets(pos.Target, pos.Cell, 1, doorCells: doors).ToArray();
            if (targets.Any(t => t.Kind != "figure" || !board.Figures.Any(f => f.Id == t.Id && f.Owner == seat))
                || Preview(blast: true) is not { } copy)
                return null;
            if (EffectRuntime.MayRewardBlast(copy, targets.Length != 0))
                return null;
            if (EffectRuntime.HasBlastConversion(copy))
            {
                // 转伤读取的是本项买下后的累计值，不是按钮上的增量。
                if (next?.Outcome?.Blast is not { } blast)
                    return null;
                copy.Board.Attack = attack with { Purchases = [.. attack.Purchases, ability.Id],
                    RemainingBlast = blast.DamagePerTarget };
                var branch = ResumeAttack(copy);
                branch.UpdateAttackTally(branch.CurrentAttackRoll, next, branch.SurgeAbilities(pos.Target.Kind == "figure"));
                if (EffectRuntime.CanConvertBlast(copy, branch.AttackWindow()))
                    return null;
            }
            return targets.Length == 0 ? "无人会被波及" : "只会波及友军";
        }
    }

    private static int? CurrentMaxDamage(RuleBatchContext rules, string chooser, RollView roll)
    {
        if (roll.Target is null || roll.Measure?.Distance is null
            || rules.PreviewAttack is not null || rules.Board.Attack is not { Position: not null } attack
            || !StoryVisibility.CanSeeRoll(rules.Board, roll, chooser)
            || rules.Board.Figures.Find(f => f.Id == attack.AttackerId) is not { } attacker)
            return null;

        // 脚本可改变电费用、转换图标或追加伤害，不能拿只枚举印刷电能力的结果当作上限。
        if (!EffectRuntime.CanBoundSurges(rules.Room.Package) || attack.DamageReplacement is not null)
            return null;
        if (EstimateContext(rules.Room, rules.Board, rules.PendingRules, roll, chooser) is not { } copy)
            return null;
        var actions = ResumeAttack(copy);
        roll = actions.EstimateAttack(copy, rules.PendingRules, chooser);
        actions.ApplyGrantedSurges(copy);
        attack = actions.CurrentAttack;
        var need = RequiredDistance(attack, actions.CurrentAttackDefinition(attacker).Type);
        var face = roll.Dice.Aggregate(new DieFace(0, 0, 0, 0, 0, 0, null),
            (sum, die) => AttackForecast.Add(sum, actions.Face(die), die.Pool == "attack"));
        var m = roll.Modifiers;
        var abilities = actions.SurgesPrevented() ? [] : actions.SurgeAbilities(roll.Target!.Kind == "figure");
        var forecast = new AttackForecast(new(m.Damage, m.Surge, m.Accuracy, m.Block, m.Evade,
            actions.EffectivePierce(m), m.Dodge), need, attack.ForcedMiss || !attack.TargetStillLegal, abilities);
        return forecast.Best(face).Damage;
    }

    // 有些能力先花标记，再按实际花费决定是否附加关键词。
    private static bool Grants(EffectOp[] operations, string type) => operations.Any(op => op.Type == type
        || op.Type == "if" && op.Arguments!.TryGetValue("then", out var branch)
            && Grants(branch.Deserialize<EffectOp[]>(Database.Json)!, type));
}

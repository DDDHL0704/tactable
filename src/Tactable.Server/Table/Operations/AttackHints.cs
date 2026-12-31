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
    private string? SurgeWarning(SurgeEffects effects, ActiveEffect? source)
    {
        var attack = CurrentAttack;
        var actor = board.Figures.Find(f => f.Id == attack.AttackerId);
        if (actor is null)
            return null;
        if (source is not null)
        {
            if (source.Definition.Operations is not [var op] || source.Definition.Choices is { Length: > 0 })
                return null;
            if (op.Type == "addBlast")
                return BlastWarning();
            if (op.Arguments is not { } args || args.GetValueOrDefault("target") is not { ValueKind: JsonValueKind.Object } target)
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
            if (op.Type == "recover")
                return EffectRuntime.Text(args.GetValueOrDefault("resource")) switch
                {
                    "damage" when figure.Damage == 0 => "没有可恢复的伤害",
                    "strain" when figure.Strain == 0 => "没有可恢复的疲劳",
                    "strainThenDamage" when figure.Strain == 0 && figure.Damage == 0 => "没有可恢复的伤害或疲劳",
                    _ => null
                };
            if (op.Type == "removeCondition")
            {
                var condition = EffectRuntime.Text(args.GetValueOrDefault("conditionId"));
                var category = EffectRuntime.Text(args.GetValueOrDefault("category"));
                if (!FigureDamage.Conditions(board, figure).Any(c => (condition is null || condition == c.Id)
                    && (category is null || room.Package.Conditions.Any(d => d.Id == c.Id && d.Category == category))))
                    return "没有可移除的状态";
            }
            return null;
        }
        if (effects.Blast > 0 && effects == new SurgeEffects(Blast: effects.Blast))
            return BlastWarning();
        if ((effects with { RecoverDamage = 0, RecoverStrain = 0 }) == new SurgeEffects()
            && (effects.RecoverDamage == 0 || actor.Damage == 0) && (effects.RecoverStrain == 0 || actor.Strain == 0))
            return (effects.RecoverDamage, effects.RecoverStrain) switch
            {
                (> 0, 0) => "没有可恢复的伤害",
                (0, > 0) => "没有可恢复的疲劳",
                (> 0, > 0) => "没有可恢复的伤害或疲劳",
                _ => null
            };
        return null;

        string? BlastWarning()
        {
            var pos = attack.Position!;
            var targets = BlastTargets(pos.Target, pos.Cell, 1, doorCells: BlastDoorCells(pos.Target))
                .Where(t => t.Kind != "token" || board.Tokens.Find(token => token.Id == t.Id) is { } token
                    && TokenFaces.CanSee(room, board, token, seat)).ToArray();
            if (targets.Length == 0)
                return "无人会被波及";
            return targets.All(t => t.Kind == "figure" && board.Figures.Any(f => f.Id == t.Id && f.Owner == seat))
                ? "只会波及友军" : null;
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

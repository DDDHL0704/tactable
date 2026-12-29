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

    private static int? CurrentMaxDamage(RuleBatchContext rules, string chooser, RollView roll)
    {
        if (rules.PreviewAttack is not null || rules.Board.Attack is not { Position: not null } attack
            || !StoryVisibility.CanSeeRoll(rules.Board, roll, chooser)
            || rules.Board.Figures.Find(f => f.Id == attack.AttackerId) is not { } attacker)
            return null;

        // 预览注册电时只替换副本的 Attack，不能提前固定正式购买清单。
        var actions = new BoardActions(rules.Room, rules.Board with { }, attack.Seat, default,
            attackSourceEffectId: attack.SourceEffectId);
        var need = RequiredDistance(attack, actions.CurrentAttackDefinition(attacker).Type);
        var face = roll.Dice.Aggregate(new DieFace(0, 0, 0, 0, 0, 0, null),
            (sum, die) => AttackForecast.Add(sum, actions.Face(die), die.Pool == "attack"));
        var budget = Math.Max(0, face.Surge + roll.Modifiers.Surge);
        var forecast = actions.BuildForecast(rules, roll, actions.SurgesPrevented(), budget, need,
            chooser != attack.Seat, out _);
        return forecast.Best(face).Damage;
    }

    // 有些能力先花标记，再按实际花费决定是否附加关键词。
    private static bool Grants(EffectOp[] operations, string type) => operations.Any(op => op.Type == type
        || op.Type == "if" && op.Arguments!.TryGetValue("then", out var branch)
            && Grants(branch.Deserialize<EffectOp[]>(Database.Json)!, type));
}

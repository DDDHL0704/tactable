using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    private RollView CurrentAttackRoll => board.Rolls.Single(roll => roll.Id == CurrentAttack.Id);

    private void UpdateAttackRoll(RollView roll) =>
        board.Rolls[board.Rolls.FindIndex(existing => existing.Id == roll.Id)] = roll;

    private void OfferReroll(RuleBatchContext rules)
    {
        var roll = CurrentAttackRoll;
        var available = roll.Dice.Select((die, index) => (die, index))
            .Where(item => item.die.Pool == "attack" && !item.die.Rerolled).ToArray();
        if (CurrentAttack.Rerolls == 0 || available.Length == 0)
        {
            OfferSurge(rules);
            return;
        }

        rules.Ask(seat, RerollChoice, $"还可重掷 {CurrentAttack.Rerolls} 次，请选择一颗攻击骰",
            [.. available.Select(item => Option(item.index, $"第 {item.index + 1} 颗，{DiceText([item.die])}")),
                new(Pass, "结束重掷")], RerollChoice);
    }

    private void ResolveReroll(RuleBatchContext rules, string option)
    {
        if (option == Pass)
        {
            OfferSurge(rules);
            return;
        }

        var roll = CurrentAttackRoll;
        var index = ChoiceIndex(option);
        var die = roll.Dice[index];
        if (die.Rerolled || die.Pool != "attack" || CurrentAttack.Rerolls <= 0)
            throw new OperationError("这颗骰不能再重掷");

        // 重启后从同一个种子跳过已用的随机数。原骰面始终由已保存的 RollView 提供。
        var random = new Random(CurrentAttack.Seed);
        for (var used = 0; used < roll.Dice.Length + roll.Dice.Count(candidate => candidate.Rerolled); used++)
            random.Next();
        var rerolled = CastAttackDie(die.DieId, die.Pool, random) with { Rerolled = true };
        var dice = roll.Dice.ToArray();
        dice[index] = rerolled;
        UpdateAttackRoll(roll with { Dice = dice });
        board.Attack = CurrentAttack with { Rerolls = CurrentAttack.Rerolls - 1 };
        rules.Log(RerollChoice, $"重掷 {roll.Label} 的第 {index + 1} 颗骰，{DiceText([die])} → {DiceText([rerolled])}",
            roll.TargetAudience);
        OfferReroll(rules);
    }

    private void OfferSurge(RuleBatchContext rules)
    {
        var roll = CurrentAttackRoll;
        var attacker = board.Figures.Single(figure => figure.Id == CurrentAttack.AttackerId);
        var abilities = SurgeAbilities(AttackFace(attacker).Surges, roll.Target!.Kind == "figure");
        var resolution = ResolveAttack(roll, abilities, CurrentAttack.Purchases);
        UpdateAttackRoll(WithAttackTally(roll, resolution, abilities));
        var options = resolution.Options.Where(option => option.CanSelect).ToArray();
        if (options.Length == 0)
        {
            OfferCleave(rules, resolution);
            return;
        }

        var definitions = AttackFace(attacker).Surges;
        rules.Ask(seat, SurgeChoice, $"剩余 {resolution.Surges.Remaining} 点涌动，请选择花法",
            [.. options.Select(option =>
            {
                var ability = option.Ability;
                var next = ResolveAttack(roll, abilities, [.. CurrentAttack.Purchases, ability.Id]);
                var definition = definitions[ChoiceIndex(ability.Id)];
                var text = definition.TextZh ?? definition.Text ?? $"效果 {ChoiceIndex(ability.Id) + 1}";
                return new ChoiceOptionView(ability.Id, $"花 {ability.Cost} 点，{text}，{next.SummaryZh}，剩余 {next.Surges.Remaining} 点涌动");
            }), new(Pass, "结束花费")], SurgeChoice);
    }

    private void ResolveSurge(RuleBatchContext rules, string option)
    {
        if (option == Pass)
        {
            OfferCleave(rules, FinalAttackResolution());
            return;
        }

        board.Attack = CurrentAttack with { Purchases = [.. CurrentAttack.Purchases, option] };
        OfferSurge(rules);
    }

    private AttackResolution FinalAttackResolution()
    {
        var roll = CurrentAttackRoll;
        var attacker = board.Figures.Single(figure => figure.Id == roll.AttackerFigureId);
        return ResolveAttack(roll, SurgeAbilities(AttackFace(attacker).Surges, roll.Target!.Kind == "figure"), CurrentAttack.Purchases);
    }

    private static SurgeAbility[] SurgeAbilities(SurgeDef[] definitions, bool figureTarget) =>
        definitions.Select((definition, index) => new SurgeAbility(
            index.ToString(System.Globalization.CultureInfo.InvariantCulture), definition.Cost,
            new(definition.Damage, definition.Pierce, definition.Accuracy,
                definition.Condition is { } condition && (figureTarget || definition.ConditionOnAttacker)
                    ? new(condition, definition.ConditionOnAttacker ? AttackConditionTarget.Attacker : AttackConditionTarget.Defender) : null,
                definition.RecoverDamage, definition.RecoverStrain, definition.Blast, definition.Cleave)))
            .Where(ability => ability.Effects != new SurgeEffects()).ToArray();

    private AttackResolution ResolveAttack(RollView roll, SurgeAbility[] abilities, string[] purchases)
    {
        var modifiers = roll.Modifiers;
        var measure = roll.Measure!;
        var result = AttackResolver.Resolve(roll.Dice.Where(die => die.Pool == "attack").Select(Face).ToArray(),
            roll.Dice.Where(die => die.Pool == "defense").Select(Face).ToArray(),
            new(modifiers.Damage, modifiers.Surge, modifiers.Accuracy, modifiers.Block, modifiers.Evade, modifiers.Pierce),
            abilities, purchases, measure.Distance!.Value, measure.Ranged);
        if (result.Rejection is { } rejection)
            throw new OperationError(rejection.Reason);
        return result;
    }

    private RollView WithAttackTally(RollView roll, AttackResolution resolution, SurgeAbility[] abilities)
    {
        var effects = abilities.Where(ability => CurrentAttack.Purchases.Contains(ability.Id)).Select(ability => ability.Effects).ToArray();
        var attack = roll.Dice.Where(die => die.Pool == "attack").Select(Face).ToArray();
        var defense = roll.Dice.Where(die => die.Pool == "defense").Select(Face).ToArray();
        var modifiers = roll.Modifiers;
        var outcome = resolution.Outcome!;
        return roll with
        {
            Modifiers = modifiers with { SurgeSpent = resolution.Surges.Spent },
            Tally = new(checked(attack.Sum(face => face.Damage) + modifiers.Damage + effects.Sum(effect => effect.Damage)),
                resolution.Surges.Total, outcome.Accuracy, checked(defense.Sum(face => face.Block) + modifiers.Block),
                checked(defense.Sum(face => face.Evade) + modifiers.Evade), defense.Sum(face => face.Dodge),
                resolution.Surges.Remaining, outcome.Damage, outcome.Hit)
        };
    }

    private void OfferCleave(RuleBatchContext rules, AttackResolution resolution)
    {
        if (resolution.Outcome!.Cleave is null)
        {
            FinishAttack(rules, resolution, null);
            return;
        }

        var attacker = board.Figures.Single(figure => figure.Id == CurrentAttack.AttackerId);
        var attack = AttackFace(attacker).Attack;
        var geometry = TableGeometry.For(board, room.Package.Settings?.Geometry);
        var candidates = AvailableAttackTargets(geometry, attacker, attack, CurrentAttack.Position!.Target)
            .Where(candidate => candidate.Positions.Length > 0).ToArray();
        if (candidates.Length <= 1)
        {
            FinishAttack(rules, resolution, candidates.FirstOrDefault()?.Target);
            return;
        }

        board.Attack = CurrentAttack with { Candidates = candidates };
        rules.Ask(seat, CleaveChoice, "请选择顺劈目标",
            [.. candidates.Select((candidate, index) => Option(index, candidate.Label)), new(Pass, "跳过顺劈")], CleaveChoice);
    }

    private void ResolveCleave(RuleBatchContext rules, string option) =>
        FinishAttack(rules, FinalAttackResolution(), option == Pass ? null : CurrentAttack.Candidates[ChoiceIndex(option)].Target);
}

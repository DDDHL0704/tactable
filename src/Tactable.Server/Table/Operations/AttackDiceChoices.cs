using System.Globalization;
using Tactable.Server.Content;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    private const string AttackDiceChoiceKind = "attack.dice";
    private const string RemoveAttackDieChoice = "attack.removeDie";

    private void OfferAttackDie(RuleBatchContext rules, AttackDiceChoice choice)
    {
        var chosenDice = CurrentAttack.ChosenDice;
        var choices = choice.Limits.Where(limit => chosenDice.Count(id => id == limit.Key) < limit.Value)
            .Select(limit => Definition(limit.Key))
            .Where(die => choice.MaxPerColor is not { } maxPerColor
                || chosenDice.Count(id => string.Equals(Definition(id).Color, die.Color,
                    StringComparison.OrdinalIgnoreCase)) < maxPerColor)
            .Select(die => new ChoiceOptionView(die.Id, ContentName.Display(die.Name, die.NameZh))).ToArray();
        if (choices.Length == 1)
        {
            // 只剩一种骰时可以一次补齐。内容校验保证剩余容量足够。
            var remaining = choice.Count - CurrentAttack.ChosenDice.Length;
            board.Attack = CurrentAttack with
            {
                ChosenDice = [.. CurrentAttack.ChosenDice, .. Enumerable.Repeat(choices[0].Id, remaining)]
            };
            PrepareAttackDice(rules);
            return;
        }

        rules.Ask(seat, AttackDiceChoiceKind, $"请选择第 {CurrentAttack.ChosenDice.Length + 1} / {choice.Count} 颗攻击骰",
            choices, AttackDiceChoiceKind);
    }

    private void ChooseAttackDie(RuleBatchContext rules, string die)
    {
        board.Attack = CurrentAttack with { ChosenDice = [.. CurrentAttack.ChosenDice, die] };
        PrepareAttackDice(rules);
    }

    private void OfferAttackDieRemoval(RuleBatchContext rules, List<string> attackDice)
    {
        var options = attackDice.Select((id, index) =>
        {
            var die = Definition(id);
            return new ChoiceOptionView(index.ToString(CultureInfo.InvariantCulture),
                $"第 {index + 1} 颗，{ContentName.Display(die.Name, die.NameZh)}");
        }).ToArray();
        rules.Ask(seat, "effect", "请选择要移除的攻击骰", options, RemoveAttackDieChoice);
    }

    private void ChooseAttackDieRemoval(RuleBatchContext rules, string option)
    {
        board.Attack = CurrentAttack with { RemovedAttackDieIndex = ChoiceIndex(option) };
        RollAttack(rules);
    }
}

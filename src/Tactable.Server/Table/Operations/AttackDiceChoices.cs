using System.Globalization;
using Tactable.Server.Content;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    internal const string AttackDiceChoiceKind = "attack.dice";
    private const string RemoveAttackDieChoice = "attack.removeDie";

    private string? AttackDieError(AttackDiceChoice choice, string[] chosen, string? id)
    {
        if (chosen.Length >= choice.Count)
            return $"本次只能选 {choice.Count} 颗攻击骰";
        if (id is null || !choice.Limits.TryGetValue(id, out var limit))
            return "请选择本次可用的攻击骰";
        if (choice.MaxPerColor is { } max)
        {
            var color = Definition(id).Color;
            if (chosen.Count(other => string.Equals(Definition(other).Color, color, StringComparison.OrdinalIgnoreCase)) >= max)
                return $"同一颜色最多选 {max} 颗";
        }
        return chosen.Count(other => other == id) >= limit ? $"这种攻击骰最多选 {limit} 颗" : null;
    }

    internal string InvalidAttackDie(string? id, int? index = null)
    {
        var choice = CurrentAttackDefinition(RequireAttacker(CurrentAttack.AttackerId, true)).DiceChoice;
        if (choice is null)
            return "本次攻击不用选骰";
        var chosen = CurrentAttack.ChosenDice;
        return AttackDieError(choice, index is { } i ? chosen[..i] : chosen, id) ?? "请选择合法的攻击骰";
    }

    private void OfferAttackDie(RuleBatchContext rules, AttackDiceChoice choice)
    {
        var choices = choice.Limits.Keys.Where(id => AttackDieError(choice, CurrentAttack.ChosenDice, id) is null)
            .Select(Definition)
            .Select(die => new ChoiceOptionView(die.Id, ContentName.Display(die.Name, die.NameZh)) { DieId = die.Id }).ToArray();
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
                $"第 {index + 1} 颗，{ContentName.Display(die.Name, die.NameZh)}") { DieId = id };
        }).ToArray();
        rules.Ask(seat, "effect", "请选择要移除的攻击骰", options, RemoveAttackDieChoice);
    }

    private void ChooseAttackDieRemoval(RuleBatchContext rules, string option)
    {
        board.Attack = CurrentAttack with { RemovedAttackDieIndex = ChoiceIndex(option) };
        RollAttack(rules);
    }
}

using System.Text.Json;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    private void ApplyAttackDicePool(RuleBatchContext rules, List<string> attack, List<string> defense)
    {
        var outputs = TakeAttackOutputs(rules, "addDie", "removeDie", "replaceDie");
        foreach (var output in outputs)
        {
            var args = output.Arguments;
            var dice = args["pool"].GetString() switch
            {
                "attack" => attack,
                "defense" => defense,
                _ => null
            };
            if (dice is null)
                continue;

            switch (output.Type)
            {
                case "addDie":
                    var count = args["count"].GetInt32();
                    CheckDiceCount(checked(attack.Count + defense.Count + count));
                    dice.AddRange(Enumerable.Repeat(args["die"].GetString()!, count));
                    break;
                case "removeDie":
                    var selector = args.GetValueOrDefault("selector");
                    var remaining = args["count"].GetInt32();
                    for (var i = 0; i < dice.Count && remaining > 0;)
                    {
                        if (selector.ValueKind == JsonValueKind.String && dice[i] != selector.GetString())
                        {
                            i++;
                            continue;
                        }
                        dice.RemoveAt(i);
                        remaining--;
                    }
                    break;
                case "replaceDie":
                    var index = dice.IndexOf(args["from"].GetString()!);
                    if (index < 0)
                        break;
                    var to = args["to"];
                    var replacement = to.ValueKind == JsonValueKind.Array ? to.EnumerateArray().Select(item => item.GetString()!).ToArray()
                        : [to.GetString()!];
                    CheckDiceCount(attack.Count + defense.Count - 1 + replacement.Length);
                    dice.RemoveAt(index);
                    dice.InsertRange(index, replacement);
                    break;
            }
        }
    }

    private void ApplyAttackRerolls(RuleBatchContext rules)
    {
        var outputs = TakeAttackOutputs(rules, "rerollDie");
        if (outputs.Length == 0)
            return;

        var roll = CurrentAttackRoll;
        var dice = roll.Dice.ToArray();
        foreach (var output in outputs)
        {
            var args = output.Arguments;
            var pool = args["pool"].GetString();
            var selector = args.GetValueOrDefault("selector");
            var candidates = dice.Select((die, index) => (Die: die, Index: index))
                .Where(item => item.Die.Pool == pool && !item.Die.Rerolled
                    && (selector.ValueKind != JsonValueKind.String || item.Die.DieId == selector.GetString()))
                .Take(args["count"].GetInt32()).ToArray();
            foreach (var (die, index) in candidates)
                RerollAttackDie(rules, roll, dice, die, index);
        }
        UpdateAttackRoll(roll with { Dice = dice });
    }

    private EffectOutput[] TakeAttackOutputs(RuleBatchContext rules, params string[] types)
    {
        // 同次攻击的窗口共用编号。骰池、掷骰与结果各自取走对应的操作。
        var outputs = rules.EffectOutputs.Where(output => output.TriggerKey == CurrentAttack.Id
            && types.Contains(output.Type)).ToArray();
        rules.EffectOutputs.RemoveAll(outputs.Contains);
        return outputs;
    }
}

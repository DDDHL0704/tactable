using System.Text.Json;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    private void ApplyAttackDicePool(RuleBatchContext rules, List<string> attack, List<string> defense)
    {
        // 骰池和后续窗口共用攻击编号，留住要等掷骰或结算才能消费的结果。
        var outputs = rules.EffectOutputs.Where(output => output.TriggerKey == CurrentAttack.Id
            && output.Type is "addDie" or "removeDie" or "replaceDie").ToArray();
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

        rules.EffectOutputs.RemoveAll(outputs.Contains);
    }
}

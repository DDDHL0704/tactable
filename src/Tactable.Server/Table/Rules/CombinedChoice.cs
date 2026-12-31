using System.Text.Json;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal sealed partial class RuleBatchContext
{
    // 只消费同一来源紧接着的那一问。两次仍走原处理器，沿途响应、费用和撤销边界不变。
    internal void ResolveCombined(string optionId)
    {
        var first = batch.Choice!;
        var combined = first.Combined!;
        if (combined.Kind is "giveMovement" or "moveNow")
        {
            if (optionId == EffectRuntime.Skip)
            {
                Resolve(optionId);
                return;
            }
            Resolve(first.Options[0].Id);
            var gift = combined.Kind == "giveMovement";
            if (batch.Choice is not { HandlerId: EffectRuntime.ChoiceHandlerId, Data: { } data } next
                || next.Seat != first.Seat)
                return;
            var state = data.Deserialize<EffectContinuation>(Database.Json)!;
            var previous = first.Data!.Value.Deserialize<EffectContinuation>(Database.Json)!;
            if (state.Source.Id != previous.Source.Id || state.Trigger.Key != previous.Trigger.Key
                || state.Awaiting != (gift ? "choose" : "movement"))
                return;
            var answer = !gift && optionId == "stay" ? state.SkipOption : optionId;
            if (answer is not null && next.Options.Any(o => o.Id == answer))
                Resolve(answer);
            return;
        }

        Resolve(optionId);
        if (combined.Kind == "counterattack" && optionId != first.Options[0].Id)
            return;
        if (batch.Choice is not { Kind: "attack.confirm" } confirm || confirm.Seat != first.Seat
            || Board.Attack is not { Position: { } position } attack)
            return;
        var target = combined.Kind == "attackTarget" ? combined.Options.Single(o => o.Id == optionId).Target : combined.Attack!.Target;
        if (combined.Attack!.AttackerFigureId == attack.AttackerId && target == position.Target
            && combined.Attack.WeaponCardId == attack.Weapon?.CardId
            && (combined.Kind == "attackTarget" || confirm.Options.Length == 1 && combined.Attack.Cell == position.Cell))
            Resolve("attack");
    }
}

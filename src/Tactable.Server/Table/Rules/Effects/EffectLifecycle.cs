using System.Text.Json;
using Tactable.Server.Storage;

namespace Tactable.Server.Table.Rules.Effects;

internal static partial class EffectRuntime
{
    internal static void AfterOperation(RuleBatchContext rules, string operation, OperationInput input, ActivationView? action)
    {
        if (rules.Room.Package.Effects is not { Length: > 0 })
            return;
        var actor = action?.FigureId;
        if (actor is null && operation is "figure.rest" or "token.interact" or "token.claimSupply" or "door.toggle")
            actor = input.OptionalText("figureId");
        switch (operation)
        {
            case "figure.rest":
                Enqueue(rules, RuleTiming.RestAfter, $"rest:{rules.Sequence}", new(rules.Seat, actor));
                break;
            case "token.interact":
            case "token.claimSupply":
            case "door.toggle" when actor is not null:
                Enqueue(rules, RuleTiming.InteractAfter, $"interact:{rules.Sequence}", new(rules.Seat, actor,
                    Values: Fields(("interact.target", input.OptionalText("tokenId") ?? input.OptionalText("doorId")))));
                break;
            case "card.draw":
                var from = rules.Room.Board.Zones.Single(zone => zone.Id == input.Text("fromZoneId"));
                var to = rules.Board.Zones.Single(zone => zone.Id == input.Text("toZoneId"));
                var drawn = from.Cards.Take(input.Int("count")).ToArray();
                for (var i = 0; i < drawn.Length; i++)
                {
                    var card = drawn[i];
                    rules.Board.Effects.CardOrigins.TryAdd(card.Id, new(from.Id, i, card.SecretOwner));
                    Enqueue(rules, RuleTiming.CardDraw, $"draw:{rules.Sequence}:{i}", new(to.Owner ?? rules.Seat, CardId: card.Id,
                        Values: Fields(("card.id", card.Id), ("card.deck", from.Id))));
                }
                break;
        }
    }

    internal static string Activate(RuleBatchContext rules, string id)
    {
        var window = new EffectWindow(rules.Seat, ActionEngine.CurrentFigure(rules.Board)?.Id, EffectId: id);
        var trigger = new RuleTrigger(RuleTiming.EffectActivate, $"effect:{rules.Sequence}",
            JsonSerializer.SerializeToElement(window, Database.Json), rules.Seat);
        var available = Discover(rules, trigger)
            .Where(effect => effect.Scope != RuleHookScope.Mission && effect.Definition.Mode == "activated" && effect.Seat == rules.Seat)
            .Take(2).ToArray();
        if (available.Length != 1)
            throw new OperationError("找不到可用的主动效果，请指定场上实例");

        Enqueue(rules, trigger.Timing, trigger.Key, window with { EffectId = available[0].Id });
        // 日志可能在双方可见的操作条目中，效果内容由独立日志按座位投影。
        return "使用主动效果";
    }
}

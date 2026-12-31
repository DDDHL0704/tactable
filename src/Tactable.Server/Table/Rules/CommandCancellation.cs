using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal static partial class CommandPlay
{
    private const string CancelChoice = "command.cancel";
    private sealed record Pending(string Seat, string CardId, int Checked = 0);
    private sealed record Window(Pending[] Stack, EffectContinuation? Response);

    internal static void OfferCancel(RuleBatchContext rules, string seat, CardView card, EffectContinuation? response = null)
    {
        // 留场牌强制结算，不向手牌持有者泄露多余的响应机会。
        foreach (var owner in new[] { rules.Board.Initiative, EffectRuntime.Opponent(rules.Board.Initiative) })
        {
            var zone = Zone(rules, owner, "play");
            if (zone.Disabled || zone.Cards.Find(c => c.Id != card.Id && c.FaceUp && !c.Disabled
                && c.SecretOwner is null && rules.Room.Package.Cards.Any(d => d.Id == c.DefId && d.CommandCancelNext))
                is not { } interceptor)
                continue;
            rules.Log(RuleTiming.CommandCardPlay, $"{rules.Room.Seats[owner].Label} 的留场牌取消了{rules.Room.Seats[seat].Label}的指令牌");
            DiscardPlayed(rules, seat, card.Id);
            DiscardPlayed(rules, owner, interceptor.Id);
            return;
        }
        Advance(rules, new([new(seat, card.Id)], response));
    }

    private static string Responder(RuleBatchContext rules, int order) =>
        order == 1 ? rules.Board.Initiative : EffectRuntime.Opponent(rules.Board.Initiative);

    private static IEnumerable<ChoiceOptionView> Options(RuleBatchContext rules, string seat, string owner, int cost)
    {
        var hand = Zone(rules, seat, "hand");
        if (Blocked(rules.Board, seat) || hand.Disabled || Zone(rules, seat, "play").Disabled || Zone(rules, seat, "discard").Disabled)
            yield break;
        var names = new HashSet<string>();
        foreach (var card in PlayableCards(rules, hand))
        {
            if (rules.Room.Package.Cards.FirstOrDefault(c => c.Id == card.DefId) is not { CommandCancel: { } cancel } def
                || cancel.OpponentOnly && owner == seat || HandCard(rules, hand, card.Id) is null)
                continue;
            var limit = cancel.MaxCost ?? rules.Board.Figures
                .Where(f => f.Owner == seat && EffectRuntime.InPlay(f)
                    && SkirmishAttachments.GroupTags(rules.Room, rules.Board, f.Owner, f.GroupId,
                        ActionEngine.Unit(rules.Room, f).Tags ?? []).Contains(cancel.FriendlyGroupTag!))
                .Select(f => f.GroupId).Distinct().Count();
            if (cost <= limit && names.Add(def.Name))
                yield return new(card.Id, ContentName.Display(def.Name, def.NameZh))
                    { CardId = card.Id, Source = ChoiceSource.Card(rules.Room.Package, def.Id) };
        }
    }

    private static void Advance(RuleBatchContext rules, Window window)
    {
        while (window.Stack.Length > 0)
        {
            var top = window.Stack[^1];
            var card = Zone(rules, top.Seat, "play").Cards.Single(c => c.Id == top.CardId);
            var def = rules.Room.Package.Cards.Single(c => c.Id == card.DefId);
            while (def.Cost is int cost && top.Checked < 2)
            {
                window.Stack[^1] = top = top with { Checked = top.Checked + 1 };
                var seat = Responder(rules, top.Checked);
                var options = Options(rules, seat, top.Seat, cost).ToArray();
                if (options.Length == 0)
                    continue;
                rules.Ask(seat, "effect", $"要不要取消指令牌「{ContentName.Display(def.Name, def.NameZh)}」？",
                    [.. options, new("@skip", options.Length > 1 ? "都不用" : "跳过")], CancelChoice,
                    JsonSerializer.SerializeToElement(window, Database.Json), resumeSeat: rules.Seat,
                    source: new(ChoiceSource.Card(rules.Room.Package, def.Id)));
                return;
            }

            if (window.Stack.Length == 1)
            {
                if (window.Response is { } response)
                    new EffectExecution(rules, response).ResolveCommand();
                return;
            }

            // 取消牌也能被取消。成对弃掉后回到上一层，已询问过的阵营不重复询问。
            var target = window.Stack[^2];
            rules.Log(RuleTiming.CommandCardPlay, $"{rules.Room.Seats[top.Seat].Label} 取消了{rules.Room.Seats[target.Seat].Label}的指令牌");
            DiscardPlayed(rules, target.Seat, target.CardId);
            DiscardPlayed(rules, top.Seat, top.CardId);
            window = window with { Stack = window.Stack[..^2] };
        }
    }

    private static void ResolveCancel(RuleBatchContext rules, string option, JsonElement? data)
    {
        var window = data!.Value.Deserialize<Window>(Database.Json)!;
        if (option != "@skip")
        {
            var seat = Responder(rules, window.Stack[^1].Checked);
            // 待选期间桌面锁定，只能提交本次列出的手牌实例。
            var card = HandCard(rules, Zone(rules, seat, "hand"), option) ?? throw new OperationError("响应牌已不在手中");
            var def = rules.Room.Package.Cards.Single(c => c.Id == card.DefId);
            Publish(rules, seat, card, def, null);
            window = window with { Stack = [.. window.Stack, new(seat, card.Id)] };
        }
        Advance(rules, window);
    }
}

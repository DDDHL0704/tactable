using System.Text.Json;
using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private string? CardReference(string? reference) =>
        reference is null or "self" && Source.CardId is { } cardId ? cardId : Reference(reference) ?? Source.CardId;

    private (ZoneState Zone, int Index, CardView Card)? FindCard(string? reference)
    {
        var id = CardReference(reference);
        foreach (var zone in Board.Zones)
        {
            var index = zone.Cards.FindIndex(card => (card.Id == id || card.Id == Source.CardId && card.DefId == id)
                && (CanSeeCard(zone, card) || Board.Effects.CardOrigins.ContainsKey(card.Id)
                    && zone.Owner == Seat && card.SecretOwner is null));
            if (index >= 0 && !zone.Disabled && !zone.Cards[index].Disabled)
                return (zone, index, zone.Cards[index]);
        }
        return null;
    }

    private void ExhaustCard()
    {
        if (FindCard(ArgText("card")) is not { } entry)
            return;
        entry.Zone.Cards[entry.Index] = entry.Card with { Exhausted = true };
        state.Changed = true;
    }

    private void DiscardCard()
    {
        if (FindCard(ArgText("card")) is not { } entry)
            return;
        var destination = Board.Zones.Find(zone => zone.Id == (Reference(ArgText("destination")) ??
            $"{entry.Zone.Owner ?? Seat}-discard")) ?? throw new OperationError("找不到效果的弃牌区");
        Remember(entry.Zone, entry.Index, entry.Card);
        entry.Zone.Cards.RemoveAt(entry.Index);
        destination.Cards.Add(entry.Card with { FaceUp = destination.Visibility == "all", AttachedToGroupId = null });
        state.Changed = true;
    }

    private void Draw()
    {
        var deckId = Reference(ArgText("deck"));
        var deck = Board.Zones.Find(zone => zone.Id == deckId && zone.Kind == "deck" && !zone.Disabled)
            ?? throw new OperationError("找不到效果的牌堆");
        var number = Number("count", 1);
        if (number > deck.Cards.Count || deck.Cards.Take(number).Any(card => card.Disabled))
            throw new OperationError("牌堆没有足够可抽取的牌");
        var visibility = ArgText("visibility");
        var owner = visibility is "p1" or "p2" ? visibility : deck.Owner ?? Seat;
        var destination = Board.Zones.Single(zone => zone.Id == $"{owner}-{(visibility == "all" ? "play" : "hand")}");
        var cards = deck.Cards.Take(number).ToArray();
        for (var i = 0; i < cards.Length; i++)
            Remember(deck, i, cards[i]);
        deck.Cards.RemoveRange(0, number);
        for (var i = 0; i < cards.Length; i++)
        {
            var card = cards[i] with { FaceUp = visibility == "all", SecretOwner = visibility == "all" ? null : owner };
            destination.Cards.Add(card);
            var drawEvent = state.Window.DrawEvent ?? $"draw:{state.Trigger.Key}:{Source.Id}:{state.StepsRun}:{i}";
            EffectRuntime.EnqueueDraw(rules, drawEvent, owner, card.Id, deck.Id);
        }
        state.Changed = true;
    }

    private void SearchDeck()
    {
        var deckId = Reference(ArgText("deck"));
        var deck = Board.Zones.Find(zone => zone.Id == deckId && zone.Kind == "deck" && !zone.Disabled)
            ?? throw new OperationError("找不到效果的牌堆");
        var count = Number("count", 1);
        if (count > deck.Cards.Count || deck.Cards.Take(count).Any(card => card.Disabled))
            throw new OperationError("牌堆没有足够可查看的牌");

        var destination = Board.Zones.Find(zone => zone.Id == Reference(ArgText("destination")) && !zone.Disabled)
            ?? throw new OperationError("找不到效果的目标牌区");
        if (destination == deck)
            throw new OperationError("查看牌堆不能把牌移动回同一牌堆");

        var chooser = ArgText("chooser") switch
        {
            "p1" => "p1",
            "p2" => "p2",
            _ => deck.Owner ?? Seat
        };
        var cards = deck.Cards.Take(count).ToArray();
        var options = cards.Select(card =>
        {
            var definition = rules.Room.Package.Cards.FirstOrDefault(item => item.Id == card.DefId);
            var label = definition is null ? "演习牌" : ContentName.Display(definition.Name, definition.NameZh);
            return new ChoiceOptionView(card.Id, label);
        }).ToArray();
        var selected = Pick("searchDeck", options, ArgText("prompt") ?? "选择一张牌", always: true,
            choosingSeat: chooser);
        if (rules.IsPaused || selected is null)
            return;

        var index = deck.Cards.FindIndex(card => card.Id == selected);
        if (index < 0)
            throw new OperationError("所选牌已不在牌堆中");
        var card = deck.Cards[index];
        Remember(deck, index, card);
        deck.Cards.RemoveAt(index);
        destination.Cards.Add(card with
        {
            FaceUp = destination.Visibility == "all",
            SecretOwner = destination.Visibility == "owner" ? destination.Owner : null,
            AttachedToGroupId = null
        });
        state.Changed = true;
    }

    private void Reveal()
    {
        var reference = ArgText("object");
        var id = Reference(reference);
        var visibility = ArgText("visibility");
        var viewer = visibility is "p1" or "p2" ? visibility : Seat;
        if (FindCard(reference) is { } entry)
        {
            if (entry.Zone.Visibility == "all" && visibility == "all")
                entry.Zone.Cards[entry.Index] = entry.Card with { FaceUp = true, SecretOwner = null };
            else
            {
                Remember(entry.Zone, entry.Index, entry.Card);
                entry.Zone.Cards.RemoveAt(entry.Index);
                var play = Board.Zones.Single(zone => zone.Id == $"{entry.Zone.Owner ?? Seat}-play");
                play.Cards.Add(entry.Card with { FaceUp = true, SecretOwner = visibility == "all" ? null : viewer });
            }
            state.Changed = true;
            return;
        }

        var index = Board.Tokens.FindIndex(item => item.Id == id && (Board.Story is null ||
            Stories.StoryVisibility.CanSeeToken(Board.Story, item.Id, Seat)));
        if (index >= 0)
        {
            var token = Board.Tokens[index];
            if (Board.Story is { } story && story.Tokens.TryGetValue(token.Id, out var metadata))
                story.Tokens[token.Id] = metadata with { Audience = visibility == "all" ? null : viewer };
            else if (visibility != "all")
                throw new OperationError("此标记只支持公开揭示");
            Board.Tokens[index] = token with { FaceUp = true };
            state.Changed = true;
            return;
        }

        var deck = Board.Zones.Find(zone => zone.Id == id && zone.Kind == "deck" && zone.Owner == Seat);
        if (deck is not null)
            foreach (var card in deck.Cards.ToArray())
            {
                var target = Board.Zones.Single(zone => zone.Id == $"{Seat}-play");
                Remember(deck, deck.Cards.IndexOf(card), card);
                target.Cards.Add(card with { FaceUp = true, SecretOwner = visibility == "all" ? null : viewer });
                state.Changed = true;
            }
        deck?.Cards.Clear();
    }

    private void ReturnCard()
    {
        if (FindCard(ArgText("card")) is not { } entry ||
            !Board.Effects.CardOrigins.TryGetValue(entry.Card.Id, out var origin))
            return;
        var zone = Board.Zones.Find(item => item.Id == origin.ZoneId)
            ?? throw new OperationError("找不到卡牌原来的区域");
        entry.Zone.Cards.RemoveAt(entry.Index);
        var position = ArgText("position");
        var index = zone.Kind == "deck" ? position switch
        {
            "top" => 0,
            "bottom" => zone.Cards.Count,
            _ => Math.Min(origin.Index, zone.Cards.Count)
        } : Math.Min(origin.Index, zone.Cards.Count);
        zone.Cards.Insert(index, entry.Card with
        {
            FaceUp = zone.Visibility == "all", SecretOwner = origin.SecretOwner, AttachedToGroupId = null
        });
        Board.Effects.CardOrigins.Remove(entry.Card.Id);
        state.Changed = true;
    }

    private void Remember(ZoneState zone, int index, CardView card) =>
        Board.Effects.CardOrigins.TryAdd(card.Id, new(zone.Id, index, card.SecretOwner));
}

using Tactable.Server.Stories;
using Tactable.Server.Table;

namespace Tactable.Server.Campaigns;

internal static class CampaignCardMoves
{
    internal static LogChange Move(string from, string to, string cardId, int order = 1, string? audience = null) =>
        new("cardMove", Amount: 1, Order: order, Audience: audience)
        {
            FromZoneId = from, ToZoneId = to, CardId = cardId
        };

    internal static LogChange Move(string from, string to, OwnedCard card, int order = 1, string? action = null) =>
        Move(from, to, card.CardDefId, order, card.Visibility == "all" ? null : StoryVisibility.Only(card.Seat))
            with { GroupId = card.HeroId, Seat = card.Seat, Event = action };

    // 只在开任务提交时调用。换装计划可以反复编辑，期间没有牌真的换手。
    internal static void CommitLoadout(Campaign campaign, OwnedCard[] owned)
    {
        if (campaign.Loadout is null || campaign.Preparation is null)
            return;
        var before = campaign.OwnedCards.ToDictionary(card => card.Id);
        foreach (var card in owned)
        {
            var previous = before[card.Id];
            var changes = new List<LogChange>();
            if (previous.AttachedToOwnedCardId != card.AttachedToOwnedCardId
                && previous.AttachedToOwnedCardId is { } old && before.TryGetValue(old, out var weapon)
                && weapon.Visibility == "all")
                changes.Add(Move("owned", "owned", previous, changes.Count + 1, "detach"));
            if (previous.HeroId != card.HeroId)
                changes.Add(Move("owned", "owned", card, changes.Count + 1, "transfer"));
            if (previous.AttachedToOwnedCardId != card.AttachedToOwnedCardId
                && card.AttachedToOwnedCardId is { } target && before[target].Visibility == "all")
                changes.Add(Move("owned", "owned", card, changes.Count + 1, "attach"));
            if (changes.Count > 0)
                PreparationRules.Note(campaign, card.Seat, $"调整装备「{PreparationRules.CardName(campaign.Story!, card.CardDefId)}」",
                    card, ledger: changes);
        }
    }
}

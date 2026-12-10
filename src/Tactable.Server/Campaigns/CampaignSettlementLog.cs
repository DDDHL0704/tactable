using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table;

namespace Tactable.Server.Campaigns;

internal static class CampaignSettlementLog
{
    public static IEnumerable<StoryLog> Balances(CampaignSides before, CampaignSides after, RoomState room) =>
        Side(before.P1, after.P1, room.Seats["p1"].Label)
            .Concat(Side(before.P2, after.P2, room.Seats["p2"].Label));

    private static IEnumerable<StoryLog> Side(CampaignSide before, CampaignSide after, string label)
    {
        foreach (var group in before.Values.Concat(after.Values).GroupBy(ValueKey))
        {
            var name = group.Last();
            var previous = before.Values.Where(row => ValueKey(row) == group.Key).Sum(row => row.Value);
            var current = after.Values.Where(row => ValueKey(row) == group.Key).Sum(row => row.Value);
            if (previous != current)
            {
                var owner = name.Group is { Length: > 0 } ? $"{label}的{name.Group}" : label;
                yield return new("campaign.reward", $"{owner} · {name.Name} {previous} → {current}（{current - previous:+0.##;-0.##;0}）。");
            }
        }

        foreach (var group in before.Items.Concat(after.Items).GroupBy(row => (row.Name, row.Group, row.CardDefId)))
        {
            var previous = before.Items.Where(row => (row.Name, row.Group, row.CardDefId) == group.Key).Sum(row => (long)row.Count);
            var current = after.Items.Where(row => (row.Name, row.Group, row.CardDefId) == group.Key).Sum(row => (long)row.Count);
            if (previous != current)
            {
                var owner = group.Key.Group is { Length: > 0 } ? $"{label}的{group.Key.Group}" : label;
                yield return new("campaign.reward", $"{owner} · {group.Key.Name} 数量 {previous} → {current}。");
            }
        }
    }

    private static (string Name, string? Owner, bool IsResource) ValueKey(CampaignValue row) =>
        row.Resource is { } resource ? (resource, row.HeroId, true) : (row.Name, row.Group, false);

    public static IEnumerable<StoryLog> Cards(Campaign before, Campaign after, RoomState room)
    {
        var existing = before.OwnedCards.Select(card => card.Id).ToHashSet();
        var story = after.Story!;
        foreach (var reward in after.OwnedCards.Where(card => !existing.Contains(card.Id))
            .GroupBy(card => (card.CardDefId, card.HeroId, card.Seat, card.Visibility)))
        {
            var (cardId, heroId, seat, visibility) = reward.Key;
            var card = story.Package.Cards.Single(item => item.Id == cardId);
            var recipient = story.Heroes.FirstOrDefault(hero => hero.Id == heroId);
            var name = recipient is null ? room.Seats[seat].Label : ContentName.Display(recipient.Name, recipient.NameZh);
            yield return new("campaign.reward", $"{name} 获得「{ContentName.Display(card.Name, card.NameZh)}」×{reward.Count()}。",
                visibility == "all" ? null : seat);
        }
    }
}

using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table;

namespace Tactable.Server.Campaigns;

internal static class CampaignSettlementLog
{
    public static IEnumerable<StoryLog> Balances(CampaignSides before, CampaignSides after, RoomState room, int lastOrder)
    {
        foreach (var detail in Side(before.P1, after.P1, room, "p1").Concat(Side(before.P2, after.P2, room, "p2")))
            yield return detail.Changes is [var move]
                ? detail with { Changes = [move with { Order = ++lastOrder }] } : detail;
    }

    private static IEnumerable<StoryLog> Side(CampaignSide before, CampaignSide after, RoomState room, string seat)
    {
        var label = room.Seats[seat].Label;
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
                // 旧式道具按数量结算，没有实例。只有公开且能对应到牌定义的道具才带牌号。
                LogChange[]? changes = null;
                if (group.Key.CardDefId is { } id && Math.Abs(current - previous) <= int.MaxValue
                    && room.Package.Cards.Any(card => card.Id == id && card.Preparation?.AgendaKind is null))
                {
                    var move = current > previous ? CampaignCardMoves.Move("reward", "owned", id)
                        : CampaignCardMoves.Move("owned", "removed", id);
                    changes = [move with { Amount = (int)Math.Abs(current - previous), Seat = seat }];
                }
                yield return new("campaign.reward", $"{owner} · {group.Key.Name} 数量 {previous} → {current}。", Changes: changes);
            }
        }
    }

    private static (string Name, string? Owner, bool IsResource) ValueKey(CampaignValue row) =>
        row.Resource is { } resource ? (resource, row.HeroId, true) : (row.Name, row.Group, false);

    public static IEnumerable<StoryLog> Cards(IEnumerable<LogChange> rewards, Campaign after, RoomState room)
    {
        var story = after.Story!;
        foreach (var reward in rewards.Where(change => change.Kind == "cardMove")
            .GroupBy(change => (change.CardId, change.GroupId, change.Seat, change.Audience)))
        {
            var (cardId, heroId, seat, audience) = reward.Key;
            var card = story.Package.Cards.Single(item => item.Id == cardId);
            var recipient = story.Heroes.FirstOrDefault(hero => hero.Id == heroId);
            var name = recipient is null ? room.Seats[seat!].Label : ContentName.Display(recipient.Name, recipient.NameZh);
            yield return new("campaign.reward", $"{name} 获得「{ContentName.Display(card.Name, card.NameZh)}」×{reward.Count()}。",
                audience, Changes: [.. reward]);
        }
    }
}

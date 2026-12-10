using System.Text.Json.Serialization;
using Tactable.Server.Content;

namespace Tactable.Server.Campaigns;

internal sealed record ItemTransfer(string OwnedCardId, string HeroId);
internal sealed record SetMissionLoadout(int? Version, ItemTransfer[]? Transfers, string[]? LeftBehindCardIds);
internal sealed record MissionLoadout(ItemTransfer[] Transfers, string[] LeftBehindCardIds);
internal sealed record MissionItem(string OwnedCardId, bool Transferable,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ItemCategory);
internal sealed record MissionLoadoutView(MissionItem[] Items, MissionLoadout? Plan, Dictionary<string, int> Limits);

internal static class CampaignLoadout
{
    private static readonly Dictionary<string, int> Limits = new()
    {
        ["armor"] = 1,
        ["weapon"] = 2,
        ["equipment"] = 3
    };

    private static bool Available(Campaign campaign) => campaign.ActiveRoomId is null
        && campaign.Preparation is { } prep && PreparationRules.ReadyBlock(campaign) is null
        && campaign.Story!.FlowAvailable(campaign.Tasks, prep.SideDeck).Next.Length > 0;

    public static MissionLoadoutView? View(Campaign campaign) => Available(campaign)
        ? new(Items(campaign), campaign.Loadout, Limits) : null;

    public static Campaign Set(Campaign campaign, string seat, SetMissionLoadout request)
    {
        if (seat != "p2")
            throw PreparationRules.Forbidden("仅英雄方可以整理物品");
        if (!Available(campaign))
            throw PreparationRules.Conflict("当前不能整理物品，请在整备完成后、任务开房前提交");

        var plan = new MissionLoadout(request.Transfers ?? [], request.LeftBehindCardIds ?? []);
        Resolve(campaign, plan);
        return campaign with { Loadout = plan.Transfers.Length + plan.LeftBehindCardIds.Length == 0 ? null : plan };
    }

    public static (OwnedCard[] Owned, OwnedCard[] Carried) Resolve(Campaign campaign, MissionLoadout? plan)
    {
        if (campaign.Preparation is null)
            return (campaign.OwnedCards, campaign.OwnedCards);

        var story = campaign.Story!;
        var items = Items(campaign).ToDictionary(item => item.OwnedCardId);
        var transfers = new Dictionary<string, string>();
        foreach (var transfer in plan?.Transfers ?? [])
        {
            if (transfer is null || string.IsNullOrWhiteSpace(transfer.OwnedCardId)
                || !items.TryGetValue(transfer.OwnedCardId, out var item))
                throw PreparationRules.BadRequest("只能转交英雄个人持有的普通物品");
            if (!item.Transferable)
                throw PreparationRules.BadRequest("奖励牌不能转交");
            if (!story.Heroes.Any(hero => hero.Id == transfer.HeroId))
                throw PreparationRules.BadRequest("找不到接收英雄");
            if (!transfers.TryAdd(transfer.OwnedCardId, transfer.HeroId))
                throw PreparationRules.BadRequest("同一件物品只能指定一个接收英雄");
        }

        var leftBehind = new HashSet<string>();
        foreach (var id in plan?.LeftBehindCardIds ?? [])
            if (string.IsNullOrWhiteSpace(id) || !items.ContainsKey(id) || !leftBehind.Add(id))
                throw PreparationRules.BadRequest("留在存档里的物品须由英雄持有，且不能重复指定");

        // 同时应用所有转交，再按最终持有者算携带数量，允许两名英雄互换物品。
        var owned = transfers.Count == 0 ? campaign.OwnedCards : campaign.OwnedCards.Select(card =>
            transfers.TryGetValue(card.Id, out var heroId) && heroId != card.HeroId
                ? card with { HeroId = heroId, AcquiredForHeroId = card.AcquiredForHeroId ?? card.HeroId }
                : card).ToArray();
        var carried = leftBehind.Count == 0 ? owned : owned.Where(card => !leftBehind.Contains(card.Id)).ToArray();
        foreach (var group in carried.Where(card => items.GetValueOrDefault(card.Id)?.ItemCategory is not null)
                     .GroupBy(card => (card.HeroId, Category: items[card.Id].ItemCategory!)))
        {
            var limit = Limits[group.Key.Category];
            if (group.Count() <= limit)
                continue;
            var name = story.Heroes.Single(hero => hero.Id == group.Key.HeroId);
            var category = group.Key.Category switch { "armor" => "护甲", "weapon" => "武器", _ => "装备" };
            throw PreparationRules.Conflict($"「{ContentName.Display(name.Name, name.NameZh)}」本关最多携带 {limit} 件{category}，请转交或留下一部分");
        }
        return (owned, carried);
    }

    private static MissionItem[] Items(Campaign campaign)
    {
        var story = campaign.Story!;
        var config = story.Book.Preparation!;
        var definitions = story.Package.Cards.ToDictionary(card => card.Id);
        var shop = config.Decks.Where(deck => deck.Kind == "shop").SelectMany(deck => deck.CardIds).ToHashSet();
        var awards = (config.StartingAwards ?? []).SelectMany(award => award.EachHeroCardIds).ToHashSet();
        var rewards = story.Book.ConfiguredRewards(story.Package).Select(reward => reward.CardDefId).ToHashSet();
        return campaign.OwnedCards.Where(owned => owned.Seat == "p2" && owned.HeroId is not null)
            .Select(owned => (Owned: owned, Def: definitions[owned.CardDefId]))
            .Where(item => item.Def.Preparation is not ({ DeploymentOnly: true } or { AgendaKind: not null })
                && (item.Def.ItemCategory is not null || shop.Contains(item.Def.Id)
                    || item.Def.Preparation?.SellUnpriced == true))
            .Select(item => new MissionItem(item.Owned.Id,
                item.Owned.Source != "reward" && !awards.Contains(item.Def.Id)
                    && (item.Owned.Source != "manual" || !rewards.Contains(item.Def.Id)),
                item.Def.ItemCategory)).ToArray();
    }
}

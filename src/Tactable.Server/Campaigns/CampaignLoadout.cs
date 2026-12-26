using System.Text.Json.Serialization;
using Tactable.Server.Content;

namespace Tactable.Server.Campaigns;

internal sealed record ItemTransfer(string OwnedCardId, string HeroId);
internal sealed record WeaponAttachment(string ModificationOwnedCardId, string WeaponOwnedCardId);
internal sealed record SetMissionLoadout(int? Version, ItemTransfer[]? Transfers, string[]? LeftBehindCardIds,
    WeaponAttachment[]? WeaponAttachments);
internal sealed record SetLoadoutEditing(int? Version, bool? Editing);
internal sealed record MissionLoadout(ItemTransfer[] Transfers, string[] LeftBehindCardIds,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WeaponAttachment[]? WeaponAttachments = null);
internal sealed record MissionItem(string OwnedCardId, bool Transferable,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ItemCategory,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ItemLimitGroup,
    bool RequiredForMission);
internal sealed record MissionLoadoutView(MissionItem[] Items, MissionLoadout? Plan, Dictionary<string, int> Limits)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? LastLeftBehindCardIds { get; init; }
}

internal sealed record ShopModificationTarget(string HeroId, string[] WeaponOwnedCardIds);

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

    public static bool HasFixedMission(Campaign campaign) => Available(campaign)
        && campaign.Story is { Step.Kind: "mission", Forced.Length: 0 } or { ReservedHere: true };

    public static DateTimeOffset? EditingUntil(Campaign campaign) =>
        campaign.LoadoutEditingUntil > DateTimeOffset.UtcNow && HasFixedMission(campaign)
            ? campaign.LoadoutEditingUntil : null;

    public static MissionLoadoutView? View(Campaign campaign)
    {
        if (!Available(campaign))
            return null;

        var items = Items(campaign);
        var leftBehind = campaign.LastLeftBehindCardIds?.Intersect(items
            .Where(item => !item.RequiredForMission).Select(item => item.OwnedCardId)).ToArray();
        return new(items, campaign.Loadout, Limits)
        {
            LastLeftBehindCardIds = leftBehind is { Length: > 0 } ? leftBehind : null
        };
    }

    public static Campaign Set(Campaign campaign, string seat, SetMissionLoadout request)
    {
        if (seat != "p2")
            throw PreparationRules.Forbidden("仅英雄方可以整理物品");
        if (!Available(campaign))
            throw PreparationRules.Conflict("当前不能整理物品，请在整备完成后、任务开房前提交");

        var plan = new MissionLoadout(request.Transfers ?? [], request.LeftBehindCardIds ?? [], request.WeaponAttachments);
        Resolve(campaign, plan);
        return campaign with
        {
            LoadoutEditingUntil = null,
            Loadout = plan.Transfers.Length + plan.LeftBehindCardIds.Length == 0 && plan.WeaponAttachments is null
                ? null : plan
        };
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
            if (item.RequiredForMission)
                throw PreparationRules.BadRequest("任务必带物品不能转交");
            if (!item.Transferable)
                throw PreparationRules.BadRequest("奖励牌不能转交");
            if (!story.Heroes.Any(hero => hero.Id == transfer.HeroId))
                throw PreparationRules.BadRequest("找不到接收英雄");
            if (!transfers.TryAdd(transfer.OwnedCardId, transfer.HeroId))
                throw PreparationRules.BadRequest("同一件物品只能指定一个接收英雄");
        }

        var leftBehind = new HashSet<string>();
        foreach (var id in plan?.LeftBehindCardIds ?? [])
            if (string.IsNullOrWhiteSpace(id) || !items.TryGetValue(id, out var item) || !leftBehind.Add(id))
                throw PreparationRules.BadRequest("留在存档里的物品须由英雄持有，且不能重复指定");
            else if (item.RequiredForMission)
                throw PreparationRules.BadRequest("任务必带物品不能留在存档");

        // 同时应用所有转交，再按最终持有者算携带数量，允许两名英雄互换物品。
        var owned = transfers.Count == 0 ? campaign.OwnedCards : campaign.OwnedCards.Select(card =>
            transfers.TryGetValue(card.Id, out var heroId) && heroId != card.HeroId
                ? card with { HeroId = heroId, AcquiredForHeroId = card.AcquiredForHeroId ?? card.HeroId }
                : card).ToArray();
        owned = AttachWeapons(story.Package, owned, plan?.WeaponAttachments);
        var carried = owned.Where(card => !leftBehind.Contains(card.Id)
            && (card.AttachedToOwnedCardId is not { } weapon || !leftBehind.Contains(weapon))).ToArray();
        // 槽位取决于本次换装后随身携带的牌，不能沿用上次任务的装配关系。
        ValidateAttachments(story.Package, owned, ModificationSlotBonuses(story.Package, carried));
        if (items.Values.Any(item => item.RequiredForMission && carried.All(card => card.Id != item.OwnedCardId)))
            throw PreparationRules.BadRequest("任务必带物品必须随英雄携带");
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
        foreach (var group in carried.Where(card => items.GetValueOrDefault(card.Id)?.ItemLimitGroup is not null)
                     .GroupBy(card => (card.HeroId, LimitGroup: items[card.Id].ItemLimitGroup!)))
        {
            if (group.Count() > 1)
                throw PreparationRules.Conflict("本关同一物品限制组最多携带 1 件，请转交或留下一部分");
        }
        return (owned, carried);
    }

    public static Dictionary<string, ShopModificationTarget[]>? ShopModificationTargets(Campaign campaign, ShopOffer[] offers)
    {
        var definitions = campaign.Story!.Package.Cards.ToDictionary(card => card.Id);
        var modifications = offers.SelectMany(offer => offer.CardDefIds).Distinct()
            .Select(id => definitions[id]).Where(card => card.Modification is not null).ToArray();
        if (modifications.Length == 0)
            return null;

        // 整备时可以先买再整理。没有出战方案时按持有物预览，携带上限留到保存方案和开房时检查。
        var carried = campaign.Loadout is { } plan ? Resolve(campaign, plan).Carried : campaign.OwnedCards;
        var heroItems = carried.Where(card => card.Seat == "p2" && card.HeroId is not null).ToArray();
        var modificationSlotBonuses = ModificationSlotBonuses(campaign.Story.Package, heroItems);
        var attached = heroItems.Where(card => card.AttachedToOwnedCardId is not null)
            .ToLookup(card => card.AttachedToOwnedCardId!);
        var weapons = heroItems.Where(card => definitions[card.CardDefId].Weapon is not null)
            .Select(card => (Card: card, Profile: definitions[card.CardDefId].Weapon!, Installed: attached[card.Id]
                .Where(item => item.HeroId == card.HeroId)
                .Select(item => definitions[item.CardDefId].Modification).OfType<WeaponModificationDef>().ToArray(),
                ExtraSlots: modificationSlotBonuses.GetValueOrDefault(card.HeroId!)))
            .ToArray();

        return modifications.ToDictionary(card => card.Id, card => weapons
            .Where(weapon => ModificationConflict(card.Modification!, weapon.Profile, weapon.Installed,
                weapon.ExtraSlots) is null)
            .GroupBy(weapon => weapon.Card.HeroId!)
            .Select(hero => new ShopModificationTarget(hero.Key, hero.Select(weapon => weapon.Card.Id).ToArray()))
            .ToArray());
    }

    private static string? ModificationConflict(WeaponModificationDef modification, CardWeaponDef profile,
        IReadOnlyCollection<WeaponModificationDef> installed, int extraSlots = 0)
    {
        if (modification.WeaponType != profile.Attack.Type)
            return "改装的近战或远程类型与武器不符";
        if (installed.Count >= profile.ModificationSlots + extraSlots)
            return "武器的改装槽已满";
        if (installed.Any(item => item.Traits.Intersect(modification.Traits).Any()))
            return "一件武器不能安装特性相同的改装";
        return null;
    }

    private static Dictionary<string, int> ModificationSlotBonuses(PackageDef package, IEnumerable<OwnedCard> cards)
    {
        var definitions = package.Cards.ToDictionary(card => card.Id);
        return cards.Where(card => card.HeroId is not null)
            .Select(card => (card.HeroId!, Slots: definitions[card.CardDefId].Preparation?.HeroMods?.ModificationSlots ?? 0))
            .Where(item => item.Slots > 0)
            .GroupBy(item => item.Item1)
            .ToDictionary(group => group.Key, group => group.Sum(item => item.Slots));
    }

    private static OwnedCard[] AttachWeapons(PackageDef package, OwnedCard[] owned, WeaponAttachment[]? requested)
    {
        var definitions = package.Cards.ToDictionary(card => card.Id);
        var heroItems = owned.Where(card => card.Seat == "p2" && card.HeroId is not null)
            .ToDictionary(card => card.Id);
        var attachments = new Dictionary<string, string>();
        var pairs = requested ?? heroItems.Values.Where(card => card.AttachedToOwnedCardId is not null)
            .Select(card => new WeaponAttachment(card.Id, card.AttachedToOwnedCardId!)).ToArray();
        foreach (var pair in pairs)
        {
            if (pair is null || string.IsNullOrWhiteSpace(pair.ModificationOwnedCardId)
                || string.IsNullOrWhiteSpace(pair.WeaponOwnedCardId)
                || !heroItems.TryGetValue(pair.ModificationOwnedCardId, out var mod)
                || !heroItems.TryGetValue(pair.WeaponOwnedCardId, out var weapon)
                || mod.HeroId != weapon.HeroId || definitions[mod.CardDefId].Modification is null
                || definitions[weapon.CardDefId].Weapon is null)
            {
                // 转交或卖出后的旧组合失效。显式提交的新组合须完整校验。
                if (requested is null)
                    continue;
                throw PreparationRules.BadRequest("改装和武器须由同一名英雄持有");
            }
            if (!attachments.TryAdd(mod.Id, weapon.Id))
                throw PreparationRules.BadRequest("同一件改装只能装到一件武器上");
        }
        return owned.Select(card => card with { AttachedToOwnedCardId = attachments.GetValueOrDefault(card.Id) }).ToArray();
    }

    private static void ValidateAttachments(PackageDef package, OwnedCard[] owned, Dictionary<string, int> bonuses)
    {
        var definitions = package.Cards.ToDictionary(card => card.Id);
        var weapons = owned.ToDictionary(card => card.Id);
        foreach (var group in owned.Where(card => card.AttachedToOwnedCardId is not null)
                     .GroupBy(card => card.AttachedToOwnedCardId!))
        {
            var weapon = weapons[group.Key];
            var installed = new List<WeaponModificationDef>();
            foreach (var card in group)
            {
                var modification = definitions[card.CardDefId].Modification!;
                if (ModificationConflict(modification, definitions[weapon.CardDefId].Weapon!, installed,
                        bonuses.GetValueOrDefault(weapon.HeroId!)) is { } conflict)
                    throw PreparationRules.Conflict(conflict);
                installed.Add(modification);
            }
        }
    }

    private static MissionItem[] Items(Campaign campaign)
    {
        var story = campaign.Story!;
        var config = story.Book.Preparation!;
        var definitions = story.Package.Cards.ToDictionary(card => card.Id);
        var shop = config.Decks.Where(deck => deck.Kind == "shop").SelectMany(deck => deck.CardIds).ToHashSet();
        var awards = (config.StartingAwards ?? []).SelectMany(award => award.EachHeroCardIds).ToHashSet();
        var rewards = story.Book.ConfiguredRewards(story.Package)
            .SelectMany(reward => reward.ChooseCardDefIds ?? [reward.CardDefId!]).ToHashSet();
        return campaign.OwnedCards.Where(owned => owned.Seat == "p2" && owned.HeroId is not null)
            .Select(owned => (Owned: owned, Def: definitions[owned.CardDefId]))
            .Where(item => item.Def.Preparation is not ({ DeploymentOnly: true } or { AgendaKind: not null })
                && (item.Def.ItemCategory is not null || item.Def.Modification is not null || shop.Contains(item.Def.Id)
                    || item.Def.Preparation?.SellUnpriced == true))
            .Select(item => new MissionItem(item.Owned.Id,
                item.Owned.Source != "reward" && !awards.Contains(item.Def.Id)
                    && (item.Owned.Source != "manual" || !rewards.Contains(item.Def.Id))
                    && item.Def.Preparation?.RequiredForMission != true,
                item.Def.ItemCategory, item.Def.ItemLimitGroup,
                item.Def.Preparation?.RequiredForMission == true)).ToArray();
    }
}

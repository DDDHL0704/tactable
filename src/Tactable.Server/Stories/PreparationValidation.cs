using Tactable.Server.Content;
using static Tactable.Server.Content.PackageValidation;

namespace Tactable.Server.Stories;

internal static class PreparationValidation
{
    public static void Validate(Storybook book, PackageDef package)
    {
        if (book.Preparation is not { } config)
        {
            Require(book.Flow!.Steps.All(step => step.PreparationAfter is null),
                $"故事书 {book.Id} 未配置 preparation");
            return;
        }

        var label = $"故事书 {book.Id} 的 preparation";
        Ids(config.Decks, deck => deck.Id);
        Require(config.StartingBalances is { HeroXp: >= 0, CommanderXp: >= 0, Credits: >= 0, Influence: >= 0 } balances
            && (balances.CreditsPerHero is null or >= 0)
            && balances.Credits + 4L * balances.CreditsPerHero.GetValueOrDefault() <= int.MaxValue,
            $"{label}.startingBalances 无效");
        Require(config.Agenda is null or { SetsToChoose: > 0, CardsPerSet: > 0, Draw: > 0, Limit: null or > 0 }, $"{label}.agenda 无效");
        Require(config.Shop is null or { DrawPerTier: > 0, SellRoundUpTo: > 0, SellUnpricedFor: >= 0 },
            $"{label}.shop 无效");

        Require(config.Decks.Any(deck => deck.Kind == "commanderClass"), $"{label}.decks 缺少指挥官方职业组");
        var cards = package.Cards.ToDictionary(card => card.Id);
        var units = package.Units.ToDictionary(unit => unit.Id);
        var missions = book.Missions.ToDictionary(mission => mission.Id);
        var tiers = new HashSet<string>();
        var heroes = new HashSet<string>();
        var deckCards = new HashSet<string>();
        foreach (var deck in config.Decks)
        {
            var where = $"{label}.decks/{deck.Id}";
            var valid = deck.Kind switch
            {
                "heroClass" => deck.Currency == "xp" && deck.UnitDefId is { } unit && units.TryGetValue(unit, out var hero)
                    && hero.Side is null or "" or "p2" && heroes.Add(unit) && deck.StartingCardIds is not null,
                "commanderClass" => deck.Currency == "xp" && deck.StartingCardIds is not null,
                "shop" => config.Shop is not null && deck.Currency == "credits"
                    && !string.IsNullOrWhiteSpace(deck.Tier) && tiers.Add(deck.Tier),
                "agenda" => config.Agenda is { } agenda && deck.Currency == "influence" && deck.CardIds?.Length == agenda.CardsPerSet,
                _ => false
            };
            Require(valid, $"{where} 的 kind、currency、unitDefId 或 tier 无效");
            var seat = deck.Kind is "heroClass" or "shop" ? "p2" : "p1";
            Require(deck.CardIds is not null && deck.CardIds.All(id => id is not null && cards.TryGetValue(id, out var card)
                && card.Cost >= 0 && (string.IsNullOrEmpty(card.Side) || card.Side == seat)
                && deckCards.Add(id) && ValidAgenda(card, deck.Kind, missions)),
                $"{where}.cardIds 的卡牌、价格、归属或任务无效");
            Require(deck.Kind is "heroClass" or "commanderClass" || deck.StartingCardIds is null,
                $"{where}.startingCardIds 只用于职业组");
            Require(deck.StartingCardIds is null || deck.StartingCardIds.All(deck.CardIds!.Contains)
                && deck.StartingCardIds.Distinct().Count() == deck.StartingCardIds.Length,
                $"{where}.startingCardIds 必须是组内不重复的卡");
            ValidatePrerequisites(deck, where);
        }

        if (config.SideDeck is { } sideDeck)
            ValidateSideDeck(sideDeck, $"{label}.sideDeck", cards, missions, heroes);

        var available = config.ForTimePeriod(cards);
        Require(config.Agenda is null || available.Decks.Count(deck => deck.Kind == "agenda") >= config.Agenda.SetsToChoose,
            $"{label}.agenda 的可选套组不足");
        if (config.TimePeriod is not null && available.SideDeck is { } filtered)
            ValidateSideDeck(filtered, $"{label}.sideDeck 按年代筛选后", cards, missions, heroes);
        if (config.StartingUpgrade is { } upgrade)
        {
            Require(upgrade.ShopSearch is null && upgrade.ShopTiers is { } startingTiers && ValidShopTiers(startingTiers),
                $"{label}.startingUpgrade.shopTiers 无效");
            Require(upgrade.DrawPerTier is null or > 0, $"{label}.startingUpgrade.drawPerTier 必须是正整数");
        }
        foreach (var step in book.Flow!.Steps.Where(step => step.PreparationAfter is not null))
        {
            var shopTiers = step.PreparationAfter!.ShopTiers;
            Require(shopTiers is not null && ValidShopTiers(shopTiers),
                $"故事书 {book.Id} 的节点 {step.Id} 的 preparationAfter.shopTiers 无效");
            Require(step.PreparationAfter.DrawPerTier is null or > 0,
                $"故事书 {book.Id} 的节点 {step.Id} 的 preparationAfter.drawPerTier 必须是正整数");
            if (step.PreparationAfter.ShopSearch is { } search)
                Require(tiers.Contains(search.Tier) && search.Discount > 0 && search.ResultIds is { Length: > 0 }
                    && search.ResultIds.Distinct().Count() == search.ResultIds.Length
                    && search.ResultIds.All(id => id is not null && step.ByResult?.GetValueOrDefault(id)?.Next is not null),
                    $"故事书 {book.Id} 的节点 {step.Id} 的 preparationAfter.shopSearch 须指定商店档位、正数折扣和有后续节点的结果");
        }

        bool ValidShopTiers(string[] values) => values.All(tiers.Contains) && values.Distinct().Count() == values.Length;

        if (config.Supply is { } supply)
        {
            Require(supply.CardIds is { Length: > 0 } && supply.CreditsPerCrate >= 0
                && (long)supply.CreditsPerCrate * supply.CardIds.Length <= int.MaxValue
                && supply.CardIds.All(id => id is not null && cards.TryGetValue(id, out var card)
                    && card.Side is null or "" or "p2" && card.Preparation is not { AgendaKind: not null }
                    && !deckCards.Contains(id)),
                $"{label}.supply 的 cardIds 或 creditsPerCrate 无效");
            if (supply.Collection is { } collection)
                Require(collection.CardIds is { Length: >= 2 }
                    && collection.CardIds.Distinct().Count() == collection.CardIds.Length
                    && collection.CardIds.All(id => supply.CardIds.Count(cardId => cardId == id) == 1)
                    && collection.RewardCardDefId is { } rewardId && !supply.CardIds.Contains(rewardId)
                    && cards.TryGetValue(rewardId, out var reward) && reward.Side is null or "" or "p2"
                    && reward.Preparation?.AgendaKind is null,
                    $"{label}.supply.collection 需要至少两种各一张的补给牌和一张独立的英雄方奖励牌");
        }

        var awards = config.StartingAwards ?? [];
        Require(awards.All(award => award is { HeroCount: > 0, EachHeroCardIds: not null }
            && award.EachHeroCardIds.All(id => id is not null && cards.TryGetValue(id, out var card)
                && card.Side is null or "" or "p2" && card.Preparation?.AgendaKind is null))
            && awards.Select(award => award.HeroCount).Distinct().Count() == awards.Length,
            $"{label}.startingAwards 的人数或奖励卡无效");

        foreach (var reward in book.ConfiguredRewards(package))
        {
            // 候选牌要公开展示给双方，保密的议程牌不能放进来。
            Require((reward.ChooseCardDefIds ?? []).All(id => cards.TryGetValue(id, out var option)
                && (string.IsNullOrEmpty(option.Side) || option.Side == reward.Seat) && option.Preparation?.AgendaKind is null),
                $"故事书 {book.Id} 的候选奖励牌 {reward.Name} 无效");
            Require(reward.CardDefId is null || (reward.Kind == "item" && reward.Amount >= 0
                && cards.TryGetValue(reward.CardDefId, out var card)
                && (string.IsNullOrEmpty(card.Side) || card.Side == reward.Seat)
                && (card.Preparation?.AgendaKind is null || reward.Seat == "p1" && ValidAgenda(card, "agenda", missions))),
                $"故事书 {book.Id} 的卡牌奖励 {reward.Name} 无效");
        }
    }

    private static void ValidatePrerequisites(PreparationDeck deck, string label)
    {
        if (deck.Prerequisites is not { } prerequisites)
            return;
        Require(deck.Kind is "heroClass" or "commanderClass", $"{label}.prerequisites 只用于职业组");
        Require(prerequisites.All(pair => deck.CardIds.Contains(pair.Key) && !deck.StartingCardIds!.Contains(pair.Key)
            && pair.Value is { Length: > 0 } && pair.Value.All(deck.CardIds.Contains)
            && pair.Value.Distinct().Count() == pair.Value.Length),
            $"{label}.prerequisites 必须引用组内卡牌且前置项不能重复");

        // 从无需前置的卡开始解锁，剩下的卡之间一定有循环依赖。
        var unlocked = deck.CardIds.Where(id => !prerequisites.ContainsKey(id)).ToHashSet();
        while (prerequisites.Any(pair => pair.Value.All(unlocked.Contains) && unlocked.Add(pair.Key)))
        {
        }
        Require(unlocked.Count == deck.CardIds.Length, $"{label}.prerequisites 存在循环依赖");
    }

    private static void ValidateSideDeck(StorySideDeck deck, string label, Dictionary<string, CardDef> cards,
        Dictionary<string, StoryMission> missions, HashSet<string> heroes)
    {
        Require(deck.Personal is not null && deck.Chosen is not null && deck.Random is not null,
            $"{label} 缺少 personal、chosen 或 random");
        Require(deck.ChooseCount >= 0 && deck.ChooseCount <= deck.Chosen!.Length
            && deck.RandomCount >= 0 && deck.RandomCount <= deck.Random!.Length
            && deck.DrawAfterFirst >= 0 && deck.DrawAfterSide >= 0, $"{label} 的选取或翻牌数量无效");
        var seenMissions = new HashSet<string>();
        var seenCards = new HashSet<string>();
        bool ValidCard(string? cardId, string? missionId) => cardId is not null && cards.ContainsKey(cardId)
            && missionId is not null && missions.GetValueOrDefault(missionId)?.Kind == "side"
            && seenMissions.Add(missionId) && seenCards.Add(cardId);

        Require(deck.Personal!.All(card => card is not null && heroes.Contains(card.HeroUnitDefId)
            && ValidCard(card.CardDefId, card.MissionId)), $"{label}.personal 的英雄、卡牌或任务无效或重复");
        var chosen = deck.Chosen!;
        Require(chosen.All(card => card is not null && ValidCard(card.CardDefId, card.MissionId)),
            $"{label}.chosen 的卡牌或任务无效或重复");
        Require(deck.Random!.All(card => card is not null && ValidCard(card.CardDefId, card.MissionId)),
            $"{label}.random 的卡牌或任务无效或重复");
        if (deck.Threat is { } threat)
            Require(threat.Cards is not null && threat.Cards.All(card => card is not null && ValidCard(card.CardDefId, card.MissionId)
                    && card.RewardCardDefId is not null && cards.ContainsKey(card.RewardCardDefId))
                && threat.Cards.Select(card => card.RewardCardDefId).Distinct().Count() == threat.Cards.Length
                && threat.DrawAfterFirst >= 0
                && (threat.DrawAfterMissions ?? []).All(item => missions.ContainsKey(item.Key) && item.Value > 0),
                $"{label}.threat 的卡牌、任务、奖励牌或翻牌数量无效或重复");
        var allyKeys = chosen.Where(card => card.AllyKey is not null).Select(card => card.AllyKey);
        Require(chosen.Count(card => card.AllyKey is null) + allyKeys.Distinct().Count() >= deck.ChooseCount,
            $"{label}.chosen 无法选出规定数量且盟友不重复的卡");
    }

    private static bool ValidAgenda(CardDef card, string kind, Dictionary<string, StoryMission> missions) =>
        (kind, card.Preparation?.AgendaKind, card.Preparation?.MissionId) switch
        {
            (not "agenda", null, null) => true,
            ("agenda", "secret" or "ongoing", null) => true,
            ("agenda", "sideMission", { } missionId) => missions.GetValueOrDefault(missionId)?.Kind == "side",
            ("agenda", "forcedMission", { } missionId) => missions.GetValueOrDefault(missionId)?.Kind == "forced",
            _ => false
        };
}

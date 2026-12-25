using System.Text.Json.Serialization;
using Tactable.Server.Content;

namespace Tactable.Server.Stories;

public sealed record StoryPreparation(PreparationDeck[] Decks, PreparationAgenda? Agenda, PreparationShop? Shop,
    PreparationBalances StartingBalances, PreparationAward[]? StartingAwards)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StorySideDeck? SideDeck { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PreparationSupply? Supply { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PreparationAfter? StartingUpgrade { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TimePeriod { get; init; }

    // 规则参考手册第 4、24 页。支线按张筛选，议程只要一张超出年代就排除整套。
    internal StoryPreparation ForTimePeriod(Dictionary<string, CardDef> cards)
    {
        if (TimePeriod is not { } period)
            return this;
        bool Available(string id) => cards[id].TimePeriod is not { } range
            || range.Min <= period && period <= range.Max;
        return this with
        {
            Decks = Decks.Where(deck => deck.Kind != "agenda" || deck.CardIds.All(Available)).ToArray(),
            SideDeck = SideDeck is null ? null : SideDeck with
            {
                Personal = SideDeck.Personal.Where(card => Available(card.CardDefId)).ToArray(),
                Chosen = SideDeck.Chosen.Where(card => Available(card.CardDefId)).ToArray(),
                Random = SideDeck.Random.Where(card => Available(card.CardDefId)).ToArray(),
                Threat = SideDeck.Threat is null ? null : SideDeck.Threat with
                    { Cards = SideDeck.Threat.Cards.Where(card => Available(card.CardDefId)).ToArray() }
            }
        };
    }
}

public sealed record StorySideDeck(StoryPersonalSideCard[] Personal, StoryChosenSideCard[] Chosen, StorySideCard[] Random,
    [property: JsonRequired] int ChooseCount, [property: JsonRequired] int RandomCount,
    [property: JsonRequired] int DrawAfterFirst, [property: JsonRequired] int DrawAfterSide)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryThreatDeck? Threat { get; init; }
}

// 和支线分开洗、分开翻的威胁任务。DrawAfterMissions 的键是任务编号，结算那一场后再翻几张。
public sealed record StoryThreatDeck(StoryThreatCard[] Cards, [property: JsonRequired] int DrawAfterFirst,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Dictionary<string, int>? DrawAfterMissions);

// RewardCardDefId 是任务生效期间归指挥官方的奖励牌。
public sealed record StoryThreatCard(string CardDefId, string MissionId, string RewardCardDefId);

public sealed record StorySideCard(string CardDefId, string MissionId);
public sealed record StoryPersonalSideCard(string CardDefId, string MissionId, string HeroUnitDefId);
public sealed record StoryChosenSideCard(string CardDefId, string MissionId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AllyKey);

public sealed record PreparationDeck(string Id, string Kind, string Currency, string[] CardIds,
    string? UnitDefId, string? Tier, string[]? StartingCardIds)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NameZh { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string[]>? Prerequisites { get; init; }
}

public sealed record PreparationSupply(string[] CardIds, [property: JsonRequired] int CreditsPerCrate)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SupplyCollection? Collection { get; init; }
}

public sealed record SupplyCollection(string[] CardIds, string RewardCardDefId);

public sealed record PreparationAgenda(
    [property: JsonRequired] int SetsToChoose, [property: JsonRequired] int CardsPerSet, [property: JsonRequired] int Draw)
{
    // 指挥官方整备结束时手里和场上合计最多留几张议程，省略时不限。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Limit { get; init; }
}
public sealed record PreparationShop([property: JsonRequired] int DrawPerTier,
    [property: JsonRequired] int SellRoundUpTo, [property: JsonRequired] int SellUnpricedFor);
public sealed record PreparationBalances([property: JsonRequired] int HeroXp, [property: JsonRequired] int CommanderXp,
    [property: JsonRequired] int Credits, [property: JsonRequired] int Influence)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? CreditsPerHero { get; init; }
}
public sealed record PreparationAward([property: JsonRequired] int HeroCount, string[] EachHeroCardIds);
public sealed record PreparationAfter(string[] ShopTiers)
{
    // 只改这一轮每个档位抽几张，省略时用 shop.drawPerTier。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DrawPerTier { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ShopSearch? ShopSearch { get; init; }
}

public sealed record ShopSearch(string Tier, int Discount, string[] ResultIds);

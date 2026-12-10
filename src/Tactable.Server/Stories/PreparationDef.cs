using System.Text.Json.Serialization;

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
}

public sealed record StorySideDeck(StoryPersonalSideCard[] Personal, StoryChosenSideCard[] Chosen, StorySideCard[] Random,
    [property: JsonRequired] int ChooseCount, [property: JsonRequired] int RandomCount,
    [property: JsonRequired] int DrawAfterFirst, [property: JsonRequired] int DrawAfterSide);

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

public sealed record PreparationSupply(string[] CardIds, [property: JsonRequired] int CreditsPerCrate);

public sealed record PreparationAgenda(
    [property: JsonRequired] int SetsToChoose, [property: JsonRequired] int CardsPerSet, [property: JsonRequired] int Draw);
public sealed record PreparationShop([property: JsonRequired] int DrawPerTier,
    [property: JsonRequired] int SellRoundUpTo, [property: JsonRequired] int SellUnpricedFor);
public sealed record PreparationBalances([property: JsonRequired] int HeroXp, [property: JsonRequired] int CommanderXp,
    [property: JsonRequired] int Credits, [property: JsonRequired] int Influence)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? CreditsPerHero { get; init; }
}
public sealed record PreparationAward([property: JsonRequired] int HeroCount, string[] EachHeroCardIds);
public sealed record PreparationAfter(string[] ShopTiers);

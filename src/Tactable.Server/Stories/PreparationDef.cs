using System.Text.Json.Serialization;

namespace Tactable.Server.Stories;

public sealed record StoryPreparation(PreparationDeck[] Decks, PreparationAgenda? Agenda, PreparationShop? Shop,
    PreparationBalances StartingBalances, PreparationAward[]? StartingAwards);

public sealed record PreparationDeck(string Id, string Kind, string Currency, string[] CardIds,
    string? UnitDefId, string? Tier, string[]? StartingCardIds)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NameZh { get; init; }
}

public sealed record PreparationAgenda(
    [property: JsonRequired] int SetsToChoose, [property: JsonRequired] int CardsPerSet, [property: JsonRequired] int Draw);
public sealed record PreparationShop([property: JsonRequired] int DrawPerTier,
    [property: JsonRequired] int SellRoundUpTo, [property: JsonRequired] int SellUnpricedFor);
public sealed record PreparationBalances([property: JsonRequired] int HeroXp, [property: JsonRequired] int CommanderXp,
    [property: JsonRequired] int Credits, [property: JsonRequired] int Influence);
public sealed record PreparationAward([property: JsonRequired] int HeroCount, string[] EachHeroCardIds);
public sealed record PreparationAfter(string[] ShopTiers);

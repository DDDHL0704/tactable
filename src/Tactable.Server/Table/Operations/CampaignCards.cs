using Tactable.Server.Campaigns;
using Tactable.Server.Content;

namespace Tactable.Server.Table;

internal sealed record AgendaChange(Guid Player, OwnedCard Card, string Action, int? Version);

internal static class CampaignCards
{
    public static void Initialize(BoardState board, Campaign campaign)
    {
        if (campaign.Preparation is null)
            return;
        var story = campaign.Story!;
        CampaignSupply.Initialize(board, story.Book.Preparation?.Supply);
        foreach (var hero in story.Heroes)
            board.Zones.Add(new($"p2-hero-{hero.Id}", "p2", "play", ContentName.Display(hero.Name, hero.NameZh), "all", []));
        foreach (var owned in campaign.OwnedCards)
        {
            var definition = story.Package.Cards.Single(card => card.Id == owned.CardDefId);
            if (definition.Preparation is { AgendaKind: "sideMission" or "forcedMission" } or { DeploymentOnly: true })
                continue;
            var secret = owned.Visibility == "owner";
            var zoneId = secret ? $"{owned.Seat}-hand" : owned.HeroId is { } hero ? $"p2-hero-{hero}" : $"{owned.Seat}-play";
            board.Zones.Single(zone => zone.Id == zoneId).Cards.Add(Instance(owned, secret));
        }
    }

    public static CardView? Remove(BoardState board, string ownedCardId)
    {
        foreach (var zone in board.Zones)
        {
            var index = zone.Cards.FindIndex(card => card.OwnedCardId == ownedCardId);
            if (index < 0)
                continue;
            var card = zone.Cards[index];
            zone.Cards.RemoveAt(index);
            return card;
        }
        return null;
    }

    public static void Reveal(BoardState board, OwnedCard card, bool placeIfMissing)
    {
        var current = Remove(board, card.Id);
        if (current is null && !placeIfMissing)
            return;
        board.Zones.Single(zone => zone.Id == $"{card.Seat}-play").Cards.Add(
            (current ?? Instance(card, secret: false)) with { FaceUp = true, SecretOwner = null });
    }

    private static CardView Instance(OwnedCard card, bool secret) =>
        new(RoomState.NewId(), card.CardDefId, !secret, false)
        {
            OwnedCardId = card.Id,
            SecretOwner = secret ? card.Seat : null
        };
}

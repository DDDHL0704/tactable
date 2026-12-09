using System.Text.Json.Serialization;
using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table;

namespace Tactable.Server.Campaigns;

public sealed record RewardPreview(CampaignSides Sides, string[] Notes,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? CampaignVersion = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CardGrant[]? CardGrants { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ResourceGrant[]? ResourceGrants { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? OwnerNotes { get; init; }

    internal RewardPreview ForSeat(string? seat) => this with
    {
        CardGrants = CardGrants?.Where(grant => grant.Visibility == "all" || grant.Seat == seat).ToArray(),
        Notes = seat == "p1" && OwnerNotes is not null ? [.. Notes, .. OwnerNotes] : Notes,
        OwnerNotes = null
    };
}

public sealed record CardGrant(string Id, string CardDefId, int Count, string Seat, string? HeroId,
    bool? ChooseHero, string Visibility);
public sealed record ResourceGrant(string Id, string Resource, int Amount, string Seat, string? HeroId, bool? ChooseHero)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Label { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Editable { get; init; }
}

internal sealed record ResourceAmountEdit(string GrantId, [property: JsonRequired] int Amount);
internal sealed record RewardRecipient(string GrantId, string HeroId);

internal static class CampaignRewards
{
    public static RewardPreview Apply(Campaign campaign, IEnumerable<Reward> rewards, BoardState board)
    {
        var heroes = campaign.Story!.Heroes;
        var values = new Dictionary<string, List<CampaignValue>>
        {
            ["p1"] = [.. campaign.Sides.P1.Values], ["p2"] = [.. campaign.Sides.P2.Values]
        };
        var items = new Dictionary<string, List<CampaignItem>>
        {
            ["p1"] = [.. campaign.Sides.P1.Items], ["p2"] = [.. campaign.Sides.P2.Items]
        };
        var notes = new List<string>();
        var ownerNotes = new List<string>();
        var cardGrants = new List<CardGrant>();
        var resourceGrants = new List<ResourceGrant>();
        var prepared = campaign.Preparation is not null;
        var fixedBalances = campaign.Sides;
        foreach (var reward in rewards)
        {
            var name = ContentName.Display(reward.Name, reward.NameZh);
            if (!string.IsNullOrWhiteSpace(reward.TextZh ?? reward.Text) || reward.Kind == "note")
            {
                var privateCard = prepared && reward.CardDefId is { } id
                    && campaign.Story.Package.Cards.Single(card => card.Id == id).Preparation?.AgendaKind == "secret";
                (privateCard ? ownerNotes : notes).Add(ContentName.Display(reward.Text ?? name, reward.TextZh));
            }
            if (reward.Kind == "note")
                continue;

            var multiplier = reward.Unit switch
            {
                "perHero" => heroes.Length,
                "perTrackerStep" => Math.Max(0, board.Trackers.Find(tracker => tracker.Id == reward.TrackerId)?.Value ?? 0) / reward.Step!.Value,
                _ => 1
            };
            var amount = checked((reward.Amount ?? 0) * multiplier);
            if (amount == 0)
                continue;
            if (prepared && (reward.CardDefId is not null || reward.Resource is not null))
            {
                var heroIds = reward.Unit == "eachHero" && reward.Seat == "p2"
                    ? heroes.Select(hero => (string?)hero.Id).ToArray() : [reward.HeroId];
                foreach (var heroId in heroIds)
                {
                    var pick = reward.ChooseHero == true ? true : (bool?)null;
                    if (reward.CardDefId is { } cardId)
                    {
                        var visibility = campaign.Story.Package.Cards.Single(card => card.Id == cardId)
                            .Preparation?.AgendaKind == "secret" ? "owner" : "all";
                        cardGrants.Add(new(RoomState.NewId(), cardId, amount, reward.Seat, heroId, pick, visibility));
                    }
                    else if (reward.Resource is { } resource)
                    {
                        resourceGrants.Add(new(RoomState.NewId(), resource, amount, reward.Seat, heroId, pick));
                        if (pick is null)
                            fixedBalances = PreparationRules.AddBalance(campaign, fixedBalances, reward.Seat, resource, heroId, amount);
                    }
                }
                continue;
            }
            IEnumerable<string?> groups = reward.Unit == "eachHero"
                ? heroes.Select(hero => (string?)ContentName.Display(hero.Name, hero.NameZh))
                : [reward.Group];
            foreach (var group in groups)
            {
                if (reward.Kind == "item")
                    AddItem(items[reward.Seat], reward, name, group, amount);
                else
                    AddValue(values[reward.Seat], name, group, amount);
            }
        }

        if (prepared && campaign.Story.Book.Preparation?.Supply is { } supply
            && board.Zones.Any(zone => zone.Id == CampaignSupply.ZoneId))
        {
            var amount = checked(board.ClaimedSupplyCrates * supply.CreditsPerCrate);
            resourceGrants.Add(new("supply-crates", "credits", amount, "p2", null, null)
            {
                Label = "补给箱", Editable = true
            });
            fixedBalances = PreparationRules.AddBalance(campaign, fixedBalances, "p2", "credits", null, amount);
        }

        var sides = new CampaignSides(new(values["p1"].ToArray(), items["p1"].ToArray()),
            new(values["p2"].ToArray(), items["p2"].ToArray()));
        if (prepared)
            sides = PreparationRules.KeepResourceRows(fixedBalances, sides);
        return new(sides, notes.ToArray(), campaign.Version)
        {
            CardGrants = cardGrants.Count == 0 ? null : cardGrants.ToArray(),
            ResourceGrants = resourceGrants.Count == 0 ? null : resourceGrants.ToArray(),
            OwnerNotes = ownerNotes.Count == 0 ? null : ownerNotes.ToArray()
        };
    }

    public static RewardPreview EditAmounts(Campaign campaign, RewardPreview preview, ResourceAmountEdit[] edits)
    {
        var grants = preview.ResourceGrants?.ToArray() ?? [];
        var sides = preview.Sides;
        var edited = new HashSet<string>();
        foreach (var edit in edits)
        {
            if (edit is null || edit.Amount < 0 || !edited.Add(edit.GrantId))
                throw new OperationError("奖励金额无效或重复");
            var index = Array.FindIndex(grants, grant => grant.Editable && grant.Id == edit.GrantId);
            if (index < 0)
                throw new OperationError("找不到可编辑的奖励");
            var grant = grants[index];
            grants[index] = grant with { Amount = edit.Amount };
            sides = PreparationRules.AddBalance(campaign, sides, grant.Seat, grant.Resource, grant.HeroId, edit.Amount - grant.Amount);
        }

        return preview with { ResourceGrants = grants, Sides = sides };
    }

    public static Campaign Confirm(Campaign campaign, CampaignSettlement settlement, RewardPreview preview)
    {
        var cards = preview.CardGrants ?? [];
        var resources = preview.ResourceGrants ?? [];
        var cardRecipients = Recipients(settlement.CardRecipients, cards.Where(grant => grant.ChooseHero == true).Select(grant => grant.Id));
        var resourceRecipients = Recipients(settlement.ResourceRecipients, resources.Where(grant => grant.ChooseHero == true).Select(grant => grant.Id));
        var story = campaign.Story!;
        var sides = PreparationRules.KeepResourceRows(campaign.Sides, settlement.Sides);
        var owned = campaign.OwnedCards.ToList();
        foreach (var grant in cards)
        {
            var hero = grant.ChooseHero == true ? cardRecipients[grant.Id] : grant.HeroId;
            PreparationRules.RequireHero(story, grant.Seat, hero);
            for (var index = 0; index < grant.Count; index++)
                owned.Add(PreparationRules.NewCard(story, grant.CardDefId, grant.Seat, hero, "reward"));
        }
        foreach (var grant in resources)
        {
            var hero = grant.ChooseHero == true ? resourceRecipients[grant.Id] : grant.HeroId;
            sides = PreparationRules.AddBalance(campaign, sides, grant.Seat, grant.Resource, hero, grant.Amount);
        }
        return campaign with { Sides = sides, OwnedCards = owned.ToArray() };
    }

    private static Dictionary<string, string> Recipients(RewardRecipient[]? recipients, IEnumerable<string> expected)
    {
        var choices = new Dictionary<string, string>();
        foreach (var recipient in recipients ?? [])
            if (recipient is null || string.IsNullOrWhiteSpace(recipient.HeroId) || string.IsNullOrWhiteSpace(recipient.GrantId)
                || !choices.TryAdd(recipient.GrantId, recipient.HeroId))
                throw PreparationRules.BadRequest("奖励接收者无效或重复");
        if (!choices.Keys.ToHashSet().SetEquals(expected))
            throw PreparationRules.BadRequest("请选择每项奖励的接收英雄");
        return choices;
    }

    private static void AddValue(List<CampaignValue> values, string name, string? group, int amount)
    {
        var index = values.FindIndex(item => item.Resource is null && item.Name == name && item.Group == group);
        if (index < 0)
            values.Add(new(name, amount, group));
        else
            values[index] = values[index] with { Value = values[index].Value + amount };
    }

    private static void AddItem(List<CampaignItem> items, Reward reward, string name, string? group, int amount)
    {
        var index = items.FindIndex(item => item.Name == name && item.Group == group && item.CardDefId == reward.CardDefId);
        var count = Math.Max(0, checked((index < 0 ? 0 : items[index].Count) + amount));
        if (index >= 0)
            items[index] = items[index] with { Count = count };
        else if (count > 0)
            items.Add(new(name, count, reward.CardDefId, group));
    }
}

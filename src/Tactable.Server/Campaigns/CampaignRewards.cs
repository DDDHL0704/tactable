using System.Text.Json.Serialization;
using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table;

namespace Tactable.Server.Campaigns;

public sealed record RewardPreview(CampaignSides Sides, string[] Notes,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? CampaignVersion = null);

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
        foreach (var reward in rewards)
        {
            var name = ContentName.Display(reward.Name, reward.NameZh);
            if (!string.IsNullOrWhiteSpace(reward.TextZh ?? reward.Text) || reward.Kind == "note")
                notes.Add(ContentName.Display(reward.Text ?? name, reward.TextZh));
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

        return new(new(new(values["p1"].ToArray(), items["p1"].ToArray()),
            new(values["p2"].ToArray(), items["p2"].ToArray())), notes.ToArray(), campaign.Version);
    }

    private static void AddValue(List<CampaignValue> values, string name, string? group, int amount)
    {
        var index = values.FindIndex(item => item.Name == name && item.Group == group);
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

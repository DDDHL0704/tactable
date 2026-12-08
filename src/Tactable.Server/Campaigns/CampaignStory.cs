using System.Text.Json.Serialization;
using Tactable.Server.Content;
using Tactable.Server.Stories;

namespace Tactable.Server.Campaigns;

internal sealed record CampaignHero(string Id, string UnitDefId, string Name, string? NameZh);
internal sealed record ForcedMission(string MissionId, int? ThreatLevel);

internal sealed record CampaignStory(
    string StorybookId, PackageDef Package, Dictionary<string, Guid> Players, CampaignHero[] Heroes, string? StepId)
{
    public string[]? SideChoices { get; init; }
    public ForcedMission[] Forced { get; init; } = [];
    public string? ActiveMissionId { get; init; }
    public string? CampaignWinner { get; init; }
    public string? PendingWinner { get; init; }

    [JsonIgnore]
    public Storybook Book => Package.Storybooks.Single(book => book.Id == StorybookId);
    [JsonIgnore]
    public StoryStep? Step => Book.Flow!.Steps.FirstOrDefault(step => step.Id == StepId);

    public string? SeatOf(Guid? player) => player is null ? null : Players.FirstOrDefault(pair => pair.Value == player).Key;

    public (string[] Next, string? ChooseBy) Available(CampaignTask[] tasks)
    {
        if (Forced.FirstOrDefault() is { } forced)
            return ([forced.MissionId], null);
        if (Step is { Kind: "mission" } step)
            return ([step.MissionId!], null);
        if (Step is not { Kind: "choice" } choice)
            return ([], null);

        var settled = tasks.Where(task => task.Status == "settled").Select(task => task.MissionId).ToHashSet();
        return (choice.MissionIds!.Where(id => !settled.Contains(id) && (SideChoices is null || SideChoices.Contains(id))).ToArray(),
            choice.ChooseBy);
    }
}

internal sealed record CampaignStoryView(
    string StorybookId, string? Active, CampaignPlayedMission[] Played, string[] Next,
    string? ChoicesBy, string? CampaignWinner, Dictionary<string, bool> Seats, string You, int PackageVersion,
    CampaignHero[] Heroes)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? SideChoices { get; init; }

    public static CampaignStoryView? Create(Campaign campaign, Guid? player)
    {
        if (campaign.Story is not { } story || story.SeatOf(player) is not { } seat)
            return null;
        var (next, chooseBy) = story.Available(campaign.Tasks);
        return new(story.StorybookId, story.ActiveMissionId,
            campaign.Tasks.Where(task => task.MissionId is not null)
                .Select(task => new CampaignPlayedMission(task.MissionId!, task.Winner, task.Status)).ToArray(),
            story.ActiveMissionId is null ? next : [], story.ActiveMissionId is null ? chooseBy : null,
            story.CampaignWinner, new() { ["p1"] = story.Players.ContainsKey("p1"), ["p2"] = story.Players.ContainsKey("p2") },
            seat, story.Package.Version, story.Heroes) { SideChoices = story.SideChoices };
    }
}

internal sealed record CampaignPlayedMission(string MissionId, string? Winner, string Status);
internal sealed record SideChoicesRequest(string[] MissionIds);

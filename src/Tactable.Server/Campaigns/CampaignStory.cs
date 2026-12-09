using System.Text.Json.Serialization;
using Tactable.Server.Content;
using Tactable.Server.Stories;

namespace Tactable.Server.Campaigns;

internal sealed record CampaignHero(string Id, string UnitDefId, string Name, string? NameZh);
internal sealed record ForcedMission(string MissionId, int? ThreatLevel, string? AgendaCardId = null);
internal sealed record AgendaSideMission(string MissionId, string OwnedCardId);
internal sealed record CampaignSkippedStep(string StepId, string By, int AfterTasks);

internal sealed record CampaignStory(
    string StorybookId, PackageDef Package, Dictionary<string, Guid> Players, CampaignHero[] Heroes, string? StepId)
{
    public string[]? SideChoices { get; init; }
    public CampaignSkippedStep[] Skipped { get; init; } = [];
    public ForcedMission[] Forced { get; init; } = [];
    public AgendaSideMission[] AgendaSides { get; init; } = [];
    public bool ActiveAgendaSide { get; init; }
    public string? ActiveMissionId { get; init; }
    public string? CampaignWinner { get; init; }
    public string? PendingWinner { get; init; }
    public CardGrant[] DeferredCards { get; init; } = [];
    public ResourceGrant[] DeferredResources { get; init; } = [];

    [JsonIgnore]
    public Storybook Book => Package.Storybooks.Single(book => book.Id == StorybookId);
    [JsonIgnore]
    public StoryStep? Step => Book.Flow!.Steps.FirstOrDefault(step => step.Id == StepId);
    [JsonIgnore]
    public bool CanRegisterSideChoices => Forced.Length == 0 && Step is { Kind: "choice" } choice && IsSideChoice(choice);
    [JsonIgnore]
    public StoryStep? SkippableStep => Forced.Length == 0 && Step is { SkipTo: not null } step ? step : null;
    [JsonIgnore]
    public string? SkipSeat => UsesDeckAtSideChoice ? "p2" : SkippableStep?.ChooseBy;

    public string? SeatOf(Guid? player) => player is null ? null : Players.FirstOrDefault(pair => pair.Value == player).Key;

    public bool IsAgendaSide(string? missionId) => Forced.Length == 0 && Step is { } step
        && step.MissionId != missionId && step.MissionIds?.Contains(missionId) != true
        && AgendaSides.Any(task => task.MissionId == missionId);

    public CampaignStory RemoveAgendaMission(string ownedCardId) => this with
    {
        Forced = Forced.Where(task => task.AgendaCardId != ownedCardId).ToArray(),
        AgendaSides = AgendaSides.Where(task => task.OwnedCardId != ownedCardId).ToArray()
    };

    internal bool UsesDeckAtSideChoice => Book.Preparation?.SideDeck is not null
        && Step is { Kind: "choice" } choice && IsSideChoice(choice);

    private string[] ExtraAgendaSideIds() => UsesDeckAtSideChoice ? []
        : AgendaSides.Select(task => task.MissionId).Where(IsAgendaSide).ToArray();

    public (string[] Next, string? ChooseBy) Available(CampaignTask[] tasks, CampaignSideDeck? deck)
    {
        var (next, chooser) = FlowAvailable(tasks, deck);
        return ([.. next, .. ExtraAgendaSideIds()], chooser);
    }

    public (string[] Next, string? ChooseBy) FlowAvailable(CampaignTask[] tasks, CampaignSideDeck? deck = null)
    {
        if (Forced.FirstOrDefault() is { } forced)
            return ([forced.MissionId], null);
        if (Step is { Kind: "mission" } step)
            return ([step.MissionId!], null);
        if (Step is not { Kind: "choice" } choice)
            return ([], null);
        if (!IsSideChoice(choice))
            return (choice.MissionIds!, choice.ChooseBy);

        var settled = tasks.Where(task => task.Status == "settled").Select(task => task.MissionId).ToHashSet();
        if (UsesDeckAtSideChoice)
        {
            var eligible = (deck?.Revealed.Select(card => card.MissionId) ?? [])
                .Concat(AgendaSides.Select(task => task.MissionId)).ToHashSet();
            return (choice.MissionIds!.Where(id => !settled.Contains(id) && eligible.Contains(id)).ToArray(), "p2");
        }
        return (choice.MissionIds!.Where(id => !settled.Contains(id) && (SideChoices is null || SideChoices.Contains(id))).ToArray(),
            choice.ChooseBy);
    }

    // 导入校验保证同一个选关节点的候选全部属于同一类。
    private bool IsSideChoice(StoryStep choice) =>
        Book.Missions.Any(mission => mission.Id == choice.MissionIds![0] && mission.Kind == "side");
}

internal sealed record CampaignStoryView(
    string StorybookId, string? Active, CampaignPlayedMission[] Played, string[] Next,
    string? ChoicesBy, string? CampaignWinner, Dictionary<string, bool> Seats, string You, int PackageVersion,
    CampaignHero[] Heroes)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? SideChoices { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CampaignSkippedStep[]? Skipped { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SkippableStepId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? AgendaSideMissionIds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? ResolvedAgendaCardIds { get; init; }

    public static CampaignStoryView? Create(Campaign campaign, Guid? player)
    {
        if (campaign.Story is not { } story || story.SeatOf(player) is not { } seat)
            return null;
        var (next, chooseBy) = story.Available(campaign.Tasks, campaign.Preparation?.SideDeck);
        var agendaIds = story.ActiveMissionId is null
            ? story.AgendaSides.Select(task => task.MissionId).Intersect(next).Where(id =>
                story.UsesDeckAtSideChoice || story.IsAgendaSide(id)).ToArray()
            : [];
        return new(story.StorybookId, story.ActiveMissionId,
            campaign.Tasks.Where(task => task.MissionId is not null)
                .Select(task => new CampaignPlayedMission(task.MissionId!, task.Winner, task.Status)).ToArray(),
            story.ActiveMissionId is null ? next : [], story.ActiveMissionId is null ? chooseBy : null,
            story.CampaignWinner, new() { ["p1"] = story.Players.ContainsKey("p1"), ["p2"] = story.Players.ContainsKey("p2") },
            seat, story.Package.Version, story.Heroes)
        {
            SideChoices = story.SideChoices,
            AgendaSideMissionIds = story.Forced.Length == 0 && agendaIds.Length > 0 ? agendaIds : null,
            ResolvedAgendaCardIds = campaign.Preparation is { } preparation
                ? campaign.OwnedCards.Where(card => card.VisibleTo(seat) && preparation.ResolvedAgendaCards.Contains(card.Id))
                    .Select(card => card.Id).ToArray() : null,
            Skipped = story.Skipped.Length == 0 ? null : story.Skipped,
            SkippableStepId = campaign.ActiveRoomId is null && story.SkippableStep is { } step && story.SkipSeat == seat
                ? step.Id : null
        };
    }
}

internal sealed record CampaignPlayedMission(string MissionId, string? Winner, string Status);
internal sealed record SideChoicesRequest(string[] MissionIds, int? Version = null);
internal sealed record SkipStoryStepRequest(string StepId, int? Version = null);

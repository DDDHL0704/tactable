using System.Text.Json.Serialization;
using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table;

namespace Tactable.Server.Campaigns;

internal sealed record CampaignHero(string Id, string UnitDefId, string Name, string? NameZh);
internal sealed record ForcedMission(string MissionId, int? ThreatLevel, string? AgendaCardId = null);
internal sealed record AgendaSideMission(string MissionId, string OwnedCardId);
internal sealed record CampaignSkippedStep(string StepId, string By, int AfterTasks)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryText? Story { get; init; }
}

internal sealed record CampaignReservation(string StepId, string? MissionId = null);

internal sealed record CampaignStory(
    string StorybookId, PackageDef Package, Dictionary<string, Guid> Players, CampaignHero[] Heroes, string? StepId)
{
    // 结算时才登记待选。旧档即使已经停在这个节点，也不补发关末选择。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CampaignReservation? Reservation { get; init; }
    [JsonIgnore]
    public bool NeedsReservation => Reservation is { MissionId: null };
    [JsonIgnore]
    public StoryStep? ReservationTarget => NeedsReservation
        ? Book.Flow!.Steps.Single(step => step.Id == Reservation!.StepId) : null;
    [JsonIgnore]
    public bool ReservedHere => Forced.Length == 0 && Reservation is { MissionId: not null } saved && saved.StepId == StepId;
    public string[]? SideChoices { get; init; }
    public CampaignSkippedStep[] Skipped { get; init; } = [];
    public ForcedMission[] Forced { get; init; } = [];
    public PreparationAfter? DeferredPreparation { get; init; }
    public AgendaSideMission[] AgendaSides { get; init; } = [];
    public bool ActiveAgendaSide { get; init; }
    public string? ActiveMissionId { get; init; }
    public string? CampaignWinner { get; init; }
    public string? PendingWinner { get; init; }
    public StoryText? Epilogue { get; init; }
    public StoryText? PendingEpilogue { get; init; }
    public CardGrant[] DeferredCards { get; init; } = [];
    public ResourceGrant[] DeferredResources { get; init; } = [];
    public CampaignEarnedVillain[] EarnedVillains { get; init; } = [];

    [JsonIgnore]
    public Storybook Book => Package.Storybooks.Single(book => book.Id == StorybookId);
    [JsonIgnore]
    public StoryStep? Step => Book.Flow!.Steps.FirstOrDefault(step => step.Id == StepId);
    [JsonIgnore]
    public bool Finished => StepId is null && Forced.Length == 0;
    [JsonIgnore]
    public bool CanRegisterSideChoices => !NeedsReservation && !ReservedHere && Forced.Length == 0 && Step is { Kind: "choice" } choice && IsSideChoice(choice);
    [JsonIgnore]
    public StoryStep? SkippableStep => !NeedsReservation && !ReservedHere && Forced.Length == 0 && Step is { SkipTo: not null } step ? step : null;
    [JsonIgnore]
    public string? SkipSeat => UsesDeckAtSideChoice ? "p2" : SkippableStep?.ChooseBy;

    public string? SeatOf(Guid? player) => player is null ? null : Players.FirstOrDefault(pair => pair.Value == player).Key;

    public bool IsAgendaSide(string? missionId) => Forced.Length == 0 && Step is { Kind: "choice" } step
        && IsSideChoice(step) && AgendaSides.Any(task => task.MissionId == missionId);

    public string? AgendaCardForMission(string missionId) =>
        Forced.FirstOrDefault(mission => mission.MissionId == missionId)?.AgendaCardId
        ?? AgendaSides.FirstOrDefault(mission => mission.MissionId == missionId)?.OwnedCardId;

    public CampaignStory RemoveAgendaMission(string ownedCardId) => this with
    {
        Forced = Forced.Where(task => task.AgendaCardId != ownedCardId).ToArray(),
        AgendaSides = AgendaSides.Where(task => task.OwnedCardId != ownedCardId).ToArray()
    };

    internal bool UsesDeckAtSideChoice => Book.Preparation?.SideDeck is not null
        && Step is { Kind: "choice" } choice && IsSideChoice(choice);

    public (string[] Next, string? ChooseBy) FlowAvailable(CampaignTask[] tasks, CampaignSideDeck? deck = null)
    {
        if (NeedsReservation)
            return ([], null);
        if (ReservedHere)
            return ([Reservation!.MissionId!], null);
        if (Forced.FirstOrDefault() is { } forced)
            return ([forced.MissionId], null);
        if (Step is { Kind: "mission" } step)
            return (CampaignTask.IsSettled(tasks, step.MissionId) ? [] : [step.MissionId!], null);
        if (Step is not { Kind: "choice" } choice)
            return ([], null);
        if (!IsSideChoice(choice))
            return (choice.MissionIds!.Where(id => !CampaignTask.IsSettled(tasks, id)).ToArray(), choice.ChooseBy);

        var settled = tasks.Where(task => task.Status == "settled").Select(task => task.MissionId).ToHashSet();
        var revealed = UsesDeckAtSideChoice ? (deck?.RevealedMissionIds ?? []).ToHashSet() : null;
        var ordinary = choice.MissionIds!.Where(id => revealed?.Contains(id) ?? (SideChoices is null || SideChoices.Contains(id)));
        var agenda = AgendaSides.Select(task => task.MissionId);
        return (ordinary.Union(agenda).Where(id => !settled.Contains(id)).ToArray(), UsesDeckAtSideChoice ? "p2" : choice.ChooseBy);
    }

    public CampaignBranch? PendingBranch(Campaign campaign)
    {
        if (campaign.ActiveRoomId is not null || (ReservationTarget ?? Step) is not { Kind: "choice" } step)
            return null;
        if (!NeedsReservation && (Forced.Length != 0 || PreparationRules.ReadyBlock(campaign) is not null))
            return null;
        var (next, seat) = NeedsReservation
            ? (step.MissionIds!.Where(id => !CampaignTask.IsSettled(campaign.Tasks, id)).ToArray(), step.ChooseBy)
            : FlowAvailable(campaign.Tasks, campaign.Preparation?.SideDeck);
        if (seat is null)
            return null;

        var options = next.Where(id => seat == "p2" || !IsAgendaSide(id)).Select(id =>
        {
            var mission = Book.Missions.Single(mission => mission.Id == id);
            var scenario = Package.Scenarios.Single(scenario => scenario.Id == mission.ScenarioId);
            return new ChoiceOptionView($"mission:{id}", ContentName.Display(scenario.Name, scenario.NameZh));
        }).ToList();
        if (step.SkipTo is not null && (NeedsReservation || seat == SkipSeat))
            options.Add(new("skip", NeedsReservation ? "跳过" : "跳过支线"));
        if (options.Count == 0)
            return null;

        if (NeedsReservation)
            return new($"reserve:{campaign.Version}:{step.Id}", seat, step.Id, "campaign.preparation",
                step.SkipTo is null ? "请选择下一张剧情任务，选定后不能更改" : "请选择要插入的任务，或跳过", [.. options]);
        var side = IsSideChoice(step);
        return new($"campaign:{campaign.Version}:{step.Id}", seat, step.Id,
            side ? "campaign.sideMission" : "campaign.nextMission",
            side ? "请选择支线任务" : "请选择下一关", [.. options]);
    }

    private CampaignReservation? NewReservation(string? nextStepId) =>
        Book.Flow!.Steps.FirstOrDefault(step => step.Id == nextStepId)?.ReserveStepId is { } target
            ? new(target) : null;

    public CampaignStory Skip(StoryStep step, string seat, int afterTasks) => this with
    {
        Skipped = [.. Skipped, new(step.Id, seat, afterTasks) { Story = step.SkipStory }],
        StepId = step.SkipTo,
        SideChoices = null,
        Reservation = NeedsReservation ? NewReservation(step.SkipTo) : Reservation
    };

    public CampaignStory Advance(CampaignResolution resolved, CampaignTask[] history, string? missionId)
    {
        // 终局路线可以先插入强制任务。队列结束后仍按主线结果宣布胜方和尾声。
        var lastRoute = resolved.StepId is null ? LastRoute(history) : null;
        var terminal = resolved.NextStepId is null;
        var finished = terminal && resolved.Forced.Length == 0;
        var winner = resolved.CampaignWinner ?? PendingWinner;
        if (winner is null && terminal)
            winner = lastRoute is { } original ? original.Route?.CampaignWinner ?? original.Task.Winner : resolved.Winner;
        var epilogue = terminal ? resolved.Epilogue ?? PendingEpilogue ?? lastRoute?.Route?.Epilogue : null;
        return this with
        {
            StepId = resolved.NextStepId,
            // 支线和强制任务不消费后续节点的选择。
            Reservation = resolved.StepId is null || (Reservation is { } saved && saved.StepId == resolved.NextStepId)
                ? Reservation : NewReservation(resolved.NextStepId),
            Forced = resolved.Forced,
            AgendaSides = AgendaSides.Where(task => task.MissionId != missionId).ToArray(),
            SideChoices = resolved.StepId is null ? SideChoices : null,
            PendingWinner = finished ? null : winner,
            CampaignWinner = finished ? winner : null,
            PendingEpilogue = finished ? null : epilogue,
            Epilogue = finished ? epilogue : null
        };
    }

    public (CampaignTask Task, StoryRoute? Route)? LastRoute(CampaignTask[] tasks)
    {
        // 旧存档已有任务结果和节点，可以恢复尚未单独保存的战役尾声。
        var task = tasks.LastOrDefault(task => task.Status == "settled" && task.StepId is not null);
        if (task is null)
            return null;
        var step = Book.Flow!.Steps.FirstOrDefault(step => step.Id == task.StepId);
        var route = task.ResultId is { } resultId ? step?.ByResult?.GetValueOrDefault(resultId) : null;
        return (task, route);
    }

    // 导入校验保证同一个选关节点的候选全部属于同一类。
    private bool IsSideChoice(StoryStep choice) =>
        Book.Missions.Any(mission => mission.Id == choice.MissionIds![0] && mission.Kind == "side");
}

internal sealed record CampaignEarnedVillain(string? SourceCardId, int ChoiceIndex, string UnitDefId);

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
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryText? Epilogue { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NextKind { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReservedMissionId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ChoiceView? Choice { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WaitingFor { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? ForcedQueue { get; init; }

    public static CampaignStoryView? Create(Campaign campaign, Guid? player)
    {
        if (campaign.Story is not { } story || story.SeatOf(player) is not { } seat)
            return null;
        var (next, chooseBy) = story.FlowAvailable(campaign.Tasks, campaign.Preparation?.SideDeck);
        var agendaIds = story.ActiveMissionId is null
            ? next.Where(story.IsAgendaSide).ToArray()
            : [];
        var pending = CampaignRewards.FinalReward(campaign);
        var branch = story.PendingBranch(campaign);
        var lastRoute = story.Finished && (story.Epilogue is null || story.CampaignWinner is null)
            ? story.LastRoute(campaign.Tasks) : null;
        var view = new CampaignStoryView(story.StorybookId, story.ActiveMissionId,
            campaign.Tasks.Where(task => task.MissionId is not null)
                .Select(task => new CampaignPlayedMission(task.MissionId!, task.Winner, task.Status)).ToArray(),
            story.ActiveMissionId is null ? next : [], story.ActiveMissionId is null ? chooseBy : null,
            story.CampaignWinner ?? lastRoute?.Route?.CampaignWinner ?? lastRoute?.Task.Winner, new() { ["p1"] = story.Players.ContainsKey("p1"), ["p2"] = story.Players.ContainsKey("p2") },
            seat, story.Package.Version, story.Heroes)
        {
            SideChoices = story.SideChoices,
            ReservedMissionId = story.Reservation?.MissionId,
            Choice = story.NeedsReservation ? branch?.View(seat)
                : PreparationEffects.Choice(campaign, seat) ?? PreparationRules.AgendaChoice(campaign, seat) ?? branch?.View(seat),
            WaitingFor = story.NeedsReservation ? (branch?.Seat == seat ? null : branch?.Seat)
                : PreparationEffects.HasEarnedVillainChoice(campaign) ? "p1"
                : PreparationRules.VisibleRound(campaign)?.CurrentSeat ?? (branch?.Seat != seat ? branch?.Seat : null),
            ForcedQueue = story.Forced.Length > 0 ? story.Forced.Select(mission => mission.MissionId).ToArray() : null,
            Epilogue = story.Epilogue ?? lastRoute?.Route?.Epilogue,
            NextKind = campaign.ActiveRoomId is not null || story.NeedsReservation ? null : story.Finished ? "epilogue"
                : story.ReservedHere ? "mission"
                : story.Forced.Length > 0 ? "forced" : story.Step?.Kind,
            AgendaSideMissionIds = story.Forced.Length == 0 && agendaIds.Length > 0 ? agendaIds : null,
            ResolvedAgendaCardIds = campaign.Preparation is { } preparation
                ? campaign.OwnedCards.Where(card => card.VisibleTo(seat) && preparation.ResolvedAgendaCards.Contains(card.Id))
                    .Select(card => card.Id).ToArray() : null,
            Skipped = story.Skipped.Length == 0 ? null : story.Skipped,
            SkippableStepId = campaign.ActiveRoomId is null && story.SkippableStep is { } step && story.SkipSeat == seat
                ? step.Id : null
        };
        // 先领完最后的奖励，再对双方公布胜方和尾声。
        return pending is null ? view : view with
        {
            CampaignWinner = null, Epilogue = null, NextKind = null,
            WaitingFor = pending.Value.Seat == seat ? null : pending.Value.Seat,
            Choice = PreparationEffects.Choice(campaign, seat)
        };
    }
}

internal sealed record CampaignPlayedMission(string MissionId, string? Winner, string Status);
internal sealed record SideChoicesRequest(string[] MissionIds, int? Version = null);
internal sealed record SkipStoryStepRequest(string StepId, int? Version = null);

internal sealed record CampaignBranch(string Id, string Seat, string StepId, string Kind, string Prompt,
    ChoiceOptionView[] Options)
{
    public static CampaignBranch Require(Campaign campaign, ChooseStoryBranch request, Guid? player)
    {
        if (campaign.Story?.PendingBranch(campaign) is not { } branch || branch.Id != request.ChoiceId)
            throw new CampaignException(StatusCodes.Status409Conflict, "选关待选已过期，请刷新战役");
        if (campaign.Story.SeatOf(player) != branch.Seat)
            throw new CampaignException(StatusCodes.Status403Forbidden, "仅指定座位可以选择任务");
        if (!branch.Options.Any(option => option.Id == request.OptionId))
            throw new CampaignException(StatusCodes.Status400BadRequest, "选关待选没有这个选项");
        return branch;
    }

    public ChoiceView View(string seat) => seat == Seat
        ? new(Options.Length, Id, Kind, Prompt, Options)
        : new(Options.Length);
}

internal sealed record ChooseStoryBranch(string ChoiceId, string OptionId, int Version);

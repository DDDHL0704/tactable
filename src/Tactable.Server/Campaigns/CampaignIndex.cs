namespace Tactable.Server.Campaigns;

// 大厅列表、进房认座位和推送版本号只用这几项。每份存档带着整个内容包，有十几 MB，不能为它们整份读一遍。
internal sealed record CampaignIndex(string Id, string Name, string PackageId, string? ActiveRoomId,
    DateTimeOffset UpdatedAt, int Version)
{
    // 以下几项只有故事书存档才有。
    public Dictionary<string, Guid>? Players { get; init; }
    public string? StorybookId { get; init; }
    public string? MissionId { get; init; }
    public string? PreparationSeat { get; init; }
    public int? SettledCount { get; init; }
    public string? LastSettledMissionId { get; init; }
    public string? LastWinner { get; init; }
    public CampaignProgress? Progress { get; init; }

    public string? SeatOf(Guid? player) =>
        player is null ? null : Players?.FirstOrDefault(pair => pair.Value == player).Key;

    public static CampaignIndex From(Campaign campaign)
    {
        var index = new CampaignIndex(campaign.Id, campaign.Name, campaign.PackageId, campaign.ActiveRoomId,
            campaign.UpdatedAt, campaign.Version);
        if (campaign.Story is not { } story)
            return index;
        var last = campaign.Tasks.LastOrDefault(task => task.Status == "settled");
        var rewardSeat = CampaignRewards.FinalReward(campaign)?.Seat;
        var preparationSeat = campaign.ActiveRoomId is null
            ? rewardSeat ?? PreparationRules.VisibleRound(campaign)?.CurrentSeat : null;
        var (next, chooseBy) = story.FlowAvailable(campaign.Tasks, campaign.Preparation?.SideDeck);
        return index with
        {
            Players = story.Players,
            StorybookId = story.StorybookId,
            MissionId = story.ActiveMissionId
                ?? campaign.Tasks.LastOrDefault(task => task.MissionId is not null)?.MissionId
                ?? (next is [var first] ? first : null),
            PreparationSeat = preparationSeat,
            SettledCount = campaign.Tasks.Count(task => task.Status == "settled"),
            LastSettledMissionId = last?.MissionId,
            LastWinner = last?.Winner,
            Progress = NextStep()
        };

        // 只在写索引时看流程。关末选择先于整备，延后奖励先于尾声。
        CampaignProgress NextStep()
        {
            if (campaign.ActiveRoomId is not null)
                return new("playing", "enterRoom");
            if (rewardSeat is not null)
                return new("preparation", "claimReward", rewardSeat);
            if (story.Finished)
                return new("finished", "review");
            if (story.ReservationTarget is { } reservation)
                return new("missionSelection", "chooseMission", reservation.ChooseBy);
            if (story.Book.Preparation is { } config)
            {
                if (campaign.Preparation is null || PreparationEffects.HasEarnedVillainChoice(campaign))
                    return new("preparation", "prepare", "p1");
                if (config.SideDeck is not null && campaign.Preparation.SideDeck is null)
                    return new("preparation", "prepare", "p2");
                if (preparationSeat is not null)
                    return new("preparation", "prepare", preparationSeat);
            }
            if (chooseBy is null)
                return new("missionSelection", "startMission");
            // 和开房权限一致。普通任务按流程选，议程支线只归英雄方，跳过也算一个选项。
            var seats = next.Select(id => story.IsAgendaSide(id) ? "p2" : chooseBy).ToHashSet();
            if (story.SkippableStep is not null && story.SkipSeat is { } skipSeat)
                seats.Add(skipSeat);
            return seats.Count == 0
                ? new("missionSelection", "wait")
                : new("missionSelection", "chooseMission", seats.Count == 1 ? seats.Single() : null);
        }
    }

    public CampaignSummary Summary(Guid? player) => new(Id, Name, PackageId, ActiveRoomId, UpdatedAt)
    {
        StorybookId = StorybookId,
        MissionId = MissionId,
        PreparationTurn = PreparationSeat is null ? null : PreparationSeat == SeatOf(player) ? "you" : "opponent",
        SettledCount = SettledCount,
        LastSettledMissionId = LastSettledMissionId,
        LastWinner = LastWinner,
        Phase = Progress?.Phase,
        NextAction = Progress?.Seat is { } seat && seat != SeatOf(player) ? "wait" : Progress?.Action
    };
}

internal sealed record CampaignProgress(string Phase, string Action, string? Seat = null);

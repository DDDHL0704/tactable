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

    public string? SeatOf(Guid? player) =>
        player is null ? null : Players?.FirstOrDefault(pair => pair.Value == player).Key;

    public static CampaignIndex From(Campaign campaign)
    {
        var index = new CampaignIndex(campaign.Id, campaign.Name, campaign.PackageId, campaign.ActiveRoomId,
            campaign.UpdatedAt, campaign.Version);
        if (campaign.Story is not { } story)
            return index;
        return index with
        {
            Players = story.Players,
            StorybookId = story.StorybookId,
            MissionId = story.ActiveMissionId
                ?? campaign.Tasks.LastOrDefault(task => task.MissionId is not null)?.MissionId
                ?? (story.FlowAvailable(campaign.Tasks, campaign.Preparation?.SideDeck).Next is [var first] ? first : null),
            PreparationSeat = campaign.ActiveRoomId is not null ? null
                : CampaignRewards.FinalReward(campaign)?.Seat ?? PreparationRules.VisibleRound(campaign)?.CurrentSeat
        };
    }

    public CampaignSummary Summary(Guid? player) => new(Id, Name, PackageId, ActiveRoomId, UpdatedAt)
    {
        StorybookId = StorybookId,
        MissionId = MissionId,
        PreparationTurn = PreparationSeat is null ? null : PreparationSeat == SeatOf(player) ? "you" : "opponent"
    };
}

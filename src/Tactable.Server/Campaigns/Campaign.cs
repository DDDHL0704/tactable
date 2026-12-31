using System.Text.Json.Serialization;
using Tactable.Server.Stories;
using Tactable.Server.Table;

namespace Tactable.Server.Campaigns;

internal sealed record Campaign(
    string Id, string Name, string PackageId, string? ActiveRoomId, DateTimeOffset UpdatedAt,
    CampaignSides Sides, CampaignTask[] Tasks)
{
    public int Version { get; init; }
    public CampaignStory? Story { get; init; }
    public CampaignPreparation? Preparation { get; init; }
    public MissionLoadout? Loadout { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? LoadoutEditingUntil { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? LastLeftBehindCardIds { get; init; }
    public OwnedCard[] OwnedCards { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, InstanceMarkerView[]>? HeroMarkers { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CampaignTaskStart? TaskStart { get; init; }
}

internal sealed record CampaignTaskStart(CampaignSides Sides, OwnedCard[] OwnedCards, string[]? AgendaPool)
{
    public CampaignSides? CorrectedSides { get; init; }
    public OwnedCard[]? CorrectedOwnedCards { get; init; }
}

internal sealed record CampaignView(string Id, string Name, string PackageId, string? ActiveRoomId,
    DateTimeOffset UpdatedAt, CampaignSides Sides, CampaignTask[] Tasks, int Version,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CampaignStoryView? Story)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PreparationView? Preparation { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OwnedCard[]? OwnedCards { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? LoadoutEditingUntil { get; init; }

    public static CampaignView Create(Campaign campaign, Guid? player)
    {
        var story = CampaignStoryView.Create(campaign, player);
        var seat = story?.You;
        var preparation = PreparationView.Create(campaign, seat);
        return new(campaign.Id, campaign.Name, campaign.PackageId, campaign.ActiveRoomId, campaign.UpdatedAt,
            campaign.Sides, campaign.Tasks.Select(task => task with
            {
                RewardPreview = task.RewardPreview?.ForSeat(seat)
            }).ToArray(), campaign.Version, story)
        {
            Preparation = preparation,
            LoadoutEditingUntil = seat == "p1" ? CampaignLoadout.EditingUntil(campaign) : null,
            OwnedCards = preparation is null ? null : campaign.OwnedCards.Where(card => card.VisibleTo(seat)).ToArray()
        };
    }
}

internal sealed record CampaignActiveChoice(string CampaignId, string RoomId);

internal sealed record CampaignSummary(string Id, string Name, string PackageId, string? ActiveRoomId, DateTimeOffset UpdatedAt)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StorybookId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MissionId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PreparationTurn { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SettledCount { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LastSettledMissionId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LastWinner { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Phase { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NextAction { get; init; }
}

public sealed record CampaignSides(CampaignSide P1, CampaignSide P2);
public sealed record CampaignSide(CampaignValue[] Values, CampaignItem[] Items);
public sealed record CampaignValue(string Name, [property: JsonRequired] double Value, string? Group)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Resource { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? HeroId { get; init; }
}
public sealed record CampaignItem(string Name, [property: JsonRequired] int Count, string? CardDefId, string? Group);

internal sealed record CampaignTask(
    string RoomId, string ScenarioId, string Status, DateTimeOffset EndedAt, string? Notes,
    CampaignSides Before, CampaignSides After)
{
    public static bool IsSettled(CampaignTask[] tasks, string? missionId) =>
        tasks.Any(task => task.Status == "settled" && task.MissionId == missionId);

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OpeningAllyUnitDefId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MissionId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Winner { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ResultId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StepId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NextStepId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RewardPreview? RewardPreview { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryText? Epilogue { get; init; }

}

internal sealed record CreateCampaign(
    string Name, string PackageId, CampaignSides Sides, string? StorybookId, string? Seat, CampaignHero[]? Heroes);
internal sealed record UpdateCampaign(string Name, CampaignSides Sides, int? Version = null);
internal sealed record CampaignSettlement(CampaignSides Sides, string? Notes, int? Version, Guid Player,
    RewardRecipient[]? CardRecipients, RewardRecipient[]? ResourceRecipients);

internal sealed class CampaignException(int statusCode, string message, CampaignView? latest = null, string? code = null) : Exception(message)
{
    public const string VersionConflict = "campaign_version_conflict";
    public const string LoadoutEditing = "campaign_loadout_editing";
    public int StatusCode => statusCode;
    public string? Code => code;
    public CampaignView? Latest => latest;
}

internal static class CampaignValidation
{
    public static bool ValidSides(CampaignSides? sides) => sides is not null && ValidSide(sides.P1) && ValidSide(sides.P2);

    private static bool ValidSide(CampaignSide? side) =>
        side is { Values: not null, Items: not null }
        && side.Values.All(value => value is not null && !string.IsNullOrWhiteSpace(value.Name) && double.IsFinite(value.Value))
        && side.Items.All(item => item is { Count: >= 0 } && !string.IsNullOrWhiteSpace(item.Name));
}

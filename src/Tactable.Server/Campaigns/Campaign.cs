using System.Text.Json.Serialization;

namespace Tactable.Server.Campaigns;

internal sealed record Campaign(
    string Id, string Name, string PackageId, string? ActiveRoomId, DateTimeOffset UpdatedAt,
    CampaignSides Sides, CampaignTask[] Tasks)
{
    public CampaignStory? Story { get; init; }
}

internal sealed record CampaignView(string Id, string Name, string PackageId, string? ActiveRoomId,
    DateTimeOffset UpdatedAt, CampaignSides Sides, CampaignTask[] Tasks,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CampaignStoryView? Story)
{
    public static CampaignView Create(Campaign campaign, Guid? player) =>
        new(campaign.Id, campaign.Name, campaign.PackageId, campaign.ActiveRoomId, campaign.UpdatedAt,
            campaign.Sides, campaign.Tasks, CampaignStoryView.Create(campaign, player));
}

internal sealed record CampaignSummary(string Id, string Name, string PackageId, string? ActiveRoomId, DateTimeOffset UpdatedAt);

internal sealed record CampaignSides(CampaignSide P1, CampaignSide P2);
internal sealed record CampaignSide(CampaignValue[] Values, CampaignItem[] Items);
internal sealed record CampaignValue(string Name, [property: JsonRequired] double Value, string? Group);
internal sealed record CampaignItem(string Name, [property: JsonRequired] int Count, string? CardDefId, string? Group);

internal sealed record CampaignTask(
    string RoomId, string ScenarioId, string Status, DateTimeOffset EndedAt, string? Notes,
    CampaignSides Before, CampaignSides After)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MissionId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Winner { get; init; }
}

internal sealed record CreateCampaign(
    string Name, string PackageId, CampaignSides Sides, string? StorybookId, string? Seat, CampaignHero[]? Heroes);
internal sealed record UpdateCampaign(string Name, CampaignSides Sides);
internal sealed record CampaignSettlement(CampaignSides Sides, string? Notes);

internal sealed class CampaignException(int statusCode, string message) : Exception(message)
{
    public int StatusCode => statusCode;
}

internal static class CampaignValidation
{
    public static bool ValidSides(CampaignSides? sides) => sides is not null && ValidSide(sides.P1) && ValidSide(sides.P2);

    private static bool ValidSide(CampaignSide? side) =>
        side is { Values: not null, Items: not null }
        && side.Values.All(value => value is not null && !string.IsNullOrWhiteSpace(value.Name) && double.IsFinite(value.Value))
        && side.Items.All(item => item is { Count: >= 0 } && !string.IsNullOrWhiteSpace(item.Name));
}

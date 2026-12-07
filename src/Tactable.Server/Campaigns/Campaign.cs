using System.Text.Json.Serialization;

namespace Tactable.Server.Campaigns;

internal sealed record Campaign(
    string Id, string Name, string PackageId, string? ActiveRoomId, DateTimeOffset UpdatedAt,
    CampaignSides Sides, CampaignTask[] Tasks);

internal sealed record CampaignSummary(string Id, string Name, string PackageId, string? ActiveRoomId, DateTimeOffset UpdatedAt);

internal sealed record CampaignSides(CampaignSide P1, CampaignSide P2);
internal sealed record CampaignSide(CampaignValue[] Values, CampaignItem[] Items);
internal sealed record CampaignValue(string Name, [property: JsonRequired] double Value, string? Group);
internal sealed record CampaignItem(string Name, [property: JsonRequired] int Count, string? CardDefId, string? Group);

internal sealed record CampaignTask(
    string RoomId, string ScenarioId, string Status, DateTimeOffset EndedAt, string? Notes,
    CampaignSides Before, CampaignSides After);

internal sealed record CreateCampaign(string Name, string PackageId, CampaignSides Sides);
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

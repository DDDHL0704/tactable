using System.Text.Json.Serialization;
using Tactable.Server.Campaigns;
using Tactable.Server.Content;
using Tactable.Server.Stories;

namespace Tactable.Server.Table;

public sealed record TableView(
    string RoomId, string Code, string Name, string Mode, string PackageId, string ScenarioId,
    long Seq, int Round, string Initiative, string? You, Dictionary<string, SeatView> Seats,
    MapDef Map, IReadOnlyList<GroupView> Groups, IReadOnlyList<FigureView> Figures,
    IReadOnlyList<TokenView> Tokens, IReadOnlyList<ZoneView> Zones, IReadOnlyList<TrackerView> Trackers,
    IReadOnlyList<RollView> Rolls, IReadOnlyList<LogEntry> Log, IReadOnlyList<ChatEntry> Chat,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CampaignId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CampaignTaskStatus = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StoryView? Story = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? CampaignVersion = null);

public sealed record SeatView(string Label, string? PlayerId, string? Nickname, bool Connected);
public sealed record GroupView(string Id, string Owner, string UnitDefId, string Label, bool Activated, string[] FigureIds);
public sealed record FigureView(
    string Id, string GroupId, string Owner, string UnitDefId, string Label, int? X, int? Y,
    int W, int H, int Damage, int Strain, string[] Conditions, Dictionary<string, bool> Flags, bool Defeated);
public sealed record TokenView(
    string Id, string? DefId, string Label, string? Color, int X, int Y, bool FaceUp, string? Owner)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Health { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Damage { get; init; }
}
public sealed record ZoneView(string Id, string? Owner, string Kind, string Name, string Visibility, int Count, CardView[] Cards);
public sealed record CardView(string Id, string? DefId, bool FaceUp, bool Exhausted)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OwnedCardId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SecretOwner { get; init; }
}
public sealed record TrackerView(string Id, string Name, string? Owner, int Value);
public sealed record LogEntry(long Seq, DateTimeOffset At, string? Seat, string Text, bool Undone)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Audience { get; init; }
}
public sealed record ChatEntry(DateTimeOffset At, string? Seat, string Nickname, string Text);
internal sealed record TableResult(bool Ok, string? Error = null, long? Seq = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Code = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CampaignView? Campaign = null);

using System.Text.Json.Serialization;
using Tactable.Geometry;
using Tactable.Server.Campaigns;

namespace Tactable.Server.Stories;

public sealed record OpenedSupply(string HeroId, string CardId, bool Used);
public sealed record SupplyCratesView(int Total, IReadOnlyDictionary<string, int> ByHero, IReadOnlyList<OpenedSupply> Opened);

public sealed record StoryScriptToken(string Ref, string DefId, string Name, string? NameZh);
public sealed record ObjectiveProgress(string ObjectiveId, string Seat, StoryText Label, int Done, int Total)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TrackerId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? TokenIds { get; init; }
}

public sealed record ObjectiveView(string Id, string Seat, string? Audience, string Text, string? TextZh,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ObjectiveCount[]? Counts);

public sealed record ObjectiveCount(string Kind, string Label, int Current, int Target, string Op)
{
    public string Direction => Op switch
    {
        "lte" => "down",
        "gte" => "up",
        _ => Current > Target || Current == Target && Target == 0 ? "down" : "up"
    };
    public long Missing => Math.Max(0, Direction == "down" ? (long)Current - Target : (long)Target - Current);

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TrackerId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? TokenIds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Seat { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? FigureIds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RegionId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RegionLabel { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[][]? Cells { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[][]? ActorCells { get; init; }

    // 仅供同一份快照的互动提示查找，不把剧本编号发给页面。
    internal string? InteractionId { get; init; }
}

public sealed record StoryView(
    string StorybookId, string MissionId, int MissionNo, StoryText Briefing, ObjectiveView[] Objectives,
    StoryEventView[] Events, StoryDoor[] Doors)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RoundLimit { get; init; }
    public bool HasAllHeroesWoundedEnding { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProtectedFigureId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ObjectiveProgress[]? Progress { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SupplyCratesView? SupplyCrates { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryResultView? Result { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MapStageId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryText? Opening { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MissionScript? Script { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryPending[]? Pending { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryRevealedEventView[]? RevealedEvents { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? SetupNotes { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? ActiveRegions { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? RevealedRegions { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? RosterExclusions { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryRegion[]? DeployRegions { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryDoorPlacementView? DoorPlacement { get; init; }
}

public sealed record StoryDoorPlacementView(int EdgeCount, int StrainCost, string[] EdgeIds, string[] DoorIds);
public sealed record StoryEventView(string Id, long Seq, StoryText Title, StoryText? Text, string[] Actions)
{
    // 只有这一方看得到，另一方的视图里没有这条事件。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OnlySeat { get; init; }
}
public sealed record StoryRevealedEventView(string Id, long Seq, StoryText Title, StoryText Text);
public sealed record StoryPending(string Id, StoryText Title, StoryText Hint)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, Cell>? TokenLandings { get; init; }
}
public sealed record StoryResultView(string Id, string? Winner, StoryText Story,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StoryText? Epilogue,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StoryText? After,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RewardPreview? RewardPreview)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reason { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReasonText { get; init; }
}

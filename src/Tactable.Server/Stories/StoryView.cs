using System.Text.Json.Serialization;

namespace Tactable.Server.Stories;

public sealed record StoryView(
    string StorybookId, string MissionId, int MissionNo, StoryText Briefing, Objective[] Objectives,
    StoryEventView[] Events, StoryDoor[] Doors)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryResultView? Result { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MissionScript? Script { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryPending[]? Pending { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? SetupNotes { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? ActiveRegions { get; init; }
}

public sealed record StoryEventView(string Id, long Seq, StoryText Title, StoryText? Text, string[] Actions);
public sealed record StoryPending(string Id, StoryText Title, StoryText Hint);
public sealed record StoryResultView(string Id, string? Winner, StoryText Story);

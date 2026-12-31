using System.Text.Json.Serialization;
using Tactable.Server.Stories;

namespace Tactable.Server.Table;

public sealed partial record LogChange
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Seat { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? HeroId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Resource { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TrackerId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Before { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? After { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Delta { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? HpBefore { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? HpAfter { get; init; }

    // 公开收支与来源分开判。存下当时能读来源的席位，重连不按当前牌面推断。
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? SourceAudience { get; init; }

    internal static LogChange Balance(string seat, string resource, double before, double after,
        string? label, string? heroId = null, string? trackerId = null,
        string? audience = null, string? sourceAudience = null) =>
        new("balance", Audience: audience)
        {
            Seat = seat, Resource = resource, HeroId = heroId, TrackerId = trackerId,
            Before = before, After = after, Delta = after - before, SourceLabel = label, SourceAudience = sourceAudience
        };

    // 用实际写入的值。封顶时仍记实收零，普通计数器和威胁等级不算余额。
    internal static LogChange? TrackerBalance(RoomState room, TrackerView before, TrackerView after,
        string? label, string? audience = null, string? sourceAudience = null)
    {
        if (before.Hidden || before.Owner is not { } seat)
            return null;
        var resource = before.Id == ModePreset.Threat ? "threat"
            : before.Bonus || ModePreset.IsScoreTracker(before.Id) ? "score" : null;
        return resource is null ? null : Balance(seat, resource, before.Value, after.Value, label,
            trackerId: before.Id, audience: StoryVisibility.Intersect(StoryVisibility.PaymentAudience(room, before), audience),
            sourceAudience: sourceAudience);
    }
}

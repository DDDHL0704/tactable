using System.Text.Json;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Stories;

internal static class MissionValues
{
    internal static long Amount(JsonElement value, Func<string, int> trackerValue) =>
        value.ValueKind switch
        {
            JsonValueKind.Undefined => 0,
            JsonValueKind.Number => value.GetInt32(),
            _ => (long)trackerValue(value.GetProperty("trackerId").GetString()!) * value.GetProperty("multiplier").GetInt32()
        };

    internal static int AdjustStat(BoardState board, string figureId, string stat, int value)
    {
        if (board.Story is not { GroupStats.Count: > 0 } story
            || board.Figures.Find(figure => figure.Id == figureId) is not { } figure
            || !story.GroupStats.TryGetValue(figure.GroupId, out var stats))
            return value;

        int TrackerValue(string id) => board.Trackers.Find(tracker => tracker.Id == id)?.Value ?? 0;
        if (stat == "speed")
            return (int)Math.Clamp(value + Amount(stats.SpeedBonus, TrackerValue), 0, int.MaxValue);
        if (stat != "health" || stats.Health.ValueKind == JsonValueKind.Undefined
            && stats.HealthBonus.ValueKind == JsonValueKind.Undefined)
            return value;

        var basis = stats.Health.ValueKind == JsonValueKind.Undefined ? value : Amount(stats.Health, TrackerValue);
        return (int)Math.Clamp(basis + Amount(stats.HealthBonus, TrackerValue), 1, int.MaxValue);
    }

    internal static void RefreshHealth(RoomState room, BoardState board, string trackerId)
    {
        if (board.Story is not { GroupStats.Count: > 0 } story)
            return;

        foreach (var figure in board.Figures.ToArray())
        {
            if (story.GroupStats.TryGetValue(figure.GroupId, out var stats)
                && (UsesTracker(stats.Health, trackerId) || UsesTracker(stats.HealthBonus, trackerId)))
                EffectRuntime.RefreshHealth(room, board, figure.Id);
        }
    }

    private static bool UsesTracker(JsonElement amount, string id) =>
        amount.ValueKind == JsonValueKind.Object && amount.GetProperty("trackerId").GetString() == id;
}

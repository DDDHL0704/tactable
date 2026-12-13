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
        if (board.Story is not { } story)
            return value;

        var groupId = board.Figures.Find(figure => figure.Id == figureId)?.GroupId;
        var stats = groupId is null ? null : story.GroupStats.GetValueOrDefault(groupId);
        int TrackerValue(string id) => EffectRuntime.TrackerValue(board, id);
        if (stat == "speed")
            return (int)Math.Clamp(value + Amount(stats?.SpeedBonus ?? default, TrackerValue)
                + CarrierStats(board, story, figureId).Sum(item => (long)item.SpeedBonus), 0, int.MaxValue);
        if (stat != "health" || stats is null || (stats.Health.ValueKind == JsonValueKind.Undefined
            && stats.HealthBonus.ValueKind == JsonValueKind.Undefined))
            return value;

        var basis = stats.Health.ValueKind == JsonValueKind.Undefined ? value : Amount(stats.Health, TrackerValue);
        return (int)Math.Clamp((decimal)basis + Amount(stats.HealthBonus, TrackerValue), 1, int.MaxValue);
    }

    internal static int DefenseBlockBonus(BoardState board, FigureView figure)
    {
        if (board.Story is not { } story)
            return 0;

        var groupBonus = story.GroupStats.GetValueOrDefault(figure.GroupId)?.BlockBonus ?? 0;
        var carrierBonus = CarrierStats(board, story, figure.Id).Sum(item => (long)item.BlockBonus);
        return (int)Math.Clamp(groupBonus + carrierBonus, int.MinValue, int.MaxValue);
    }

    private static IEnumerable<StoryCarrierStats> CarrierStats(BoardState board, StoryState story, string figureId)
    {
        if (story.CarrierStats.Count == 0)
            yield break;
        foreach (var (tokenId, carrier) in board.Interaction.Carriers)
        {
            if (carrier == figureId && story.Tokens.GetValueOrDefault(tokenId)?.Ref is { } reference
                && story.CarrierStats.TryGetValue(reference, out var stats))
                yield return stats;
        }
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

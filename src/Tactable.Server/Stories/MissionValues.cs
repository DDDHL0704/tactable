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

    internal static int Speed(RoomState room, BoardState board, FigureView figure, int value)
    {
        if (board.Story is not { } story)
            return value;

        var stats = story.GroupStats.GetValueOrDefault(figure.GroupId);
        var groupBonus = Amount(stats?.SpeedBonus ?? default, id => EffectRuntime.TrackerValue(board, id));
        var carrierBonus = CarrierStats(board, story, figure.Id).Sum(item => (long)item.SpeedBonus);
        var regions = StoryDeploymentCells.CurrentStage(room, board)?.Regions ?? [];
        var occupied = BoardActions.OccupiedCells(board, figure);
        var missionSeat = MissionAffiliation.Seat(room.Package, figure);
        // 每个区域只叠加一次，底座有任一格在区域内即满足。
        var regionBonus = missionSeat is null ? 0 : regions.Where(region => region.SpeedBonusBySeat?.ContainsKey(missionSeat) == true
                && StoryMapReveal.IsVisible(region, story)
                && region.Cells.Any(cell => occupied.Any(point => point.X == cell[0] && point.Y == cell[1])))
            .Sum(region => (long)region.SpeedBonusBySeat![missionSeat]);
        return (int)Math.Clamp((decimal)value + groupBonus + carrierBonus + regionBonus, 0, int.MaxValue);
    }

    internal static int Health(BoardState board, string figureId, int value)
    {
        if (board.Story is not { } story)
            return value;

        var groupId = board.Figures.Find(figure => figure.Id == figureId)?.GroupId;
        var stats = groupId is null ? null : story.GroupStats.GetValueOrDefault(groupId);
        int TrackerValue(string id) => EffectRuntime.TrackerValue(board, id);
        if (stats is null || (stats.Health.ValueKind == JsonValueKind.Undefined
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
        foreach (var figure in board.Figures.Where(f => HealthUsesTracker(board, f, trackerId)).ToArray())
            EffectRuntime.RefreshHealth(room, board, figure.Id);
    }

    internal static bool HealthUsesTracker(BoardState board, FigureView figure, string trackerId) =>
        board.Story?.GroupStats.GetValueOrDefault(figure.GroupId) is { } stats
        && (UsesTracker(stats.Health, trackerId) || UsesTracker(stats.HealthBonus, trackerId));

    private static bool UsesTracker(JsonElement amount, string id) =>
        amount.ValueKind == JsonValueKind.Object && amount.GetProperty("trackerId").GetString() == id;
}

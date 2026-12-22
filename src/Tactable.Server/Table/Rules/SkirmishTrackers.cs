using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules;

// 任务自带的公开计数器。每方一份的在桌上写成“编号-座位”，和胜利点的写法一致。
internal static class SkirmishTrackers
{
    internal static IEnumerable<TrackerView> For(ScenarioDef scenario) =>
        from tracker in scenario.Trackers ?? []
        from seat in tracker.PerSeat ? new[] { "p1", "p2" } : [null]
        select new TrackerView(seat is null ? tracker.Id : $"{tracker.Id}-{seat}",
            ContentName.Display(tracker.Name, tracker.NameZh), seat, tracker.Value) { Bonus = tracker.Bonus is not null };

    // 效果里只写编号。先找同名的，再找当前这一方的那份。
    internal static int Index(BoardState board, string id, string seat)
    {
        var exact = board.Trackers.FindIndex(tracker => tracker.Id == id && (tracker.Owner is null || tracker.Owner == seat));
        return exact >= 0 ? exact : board.Trackers.FindIndex(tracker => tracker.Id == $"{id}-{seat}");
    }

    internal static bool IsDefined(RoomState room, BoardState board, string id) =>
        SkirmishControl.Scenario(room, board) is { } scenario && For(scenario).Any(tracker => tracker.Id == id);

    internal static bool Valid(ScenarioDef scenario) => scenario.Trackers is not { } trackers
        || scenario.Script is null && trackers.Length > 0
            && trackers.All(tracker => tracker is { Value: >= 0 } && !string.IsNullOrWhiteSpace(tracker.Id)
                && !string.IsNullOrWhiteSpace(tracker.Name) && tracker.Id is not ("vp" or "control")
                && (tracker.Bonus is null || tracker.PerSeat && SkirmishBonusPoints.Valid(tracker.Bonus)))
            && For(scenario).Select(tracker => tracker.Id).ToArray() is var ids
            && ids.Distinct().Count() == ids.Length && !ids.Any(id => ModePreset.IsPresetTracker(id) || id is "control-p1" or "control-p2");
}

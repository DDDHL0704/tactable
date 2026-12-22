using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules;

// 任务自带的公开计数器。每方一份的在桌上写成“编号-座位”，和胜利分的写法一致。
internal static class SkirmishTrackers
{
    internal static IEnumerable<TrackerView> For(ScenarioDef scenario) =>
        from tracker in scenario.Trackers ?? []
        from seat in tracker.PerSeat ? new[] { "p1", "p2" } : [null]
        select new TrackerView(seat is null ? tracker.Id : $"{tracker.Id}-{seat}",
            ContentName.Display(tracker.Name, tracker.NameZh), seat, tracker.Value) { Bonus = tracker.Bonus is not null };

    // 双方各有一份时，日志要写明是谁的。
    internal static string Label(RoomState room, TrackerView tracker) =>
        room.Mode == "skirmish" && tracker.Owner is { } seat && room.Seats.GetValueOrDefault(seat) is { } side
            ? $"{side.Label} {tracker.Name}" : tracker.Name;

    // 效果里只写编号。先找同名的，再找当前这一方的那份。
    internal static int Index(BoardState board, string id, string seat)
    {
        var exact = board.Trackers.FindIndex(tracker => tracker.Id == id && (tracker.Owner is null || tracker.Owner == seat));
        return exact >= 0 ? exact : board.Trackers.FindIndex(tracker => tracker.Id == $"{id}-{seat}");
    }

    // 跟着场上的控制情况走。移动、拾取和效果结算后都重算，撤销和重启随桌面恢复。
    internal static void SyncControl(RuleBatchContext rules)
    {
        var (room, board) = (rules.Room, rules.Board);
        var tracked = SkirmishControl.Scenario(room, board)?.Trackers?.Where(tracker => tracker.ControlledTokenDefIds is not null).ToArray();
        if (tracked is not { Length: > 0 })
            return;
        var geometry = TableGeometry.For(board, room.Package);
        foreach (var tracker in tracked)
        {
            var controllers = board.Tokens.Where(token => token.FaceUp && tracker.ControlledTokenDefIds!.Contains(token.DefId))
                .Select(token => TableGeometry.TokenController(room, board, token, geometry)).ToArray();
            foreach (var seat in new[] { "p1", "p2" })
            {
                var index = Index(board, tracker.Id, seat);
                var count = controllers.Count(controller => controller == seat);
                if (index >= 0 && board.Trackers[index].Value != count)
                    board.Trackers[index] = board.Trackers[index] with { Value = count };
            }
        }
    }

    internal static bool IsDefined(RoomState room, BoardState board, string id) =>
        SkirmishControl.Scenario(room, board) is { } scenario && For(scenario).Any(tracker => tracker.Id == id);

    internal static bool Valid(ScenarioDef scenario, HashSet<string> tokenDefIds) => scenario.Trackers is not { } trackers
        || scenario.Script is null && trackers.Length > 0
            && trackers.All(tracker => tracker is { Value: >= 0 } && !string.IsNullOrWhiteSpace(tracker.Id)
                && !string.IsNullOrWhiteSpace(tracker.Name) && tracker.Id is not ("vp" or "control")
                && (tracker.ControlledTokenDefIds is not { } tokens
                    || tracker is { PerSeat: true, Value: 0, Bonus: null } && tokens.Length > 0 && tokens.All(tokenDefIds.Contains))
                && (tracker.Bonus is null || tracker.PerSeat && SkirmishBonusPoints.Valid(tracker.Bonus)))
            && For(scenario).Select(tracker => tracker.Id).ToArray() is var ids
            && ids.Distinct().Count() == ids.Length && !ids.Any(id => ModePreset.IsPresetTracker(id) || id is "control-p1" or "control-p2");
}

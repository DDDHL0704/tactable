namespace Tactable.Server.Table;

internal static class ModePreset
{
    private const string RedScore = "vp-p1";
    private const string BlueScore = "vp-p2";
    private const string Threat = "threat";
    private const string ThreatLevel = "threat-level";

    public static List<TrackerView> Trackers(string mode) => mode == "campaign"
        ? [new(Threat, "威胁值", "p1", 0), new(ThreatLevel, "威胁等级", "p1", 1)]
        : [new(RedScore, "胜利点", "p1", 0), new(BlueScore, "胜利点", "p2", 0)];

    public static bool IsPresetTracker(string id) => id is RedScore or BlueScore or Threat or ThreatLevel;

    public static RoomState EnsureTrackers(RoomState room)
    {
        // 模式预设上线以前的房间可能已有自定义计数器，保留它们。
        var board = room.Board;
        var missing = Trackers(room.Mode).Where(preset => board.Trackers.All(tracker => tracker.Id != preset.Id));
        board.Trackers.InsertRange(0, missing.ToArray());
        if (room.Mode == "campaign")
            board.Initiative = "p2";
        return room;
    }

    public static string EndRound(BoardState board, string mode, Dictionary<string, SeatState> seats, bool advance = true)
    {
        if (advance)
            board.Round = checked(board.Round + 1);
        for (var i = 0; i < board.Groups.Count; i++)
        {
            board.Groups[i] = board.Groups[i] with { Activated = false };
        }

        foreach (var zone in board.Zones)
        {
            for (var i = 0; i < zone.Cards.Count; i++)
            {
                zone.Cards[i] = zone.Cards[i] with { Exhausted = false };
            }
        }

        if (mode == "campaign")
        {
            board.Initiative = "p2";
            var level = board.Trackers.Single(tracker => tracker.Id == ThreatLevel).Value;
            var index = board.Trackers.FindIndex(tracker => tracker.Id == Threat);
            var threat = board.Trackers[index];
            var updated = checked(threat.Value + level);
            board.Trackers[index] = threat with { Value = updated };
            var transition = advance ? $"结束回合，进入第 {board.Round} 回合" : $"结束第 {board.Round} 回合";
            return $"{transition}，复位部署组和卡牌，英雄方先手，威胁值 {threat.Value} → {updated}";
        }

        board.Initiative = board.Initiative == "p1" ? "p2" : "p1";
        return $"结束回合，进入第 {board.Round} 回合，复位部署组和卡牌，{seats[board.Initiative].Label} 先手";
    }
}

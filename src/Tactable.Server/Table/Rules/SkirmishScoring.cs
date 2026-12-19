using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal static class SkirmishScoring
{
    internal static void Update(RuleBatchContext rules, BoardState previous)
    {
        var room = rules.Room;
        var board = rules.Board;
        if (room.Mode != "skirmish" || !board.SkirmishSetupCompleted)
            return;

        // 待选可分多次续跑。响应全部完成后才和操作开始时的快照比较，撤销时计分随桌面一起回退。
        var fallen = board.Figures.Where(f => f.Defeated).Select(f => f.Id).ToHashSet();
        fallen.ExceptWith(previous.Figures.Where(f => f.Defeated).Select(f => f.Id));
        foreach (var group in board.Groups.Where(g => !g.IsCompanion))
        {
            if (!group.FigureIds.Any(fallen.Contains) || !GroupAttachments.LastDefeated(board, group.Id))
                continue;
            var points = room.Package.Units.Single(unit => unit.Id == group.UnitDefId).Cost;
            var opponent = group.Owner == "p1" ? "p2" : "p1";
            var index = board.Trackers.FindIndex(t => t.Id == $"vp-{opponent}");
            var score = board.Trackers[index];
            board.Trackers[index] = ModePreset.WithTrackerValue(score, (long)score.Value + points);
            rules.Log("skirmish.score", $"{group.Label} 全组被击败，{room.Seats[opponent].Label} 获得 {points} 胜利点");
        }

        bool Eliminated(string seat)
        {
            var groups = board.Groups.Where(g => g.Owner == seat && !g.IsCompanion).Select(g => g.Id).ToHashSet();
            var army = board.Figures.Where(f => groups.Contains(f.GroupId)).ToArray();
            return army.Length > 0 && army.All(f => f.Defeated);
        }

        var redLost = Eliminated("p1");
        var blueLost = Eliminated("p2");
        var red = EffectRuntime.TrackerValue(board, "vp-p1");
        var blue = EffectRuntime.TrackerValue(board, "vp-p2");
        if (redLost != blueLost)
            board.SkirmishResult = new(redLost ? "p2" : "p1", "elimination");
        else if (Math.Max(red, blue) >= 40 && red != blue)
            board.SkirmishResult = new(red > blue ? "p1" : "p2", "points");
        if (board.SkirmishResult is { } result)
            rules.Log("skirmish.end", $"遭遇战结束，{room.Seats[result.Winner].Label} 获胜，胜利点 {red} 比 {blue}");
    }
}

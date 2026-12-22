using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal static class SkirmishScoring
{
    internal static void Update(RuleBatchContext rules, BoardState previous, bool onlyIfEnding = false)
    {
        var room = rules.Room;
        var board = rules.Board;
        if (room.Mode != "skirmish" || !board.SkirmishSetupCompleted || board.SkirmishResult is not null)
            return;
        SkirmishBonusPoints.Refresh(rules);

        // 待选可分多次续跑。响应全部完成后才和操作开始时的快照比较，撤销时计分随桌面一起回退。
        var fallen = board.Figures.Where(f => f.Defeated).Select(f => f.Id).ToHashSet();
        fallen.ExceptWith(previous.Figures.Where(f => f.Defeated).Select(f => f.Id));
        var awards = board.Groups.Where(group => !group.IsCompanion && group.FigureIds.Any(fallen.Contains)
                && GroupAttachments.LastDefeated(board, group.Id))
            .Select(group =>
            {
                // 转附后的组也可能在同批次内全灭。保留原组得分，并按新组收到的附属费用计分。
                var attachment = rules.TransferredAttachmentCosts.TryGetValue(group.Id, out var transferred)
                    ? transferred : SkirmishAttachments.Cost(room, previous, group);
                var cost = (long)room.Package.Units.Single(unit => unit.Id == group.UnitDefId).Cost + attachment;
                // 同分比较累计击败费用。只调整胜利分，不改部署费用。
                var value = Math.Max(0, cost - rules.DefeatPointReductions.GetValueOrDefault(group.Id));
                if (rules.DoubleVictoryPointGroups.Contains(group.Id))
                    value *= 2;
                var points = rules.HalfVictoryPointGroups.Contains(group.Id) ? value / 2 : value;
                return (Group: group, Seat: group.Owner == "p1" ? "p2" : "p1", Cost: cost, Points: points);
            }).ToArray();

        bool Eliminated(string seat)
        {
            var groups = board.Groups.Where(g => g.Owner == seat && !g.IsCompanion && !g.SetAside).Select(g => g.Id).ToHashSet();
            var army = board.Figures.Where(f => groups.Contains(f.GroupId)).ToArray();
            return army.Length > 0 && army.All(f => f.Defeated);
        }

        var redLost = Eliminated("p1");
        var blueLost = Eliminated("p2");
        // 额外胜利分只参与判胜，不写进已得分。
        long Score(string seat) => (long)EffectRuntime.TrackerValue(board, $"vp-{seat}") + SkirmishBonusPoints.Total(board, seat)
            + awards.Where(a => a.Seat == seat).Sum(a => (long)a.Points);
        var red = Score("p1");
        var blue = Score("p2");
        // 对方带着某些标记时不能获胜。标记掉落或换手后，下一次结算再按当时的分数判断。
        bool Wins(string seat, bool reached) => reached && !SkirmishCarry.DeniesVictory(room, board, seat);
        var decided = redLost != blueLost;
        var redWins = Wins("p1", decided ? blueLost : red >= 40);
        var blueWins = Wins("p2", decided ? redLost : blue >= 40);
        // 在交换先手前判断轮末是否已决胜。尚未结束时留给批次收尾统一入账，避免重复计分。
        if (onlyIfEnding && !redWins && !blueWins)
            return;
        // 旧房间第一次记账时按操作前仍保留的全灭组补记。此后删组或改分都不改击败费用。
        board.SkirmishDefeatedCosts ??= previous.SkirmishSetupCompleted
            ? PreviousCosts(room, previous) : [];
        foreach (var (group, opponent, cost, points) in awards)
        {
            board.SkirmishDefeatedCosts[opponent] = board.SkirmishDefeatedCosts.GetValueOrDefault(opponent) + cost;
            var index = board.Trackers.FindIndex(t => t.Id == $"vp-{opponent}");
            var score = board.Trackers[index];
            board.Trackers[index] = ModePreset.WithTrackerValue(score, (long)score.Value + points);
            rules.Log("skirmish.score", $"{group.Label} 全组被击败，{room.Seats[opponent].Label} 获得 {points} 胜利分");
        }
        if (redWins || blueWins)
        {
            var winner = redWins != blueWins ? redWins ? "p1" : "p2" : red == blue ? BreakTie(rules) : red > blue ? "p1" : "p2";
            board.SkirmishResult = new(winner, decided ? "elimination" : "points");
        }
        if (board.SkirmishResult is { } result)
            rules.Log("skirmish.end", $"遭遇战结束，{room.Seats[result.Winner].Label} 获胜，{room.Seats["p1"].Label} {red} : {room.Seats["p2"].Label} {blue}");
    }

    private static Dictionary<string, long> PreviousCosts(RoomState room, BoardState board)
    {
        long LostCost(string seat) => board.Groups.Where(g => g.Owner == seat && !g.IsCompanion
                && g.FigureIds.Length > 0 && GroupAttachments.LastDefeated(board, g.Id))
            .Sum(g => (long)room.Package.Units.Single(u => u.Id == g.UnitDefId).Cost);
        return new() { ["p1"] = LostCost("p2"), ["p2"] = LostCost("p1") };
    }

    private static string BreakTie(RuleBatchContext rules)
    {
        var board = rules.Board;
        // 规则参考手册第 25 页。任务分不计入击败费用，离场棋子不计入剩余伤害。
        long Damage(string seat) => board.Figures.Where(f => f.Owner == seat && EffectRuntime.InPlay(f))
            .Sum(f => (long)f.Damage);
        var costs = board.SkirmishDefeatedCosts!;
        var red = costs.GetValueOrDefault("p1");
        var blue = costs.GetValueOrDefault("p2");
        if (red != blue)
        {
            rules.Log("skirmish.tie", $"同分，双方击败费用 {red} 比 {blue}");
            return red > blue ? "p1" : "p2";
        }
        red = Damage("p1");
        blue = Damage("p2");
        if (red != blue)
        {
            rules.Log("skirmish.tie", $"同分且击败费用相等，双方在场伤害 {red} 比 {blue}");
            return red < blue ? "p1" : "p2";
        }
        rules.Log("skirmish.tie", "同分且击败费用和在场伤害相等，本轮先手获胜");
        return board.Initiative;
    }
}

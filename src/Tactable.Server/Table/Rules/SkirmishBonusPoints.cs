using Tactable.Server.Content;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

// “视为额外拥有”的胜利分。判胜和比较分数时计入，但没有真正得到，所以记在单独的公开计数器里。
internal static class SkirmishBonusPoints
{
    internal static long Score(BoardState board, string seat) =>
        (long)EffectRuntime.TrackerValue(board, $"vp-{seat}") + Total(board, seat);

    internal static int Total(BoardState board, string seat) =>
        board.Trackers.Where(tracker => tracker.Bonus && tracker.Owner == seat).Sum(tracker => tracker.Value);

    // 按当前局面重算。每次操作结算完、判胜之前调用，撤销随桌面快照一起回退。
    internal static void Refresh(RuleBatchContext rules)
    {
        if (SkirmishControl.Scenario(rules.Room, rules.Board) is not { Trackers: { } trackers } scenario)
            return;
        foreach (var tracker in trackers)
            if (tracker.Bonus is { Per: { } per } bonus)
                foreach (var seat in new[] { "p1", "p2" })
                {
                    var index = rules.Board.Trackers.FindIndex(item => item.Id == $"{tracker.Id}-{seat}");
                    if (index < 0)
                        continue;
                    var count = EffectExecution.Count(rules, scenario.Id, seat, per, bonus.Condition);
                    var value = bonus.Tiers is not { } tiers ? checked(bonus.Points * count)
                        : count == 0 ? 0 : tiers[Math.Min(count, tiers.Length) - 1];
                    var before = rules.Board.Trackers[index];
                    if (before.Value == value)
                        continue;
                    var updated = before with { Value = value };
                    rules.Board.Trackers[index] = updated;
                    if (LogChange.TrackerBalance(rules.Room, before, updated, before.Name) is { } change)
                        rules.Note(change);
                    rules.Log("skirmish.bonus", $"{rules.Room.Seats[seat].Label} 的{before.Name} {before.Value} → {value}");
                }
    }

    // 不写 per 时由效果改数值，其余几项没有意义。分档和每个几分二选一。
    internal static bool Valid(SkirmishBonus bonus) => bonus.Per is null
        ? bonus is { Points: 0, Tiers: null, Condition: null }
        : bonus.Per is { Kind: "all" or "region", ObjectKind: "figure" or "token" }
            && (bonus.Tiers is { } tiers ? bonus.Points == 0 && tiers.Length > 0 && tiers.All(points => points >= 0) : bonus.Points > 0);
}

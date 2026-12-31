using Tactable.Geometry;

namespace Tactable.Server.Table.Rules;

internal sealed record TargetCandidate(string Id, MeasureTarget Location, string? Owner = null, bool InSight = false);

internal sealed record TargetAssessment(string Id, int? Distance, string? Reason)
{
    public bool IsLegal => Reason is null;
}

internal readonly record struct AttackSight(Cell? Origin = null, bool IgnoreFigures = false,
    string[]? IgnoredFigureIds = null, string? FigureSightRegionId = null)
{
    internal bool CanSee(BoardGeometry geometry, MeasureTarget from, MeasureTarget to, bool ignoreTargetOccupants = false) =>
        geometry.HasSight(from, to, Origin, IgnoreFigures, ignoreTargetOccupants, IgnoredFigures());

    internal IReadOnlySet<Cell> CellsUnder(BoardGeometry geometry, MeasureTarget from, MeasureTarget to, IReadOnlyCollection<Cell> cells) =>
        geometry.CellsUnderSight(from, to, cells, Origin, IgnoreFigures, IgnoredFigures());

    private IReadOnlySet<string>? IgnoredFigures() => IgnoredFigureIds is { Length: > 0 }
        ? IgnoredFigureIds.ToHashSet(StringComparer.Ordinal) : null;
}

internal static class Targeting
{
    internal const string OutOfSight = "看不到目标，换个位置或目标";
    internal const string BeyondReach = "超出近战范围，先靠近再攻击";
    internal const string NotAdjacent = "目标不相邻，先靠近再攻击";

    // 调用方提供可见的候选。道具可以传格坐标，棋子传棋子 ID 和控制方。
    public static IReadOnlyList<TargetAssessment> Evaluate(BoardGeometry geometry, Figure attacker,
        IEnumerable<TargetCandidate> candidates, bool ranged, int meleeReach = 1, AttackSight sight = default,
        bool allFiguresHostile = false, bool ignoreTargetOccupants = false)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(meleeReach, 1);
        var from = MeasureTarget.ForFigure(attacker.Id);
        var inPlay = geometry.Distance(from, from) is not null;
        return candidates.Select(Assess).ToArray();

        TargetAssessment Assess(TargetCandidate candidate)
        {
            if (!inPlay)
                return new(candidate.Id, null, "攻击棋子不在场");
            if (candidate.Location.FigureId == attacker.Id)
                return new(candidate.Id, null, "不能攻击自己");
            if (!allFiguresHostile && candidate.Owner == attacker.Owner)
                return new(candidate.Id, null, "不能攻击友方棋子");

            // 普通近战只需相邻，隔着墙的瞭望格不算。参考规则第 21 页，延伸近战按数格，还要求视线，无需精度。
            var needsSight = ranged || meleeReach > 1;
            var distance = geometry.Distance(from, candidate.Location);
            var hasSight = needsSight && (candidate.InSight
                || sight.CanSee(geometry, from, candidate.Location, ignoreTargetOccupants));
            if (distance is null && !hasSight
                && geometry.Distance(candidate.Location, candidate.Location) is null)
                return new(candidate.Id, null, "目标不在场");

            if (!ranged && !geometry.IsWithin(from, candidate.Location, meleeReach))
                return new(candidate.Id, distance, meleeReach == 1 ? Targeting.NotAdjacent : Targeting.BeyondReach);
            if (needsSight && !hasSight)
                return new(candidate.Id, distance, Targeting.OutOfSight);
            if (distance is null)
                return new(candidate.Id, null, "无法计算目标距离");

            // 远程沿用攻击汇总的最短数格距离。精度在掷骰后与这个距离比较。
            return new(candidate.Id, distance, null);
        }
    }
}

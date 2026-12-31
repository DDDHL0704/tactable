using Tactable.Geometry;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class TargetingTests
{
    [Fact]
    public void MeleeIncludesDiagonalsAndReportsRejectedCandidates()
    {
        var attacker = new Figure("步兵", "p1", [new(0, 0)]);
        var diagonal = new Figure("突击兵", "p2", [new(1, 1)]);
        var far = new Figure("重装兵", "p2", [new(2, 0)]);
        var ally = new Figure("哨兵", "p1", [new(0, 1)]);
        var board = new BoardGeometry(3, 2, ["...", "..."], [], [attacker, diagonal, far, ally]);
        var supply = new TargetCandidate("补给箱", MeasureTarget.At(new Cell(0, 0)));
        var absent = new TargetCandidate("传令兵", MeasureTarget.ForFigure("传令兵"), "p2");
        var results = Targeting.Evaluate(board, attacker,
            [Candidate(diagonal), Candidate(far), Candidate(ally), Candidate(attacker), supply, absent], ranged: false);
        Assert.Equal(new TargetAssessment(diagonal.Id, 1, null), results[0]);
        Assert.Equal(new TargetAssessment(far.Id, 2, "目标不相邻，先靠近再攻击"), results[1]);
        Assert.Equal("不能攻击友方棋子", results[2].Reason);
        Assert.Equal("不能攻击自己", results[3].Reason);
        Assert.Equal(new TargetAssessment(supply.Id, 0, null), results[4]);
        Assert.Equal("目标不在场", results[5].Reason);
        Assert.Equal(new[] { diagonal.Id, supply.Id }, results.Where(result => result.IsLegal).Select(result => result.Id));
    }

    [Theory]
    [InlineData("wall", false, false)]
    [InlineData("door", false, false)]
    [InlineData("door", true, true)]
    public void EdgesAffectBothMeleeAdjacencyAndRangedSight(string kind, bool open, bool allowed)
    {
        var attacker = new Figure("步兵", "p1", [new(0, 0)]);
        var opponent = new Figure("突击兵", "p2", [new(1, 0)]);
        var board = new BoardGeometry(2, 1, [".."], [new("v:1,0", kind, open)], [attacker, opponent]);
        var melee = Assert.Single(Targeting.Evaluate(board, attacker, [Candidate(opponent)], ranged: false));
        var ranged = Assert.Single(Targeting.Evaluate(board, attacker, [Candidate(opponent)], ranged: true));
        Assert.Equal(allowed ? new TargetAssessment(opponent.Id, 1, null) : new(opponent.Id, null, "目标不相邻，先靠近再攻击"), melee);
        Assert.Equal(allowed ? new TargetAssessment(opponent.Id, 1, null) : new(opponent.Id, null, "看不到目标，换个位置或目标"), ranged);
    }

    [Fact]
    public void PlainMeleeCannotReachAcrossAWallFromALookoutSpace()
    {
        var attacker = new Figure("步兵", "p1", [new(0, 0)]);
        var opponent = new Figure("突击兵", "p2", [new(1, 0)]);
        var board = new BoardGeometry(2, 1, [".."], [new("v:1,0", "wall")], [attacker, opponent], lookoutCells: [new(0, 0)]);

        TargetAssessment Assess(bool ranged, int reach = 1) =>
            Assert.Single(Targeting.Evaluate(board, attacker, [Candidate(opponent)], ranged, reach));

        Assert.Equal(new TargetAssessment(opponent.Id, 1, "目标不相邻，先靠近再攻击"), Assess(ranged: false));
        // 延伸近战和远程按数格，仍能打到。
        Assert.True(Assess(ranged: false, reach: 2).IsLegal);
        Assert.True(Assess(ranged: true).IsLegal);
    }

    [Fact]
    public void RangedReportsTheMinimumCountingDistanceForLargeFigures()
    {
        var attacker = new Figure("装甲车", "p1", [new(0, 0), new(1, 0)]);
        var opponent = new Figure("侦察车", "p2", [new(3, 0), new(4, 0)]);
        var board = new BoardGeometry(5, 1, ["..x.."], [], [attacker, opponent]);
        var result = Assert.Single(Targeting.Evaluate(board, attacker, [Candidate(opponent)], ranged: true));
        Assert.Equal(new TargetAssessment(opponent.Id, 2, null), result);
    }

    [Fact]
    public void RangedUsesCountingDistanceWhenSightGoesAroundAWall()
    {
        var attacker = new Figure("步兵", "p1", [new(0, 0)]);
        var opponent = new Figure("突击兵", "p2", [new(1, 0)]);
        var board = new BoardGeometry(2, 2, ["..", ".."], [new("v:1,0", "wall")], [attacker, opponent]);
        var result = Assert.Single(Targeting.Evaluate(board, attacker, [Candidate(opponent)], ranged: true));
        Assert.Equal(new TargetAssessment(opponent.Id, 2, null), result);
    }

    [Fact]
    public void ExtendedMeleeChecksRangeAndSight()
    {
        var attacker = new Figure("步兵", "p1", [new(0, 0)]);
        var opponent = new Figure("突击兵", "p2", [new(2, 0)]);
        var blocker = new Figure("哨兵", "p1", [new(1, 0)]);
        var clear = new BoardGeometry(3, 1, ["..."], [], [attacker, opponent]);
        var blocked = new BoardGeometry(3, 1, ["..."], [], [attacker, opponent, blocker]);

        TargetAssessment Assess(BoardGeometry board, bool ranged, int reach = 1) =>
            Assert.Single(Targeting.Evaluate(board, attacker, [Candidate(opponent)], ranged, reach));

        Assert.Equal("目标不相邻，先靠近再攻击", Assess(clear, false).Reason);
        Assert.Equal(new TargetAssessment(opponent.Id, 2, null), Assess(clear, false, 2));
        Assert.Equal(new TargetAssessment(opponent.Id, 2, "看不到目标，换个位置或目标"), Assess(blocked, false, 2));
        Assert.Equal(new TargetAssessment(opponent.Id, 2, "看不到目标，换个位置或目标"), Assess(blocked, true));
    }

    [Fact]
    public void RejectsAnAttackerNotOnTheBoard()
    {
        var attacker = new Figure("后备步兵", "p1", []);
        var opponent = new Figure("突击兵", "p2", [new(0, 0)]);
        var board = new BoardGeometry(1, 1, ["."], [], [opponent]);
        var result = Assert.Single(Targeting.Evaluate(board, attacker, [Candidate(opponent)], ranged: true));
        Assert.Equal("攻击棋子不在场", result.Reason);
    }

    private static TargetCandidate Candidate(Figure figure) =>
        new(figure.Id, MeasureTarget.ForFigure(figure.Id), figure.Owner);
}

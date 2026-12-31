using static Tactable.Geometry.Tests.AsciiBoard;

namespace Tactable.Geometry.Tests;

public class SightTests
{
    [Fact]
    public void SharedSpaceConnectsDistinctTargetsButNeverTheSameFigureOrBareCell()
    {
        var shared = new Cell(1, 0);
        var board = new BoardGeometry(3, 1, ["..."], [],
            [new("wide", "p1", [new(0, 0), shared]) { Massive = true },
             new("other", "p2", [shared, new(2, 0)])]);
        var from = MeasureTarget.ForFigure("wide");
        var token = MeasureTarget.ForObject(shared, "marker");
        foreach (var target in new[] { token, MeasureTarget.ForFigure("other"), MeasureTarget.ForFigureCell("other", shared) })
        {
            var measure = board.Measure(from, target);
            Assert.Equal(0, measure.Distance);
            Assert.True(measure.Los);
            Assert.All(measure.LosLines!, line => Assert.Equal(1, line[0]));
            Assert.True(board.HasSight(target, from));
            Assert.Empty(board.CellsUnderSight(from, target, [shared]));
        }
        Assert.True(board.HasSight(token, MeasureTarget.ForObject(shared, "second")));
        Assert.False(board.HasSight(token, token));
        Assert.False(board.HasSight(from, MeasureTarget.ForFigureCell("wide", shared)));
        Assert.False(board.HasSight(MeasureTarget.ForFigureCell("wide", shared), MeasureTarget.At(shared)));
        // 另选的起点即使落在目标格，也不会改变射手自己的占格。
        var far = new Cell(2, 0);
        Assert.False(board.HasSight(from, MeasureTarget.ForFigureCell("other", far), sightOrigin: far));
        Assert.False(board.HasSight(from, MeasureTarget.ForObject(far, "far"), sightOrigin: far));
        Assert.True(board.HasSight(from, token, sightOrigin: shared));
        Assert.True(board.HasSight(from, MeasureTarget.ForFigureCell("other", far), sightOrigin: shared));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CompanionCanBeSeenWithoutBlockingOthers(bool stacked)
    {
        var middle = new Cell(1, 0);
        var figures = new List<Figure> { new("helper", "p1", [middle]) { Companion = true } };
        if (stacked)
            figures.Add(new("guard", "p2", [middle]));
        var board = new BoardGeometry(3, 1, ["..."], [], figures.ToArray());
        var from = MeasureTarget.At(new Cell(0, 0));
        Assert.Equal(!stacked, board.Measure(from, MeasureTarget.At(new Cell(2, 0))).Los);
        if (!stacked)
            Assert.True(board.Measure(from, MeasureTarget.ForFigure("helper")).Los);
    }

    [Fact]
    public void LinesShareOneSourceCornerAndEndAtAnEdgeOfTheTarget()
    {
        var board = Parse("A.B");
        var measured = board.Measure(A, B);
        Assert.True(measured.Los);
        var lines = Assert.IsType<int[][]>(measured.LosLines);
        Assert.Equal(2, lines.Length);
        Assert.All(lines, line =>
        {
            Assert.Equal(4, line.Length);
            Assert.InRange(line[0], 0, 1);
            Assert.InRange(line[1], 0, 1);
            Assert.InRange(line[2], 2, 3);
            Assert.InRange(line[3], 0, 1);
        });
        Assert.Equal(lines[0][..2], lines[1][..2]);
        Assert.Equal(1, Math.Abs(lines[0][2] - lines[1][2]) + Math.Abs(lines[0][3] - lines[1][3]));
        Assert.NotEqual(0, (lines[0][2] - lines[0][0]) * (lines[1][3] - lines[1][1]) -
            (lines[1][2] - lines[1][0]) * (lines[0][3] - lines[0][1]));
    }

    [Theory]
    [InlineData("AFB")]
    [InlineData("AEB")]
    public void AnyOtherFigureBlocksSightButNotDistance(string layout)
    {
        var board = Parse(layout);
        Assert.Equal(new MeasureResult(2, false, false, null), board.Measure(A, B));

        var gap = Parse("""
            A.B
            .E.
            """);
        Assert.True(gap.Measure(A, B).Los);
    }

    [Fact]
    public void IgnoringFiguresDoesNotIgnoreBlockingEdges()
    {
        var clearEdge = Parse("AFB");
        Assert.True(clearEdge.HasSight(A, B, ignoreFigures: true));

        var wall = Parse("AFB", [new("v:1,0", "wall")]);
        Assert.False(wall.HasSight(A, B, ignoreFigures: true));
    }

    [Fact]
    public void CanSeeAroundTheEndOfAWallWithoutBeingAdjacent()
    {
        var board = Parse("""
            AB
            ..
            """, [new("v:1,0", "wall")]);
        var measured = board.Measure(A, B);
        Assert.Equal(2, measured.Distance);
        Assert.False(measured.Adjacent);
        Assert.True(measured.Los);
    }

    [Fact]
    public void AWallBetweenTheRaysBlocksSightEvenWhenTheRaysGrazeItsEndpoints()
    {
        const string layout = """
            .A....
            ..#...
            ....B.
            """;
        var clear = Parse(layout, [new("h:2,2", "wall")]);
        Assert.True(clear.Measure(A, B).Los);

        var blocked = Parse(layout, [new("h:2,2", "wall"), new("h:4,2", "wall")]);
        Assert.Equal(new MeasureResult(3, false, false, null), blocked.Measure(A, B));
    }

    [Theory]
    [InlineData("wall")]
    [InlineData("door")]
    [InlineData("blocking")]
    public void ABlockingEdgeOnTheNearSideOfTheTargetClosesTheSightTriangle(string kind)
    {
        const string layout = """
            .B..
            ....
            .A..
            """;
        var near = Parse(layout, [new("h:1,1", kind)]);
        Assert.Equal(new MeasureResult(2, false, false, null), near.Measure(A, B));

        var far = Parse(layout, [new("h:1,0", kind)]);
        Assert.True(far.Measure(A, B).Los);
    }

    [Fact]
    public void SightCanWorkInOnlyOneDirection()
    {
        var board = Parse("""
            B.A
            ...
            """, [new("v:2,0", "wall")]);
        Assert.Equal(2, board.Distance(A, B));
        Assert.Equal(2, board.Distance(B, A));
        Assert.True(board.Measure(A, B).Los);
        Assert.False(board.Measure(B, A).Los);
    }

    [Fact]
    public void RaysCanGrazeABoundaryByDefault()
    {
        const string layout = """
            A.
            ..
            ..
            _B
            """;
        MapEdge[] edges = [new("h:1,2", "wall")];
        var standard = Parse(layout, edges);
        Assert.True(standard.Measure(A, B).Los);

        var strict = Parse(layout, edges, new(AllowLosGrazing: false));
        Assert.Equal(new MeasureResult(3, false, false, null), strict.Measure(A, B));

        var wide = Parse("""
            ...
            A.B
            ...
            """, settings: new(AllowLosGrazing: false));
        Assert.True(wide.Measure(A, B).Los);
    }

    [Fact]
    public void SightOnlyCellsCloseDiagonalGapsWithoutChangingAdjacency()
    {
        var from = MeasureTarget.At(new(0, 0));
        var to = MeasureTarget.At(new(1, 1));
        var single = new BoardGeometry(2, 2, ["..", ".."], [], [], sightBlockers: [new(1, 0)]);
        Assert.True(single.HasSight(from, to));
        var pair = new BoardGeometry(2, 2, ["..", ".."], [], [], sightBlockers: [new(1, 0), new(0, 1)]);
        Assert.Equal(new MeasureResult(1, true, false, null), pair.Measure(from, to));
        var terrain = new BoardGeometry(2, 2, ["..", "#."], [], [], sightBlockers: [new(1, 0)]);
        Assert.False(terrain.HasSight(from, to));
        var wall = new BoardGeometry(2, 2, ["..", ".."], [new("h:0,1", "wall")], [], sightBlockers: [new(1, 0)]);
        Assert.False(wall.HasSight(from, to));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LookoutCellsIgnoreWallsAndFiguresForSightAndCountingButNotForSteps(bool lookout)
    {
        // C 在 A 和 B 中间，竖墙把 A 和右边三格隔开。
        Figure[] figures = [new("A", "p2", [new(0, 0)]), new("C", "p1", [new(1, 0)]), new("B", "p1", [new(2, 0)])];
        var board = new BoardGeometry(4, 1, ["...."], [new("v:1,0", "wall")], figures,
            lookoutCells: lookout ? [new(0, 0)] : null);
        MeasureTarget from = MeasureTarget.ForFigure("A"), next = MeasureTarget.ForFigure("C"), to = MeasureTarget.ForFigure("B");
        int? far = lookout ? 2 : null, near = lookout ? 1 : null;
        Assert.Equal((far, lookout), (board.Measure(from, to).Distance, board.Measure(from, to).Los));
        Assert.Equal((far, lookout), (board.Measure(to, from).Distance, board.Measure(to, from).Los));
        Assert.Equal((near, false), (board.Measure(from, next).Distance, board.Measure(from, next).Adjacent));
        Assert.False(board.IsAdjacent(next, from));
        // 1 格以内就是同格或相邻，隔墙不算。2 格以上按数格。
        Assert.False(board.IsWithin(next, from, 1));
        Assert.Equal(lookout, board.IsWithin(next, from, 2));
        Assert.True(board.IsWithin(from, from, 1));
        Assert.True(board.IsWithin(next, to, 1));
        Assert.Equal([new(0, 0)], board.CellsWithin([new(0, 0)], 1));
        Assert.Equal(lookout ? 3 : 1, board.CellsWithin([new(0, 0)], 2).Count());
        // 两端都不在瞭望格上时，棋子照常挡视线。
        Assert.False(board.HasSight(MeasureTarget.At(new(1, 0)), MeasureTarget.At(new(3, 0))));
        Assert.DoesNotContain(board.Reach("A", 3), cell => cell.X > 0);
    }

    [Fact]
    public void TwoBlockingTerrainCornersSealTheGapUnlessCornerRuleIsDisabled()
    {
        const string layout = """
            A#
            #B
            """;
        var sealedCorner = Parse(layout);
        Assert.Equal(new MeasureResult(null, false, false, null), sealedCorner.Measure(A, B));
        var oneObstruction = Parse("""
            A#
            .B
            """);
        Assert.True(oneObstruction.Measure(A, B).Los);

        var loose = Parse(layout, settings: new(BlockLosCorners: false));
        Assert.Null(loose.Distance(A, B));
        Assert.True(loose.Measure(A, B).Los);
    }

    [Fact]
    public void FigureCornersDoNotSealTheGap()
    {
        var twoFigures = Parse("""
            AF
            EB
            """);
        Assert.True(twoFigures.Measure(A, B).Los);
        var mixed = Parse("""
            A#
            EB
            """);
        Assert.True(mixed.Measure(A, B).Los);
    }

    [Fact]
    public void SightAndDistanceUseAllOccupiedCells()
    {
        var board = Parse("AABBB");
        var measured = board.Measure(A, B);
        Assert.Equal(1, measured.Distance);
        Assert.True(measured.Adjacent);
        Assert.True(measured.Los);
        Assert.InRange(measured.LosLines![0][0], 0, 1);
        Assert.Empty(board.Reach("A", 8));
        Assert.Empty(board.Reach("B", 8));

        var anotherRow = Parse("""
            A#B
            A.B
            """);
        Assert.Equal(2, anotherRow.Distance(A, B));
        Assert.True(anotherRow.Measure(A, B).Los);

        var blocked = Parse("""
            A#B
            A#B
            """);
        Assert.Equal(new MeasureResult(null, false, false, null), blocked.Measure(A, B));
    }

    [Fact]
    public void ACoordinateDoesNotSilentlySelectTheFigureStandingThere()
    {
        var board = Parse("""
            A.
            B.
            """, [new("h:0,1", "wall")]);
        Assert.True(board.Measure(A, B).Los);
        Assert.Equal(new MeasureResult(2, false, false, null), board.Measure(A, At(0, 1)));
    }

    [Fact]
    public void CellsUnderSightListsCoverThatEveryTraceMustCross()
    {
        var straight = Parse("A..B");
        Assert.Equal([new Cell(1, 0)], straight.CellsUnderSight(A, B, [new(1, 0)]));
        Assert.Equal([new Cell(1, 0), new Cell(2, 0)],
            straight.CellsUnderSight(A, B, [new(1, 0), new(2, 0)]).OrderBy(cell => cell.X));
        // 两端所在的格不算经过。
        Assert.Empty(straight.CellsUnderSight(A, B, [new(0, 0), new(3, 0)]));

        // 斜着看可以从另一侧绕开这一格。
        var diagonal = Parse("""
            A..
            ...
            ..B
            """);
        Assert.Empty(diagonal.CellsUnderSight(A, B, [new(1, 0)]));

        // 看不见目标时没有视线可言。
        Assert.Empty(Parse("AE.B").CellsUnderSight(A, B, [new(2, 0)]));
    }
}

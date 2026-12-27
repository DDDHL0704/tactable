using static Tactable.Geometry.Tests.AsciiBoard;

namespace Tactable.Geometry.Tests;

public class TraversalTests
{
    [Fact]
    public void CompanionIsAdjacentToOtherOccupantsButNotItsOwnSpace()
    {
        var cell = new Cell(0, 0);
        var board = new BoardGeometry(1, 1, ["."], [],
            [new Figure("helper", "p1", [cell]) { Companion = true }, new("guard", "p2", [cell])]);
        var helper = MeasureTarget.ForFigure("helper");
        var guard = MeasureTarget.ForFigure("guard");
        var item = MeasureTarget.ForObject(cell);
        foreach (var other in new[] { guard, item })
        {
            Assert.True(board.IsAdjacent(helper, other));
            Assert.True(board.Measure(other, helper).Adjacent);
            Assert.Equal(0, board.Distance(helper, other));
        }
        Assert.False(board.IsAdjacent(helper, helper));
        Assert.False(board.IsAdjacent(helper, MeasureTarget.At(cell)));
        Assert.False(board.IsAdjacent(guard, item));
    }

    [Theory]
    [InlineData("wall", false, false)]
    [InlineData("wall", true, false)]
    [InlineData("blocking", false, false)]
    [InlineData("blocking", true, false)]
    [InlineData("door", false, false)]
    [InlineData("door", true, true)]
    public void SharedEdgeControlsMovementDistanceAdjacencyAndSight(string kind, bool open, bool pass)
    {
        var board = Parse("AB", [new("v:1,0", kind, open)]);

        // The destination is occupied and needs two points to enter.
        Assert.Equal(pass, board.Reach("A", 3).Any(cell => cell.X == 1));
        var measured = board.Measure(A, B);
        Assert.Equal(pass ? 1 : (int?)null, measured.Distance);
        Assert.Equal(pass, measured.Adjacent);
        Assert.Equal(pass, measured.Los);
        Assert.Equal(pass, board.Measure(B, A).Los);
    }

    [Fact]
    public void ImpassableEdgesOnlyBlockMovementIncludingDiagonalRoutes()
    {
        var board = Parse("A.\n.B", [new("v:1,0", "impassable"), new("h:0,1", "impassable")]);

        Assert.Single(board.Reach("A", 4));
        Assert.Contains(new Cell(1, 0), board.StepNeighbors(new(0, 0), id => id == "v:1,0"));
        Assert.Equal(1, board.Distance(A, At(1, 0)));
        var measured = board.Measure(A, B);
        Assert.Equal(1, measured.Distance);
        Assert.True(measured.Adjacent);
        Assert.True(measured.Los);
        Assert.True(board.Measure(B, A).Los);
    }

    [Theory]
    [InlineData('.', true, 2, true)]
    [InlineData('~', true, 2, true)]
    [InlineData('x', false, 2, true)]
    [InlineData('#', false, null, false)]
    [InlineData('_', false, null, false)]
    public void TerrainHasIndependentEffects(char middle, bool move, int? distance, bool sight)
    {
        var board = Parse($"A{middle}B");
        Assert.Equal(move, board.Reach("A", 5).Any(cell => cell.X == 1));
        var measured = board.Measure(A, B);
        Assert.Equal(distance, measured.Distance);
        Assert.False(measured.Adjacent);
        Assert.Equal(sight, measured.Los);
    }

    [Fact]
    public void MobileObjectInBlockingTerrainCanBeADistanceEndpoint()
    {
        var board = Parse("A##B");
        var endpoint = MeasureTarget.ForMobileObject(new(1, 0));

        Assert.True(board.IsAdjacent(A, endpoint));
        Assert.True(board.IsAdjacent(endpoint, A));
        Assert.Null(board.Distance(A, At(1, 0)));
        Assert.Null(board.Distance(endpoint, B));
        Assert.Single(board.Reach("A", 4));
    }

    [Fact]
    public void SightExceptionAppliesOnlyToTheNamedEndpoint()
    {
        var board = Parse("A#B");
        var endpoint = MeasureTarget.ForMobileObject(new(1, 0), allowSight: true);
        Assert.True(board.HasSight(A, endpoint));
        Assert.True(board.Measure(endpoint, A).Los);
        Assert.False(board.HasSight(A, MeasureTarget.ForMobileObject(new(1, 0))));
        Assert.False(board.HasSight(A, At(1, 0)));
        Assert.False(board.HasSight(A, B));
        Assert.Null(board.Distance(A, B));
        Assert.Single(board.Reach("A", 3));
        Assert.False(Parse("A#B", [new("v:1,0", "door", false)]).HasSight(A, endpoint));
        Assert.False(Parse("A##B").HasSight(endpoint, B));
    }

    [Fact]
    public void DifficultGroundCostsOneMoreToEnterAndNothingExtraToLeave()
    {
        var board = Parse("A~.");
        Assert.Equal([new(0, 0, 0, true)], board.Reach("A", 1));
        Assert.Equal([new(0, 0, 0, true), new(1, 0, 2, true)], board.Reach("A", 2));
        Assert.Contains(new(2, 0, 3, true), board.Reach("A", 3));
    }

    [Theory]
    [InlineData("AF.", 1)]
    [InlineData("AE.", 2)]
    public void OccupiedCellsAllowTransitWithPointsLeft(string layout, int entryCost)
    {
        var board = Parse(layout);
        Assert.Equal([new(0, 0, 0, true)], board.Reach("A", entryCost));
        Assert.Equal(
            [new(0, 0, 0, true), new(1, 0, entryCost, false), new(2, 0, entryCost + 1, true)],
            board.Reach("A", entryCost + 1));
        Assert.Equal(2, board.Distance(A, At(2, 0)));
    }

    [Fact]
    public void IncapacitatedFiguresAllowTransitAndSightButStillOccupyTheirSpaces()
    {
        var board = new BoardGeometry(4, 1, ["...."], [],
        [
            new("A", "p1", [new(0, 0)]),
            new("E", "p2", [new(1, 0)]) { Incapacitated = true },
            new("B", "p2", [new(3, 0)])
        ]);

        Assert.Equal(
            [new(0, 0, 0, true), new(1, 0, 1, false), new(2, 0, 2, true)],
            board.Reach("A", 2));
        Assert.True(board.Measure(MeasureTarget.ForFigure("A"), MeasureTarget.ForFigure("B")).Los);
    }

    [Fact]
    public void DifficultGroundAndEnemySurchargesStack()
    {
        var board = new BoardGeometry(3, 1, ["~.~"], [],
            [new("A", "p1", [new(1, 0)]), new("E", "p2", [new(2, 0)])]);
        Assert.Equal([new(0, 0, 2, true), new(1, 0, 0, true)], board.Reach("A", 3));
        Assert.Contains(new(2, 0, 3, false), board.Reach("A", 4));
    }

    [Fact]
    public void ReachUsesTheCheapestRouteAroundDifficultGround()
    {
        var board = Parse("""
            A~~.
            ....
            """);
        Assert.Equal([new(0, 0, 0, true)], board.Reach("A", 0));
        Assert.DoesNotContain(board.Reach("A", 2), cell => cell is { X: 3, Y: 0 });
        Assert.Contains(new(3, 0, 3, true), board.Reach("A", 3));
        Assert.Contains(new(1, 0, 2, true), board.Reach("A", 3));
    }

    [Theory]
    [InlineData('#')]
    [InlineData('x')]
    [InlineData('_')]
    public void DiagonalCanPassOneBlockedSide(char terrain)
    {
        var layout = $"A{terrain}\n..";
        var standard = Parse(layout);
        Assert.Contains(new(1, 1, 1, true), standard.Reach("A", 1));
        Assert.True(standard.IsAdjacent(A, At(1, 1)));

        var strict = Parse(layout, settings: new(Diagonal: "bothRoutes"));
        Assert.DoesNotContain(strict.Reach("A", 1), cell => cell is { X: 1, Y: 1 });
        Assert.Equal(terrain == 'x' ? 1 : 2, strict.Distance(A, At(1, 1)));
    }

    [Fact]
    public void TwoBlockedSidesSealTheCornerButPitsOnlyBlockMovement()
    {
        var blocked = Parse("""
            A#
            #.
            """);
        Assert.Equal([new(0, 0, 0, true)], blocked.Reach("A", 8));
        Assert.Null(blocked.Distance(A, At(1, 1)));

        var pits = Parse("""
            Ax
            x.
            """);
        Assert.Equal([new(0, 0, 0, true)], pits.Reach("A", 8));
        Assert.True(pits.IsAdjacent(A, At(1, 1)));
        Assert.True(pits.Measure(A, At(1, 1)).Los);
    }

    [Theory]
    [InlineData("wall")]
    [InlineData("door")]
    [InlineData("blocking")]
    public void AJoinedBoundaryClosesBothOrthogonalRoutes(string kind)
    {
        const string layout = """
            A.
            .B
            """;
        var single = Parse(layout, [new("v:1,0", kind)]);
        Assert.Contains(new(1, 1, 2, false), single.Reach("A", 3));
        Assert.True(single.IsAdjacent(A, B));

        var joined = Parse(layout, [new("v:1,0", kind), new("h:0,1", "wall")]);
        Assert.Equal([new(0, 0, 0, true)], joined.Reach("A", 8));
        Assert.Null(joined.Distance(A, B));
        Assert.False(joined.Measure(A, B).Los);
    }

    [Fact]
    public void BothRoutesSettingAllowsAClearDiagonal()
    {
        var board = Parse("""
            A.
            ..
            """, settings: new(Diagonal: "bothRoutes"));
        Assert.Contains(new(1, 1, 1, true), board.Reach("A", 1));
        Assert.True(board.IsAdjacent(A, At(1, 1)));
    }

    [Fact]
    public void WidthHeightAndShortRowsLimitTheBoard()
    {
        var board = Parse("""
            A...
            .
            """, width: 3, height: 3);

        Assert.Equal(4, board.Reach("A", 20).Count);
        Assert.Equal(2, board.Distance(A, At(2, 0)));
        foreach (var outside in new[] { At(3, 0), At(1, 1), At(0, 2), At(-1, 0), At(0, -1) })
        {
            Assert.Equal(new MeasureResult(null, false, false, null), board.Measure(A, outside));
        }
    }

    [Fact]
    public void SameCellHasZeroDistanceAndUnknownFigureHasNoMeasurement()
    {
        var board = Parse("AB");
        Assert.Equal(new MeasureResult(0, false, false, null), board.Measure(A, At(0, 0)));
        Assert.Equal(new MeasureResult(null, false, false, null), board.Measure(A, MeasureTarget.ForFigure("missing")));
        Assert.Empty(board.Reach("missing", 3));
        Assert.Empty(board.Reach("A", -1));
    }
}

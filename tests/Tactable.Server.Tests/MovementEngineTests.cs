using Tactable.Geometry;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class MovementEngineTests
{
    [Fact]
    public void HiddenTerrainDoesNotDiscloseTheMissingPoints()
    {
        var mover = new Figure("步兵", "p1", [new(0, 0)]);
        var engine = new MovementEngine(3, 1, [".~~"], [], mover, [mover]) { HideCost = true };
        Assert.Equal("移动点不足", engine.ValidatePath([new(1, 0), new(2, 0)], 1).Reason);
    }

    [Theory]
    [InlineData('#')]
    [InlineData('x')]
    public void MobileTransitRequiresTheWholeBaseToLandOnOpenTerrain(char terrain)
    {
        var mover = new Figure("重装兵", "p1", [new(0, 0), new(1, 0)]);
        var engine = new MovementEngine(6, 1, [$"..{terrain}..."], [], mover, [mover],
            mobile: true, restrictTerrainEnd: true);
        var reach = engine.Reach(3, countSpaces: true);
        Assert.False(reach.Single(c => c.Cell == new Cell(1, 0)).CanEnd);
        Assert.False(reach.Single(c => c.Cell == new Cell(2, 0)).CanEnd);
        Assert.True(reach.Single(c => c.Cell == new Cell(3, 0)).CanEnd);
        Assert.NotNull(engine.ValidatePath([new(1, 0)], 3).Reason);
        Assert.Null(engine.ValidatePath([new(1, 0), new(2, 0), new(3, 0)], 3).Reason);
    }

    [Fact]
    public void ReturnsCheapestPathAndValidatesAnAlternativeRoute()
    {
        var engine = Engine([".~~.", "...."], [new(0, 0)]);
        Cell destination = new(3, 0);
        var reach = engine.Reach(5).Single(entry => entry.Cell == destination);
        Assert.Equal(3, reach.Cost);
        Assert.Equal(new Cell[] { new(1, 1), new(2, 1), destination }, reach.Path);
        Assert.Equal(new MovementPathValidation(3, null), engine.ValidatePath(reach.Path, 3));
        Cell[] alternative = [new(1, 0), new(2, 0), destination];
        Assert.Equal(new MovementPathValidation(5, null), engine.ValidatePath(alternative, 5));
        Assert.Equal(new MovementPathValidation(5, "还差1移动点"), engine.ValidatePath(alternative, 4));
    }

    [Fact]
    public void OccupiedCellsCanBePassedThroughButCannotBeDestinations()
    {
        var engine = Engine([".~.."], [new(0, 0)], figures:
        [
            new("敌一", "p2", [new(1, 0)]), new("敌二", "p2", [new(1, 0)]),
            new("友军", "p1", [new(2, 0)])
        ]);
        Cell hostile = new(1, 0);
        Cell friendly = new(2, 0);
        Cell destination = new(3, 0);
        Assert.DoesNotContain(engine.Reach(3), entry => entry.Cell == hostile);
        Assert.DoesNotContain(engine.Reach(4), entry => entry.Cell == friendly);
        var reach = engine.Reach(5);
        Assert.Contains(reach, entry => entry.Cell == hostile && entry.Cost == 3 && !entry.CanEnd);
        Assert.Contains(reach, entry => entry.Cell == friendly && entry.Cost == 4 && !entry.CanEnd);
        Assert.Contains(reach, entry => entry.Cell == destination && entry.Cost == 5 && entry.CanEnd);
        Assert.Equal(new MovementPathValidation(3, "落点有棋子，换个空位"), engine.ValidatePath([hostile], 5));
        Assert.Equal(new MovementPathValidation(4, "落点有棋子，换个空位"), engine.ValidatePath([hostile, friendly], 5));
        Assert.Equal(new MovementPathValidation(5, null), engine.ValidatePath([hostile, friendly, destination], 5));
    }

    [Theory]
    [InlineData("#")]
    [InlineData("x")]
    [InlineData("_")]
    public void BlockingAndOutsideTerrainRejectMovement(string terrain)
    {
        var engine = Engine(["." + terrain + "."], [new(0, 0)]);
        Assert.Equal(new Cell(0, 0), Assert.Single(engine.Reach(4)).Cell);
        Assert.False(engine.ValidatePath([new(1, 0)], 4).IsLegal);
    }

    [Theory]
    [InlineData("door", true, true)]
    [InlineData("door", false, false)]
    [InlineData("wall", true, false)]
    [InlineData("blocking", false, false)]
    [InlineData("impassable", false, false)]
    public void UsesCurrentEdgeState(string kind, bool open, bool allowed)
    {
        var engine = Engine([".."], [new(0, 0)], [new("v:1,0", kind, open)]);
        Cell destination = new(1, 0);
        Assert.Equal(allowed, engine.Reach(1).Any(entry => entry.Cell == destination));
        Assert.Equal(allowed, engine.ValidatePath([destination], 1).IsLegal);
    }

    [Fact]
    public void LargeBasePlacementUsesNearestLayerAndRespectsConfinement()
    {
        var original = new MovementFootprint(new(0, 0), 2, 1);
        var mover = new Figure("巡逻车", "p1", original.Cells());
        var other = new Figure("运输车", "p2", original.Cells());
        string[] terrain = ["..x", "x.x", "..."];
        var engine = new MovementEngine(3, 3, terrain, [], mover, [mover, other]);
        Assert.Empty(engine.ClosestPushCells());
        Assert.Equal(new MovementFootprint(new(1, 1), 1, 2), Assert.Single(engine.NearestPlacements(original)));

        var confined = new MovementEngine(3, 3, terrain, [], mover, [mover, other],
            noExitRegions: [original.Cells().ToHashSet()]);
        Assert.Empty(confined.NearestPlacements(original));

        var blocked = new MovementEngine(3, 3, terrain, [], mover, [mover, other],
            noStopCells: [new(1, 2)]);
        Assert.Empty(blocked.NearestPlacements(original));
    }

    [Fact]
    public void PushLooksForSpaceOnTheReachableSideOfAnImpassableEdge()
    {
        var engine = Engine(["...."], [new(2, 0)], [new("v:3,0", "impassable")],
            [new("运输车", "p1", [new(1, 0), new(2, 0)])]);

        Assert.Equal(new Cell(0, 0), Assert.Single(engine.ClosestPushCells()));
    }

    [Fact]
    public void UsesTheConfiguredCornerRuleAndRejectsOutOfBoundsSteps()
    {
        Cell[] start = [new(0, 0)];
        Cell[] diagonal = [new(1, 1)];
        Assert.True(Engine([".x", ".."], start).ValidatePath(diagonal, 1).IsLegal);
        Assert.False(Engine([".x", "x."], start).ValidatePath(diagonal, 1).IsLegal);
        Assert.False(Engine([".x", ".."], start, settings: new("bothRoutes")).ValidatePath(diagonal, 1).IsLegal);
        var engine = Engine(["..."], start);
        Assert.False(engine.ValidatePath([new(-1, 0)], 1).IsLegal);
        Assert.False(engine.ValidatePath([new(2, 0)], 2).IsLegal);
        Assert.False(engine.ValidatePath(start, 1).IsLegal);
        Assert.Equal(new MovementPathValidation(0, null), engine.ValidatePath([], 0));
        Assert.Empty(engine.Reach(-1));
        Assert.Empty(Engine(["."], []).Reach(2));
    }

    [Fact]
    public void LargeFootprintPaysSurchargesOnlyForNewlyEnteredCells()
    {
        Cell[] start = [new(0, 0), new(1, 0), new(0, 1), new(1, 1)];
        var engine = Engine(["..~..", "..~..", "....."], start, figures:
        [
            new("敌一", "p2", [new(2, 0)]), new("敌二", "p2", [new(2, 1)])
        ]);
        Cell first = new(1, 0);
        Cell second = new(2, 0);
        Cell third = new(3, 0);
        Assert.False(engine.ValidatePath([new(1, 1)], 5).IsLegal);
        Assert.False(engine.ValidatePath([first, second, third, new(4, 0)], 6).IsLegal);
        // 规则参考手册第 11、16 页。第一步进两格，困难地形和敌人各加 1 点。第二步还压着这两格，不再加。
        Assert.Equal(new MovementPathValidation(4, "落点有棋子，换个空位"), engine.ValidatePath([first, second], 4));
        var reach = engine.Reach(5).Single(entry => entry.Cell == third);
        Assert.True(reach.CanEnd);
        Assert.Equal(5, reach.Cost);
        Assert.Equal(new Cell[] { first, second, third }, reach.Path);
        Assert.Equal(new MovementPathValidation(5, null), engine.ValidatePath(reach.Path, 5));
        Assert.Equal("还差1移动点", engine.ValidatePath(reach.Path, 4).Reason);
    }

    [Fact]
    public void LargeFootprintPaysAgainAfterLeavingAndReentering()
    {
        Cell[] start = [new(0, 0), new(1, 0)];
        var engine = Engine(["..~..."], start);
        int[] costs = new int[6];

        Assert.True(engine.ValidatePath([new(1, 0), new(2, 0), new(3, 0), new(2, 0), new(1, 0), new(2, 0)], 9, stepCosts: costs).IsLegal);
        // 离开困难地形格以后再进去，照样多花 1 点。
        Assert.Equal([2, 1, 1, 2, 1, 1], costs);
    }

    [Theory]
    [InlineData(new[] { "..", "~." }, 2)]
    [InlineData(new[] { "~.", ".." }, 1)]
    public void RotationPaysForDifficultTerrainItNewlyEnters(string[] terrain, int cost)
    {
        var engine = Engine(terrain, [new(0, 0), new(1, 0)]);

        Assert.Equal(new MovementRotationValidation(cost, null), engine.ValidateRotation([new(0, 0), new(0, 1)], cost));
        Assert.Equal("转向还差1移动点", engine.ValidateRotation([new(0, 0), new(0, 1)], cost - 1).Reason);
    }

    [Fact]
    public void LargeFootprintCanRotateNinetyDegreesWithHalfOverlap()
    {
        var engine = Engine(["...", "..."], [new(0, 0), new(1, 0)]);

        Assert.Equal(new MovementRotationValidation(1, null),
            engine.ValidateRotation([new(0, 0), new(0, 1)], 1));
        Assert.Equal(new MovementRotationValidation(1, "转向还差1移动点"),
            engine.ValidateRotation([new(0, 0), new(0, 1)], 0));
        Assert.Equal("转向后的底座不是九十度转向",
            engine.ValidateRotation([new(0, 1), new(1, 1)], 1).Reason);
        Assert.Equal("转向后没有保留一半底座",
            engine.ValidateRotation([new(2, 0), new(2, 1)], 1).Reason);
    }

    [Fact]
    public void LargeFootprintRotationChecksTerrainEdgesAndOtherFigures()
    {
        Cell[] turn = [new(0, 0), new(0, 1)];
        Assert.Equal("转向后放不下底座，换个位置",
            Engine(["..", "x.", ".."], [new(0, 0), new(1, 0)])
                .ValidateRotation(turn, 1).Reason);
        Assert.Equal("转向后放不下底座，换个位置",
            Engine(["..", ".."], [new(0, 0), new(1, 0)], [new("h:0,1", "wall")])
                .ValidateRotation(turn, 1).Reason);
        Assert.Equal("转向后放不下底座，换个位置",
            Engine(["..", ".."], [new(0, 0), new(1, 0)], figures: [new("敌一", "p2", [new(0, 1)])])
                .ValidateRotation(turn, 1).Reason);
    }

    [Fact]
    public void SixCellFootprintRotationRequiresHalfOverlap()
    {
        Cell[] start = [new(0, 0), new(1, 0), new(2, 0), new(0, 1), new(1, 1), new(2, 1)];
        var engine = Engine(["...", "...", "...", "..."], start);

        Assert.True(engine.ValidateRotation(
            [new(0, 0), new(0, 1), new(0, 2), new(1, 0), new(1, 1), new(1, 2)], 1).IsLegal);
        Assert.Equal("转向后没有保留一半底座", engine.ValidateRotation(
            [new(0, 1), new(0, 2), new(0, 3), new(1, 1), new(1, 2), new(1, 3)], 1).Reason);
    }

    [Fact]
    public void LargeFootprintCannotCrossOrStraddleClosedEdges()
    {
        Cell[] start = [new(0, 1), new(0, 0)];
        Cell[] right = [new(1, 0)];
        Assert.False(Engine(["..", ".."], start, [new("v:1,1", "wall")]).ValidatePath(right, 1).IsLegal);
        Assert.False(Engine(["..", ".."], start, [new("h:1,1", "door")]).ValidatePath(right, 1).IsLegal);
        Assert.True(Engine(["..", ".."], start, [new("h:1,1", "door", true)]).ValidatePath(right, 1).IsLegal);
        Assert.False(Engine(["..", ".x"], start).ValidatePath(right, 1).IsLegal);
    }

    [Fact]
    public void TakesDifficultTerrainCostFromTheInput()
    {
        var engine = Engine([".~"], [new(0, 0)], difficultTerrainCost: 4);
        Assert.Equal(new MovementPathValidation(4, "还差1移动点"), engine.ValidatePath([new(1, 0)], 3));
        Assert.Contains(engine.Reach(4), entry => entry.Cost == 4 && entry.CanEnd);
    }

    [Fact]
    public void MovementCostOverridesCanIgnoreDifficultTerrainOrHostileFigures()
    {
        var enemy = new Figure("守卫", "p2", [new(1, 0)]);
        var ordinary = Engine([".~."], [new(0, 0)], figures: [enemy]);
        var ignoreTerrain = Engine([".~."], [new(0, 0)], figures: [enemy], difficultTerrainCost: 1);
        var ignoreHostile = Engine([".~."], [new(0, 0)], figures: [enemy], ignoreHostileMovementCost: true);

        var preview = Assert.Single(ordinary.Reach(4), step => step.Cell == new Cell(2, 0));
        Assert.Equal((4, 1, 1), (preview.Cost, preview.DifficultExtra, preview.EnemyExtra));
        var report = Table.MovementView.Travel(new("mover", "group", "p1", "unit", "步兵", 0, 0, 1, 1, 0, 0, [], [], false),
            preview.Path, null, false, ordinary);
        Assert.Equal((4L, 1, 1), (report.Cost, report.DifficultExtra, report.EnemyExtra));
        Assert.Equal("，花费 4 点（穿过敌方 +1，困难地形 +1）", report.CostText());
        Assert.Equal(4, ordinary.ValidatePath([new(1, 0), new(2, 0)], 4).Cost);
        Assert.Equal(3, ignoreTerrain.ValidatePath([new(1, 0), new(2, 0)], 3).Cost);
        Assert.Equal(3, ignoreHostile.ValidatePath([new(1, 0), new(2, 0)], 3).Cost);
    }

    [Fact]
    public void PushingCountsSpacesAndPreservesPathAndFootprintRules()
    {
        var engine = Engine([".~..", "...."], [new(0, 0), new(0, 1)],
            [new("v:3,1", "impassable")], [new("守卫", "p2", [new(1, 1)])]);
        Cell first = new(1, 0);
        Cell end = new(2, 0);
        Cell blocked = new(3, 0);

        Assert.Single(engine.Reach(2));
        var reach = engine.Reach(3, countSpaces: true);
        Assert.Contains(reach, entry => entry.Cell == first && entry.Cost == 1 && !entry.CanEnd);
        Assert.Contains(reach, entry => entry.Cell == end && entry.Cost == 2 && entry.CanEnd);
        Assert.DoesNotContain(reach, entry => entry.Cell == blocked);
        Assert.Equal(new MovementPathValidation(2, null), engine.ValidatePath([first, end], 2, countSpaces: true));
        Assert.False(engine.ValidatePath([first], 2, countSpaces: true).IsLegal);
        Assert.False(engine.ValidatePath([first, end, blocked], 3, countSpaces: true).IsLegal);
        Assert.False(engine.ValidatePath([new(1, 1)], 1, countSpaces: true).IsLegal);
    }

    [Fact]
    public void ExactSpaceStepsRequireAFullRouteAndAllowPassingThroughOccupiedSpaces()
    {
        var start = new Cell(0, 0);
        var occupied = new Cell(1, 0);
        var end = new Cell(2, 0);
        var engine = Engine([".~.."], [start], figures: [new("守卫", "p2", [occupied])]);

        var route = engine.SpaceSteps(2, [end]);
        Assert.Equal(2, route.Count);
        Assert.Equal(occupied, Assert.Single(route[0][start]));
        Assert.Equal(end, Assert.Single(route[1][occupied]));
        Assert.False(engine.CanEnd(occupied));
        Assert.Empty(engine.SpaceSteps(1, [end]));
        Assert.Equal(start, Assert.Single(engine.SpaceSteps(2, [start])[1][occupied]));

        // 可以提前停时，每步都保留还能停下的走法。最后一步不再走进占着的格。
        var flexible = engine.SpaceSteps(3, [start, end, new(3, 0)], allowShort: true);
        Assert.Equal([start, end], flexible[1][occupied].OrderBy(cell => cell.X));
        Assert.Equal(new Cell(3, 0), Assert.Single(flexible[2][end]));
        Assert.Empty(engine.SpaceSteps(1, [end], allowShort: true));
    }

    [Fact]
    public void PlacementChecksTerrainFootprintAndOccupancyWithoutRequiringAPath()
    {
        var engine = Engine(["..x", ".~."], [new(0, 0)], figures: [new("友军", "p1", [new(1, 0)])]);

        Assert.True(engine.CanPlaceAt(new(2, 1)));
        HashSet<Cell> neutral = [new(2, 1)];
        Assert.False(engine.CanPlaceAt(new(2, 1), neutral));
        Assert.False(engine.CanPlaceFootprint(new(new(1, 1), 2, 1), neutral));
        Assert.True(engine.CanPlaceFootprint(new(new(0, 1), 2, 1), neutral));
        Assert.False(engine.CanPlaceAt(new(1, 0)));
        Assert.False(engine.CanPlaceAt(new(2, 0)));
    }

    [Fact]
    public void OverlappingRegionPreventsPushAndRotationFromRemovingTheLastOccupiedCell()
    {
        var mover = new Figure("巡逻车", "p1", [new(0, 1), new(1, 1)]);
        var map = new[] { "....", "....", "...." };
        var region = new HashSet<Cell> { new(1, 1), new(1, 2) };
        var other = new Figure("重装车", "p2", [new(0, 1)]);
        var engine = new MovementEngine(4, 3, map, [], mover, [mover, other], noExitRegions: [region]);

        Assert.Equal("棋子不能离开该区域", engine.ValidateRotation([new(0, 1), new(0, 2)], 1).Reason);
        Assert.True(engine.ValidateRotation([new(1, 1), new(1, 2)], 1).IsLegal);
        var pushes = engine.ClosestPushCells();
        Assert.Contains(new Cell(0, 2), pushes);
        Assert.DoesNotContain(new Cell(0, 0), pushes);
    }

    [Fact]
    public void StopMarkerChecksWholeBaseOnlyAtEndOfRoute()
    {
        var mover = new Figure("巡逻车", "p1", [new(0, 1), new(1, 1)]);
        var engine = new MovementEngine(4, 3, ["....", "....", "...."], [], mover, [mover],
            noStopCells: [new(1, 2)]);

        Assert.False(engine.ValidatePath([new(0, 2)], 2).IsLegal);
        Assert.True(engine.ValidatePath([new(0, 2), new(0, 1)], 2).IsLegal);
        Cell[] turned = [new(1, 1), new(1, 2)];
        Assert.False(engine.ValidateRotation(turned, 1).IsLegal);
        Assert.True(engine.ValidateRotation(turned, 1, requireEnd: false).IsLegal);
    }

    [Fact]
    public void AdjacentExitRestrictionChecksAllCellsButAllowsForcedDisplacement()
    {
        var mover = new Figure("巡逻车", "p1", [new(0, 1), new(1, 1)]);
        var blocker = new Figure("重装车", "p2", [new(0, 1)]);
        var engine = new MovementEngine(4, 3, ["....", "....", "...."], [], mover, [mover, blocker],
            blocksExit: cell => cell == new Cell(1, 1));

        Assert.False(engine.ValidatePath([new(0, 2)], 1).IsLegal);
        Assert.False(engine.ValidateRotation([new(1, 1), new(1, 2)], 1).IsLegal);
        Assert.Contains(new Cell(0, 2), engine.ClosestPushCells());
    }

    [Fact]
    public void VoluntaryDirectionUsesTheWholeFootprintAndAllowsForcedPush()
    {
        var mover = new Figure("巡逻车", "p1", [new(0, 1), new(1, 1)]);
        var blocker = new Figure("重装车", "p2", [new(0, 1)]);
        var region = new HashSet<Cell> { new(1, 1) };
        var steps = new HashSet<Cell> { new(0, -1) };
        var engine = new MovementEngine(4, 3, ["....", "....", "...."], [], mover, [mover, blocker],
            directionRegions: [(region, steps)]);

        Assert.False(engine.ValidatePath([new(0, 2)], 1).IsLegal);
        Assert.True(engine.ValidatePath([new(0, 0)], 1).IsLegal);
        Assert.Contains(new Cell(0, 2), engine.ClosestPushCells());
    }

    private static MovementEngine Engine(string[] terrain, Cell[] start, MapEdge[]? edges = null,
        Figure[]? figures = null, GeometrySettings? settings = null, int difficultTerrainCost = 2,
        bool ignoreHostileMovementCost = false)
    {
        var mover = new Figure("步兵", "p1", start);
        return new MovementEngine(terrain[0].Length, terrain.Length, terrain, edges ?? [], mover,
            [mover, .. figures ?? []], settings, difficultTerrainCost,
            ignoreHostileMovementCost: ignoreHostileMovementCost);
    }
}

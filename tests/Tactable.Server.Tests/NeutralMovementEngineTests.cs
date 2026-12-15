using Tactable.Geometry;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class NeutralMovementEngineTests
{
    [Fact]
    public void NeutralFigureBlocksSight()
    {
        var source = new Figure("source", "p1", [new(0, 0)]);
        var neutral = new Figure("courier", "neutral", [new(1, 0)]);
        var target = new Figure("target", "p2", [new(2, 0)]);
        var board = new BoardGeometry(3, 1, ["..."], [], [source, neutral, target]);
        Assert.False(board.Measure(MeasureTarget.ForFigure(source.Id), MeasureTarget.ForFigure(target.Id)).Los);
    }

    [Theory]
    [InlineData("p1", "neutral")]
    [InlineData("p2", "neutral")]
    [InlineData("neutral", "p1")]
    [InlineData("neutral", "p2")]
    public void NeutralFiguresOccupyCellsWithoutHostilePassThroughCost(string moverSeat, string otherSeat)
    {
        var mover = new Figure("信使", moverSeat, [new(0, 0)]);
        var other = new Figure("步兵", otherSeat, [new(1, 0)]);
        var engine = new MovementEngine(3, 1, ["..."], [], mover, [mover, other]);
        Assert.Contains(engine.Reach(2), move => move.Cell == new Cell(1, 0) && move.Cost == 1 && !move.CanEnd);
        Assert.Contains(engine.Reach(2), move => move.Cell == new Cell(2, 0) && move.Cost == 2 && move.CanEnd);
        Assert.False(engine.ValidatePath([new(1, 0)], 2).IsLegal);
        Assert.True(engine.ValidatePath([new(1, 0), new(2, 0)], 2).IsLegal);
    }
}

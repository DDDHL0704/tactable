using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class ObjectiveTokenEngineTests
{
    [Fact]
    public void PickupMarksTheCarrierAndMovementUpdatesTheTokenPosition()
    {
        var token = new ObjectiveTokenState("任务标记", new(1, 0));
        var pickup = ObjectiveTokenEngine.PickUp(token, "步兵", new(0, 0), figureCanCarry: true,
            withinInteractionRange: true);
        Assert.True(pickup.IsLegal);
        var pickedUp = pickup.Token!;
        var moved = ObjectiveTokenEngine.FollowCarrier(pickedUp, "步兵", new(2, 1));

        Assert.Equal("步兵", pickedUp.CarrierFigureId);
        Assert.Equal(new Cell(0, 0), pickedUp.Cell);
        Assert.Equal(new Cell(2, 1), moved.Cell);
        Assert.Equal("步兵", moved.CarrierFigureId);
    }

    [Fact]
    public void RejectsInvalidPickupAndDoesNotMoveForAnotherFigure()
    {
        var token = new ObjectiveTokenState("任务标记", new(1, 0));

        Assert.Equal("该棋子不能携带任务标记",
            ObjectiveTokenEngine.PickUp(token, "重装兵", new(1, 0), false, true).Reason);
        Assert.Equal("棋子不在任务标记的互动范围内",
            ObjectiveTokenEngine.PickUp(token, "步兵", new(1, 0), true, false).Reason);
        Assert.Equal(token, ObjectiveTokenEngine.FollowCarrier(token, "步兵", new(2, 0)));
        var carried = token with { CarrierFigureId = "重装兵" };
        Assert.Equal("任务标记已被携带",
            ObjectiveTokenEngine.PickUp(carried, "步兵", new(1, 0), true, true).Reason);
        Assert.Equal(carried, ObjectiveTokenEngine.FollowCarrier(carried, "步兵", new(2, 0)));
    }

    [Fact]
    public void DropsOnlyTheAffectedCarriersTokenAtItsOriginalCell()
    {
        var carried = new ObjectiveTokenState("任务标记", new(3, 2), "步兵");

        var dropped = ObjectiveTokenEngine.DropOnWoundOrDefeat(carried, "步兵", new(2, 2));

        Assert.Null(dropped.CarrierFigureId);
        Assert.Equal(new Cell(2, 2), dropped.Cell);
        Assert.Equal(carried, ObjectiveTokenEngine.DropOnWoundOrDefeat(carried, "重装兵", new(3, 2)));
    }

    [Fact]
    public void RemovingFigureDropsCarriedTokenAndKeepsOtherTokensUntouched()
    {
        var board = new BoardState(new MapDef("test", "测试", 4, 4, ["....", "....", "....", "...."], [], null), 1, "p1");
        var figure = new FigureView("figure", "group", "p1", "unit", "步兵", 2, 1, 1, 1, 0, 0, [], [], false);
        var carried = new TokenView("carried", "objective", "任务标记", null, 0, 0, true, null);
        var loose = new TokenView("loose", "objective", "另一枚标记", null, 3, 3, true, null);
        board.Figures.Add(figure);
        board.Tokens.AddRange([carried, loose]);
        board.Interaction.Carriers[carried.Id] = figure.Id;

        BoardActions.DropCarriedTokens(board, figure);

        Assert.Equal((2, 1), (board.Tokens.Single(token => token.Id == carried.Id).X,
            board.Tokens.Single(token => token.Id == carried.Id).Y));
        Assert.DoesNotContain(carried.Id, board.Interaction.Carriers.Keys);
        Assert.Equal((3, 3), (board.Tokens.Single(token => token.Id == loose.Id).X,
            board.Tokens.Single(token => token.Id == loose.Id).Y));
    }

    [Fact]
    public void RemovingOffMapFigureKeepsCarriedTokenAtItsLastCell()
    {
        var board = new BoardState(new MapDef("test", "测试", 2, 2, ["..", ".."], [], null), 1, "p1");
        var figure = new FigureView("figure", "group", "p1", "unit", "步兵", null, null, 1, 1, 0, 0, [], [], true);
        var carried = new TokenView("carried", "objective", "任务标记", null, 1, 0, true, null);
        board.Figures.Add(figure);
        board.Tokens.Add(carried);
        board.Interaction.Carriers[carried.Id] = figure.Id;

        BoardActions.DropCarriedTokens(board, figure);

        Assert.Equal((1, 0), (board.Tokens.Single().X, board.Tokens.Single().Y));
        Assert.Empty(board.Interaction.Carriers);
    }

    [Fact]
    public void TransfersOnlyWhenTheMissionAllowsItAndTheRecipientCanCarry()
    {
        var carried = new ObjectiveTokenState("任务标记", new(1, 1), "步兵");

        Assert.Equal("规则不允许交接任务标记", ObjectiveTokenEngine.Transfer(
            carried, "步兵", "重装兵", new(1, 1), false, true, true).Reason);
        Assert.Equal("接收棋子不能携带任务标记", ObjectiveTokenEngine.Transfer(
            carried, "步兵", "重装兵", new(1, 1), true, false, true).Reason);
        Assert.Equal("接收棋子不在交接位置", ObjectiveTokenEngine.Transfer(
            carried, "步兵", "重装兵", new(4, 4), true, true, false).Reason);
        Assert.Equal("该棋子没有携带任务标记", ObjectiveTokenEngine.Transfer(
            carried, "哨兵", "重装兵", new(2, 1), true, true, true).Reason);

        var transferred = ObjectiveTokenEngine.Transfer(carried, "步兵", "重装兵", new(2, 1), true, true, true);

        Assert.True(transferred.IsLegal);
        Assert.Equal("重装兵", transferred.Token!.CarrierFigureId);
        Assert.Equal(new Cell(2, 1), transferred.Token.Cell);
    }
}

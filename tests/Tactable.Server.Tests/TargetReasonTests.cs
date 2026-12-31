using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class TargetReasonTests
{
    private static RoomState Create(bool ranged = false, int width = 8, EdgeDef[]? edges = null)
    {
        var die = new DieDef("training", "训练骰", "#008844", "attack", [new(1, 0, 5, 0, 0, 0, null)]);
        var unit = new UnitDef("guard", "护卫", null, null, 1, new(1, 1), 10, null, 4,
            [], new(ranged ? "ranged" : "melee", [die.Id]), [], 0, null);
        var map = new MapDef("yard", "训练场", width, 1, [new string('.', width)], edges ?? [], null);
        var scene = new ScenarioDef("training", "演习", map.Id, [], [], null);
        var package = new PackageDef("training", "演习", 1, null, [die], [], [unit], [], [], [map], [scene]);
        var room = RoomState.Create(new("训练场", "campaign", package.Id, scene.Id), package, scene, "ABC", null);
        var board = room.Board with { Story = new("yard", "training", 1) };
        foreach (var (owner, x) in new[] { ("p2", 0), ("p1", 4), ("p1", 2) })
        {
            BoardActions.AddGroup(board, unit, owner, "护卫");
            board.Figures[^1] = board.Figures[^1] with { X = x, Y = 0 };
        }
        var actor = board.Figures[0];
        board.Activation = new(actor.GroupId, actor.Owner, actor.Id, 2, []);
        board.Story.UnrevealedReserveGroups[board.Figures[2].GroupId] = [board.Figures[2].Id];
        return room with { Board = board };
    }

    private static TargetReasonView Ask(RoomState room, string? id = null, string seat = "p2") =>
        RoomService.ExplainTarget(room, seat, 17, new(room.Board.Figures[0].Id, "attack",
            new("figure", id ?? room.Board.Figures[1].Id)));

    [Fact]
    public void HiddenAndMissingAreByteIdenticalAndDoNotChangeTheSuggestedPath()
    {
        var room = Create();
        var b = room.Board;
        var hidden = b.Figures[2];
        byte[] Bytes(TargetReasonView answer) => JsonSerializer.SerializeToUtf8Bytes(answer, Database.Json);
        var empty = Bytes(Ask(room, "empty"));
        Assert.Equal("unavailable", Ask(room, hidden.Id).Reason!.Code);
        Assert.Equal(empty, Bytes(Ask(room, hidden.Id)));
        Assert.Equal(empty, Bytes(Ask(room, seat: "p1")));
        b.Tokens.Add(new("box", "box", "箱子", null, 1, 0, false, null));
        b.Story!.Tokens["box"] = new(null, "only:p1");
        Assert.Equal(empty, Bytes(RoomService.ExplainTarget(room, "p2", 17,
            new(b.Figures[0].Id, "interact", new("token", "box")))));
        var before = Bytes(Ask(room));
        b.Figures.RemoveAt(2);
        b.Tokens.Clear();
        Assert.Equal(before, Bytes(Ask(room)));
    }

    [Theory]
    [InlineData(2, 0, true)]
    [InlineData(2, 1, true)]
    [InlineData(2, 3, false)]
    [InlineData(1, 3, false)]
    [InlineData(1, 2, null)]
    public void LeavesTheAttackActionAndSpendsExistingPointsFirst(int actions, int points, bool? buy)
    {
        var room = Create();
        var b = room.Board;
        b.Activation = b.Activation! with { ActionsLeft = actions };
        b.ActionState = b.ActionState with { MovementPoints = points };
        var before = JsonSerializer.Serialize(b, Database.Json);
        var reason = Ask(room).Reason!;
        Assert.Equal("distance", reason.Code);
        Assert.Equal((4, 1, 3), (reason.Current, reason.Limit, reason.Missing));
        Assert.Equal(buy, reason.Nearest?.UsesMoveAction);
        if (buy is not null)
        {
            Assert.Equal((3, 0, 3), (reason.Nearest!.X, reason.Nearest.Y, reason.Nearest.Cost));
            Assert.Equal([1, 2, 3], reason.Nearest.Path.Select(s => s.X));
        }
        Assert.Equal(before, JsonSerializer.Serialize(b, Database.Json));
    }

    [Fact]
    public void ActionLimitPrecedesCostAndPosition()
    {
        var room = Create();
        room.Board.Activation = room.Board.Activation! with { ActionsLeft = 0 };
        Assert.Equal("action", Ask(room).Reason!.Code);
        Assert.Equal(1, Ask(room).Reason!.Missing);
        room.Board.ActionState = room.Board.ActionState with { AttackActionUsed = true };
        Assert.Equal("used", Ask(room).Reason!.Code);
    }

    [Theory]
    [InlineData("wall", "sight")]
    [InlineData("door", "doorClosed")]
    public void IdentifiesBlockingEdge(string kind, string code)
    {
        var room = Create(true, edges: [new("v:2,0", kind, false)]);
        var reason = Ask(room).Reason!;
        Assert.Equal(code, reason.Code);
        Assert.Equal("v:2,0", reason.Blocker!.EdgeId);
        Assert.Null(reason.Nearest);
    }

    [Fact]
    public void SharedSpaceDoesNotMakeAnAttackableObjectItsOwnBlocker()
    {
        var room = Create(ranged: true);
        var b = room.Board;
        var actor = b.Figures[0];
        b.Tokens.Add(new("box", "box", "箱子", null, 0, 0, true, null) { Health = 3 });
        var answer = RoomService.ExplainTarget(room, "p2", 17, new(actor.Id, "attack", new("token", "box")));
        Assert.True(answer.Ok);
        Assert.Null(answer.Reason);
        var map = TableGeometry.For(b, room.Package, actor);
        Assert.Null(map.SightBlocker(Tactable.Geometry.MeasureTarget.ForFigure(actor.Id),
            TableGeometry.ObjectSightEndpoint(room, b, b.Tokens[^1]), ignoreTargetOccupants: true));
    }

    [Fact]
    public void OnlyVisibleOccupantsBlockSight()
    {
        var room = Create(true);
        Assert.True(Ask(room).Ok);
        room.Board.Story!.UnrevealedReserveGroups.Clear();
        var blocker = Ask(room).Reason!.Blocker!;
        Assert.Equal(room.Board.Figures[2].Id, blocker.Id);
        Assert.Equal(2, blocker.X);
    }

    [Fact]
    public void StopsAfterThirtyTwoCandidatesAndKeepsReason()
    {
        var room = Create(width: 40);
        room.Board.Figures[1] = room.Board.Figures[1] with { X = 34 };
        room.Board.ActionState = room.Board.ActionState with { MovementPoints = 36 };
        var reason = Ask(room).Reason!;
        Assert.Null(reason.Nearest);
        Assert.Equal(33, reason.Missing);
    }
}

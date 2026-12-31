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
    public void BuyingPointsWaitsForThePublicAllyMoveButExistingPointsDoNot()
    {
        var room = Create();
        var b = room.Board;
        b.Map = b.Map with { Height = 2, Terrain = ["........", "........"] };
        b.Story!.HeroGroups.Add(b.Figures[0].GroupId);
        b.Figures[2] = b.Figures[2] with { X = 1, Y = 1, Owner = "p2" };
        b.Groups[2] = b.Groups[2] with { Owner = "p2" };
        var rule = new EffectDef("support", 1, new("unit", "guard"), "triggered", [RuleTiming.MoveAction],
            [JsonSerializer.Deserialize<EffectOp>(
                """{"type":"extraMovement","target":{"kind":"self"},"points":2,"immediateOutsideActivation":true}""",
                Database.Json)!])
        {
            Visibility = "all", Conditions = new("hasTargets") { Target = new("context") {
                Selector = "movement.figure", ObjectKind = "hero", Relation = "ally", Range = 3, ExcludeRef = "source.figure" } }
        };
        room = room with { Package = room.Package with { Effects = [rule] } };
        Assert.True(Ask(room).Reason!.Nearest!.UsesMoveAction);
        b.Story.UnrevealedReserveGroups.Clear();
        var reason = Ask(room).Reason!;
        Assert.Equal("distance", reason.Code);
        Assert.Null(reason.Nearest);
        b.ActionState = b.ActionState with { MovementPoints = 3 };
        Assert.False(Ask(room).Reason!.Nearest!.UsesMoveAction);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(2, false)]
    public void OnlyANonemptyPublicLoopCanInterruptThePath(int range, bool suggest)
    {
        var room = Create();
        var rule = new EffectDef("pass", 1, new("unit", "guard"), "triggered", [RuleTiming.FigureLeaveSpace],
            [JsonSerializer.Deserialize<EffectOp>($$"""
                {"type":"forEachTarget","limit":8,"target":{"kind":"range","anchor":"movement.fromSpace",
                "range":{{range}},"relation":"enemy","objectKind":"figure"},"operations":[{"type":"damage","amount":1}]}
                """, Database.Json)!])
        {
            Visibility = "all", Conditions = new("compare") { Ref = "movement.figure", Operator = "eq",
                Value = JsonSerializer.SerializeToElement(new { @ref = "source.figure" }) }
        };
        room = room with { Package = room.Package with { Effects = [rule] } };
        Assert.Equal(suggest, Ask(room).Reason!.Nearest is not null);
    }

    [Fact]
    public void ClosedDoorDisconnectingTheCorridorPrecedesMeleeDistance()
    {
        var room = Create(edges: [new("v:2,0", "door", false)]);
        var b = room.Board;
        b.Figures[1] = b.Figures[1] with { X = 2 };
        var reason = Ask(room).Reason!;
        Assert.Equal("doorClosed", reason.Code);
        Assert.Equal("v:2,0", reason.Blocker!.EdgeId);
        Assert.Null(reason.Nearest);
        Assert.False(b.Map.Edges[0].Open);
        b.Map = b.Map with { Height = 2, Terrain = ["........", "........"] };
        Assert.Equal("distance", Ask(room).Reason!.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void LeavingTheStartingSpaceBlocksAttackingWithEitherBudget(int points)
    {
        var room = Create();
        var b = room.Board;
        var rule = new EffectDef("anchor", 1, new("unit", "guard"), "triggered", [RuleTiming.FigureLeaveSpace],
            [JsonSerializer.Deserialize<EffectOp>(
                """{"type":"setActivationActionAvailability","target":{"kind":"self"},"actions":["attack"],"available":false}""",
                Database.Json)!])
        {
            Visibility = "all", Conditions = new("activationMovement") { State = "leftStartingSpace" }
        };
        b.ActionState = b.ActionState with { MovementPoints = points, StartingSpaces = ["cell:0:0"] };
        Assert.NotNull(Ask(room).Reason!.Nearest);
        room = room with { Package = room.Package with { Effects = [rule] } };
        var before = JsonSerializer.Serialize(b, Database.Json);
        var reason = Ask(room).Reason!;
        Assert.Equal("distance", reason.Code);
        Assert.Null(reason.Nearest);
        Assert.Equal(before, JsonSerializer.Serialize(b, Database.Json));
    }

    [Theory]
    [InlineData("damage", 9, false)]
    [InlineData("damage", 8, true)]
    [InlineData("stop", 0, false)]
    public void TargetReasonReplaysThePathBeforeSuggestingAShot(string kind, int damage, bool suggest)
    {
        var room = Create();
        var op = kind == "damage"
            ? """{"type":"damage","amount":1,"target":{"kind":"context","selector":"movement.figure"}}"""
            : """{"type":"applyCondition","conditionId":"stun","target":{"kind":"context","selector":"movement.figure"}}""";
        var rule = new EffectDef("ground", 1, new("scenario", "training"), "triggered", [RuleTiming.FigureEnterSpace],
            [JsonSerializer.Deserialize<EffectOp>(op, Database.Json)!])
        {
            Visibility = "all", Conditions = new("compare") { Ref = "movement.toSpace", Operator = "eq",
                Value = JsonSerializer.SerializeToElement("cell:1:0") }
        };
        room = room with { Package = room.Package with { Effects = [rule], Conditions = [new("stun", "眩晕", "#008844")] } };
        var b = room.Board;
        b.Figures[0] = b.Figures[0] with { Damage = damage };
        var before = JsonSerializer.Serialize(b, Database.Json);
        Assert.Equal(suggest, Ask(room).Reason!.Nearest is not null);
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
    public void StopsAfterSixteenCandidatesAndKeepsReason()
    {
        var room = Create(width: 20);
        room.Board.Figures[1] = room.Board.Figures[1] with { X = 18 };
        room.Board.ActionState = room.Board.ActionState with { MovementPoints = 18 };
        var reason = Ask(room).Reason!;
        Assert.Null(reason.Nearest);
        Assert.Equal(17, reason.Missing);
    }
}

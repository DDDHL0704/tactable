using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class RoutePreviewTests
{
    private static RoomState Room(int width = 1)
    {
        var die = new DieDef("training", "训练骰", "#008844", "attack", [new(1, 0, 5, 0, 0, 0, null)]);
        var unit = new UnitDef("guard", "护卫", null, null, 1, new(width, 1), 10, null, 6,
            [], new("melee", [die.Id]), [], 0, null);
        var map = new MapDef("yard", "训练场", 6, 3, ["......", "..~...", "......"], [], null);
        var scene = new ScenarioDef("training", "演习", map.Id, [], [], null);
        var package = new PackageDef("training", "演习", 1, null, [die], [], [unit], [], [], [map], [scene]);
        var room = RoomState.Create(new("训练场", "campaign", package.Id, scene.Id), package, scene, "ABC", null);
        BoardActions.AddGroup(room.Board, unit, "p2", "护卫");
        var b = room.Board;
        var actor = b.Figures[0] = b.Figures[0] with { X = 0, Y = 1 };
        b.Activation = new(actor.GroupId, actor.Owner, actor.Id, 1, []);
        b.ActionState = b.ActionState with { MovementPoints = 6 };
        return room;
    }

    private static RouteView Ask(RoomState room, int x, int y, object? path = null, string? seat = "p2") =>
        RoutePreview.Plan(room, seat, 14, new(room.Board.Figures[0].Id, x, y,
            path is null ? default : JsonSerializer.SerializeToElement(path, Database.Json)));

    [Fact]
    public void EqualCostFollowsServerAndExplicitRouteDoesNotGetReplaced()
    {
        var room = Room();
        var b = room.Board;
        var actor = b.Figures[0];
        var before = JsonSerializer.Serialize(b, Database.Json);
        var actual = ActionEngine.PlanMovement(room, b, "p2", actor, new(4, 1), default);
        var preview = Ask(room, 4, 1);
        Assert.True(preview.Ok);
        Assert.Equal(actual.Path, preview.Steps.Select(s => new Cell(s.X, s.Y)));
        Assert.Equal(actual.Costs, preview.Steps.Select(s => (int)s.Cost));
        var y = actual.Path[1].Y == 0 ? 2 : 0;
        var route = new[] { new Cell(1, y), new Cell(2, y), new Cell(3, y), new Cell(4, 1) };
        var selected = Ask(room, 4, 1, route);
        Assert.Equal(route, selected.Steps.Select(s => new Cell(s.X, s.Y)));
        Assert.Equal(preview.Steps.Sum(s => s.Cost), selected.Steps.Sum(s => s.Cost));
        Assert.False(Ask(room, 3, 1, route).Ok);
        Assert.False(Ask(room, 4, 1, new[] { new Cell(4, 1) }).Ok);
        Assert.False(Ask(room, 4, 1, seat: "p1").Ok);
        Assert.Equal(before, JsonSerializer.Serialize(b, Database.Json));
    }

    [Fact]
    public void DestinationSearchMatchesAllPredecessorsOnTheFullMap()
    {
        var room = Room();
        var board = room.Board;
        var movement = ActionEngine.Movement(room, board, board.Figures[0]);
        foreach (var result in movement.Reach(6))
        {
            var single = Assert.Single(movement.Reach(6, destination: result.Cell));
            Assert.Equal(result.Path, single.Path);
            Assert.Equal(result.Cost, single.Cost);
            Assert.Equal(result.Previous, single.Previous);
        }
        Assert.Empty(movement.Reach(1, destination: new Cell(4, 1)));
    }

    [Fact]
    public void RouteShowsNewFootprintCostsAndRotation()
    {
        var room = Room(2);
        var view = Ask(room, 2, 1, new[] { new Cell(1, 1), new Cell(2, 1) });
        Assert.Equal([2L, 1L], view.Steps.Select(s => s.Cost));
        Assert.Equal([1, 0], view.Steps.Select(s => s.DifficultExtra));
        var turn = ActionEngine.Movement(room, room.Board, room.Board.Figures[0])
            .RotationOptions(MovementFootprint.Of(room.Board.Figures[0]), 6).First();
        var rotated = Ask(room, turn.Cell[0], turn.Cell[1],
            new[] { new { x = turn.Cell[0], y = turn.Cell[1], rotate = true } });
        Assert.True(Assert.Single(rotated.Steps).Rotate);
        Assert.Equal(turn.Cost, rotated.Steps[0].Cost);
    }

    private static EffectDef Hazard(string id, string visibility, string timing, string space) =>
        new(id, 1, new("scenario", "training"), "triggered", [timing],
            [JsonSerializer.Deserialize<EffectOp>(
                """{"type":"damage","target":{"kind":"context","selector":"movement.figure"},"amount":2}""", Database.Json)!])
        {
            NameZh = id, Visibility = visibility, Conditions = new("compare")
            {
                Ref = timing == RuleTiming.FigureLeaveSpace ? "movement.fromSpace" : "movement.toSpace",
                Operator = "eq", Value = JsonSerializer.SerializeToElement(space)
            }
        };

    [Fact]
    public void HiddenTriggersAndOccupantsLeaveTheWholeReplyByteIdentical()
    {
        var room = Room();
        var entry = Hazard("公开地带", "all", RuleTiming.FigureEnterSpace, "cell:2:1");
        var exit = Hazard("离开地带", "all", RuleTiming.FigureLeaveSpace, "cell:0:1");
        room = room with { Package = room.Package with { Effects = [entry, exit] },
            Board = room.Board with { Story = new("yard", "training", 1) } };
        var path = new[] { new Cell(1, 1), new Cell(2, 1), new Cell(3, 1) };
        var view = Ask(room, 3, 1, path);
        Assert.Equal(new Cell(0, 1), Assert.Single(view.Steps[0].Events).At);
        var damage = Assert.Single(view.Steps[1].Events);
        Assert.Equal("damage", damage.Kind);
        Assert.Equal(2, damage.Amount);
        Assert.Equal("公开地带", damage.SourceLabel);
        Assert.Empty(view.Steps[2].Events);
        var secret = Hazard("未公开", "owner", RuleTiming.FigureEnterSpace, "cell:1:1");
        room = room with { Package = room.Package with { Effects = [secret, entry, exit] } };
        var board = room.Board;
        BoardActions.AddGroup(board, room.Package.Units[0], "p1", "护卫");
        var hidden = board.Figures[1] = board.Figures[1] with { X = 1, Y = 1 };
        board.Story!.UnrevealedReserveGroups[hidden.GroupId] = [hidden.Id];
        Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(view, Database.Json),
            JsonSerializer.SerializeToUtf8Bytes(Ask(room, 3, 1, path), Database.Json));
        board.Story.UnrevealedReserveGroups.Clear();
        Assert.Equal(1, Ask(room, 3, 1, path).Steps[0].EnemyExtra);
    }

    [Fact]
    public void GuardStopsTheMoverAtTheFirstAdjacentCell()
    {
        var room = Room();
        var guard = new ConditionDef("watch", "警戒", "#008844") { PreventAdjacentSmallEnemyExit = true };
        room = room with { Package = room.Package with { Conditions = [guard] } };
        var b = room.Board;
        BoardActions.AddGroup(b, room.Package.Units[0], "p1", "守卫");
        b.Figures[1] = b.Figures[1] with { X = 3, Y = 1, Conditions = [guard.Id] };
        var path = new[] { new Cell(1, 1), new Cell(2, 1) };
        var answer = Ask(room, 2, 1, path);
        Assert.Empty(answer.Steps[0].Events);
        var stop = Assert.Single(answer.Steps[1].Events);
        Assert.Equal("stop", stop.Kind);
        Assert.Equal(path[1], stop.At);
        Assert.False(stop.Possible);
        Assert.False(Ask(room, 2, 0, path.Append(new Cell(2, 0))).Ok);
    }

    [Fact]
    public void RegionTriggerNeedsPriorDisclosureAndFiresOnTheFirstEnteredSquare()
    {
        var room = Room();
        var scene = room.Package.Scenarios[0];
        var region = new StoryRegion("yard-end", "终点", null, [[2, 1], [3, 1]], null);
        var when = new StoryCondition("figure") { State = "entered", RegionId = region.Id,
            Selector = new(null, null, null, "p2", null, "any") };
        var item = new StoryEventDef("watch", "警戒", null, when, null, null, null, null, null, [])
            { EarlyReveal = new("进入终点时有响应", null) };
        var script = new MissionScript(new("演习", null), [], [region], null, null, [item], [], null);
        room = room with { Board = room.Board with { Story = new("yard", "training", 1) },
            Package = room.Package with { Scenarios = [scene with { Script = script }] } };
        var path = new[] { new Cell(1, 1), new Cell(2, 1), new Cell(3, 1) };
        Assert.All(Ask(room, 3, 1, path).Steps, step => Assert.Empty(step.Events));
        room.Board.Story!.EarlyRevealedEvents.Add(item.Id, 1);
        var answer = Ask(room, 3, 1, path);
        var entered = Assert.Single(answer.Steps.SelectMany(s => s.Events));
        Assert.Equal("警戒", entered.SourceLabel);
        Assert.Equal(new Cell(2, 1), entered.At);
        Assert.Empty(room.Board.Story.Events);
    }
}

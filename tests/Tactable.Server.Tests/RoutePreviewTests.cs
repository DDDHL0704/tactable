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
    public void DamageHitsTheNewTerrainCellForTranslationAndRotation()
    {
        var room = RoughGround(2);
        var step = Assert.Single(Ask(room, 1, 1, new[] { new Cell(1, 1) }).Steps);
        Assert.Equal(1, step.X);
        Assert.Equal(new Cell(2, 1), Assert.Single(step.Events).At);
        room.Board.Map = room.Board.Map with { Terrain = ["......", "......", ".~...."] };
        var turn = Assert.Single(Ask(room, 1, 1, new[] { new { x = 1, y = 1, rotate = true } }).Steps);
        Assert.True(turn.Rotate);
        Assert.Equal(new Cell(1, 2), Assert.Single(turn.Events).At);
    }

    private static RoomState RoughGround(int width)
    {
        var room = Room(width);
        var hit = Hazard("危险地形", "all", RuleTiming.FigureEnterSpace, "unused") with
        {
            Conditions = new("hasTargets")
            {
                Target = new("context") { ObjectKind = "space", Selector = "movement.enteredSpaces", Terrain = "~" }
            },
            Operations = [JsonSerializer.Deserialize<EffectOp>(
                """{"type":"damage","target":{"kind":"context","selector":"movement.figure"},"amount":1}""", Database.Json)!]
        };
        return room with { Package = room.Package with { Effects = [hit] } };
    }

    [Fact]
    public void OrderedHeroPreviewsAndTakesBothHitsAcrossFirstWound()
    {
        var room = RoughGround(1);
        var batch = new RuleBatch("walk");
        room = room with { Board = room.Board with { Story = new("yard", "training", 1) }, PendingBatch = batch };
        var b = room.Board;
        b.Map = b.Map with { Width = 16, Height = 9,
            Terrain = Enumerable.Range(0, 9).Select(y => y is 6 or 7 ? "~~~~~~~~~~~~~~~~" : "................").ToArray() };
        var hero = b.Figures[0] = b.Figures[0] with { X = 13, Y = 5, Damage = 9 };
        b.Story!.HeroGroups.Add(hero.GroupId);
        BoardActions.AddGroup(b, room.Package.Units[0], "p2", "指挥");
        var lead = b.Figures[1] = b.Figures[1] with { X = 14, Y = 5 };
        b.Activation = new(lead.GroupId, lead.Owner, lead.Id, 1, []);
        var rules = new RuleBatchContext(room, b, "p2", null, new RuleHooks(), batch);
        rules.InsertAction(new(hero.Id, "move", 4, null));
        rules.Drain();
        var route = RoutePreview.Plan(room, "p2", 14, new(hero.Id, 11, 7, ChoiceId: batch.Choice!.Id));
        Assert.True(route.Ok);
        Assert.Equal([2L, 2L], route.Steps.Select(s => s.Cost));
        Assert.All(route.Steps, s => Assert.Equal("damage", Assert.Single(s.Events).Kind));
        Assert.Equal("wounded", route.Steps[0].Events[0].Outcome);
        Assert.Null(route.Steps[1].Events[0].Outcome);

        rules.Resolve("cell:11:7");
        rules.Drain();
        Assert.Null(batch.Choice);
        var damage = rules.Logs.SelectMany(l => l.Changes ?? []).Concat(rules.TakeChanges() ?? [])
            .Where(c => c.Kind == "damage").ToArray();
        Assert.Equal(2, damage.Length);
        Assert.All(damage, change => Assert.Equal("terrain", change.Reason));
        var moved = b.Figures[0];
        Assert.Equal((11, 7, 1), (moved.X, moved.Y, moved.Damage));
        Assert.True(moved.Flags["wounded"]);
        Assert.Equal(lead.Id, b.Activation!.FigureId);
    }

    [Theory]
    [InlineData(true, 9, "wounded", 0)]
    [InlineData(false, 9, "defeated", 0)]
    [InlineData(false, 8, "defeated", 1)]
    public void LethalStepsStopChargingAndReporting(bool hero, int damage, string outcome, int last)
    {
        var room = RoughGround(1);
        var b = room.Board;
        b.Map = b.Map with { Terrain = ["......", ".~~~..", "......"] };
        b.Figures[0] = b.Figures[0] with { Damage = damage };
        if (hero)
        {
            room = room with { Board = b with { Story = new("yard", "training", 1) } };
            room.Board.Story!.HeroGroups.Add(b.Figures[0].GroupId);
        }
        var before = JsonSerializer.Serialize(room.Board, Database.Json);
        var path = new[] { new Cell(1, 1), new Cell(2, 1), new Cell(3, 1) };
        var route = Ask(room, 3, 1, path);
        Assert.True(route.Ok);
        Assert.Equal(path.Length, route.Steps.Length);
        var hit = Assert.Single(route.Steps[last].Events, e => e.Kind == "damage");
        Assert.Equal(outcome, hit.Outcome);
        Assert.Equal(1, hit.Amount);
        Assert.Equal(path[last], hit.At);
        Assert.Contains(route.Steps[last].Events, e => e.Kind == "stop" && e.At == path[last]);
        Assert.Equal(2L * (last + 1), route.Steps.Sum(s => s.Cost));
        Assert.All(route.Steps.Skip(last + 1), s =>
        {
            Assert.True(s.Skipped);
            Assert.Equal(0, s.DifficultExtra);
            Assert.Empty(s.Events);
        });
        Assert.Equal(before, JsonSerializer.Serialize(room.Board, Database.Json));
    }

    [Theory]
    [InlineData(false, RuleTiming.FigureBeforeWound, "wounded")]
    [InlineData(true, RuleTiming.FigureBeforeDefeat, "withdrawn")]
    public void PublicRescueKeepsLaterStepsAndTheirCosts(bool wounded, string timing, string outcome)
    {
        var room = RoughGround(1);
        var rescue = new EffectDef("aid", 1, new("card", "kit"), "replacement", [timing],
            [JsonSerializer.Deserialize<EffectOp>(
                """{"type":"replaceDefeat","operations":[{"type":"recover","resource":"damage","amount":3}]}""",
                Database.Json)!])
        {
            Visibility = "all", Cost = new() { Optional = true, Exhaust = true },
            Conditions = new("all") { All = [
                new("compare") { Ref = "defeat.fromDamage", Operator = "eq", Value = JsonSerializer.SerializeToElement(true) },
                new("hasTargets") { Target = new("context") { Selector = "defeat.figure", ObjectKind = "hero",
                    Range = 4, Relation = "ally", ExcludeRef = "source.figure" } }
            ] }
        };
        room = room with
        {
            Board = room.Board with { Story = new("yard", "training", 1) },
            Package = room.Package with { Cards = [new("kit", "急救", "gear", null, null, null, null)],
                Effects = [.. room.Package.Effects!, rescue] }
        };
        var b = room.Board;
        b.Map = b.Map with { Terrain = ["......", ".~~...", "......"] };
        b.Figures[0] = b.Figures[0] with { Damage = 9, Flags = new() { ["wounded"] = wounded } };
        BoardActions.AddGroup(b, room.Package.Units[0], "p2", "医护");
        b.Figures[1] = b.Figures[1] with { X = 2, Y = 0 };
        b.Groups[1] = b.Groups[1] with { HeroId = "medic" };
        b.Story!.HeroGroups.UnionWith(b.Groups.Select(g => g.Id));
        b.Zones.Add(new("p2-hero-medic", "p2", "play", "装备区", "all",
            [new("first-aid", "kit", true, false) { HeroId = "medic" }]));
        var path = new[] { new Cell(1, 1), new Cell(2, 1) };
        var before = JsonSerializer.Serialize(b, Database.Json);
        var route = Ask(room, 2, 1, path);
        Assert.Equal([2L, 2L], route.Steps.Select(s => s.Cost));
        Assert.All(route.Steps, step =>
        {
            Assert.False(step.Skipped);
            var hit = Assert.Single(step.Events);
            Assert.Equal("damage", hit.Kind);
            Assert.True(hit.Possible);
        });
        Assert.Equal(outcome, route.Steps[0].Events[0].Outcome);
        Assert.Null(route.Steps[1].Events[0].Outcome);
        Assert.Equal(before, JsonSerializer.Serialize(b, Database.Json));
        b.Zones[^1].Cards[0] = b.Zones[^1].Cards[0] with { Exhausted = true };
        Assert.True(Ask(room, 2, 1, path).Steps[1].Skipped);
    }

    [Fact]
    public void MassivePushOnlyCountsOccupantsAndKeepsEarlierDamageUncertain()
    {
        var room = RoughGround(2);
        var mover = room.Package.Units[0] with { Massive = true };
        var small = mover with { Id = "scout", Size = new(1, 1), Massive = false };
        room = room with { Package = room.Package with { Units = [mover, small] } };
        var b = room.Board;
        b.Figures[0] = b.Figures[0] with { Damage = 9 };
        foreach (var x in new[] { 2, 3 })
        {
            BoardActions.AddGroup(b, small, "p1", "侦察员");
            b.Figures[^1] = b.Figures[^1] with { X = x, Y = 1 };
        }
        var path = new[] { new Cell(1, 1), new Cell(2, 1) };
        var before = JsonSerializer.Serialize(b, Database.Json);
        var answer = Ask(room, 2, 1, path);
        var hazard = Assert.Single(answer.Steps[0].Events);
        Assert.Equal("damage", hazard.Kind);
        Assert.True(hazard.Possible);
        Assert.Null(hazard.Amount);
        Assert.Null(hazard.Outcome);
        var last = answer.Steps[1];
        Assert.False(last.Skipped);
        Assert.True(last.Cost > 0);
        var push = Assert.Single(last.Events);
        Assert.Equal("push", push.Kind);
        Assert.Equal(2, push.Count);
        Assert.Equal(path[1], push.At);
        Assert.Null(push.TargetId);
        Assert.Equal(before, JsonSerializer.Serialize(b, Database.Json));
    }

    [Fact]
    public void DamageImmunityLeavesTheRestOfThePathIntact()
    {
        var room = RoughGround(1);
        var actor = room.Board.Figures[0] = room.Board.Figures[0] with { Damage = 9 };
        room.Board.FigureConditions.DamageImmuneFigureIds.Add(actor.Id);
        var path = new[] { new Cell(1, 1), new Cell(2, 1), new Cell(3, 1) };
        var answer = Ask(room, 3, 1, path);
        Assert.True(answer.Ok);
        Assert.Equal(4L, answer.Steps.Sum(s => s.Cost));
        Assert.All(answer.Steps, s => Assert.Empty(s.Events));
    }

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

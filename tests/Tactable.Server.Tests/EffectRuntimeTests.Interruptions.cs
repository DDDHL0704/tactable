using Tactable.Server.Stories;
using Tactable.Server.Campaigns;
using System.Net.Http.Json;
using Tactable.Server.Table;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed partial class EffectRuntimeTests
{
    private static EffectDef OnArrival(string id, string cell, string operation) =>
        Effect(id, "scenario", "supplies", RuleTiming.FigureEnterSpace, operation) with
        {
            Conditions = new("compare") { Ref = "movement.toSpace", Operator = "eq",
                Value = JsonSerializer.SerializeToElement(cell) }
        };

    private static PackageDef FlatMap(PackageDef package) => package with
    {
        Maps = package.Maps.Select(map => map with { Edges = [],
            Terrain = Enumerable.Repeat(new string('.', map.Width), map.Height).ToArray() }).ToArray()
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EarlyStopRunsOnlyEndEffectsAndNeverSpendsLastPointPassingAnEnemy(bool finalBlocked)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var cell = finalBlocked ? "cell:6:7" : "cell:1:0";
        var enter = OnArrival("enter", cell, """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""");
        var stop = OnArrival("stop", cell, """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":10}""") with
        {
            Conditions = new("all") { All = [enter.Conditions!,
                new("compare") { Ref = "movement.lastStep", Operator = "eq", Value = JsonSerializer.SerializeToElement(true) }] }
        };
        var block = Effect("block", "unit", Enemy, RuleTiming.FigureEnterSpace, finalBlocked
            ? """{"type":"move","target":{"kind":"self"},"destination":{"x":6,"y":8},"points":1}"""
            : """{"type":"move","target":{"kind":"self"},"destination":{"x":2,"y":0},"points":1}""") with
        { Conditions = enter.Conditions };
        var room = await Create(http, token, [block, enter, stop], p => FlatMap(p) with
        {
            Units = p.Units.Select(u => u.Id == Unit ? u with { Speed = 3 } : u).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var actor = await Place(red, "p1", finalBlocked ? 5 : 0, finalBlocked ? 7 : 0, token);
        await Place(red, "p2", finalBlocked ? 5 : 2, finalBlocked ? 8 : 1, token);
        await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        await red.Apply(new { type = "action.move" }, token);
        var figureId = actor.FigureIds[0];
        var result = await red.Apply(new { type = "figure.move", figureId, x = finalBlocked ? 6 : 3, y = finalBlocked ? 8 : 0,
            path = finalBlocked ? new[] { new { x = 6, y = 7 }, new { x = 6, y = 8 } }
                : [new { x = 1, y = 0 }, new { x = 2, y = 0 }, new { x = 3, y = 0 }] }, token);
        Assert.Null(result.Action.Choice);
        Assert.Equal(finalBlocked ? 6 : 1, result.Figures.Single(f => f.Id == figureId).X);
        Assert.Equal(2, result.Action.MovementPoints);
        Assert.Equal(11, result.Trackers.Single(t => t.Id == "vp-p1").Value);
    }

    [Fact]
    public async Task RerouteCanTurnAcrossSharedSpace()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var block = Effect("block", "unit", Enemy, RuleTiming.FigureEnterSpace,
            """{"type":"move","target":{"kind":"self"},"destination":{"x":1,"y":3},"points":1}""") with
        {
            Conditions = new("compare") { Ref = "movement.toSpace", Operator = "eq",
                Value = JsonSerializer.SerializeToElement("cell:1:2") }
        };
        var room = await Create(http, token, [block], p => FlatMap(p) with
        {
            Units = p.Units.Select(u => u.Id == Unit ? u with { Size = new(2, 1), Speed = 2 } : u).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var actor = await Place(red, "p1", 1, 1, token);
        await Place(red, "p1", 0, 2, token);
        await Place(red, "p2", 0, 3, token);
        await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        await red.Apply(new { type = "action.move" }, token);
        var figureId = actor.FigureIds[0];
        var pending = await red.Apply(new { type = "figure.move", figureId, x = 1, y = 3,
            path = new[] { new { x = 1, y = 2 }, new { x = 1, y = 3 } } }, token);
        var turn = Assert.Single(pending.Action.Choice!.Options!, o => o.Id == "2,2:turn");
        Assert.Equal(1, turn.MoveCost!.Value.Cost);
        Assert.Contains(pending.Action.Choice.Options!, o => o.Id == "2,2");
        var end = await red.Apply(Choose(pending, turn.Id), token);
        var moved = end.Figures.Single(f => f.Id == figureId);
        Assert.Equal((2, 2, 1, 2), (moved.X!.Value, moved.Y!.Value, moved.W, moved.H));
        Assert.Equal(0, end.Action.MovementPoints);
    }

    [Fact]
    public async Task RepeatedDetoursKeepCostAndUndoReplaysTheSameDie()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var rolled = OnArrival("rolled", "cell:2:2", """{"type":"roll","dice":["aim"],"storeAs":"result","visibility":"all"}""");
        var first = Effect("block-one", "unit", Enemy, RuleTiming.FigureEnterSpace,
            """{"type":"move","target":{"kind":"self"},"destination":{"x":2,"y":3},"points":1}""") with { Conditions = rolled.Conditions };
        var second = Effect("block-two", "unit", Enemy, RuleTiming.FigureEnterSpace,
            """{"type":"move","target":{"kind":"self"},"destination":{"x":4,"y":4},"points":3}""") with
        {
            Conditions = new("compare") { Ref = "movement.toSpace", Operator = "eq",
                Value = JsonSerializer.SerializeToElement("cell:3:3") }
        };
        var room = await Create(http, token, [first, second, rolled], FlatMap);
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var actor = await Place(red, "p1", 1, 1, token);
        await Place(red, "p1", 2, 2, token);
        await Place(red, "p1", 3, 3, token);
        await Place(red, "p2", 3, 2, token);
        var figureId = actor.FigureIds[0];
        await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        await red.Apply(new { type = "action.move" }, token);
        var move = new { type = "figure.move", figureId, x = 2, y = 3,
            path = new[] { new { x = 2, y = 2 }, new { x = 2, y = 3 } } };
        var once = await red.Apply(move, token);
        var twice = await red.Apply(Choose(once, "4,4"), token);
        Assert.Contains("已花 2", twice.Action.Choice!.Prompt);
        var done = await red.Apply(Choose(twice, "3,4"), token);
        Assert.Contains(done.Log, l => l.Movement is { Cost: 3 } m && m.FigureId == figureId);
        await red.Apply(new { type = "undo" }, token);
        var retry = await red.Apply(move, token);
        Assert.Equal(Assert.Single(done.Rolls).Dice[0].Face, Assert.Single(retry.Rolls).Dice[0].Face);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnteringMeleeRangeResolvesInsertedAttackBeforeWalkingAway(bool inserted)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var counter = Effect("counter", "unit", Enemy, RuleTiming.FigureEnterSpace,
            """{"type":"insertAction","target":{"kind":"self"},"actionKind":"attack"}""") with
        {
            Conditions = new("compare") { Ref = "movement.toSpace", Operator = "eq",
                Value = JsonSerializer.SerializeToElement("cell:1:2") }
        };
        var advance = Effect("advance", "unit", Unit, RuleTiming.ActivationStart,
            """{"type":"insertAction","target":{"kind":"self"},"actionKind":"move","points":2}""");
        var room = await Create(http, token, inserted ? [counter, advance] : [counter], demo =>
        {
            var p = NestedAttackPackage(FlatMap(demo), redHealth: 20);
            return p with { Maps = p.Maps.Select(m => m with { Terrain = m.Terrain.Select((row, y) =>
                    inserted && y is 1 or 3 ? "._" + row[2..] : row).ToArray() }).ToArray(),
                Units = p.Units.Select(u => u with { Size = new(1, 1), Figures = 1,
                Attack = u.Attack with { Type = "melee" } }).ToArray() };
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var actor = await Place(red, "p1", 0, 2, token);
        await Place(red, "p2", inserted ? 0 : 2, inserted ? 3 : 2, token);
        var figureId = actor.FigureIds[0];
        var start = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        if (!inserted)
            await red.Apply(new { type = "action.move" }, token);
        var view = inserted ? await red.Apply(Choose(start, "cell:2:2"), token)
            : await red.Apply(new { type = "figure.move", figureId, x = 0, y = 3,
                path = new[] { new { x = 1, y = 2 }, new { x = 0, y = 3 } } }, token);
        Assert.Equal(1, view.Figures.Single(f => f.Id == figureId).X);
        var prompt = await blue.View(v => v.Seq == view.Seq && v.Action.Choice?.Options is not null, token);
        view = await blue.Apply(Choose(prompt, "attack"), token);
        if (view.Action.Choice?.Options?.Any(o => o.Id == figureId) == true)
            view = await blue.Apply(Choose(view, figureId), token);
        Assert.Single(view.Rolls);
        var end = view.Figures.Single(f => f.Id == figureId);
        Assert.Equal(inserted ? (2, 2) : (0, 3), (end.X!.Value, end.Y!.Value));
    }

    [Fact]
    public async Task FirstWoundOnOccupiedSpacePromptsOriginalControllerAfterActivationEnds()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var hit = OnArrival("hit", "cell:11:6",
            """{"type":"damage","target":{"kind":"context","selector":"movement.figure"},"amount":1}""");
        var flat = FlatMap(demo);
        var room = TestRoom(flat with
        {
            Maps = flat.Maps.Select(m => m with { Terrain = m.Terrain.Select((row, y) =>
                y == 6 && row.Length > 11 ? row[..11] + "~" + row[12..] : row).ToArray() }).ToArray(),
            Effects = [hit],
            Units = demo.Units.Select(u => u.Id == Enemy ? u with { Health = 1, Strain = 4,
                Wounded = new(6, 4, null, null, null, null, null, null, null) } : u).ToArray()
        }) with { Mode = "campaign" };
        var board = room.Board;
        var hero = NoticeFigure("h", "hero", "p2", Enemy, 11, 4);
        board.Figures.AddRange([hero, NoticeFigure("a", "ally", "p2", Enemy, 11, 5),
            NoticeFigure("b", "other", "p2", Enemy, 11, 6)]);
        foreach (var figure in board.Figures)
            board.Groups.Add(new(figure.GroupId, figure.Owner, Enemy, figure.Label, false, [figure.Id]));
        board.Activation = new("hero", "p2", "h", 1, []) { Id = "activation" };
        board.ActionState = board.ActionState with { MovementPoints = 4 };
        room = room with { Board = board with { Figures = [.. board.Figures] } };
        var batch = new RuleBatch("walk");
        var rules = new RuleBatchContext(room, board, "p2", null, new RuleHooks(), batch);
        rules.StartMovement(hero, [new(new(11, 5), 1, 1), new(new(11, 6), 1, 1), new(new(10, 6), 1, 1)], 1, 0);
        ActionEngine.Drain(rules, () => batch.Choice is not null, "figure.move");
        Assert.True(board.Figures[0].IsWounded);
        Assert.Null(board.Activation);
        Assert.Contains(rules.Logs, e => e.Movement?.Cost == 3);
        Assert.DoesNotContain(rules.Logs, e => e.Text.Contains("保留"));
        Assert.Equal("p2", batch.Choice!.Seat);
        var stop = Assert.Single(batch.Choice.Options, o => o.Cell is { X: 10, Y: 6 });
        rules.Resolve(stop.Id);
        rules.Drain();
        Assert.Equal(10, board.Figures[0].X);
    }

    private static async Task<RoomState> OrderedMoveRoom(FigureView[] figures, params EffectDef[] effects)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var p = NestedAttackPackage(FlatMap(demo), blueHealth: 1);
        var room = TestRoom(p with
        {
            Maps = p.Maps.Select(m => m with { Width = 16, Height = 16,
                Terrain = Enumerable.Repeat("................", 16).ToArray() }).ToArray(),
            Units = p.Units.Select(u => u with { Figures = 1, Size = new(1, 1),
                Attack = u.Attack with { Type = "melee" } }).ToArray(),
            Effects = effects
        });
        room.Board.Figures.AddRange(figures);
        foreach (var f in figures)
            room.Board.Groups.Add(new(f.GroupId, f.Owner, f.UnitDefId, f.Label, false, [f.Id]));
        return room;
    }

    [Fact]
    public async Task InsertedRouteFinishesBeforeItsAttackAndNextFiguresMove()
    {
        var enter = OnArrival("enter", "cell:7:12", """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""");
        enter = enter with { Conditions = enter.Conditions! with { Ref = "movement.fromSpace" } };
        var room = await OrderedMoveRoom([NoticeFigure("a", "a", "p1", Unit, 7, 12),
            NoticeFigure("b", "b", "p1", Unit, 6, 12), NoticeFigure("h", "h", "p2", Enemy, 8, 8)], enter);
        var batch = new RuleBatch("walk");
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), batch);
        foreach (var id in new[] { "a", "b" })
        {
            rules.InsertAction(new(id, "move", 4, null));
            rules.InsertAction(new(id, "attack", null, null));
        }
        rules.Drain();
        rules.Resolve("cell:8:9");
        rules.Drain();
        Assert.Equal(1, room.Board.Trackers[0].Value);
        Assert.Equal(9, room.Board.Figures[0].Y);
        Assert.Contains(batch.Choice!.Options, o => o.Id == "attack");
        rules.Resolve("pass");
        rules.Drain();
        Assert.Contains(batch.Choice!.Options, o => o.Cell is { X: 7, Y: 12 });
    }

    [Fact]
    public async Task InsertedRouteEarlyStopTriggersEndDamageOnce()
    {
        var enter = OnArrival("enter", "cell:6:7", """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""");
        var block = Effect("block", "unit", Enemy, RuleTiming.FigureEnterSpace,
            """{"type":"move","target":{"kind":"self"},"destination":{"x":7,"y":8},"points":2}""") with
        { Conditions = enter.Conditions };
        var stop = OnArrival("stop", "cell:6:7",
            """{"type":"damage","target":{"kind":"context","selector":"movement.figure"},"amount":10}""") with
        {
            Conditions = new("all") { All = [enter.Conditions!,
                new("compare") { Ref = "movement.lastStep", Operator = "eq", Value = JsonSerializer.SerializeToElement(true) }] }
        };
        var room = await OrderedMoveRoom([NoticeFigure("a", "a", "p1", Unit, 5, 7),
            NoticeFigure("c", "c", "p1", Unit, 5, 8), NoticeFigure("h", "h", "p2", Enemy, 8, 8)], enter, block, stop);
        room.Board.Map.Terrain[8] = "......~.........";
        var batch = new RuleBatch("walk");
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), batch);
        rules.InsertAction(new("a", "move", 3, null));
        rules.Drain();
        rules.Resolve("cell:7:8");
        rules.Drain();
        Assert.Equal(1, room.Board.Trackers[0].Value);
        Assert.True(room.Board.Figures[0].Defeated);
        Assert.Null(batch.Choice);
    }

    [Fact]
    public async Task InsertedRouteRepricesEnemyCrossingWithoutBorrowingOuterPoints()
    {
        var enter = OnArrival("enter", "cell:5:10", """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""");
        var block = Effect("block", "unit", Enemy, RuleTiming.FigureEnterSpace,
            """{"type":"move","target":{"kind":"self"},"destination":{"x":6,"y":11},"points":1}""") with
        { Conditions = enter.Conditions };
        var room = await OrderedMoveRoom([NoticeFigure("a", "a", "p1", Unit, 4, 9),
            NoticeFigure("c", "c", "p1", Unit, 5, 9), NoticeFigure("h", "h", "p2", Enemy, 6, 10)], block);
        room.Board.Map.Terrain[11] = "................";
        room.Board.ActionState = room.Board.ActionState with { MovementPoints = 6 };
        var batch = new RuleBatch("walk");
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), batch);
        rules.InsertAction(new("a", "move", 4, null));
        rules.Drain();
        rules.Resolve("cell:8:13");
        rules.Drain();
        Assert.Equal(11, room.Board.Figures[2].Y);
        Assert.Equal(5, room.Board.Figures[0].X);
        Assert.Equal(6, room.Board.ActionState.MovementPoints);
        Assert.Contains(rules.Logs, e => e.Movement?.Cost == 1);
    }

    [Fact]
    public async Task InsertedRouteMissionEndCancelsRemainingOrdersAndSettles()
    {
        var respond = OnArrival("respond", "cell:8:11",
            """{"type":"insertAction","target":{"kind":"self"},"actionKind":"move","points":2}""") with
        { Source = new("unit", Enemy) };
        var room = await OrderedMoveRoom([NoticeFigure("a", "a", "p1", Unit, 7, 12),
            NoticeFigure("b", "b", "p1", Unit, 6, 12), NoticeFigure("h", "h", "p2", Enemy, 8, 8)], respond);
        var board = room.Board with { Story = new("book", "m", 1) };
        board.Story!.HeroGroups.Add("h");
        var side = new StorySide("队伍", null, null, null, null);
        var wounded = new StoryCondition("figure") { State = "wounded", Selector = new(null, null, null, null, true, "all") };
        var p = room.Package with
        {
            Units = room.Package.Units.Select(u => u.Id == Enemy ? u with
                { Strain = 4, Wounded = new(6, 4, null, null, null, null, null, null, null) } : u).ToArray(),
            Scenarios = room.Package.Scenarios.Select(s => s with { MapId = board.Map.Id,
                Script = new(new("演习", null), [], null, null, null, [],
                    [new("end", wounded, null, "p1", new("结束", null), null)], null) }).ToArray(),
            Storybooks = [new("book", "演习", null, new("开场", null), new(side, side), null,
                [new("m", "supplies", "story")], new("play", [new("play", "mission", "m", null, null, 1, null, null, null)]), null)]
        };
        room = room with { Mode = "campaign", Package = p, Board = board };
        room.Seats["p1"] = new("攻方");
        room.Seats["p2"] = new("守方");
        var campaign = new Campaign("c", "演习", p.Id, room.RoomId, DateTimeOffset.UtcNow, new(new([], []), new([], [])), [])
            { Story = new("book", p, [], [new("h", Enemy, "守卫", null)], "play") { ActiveMissionId = "m" } };
        var batch = new RuleBatch("walk");
        var story = new StoryEngine(room, board, 1, () => campaign);
        var hooks = new RuleHooks();
        BoardActions.RegisterAttack(hooks);
        var rules = new RuleBatchContext(room, board, "p1", story, hooks, batch);
        foreach (var id in new[] { "a", "b" })
        {
            rules.InsertAction(new(id, "move", 4, null));
            rules.InsertAction(new(id, "attack", null, null));
        }
        rules.Drain();
        rules.Resolve("cell:9:10");
        rules.Drain();
        Assert.Equal(11, board.Figures[0].Y);
        Assert.Equal("p2", batch.Choice!.Seat);
        rules.Resolve("cell:9:10");
        rules.Drain();
        Assert.Equal((9, 10), (board.Figures[2].X!.Value, board.Figures[2].Y!.Value));
        rules.Resolve("attack");
        rules.Drain();
        if (batch.Choice?.Options.Any(o => o.Id == "h") == true)
        {
            rules.Resolve("h");
            rules.Drain();
        }
        Assert.Equal("attack.confirm", batch.Choice?.Kind);
        rules.Resolve("attack");
        rules.Drain();
        Assert.True(Assert.Single(board.Rolls).Applied);
        Assert.True(board.Figures[2].IsWounded);
        Assert.Null(batch.Choice);
        Assert.Empty(batch.InsertedActions);
        Assert.Null(batch.AfterInsertedActions);
        Assert.Equal("end", board.Story.ResultId);
        Assert.NotNull(board.Story.Resolution);
    }
}

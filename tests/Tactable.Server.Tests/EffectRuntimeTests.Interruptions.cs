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
}

using System.Net.Http.Json;
using Tactable.Server.Content;
using Tactable.Server.Table;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

public sealed class SkirmishControlTests
{
    private static async Task<PackageDef> Package(Game game, SkirmishControlRule rule)
    {
        var demo = await game.Demo();
        return demo with
        {
            Scenarios = demo.Scenarios.Select(s => s.Id != "supplies" ? s : s with
            {
                Tokens = [new("beacon", 1, 1), new("beacon", 2, 1), new("beacon", 3, 1)],
                SkirmishControl = rule
            }).ToArray()
        };
    }

    private static int Value(TableView view, string id) => view.Trackers.Single(t => t.Id == id).Value;

    [Fact]
    public async Task ControlledTokenOnBlockedTerrainIsAnInteractionAndScoringEndpoint()
    {
        await using var game = new Game();
        var package = await Package(game, new("beacon", 6, 3));
        var mapId = package.Scenarios.Single(s => s.Id == "supplies").MapId;
        var map = package.Maps.Single(m => m.Id == mapId);
        map.Terrain[1] = ".###" + map.Terrain[1][4..];
        await game.Join(package);
        var group = await game.Group("p1", 3);
        var figureId = group.FigureIds.Single();
        await game.Red.Apply(new { type = "figure.move", figureId, x = 0, y = 1 }, game.Token);
        var start = await game.Red.Apply(new { type = "activation.start", groupId = group.Id }, game.Token);
        var id = start.Tokens.Single(t => t.X == 1).Id;
        var action = Assert.Single(start.Action.Available, a => a.Type == "interact");
        Assert.Contains(id, action.TargetIds!);
        Assert.DoesNotContain(start.Tokens.Single(t => t.X == 2).Id, action.TargetIds!);
        await game.Red.Apply(new { type = "interact", figureId, target = new { kind = "token", id } }, game.Token);
        await game.Red.Apply(new { type = "activation.end" }, game.Token);
        var next = await game.Red.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal(3, Value(next, "vp-p1"));
    }

    [Fact]
    public async Task FlipsShareOneAllowancePerSeatAndScoreBeforeChangingInitiative()
    {
        await using var game = new Game();
        await game.Join(await Package(game, new("beacon", 6, 3)));
        var red = await game.Group("p1", 3);
        var blue = await game.Group("p2", 3);
        await game.Red.Apply(new { type = "figure.move", figureId = red.FigureIds.Single(), x = 1, y = 1 }, game.Token);
        await game.Blue.Apply(new { type = "figure.move", figureId = blue.FigureIds.Single(), x = 3, y = 1 }, game.Token);
        var start = await game.Red.Apply(new { type = "activation.start", groupId = red.Id }, game.Token);
        var left = start.Tokens.Single(t => t.X == 1).Id;
        var middle = start.Tokens.Single(t => t.X == 2).Id;
        var right = start.Tokens.Single(t => t.X == 3).Id;
        static object Flip(GroupView group, string id) =>
            new { type = "interact", figureId = group.FigureIds.Single(), target = new { kind = "token", id } };
        var flipped = await game.Red.Apply(Flip(red, left), game.Token);
        Assert.False(flipped.Tokens.Single(t => t.Id == left).FaceUp);
        Assert.False((await game.Red.Do(Flip(red, middle), game.Token)).Ok);
        var restored = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.True(restored.Tokens.Single(t => t.Id == left).FaceUp);
        await game.Red.Apply(Flip(red, left), game.Token);
        await game.Restart();
        Assert.False((await game.Red.Do(Flip(red, middle), game.Token)).Ok);
        await game.Red.Apply(new { type = "activation.end" }, game.Token);
        await game.Blue.Apply(new { type = "activation.start", groupId = blue.Id }, game.Token);
        await game.Blue.Apply(Flip(blue, right), game.Token);
        await game.Blue.Apply(new { type = "activation.end" }, game.Token);
        var next = await game.Red.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal(3, Value(next, "vp-p1"));
        Assert.Equal(3, Value(next, "vp-p2"));
        await game.Blue.Apply(new { type = "activation.start", groupId = blue.Id }, game.Token);
        await game.Blue.Apply(Flip(blue, right), game.Token);
        await game.Blue.Apply(new { type = "activation.end" }, game.Token);
        await game.Blue.Apply(new { type = "tracker.adjust", trackerId = "vp-p2", delta = 31 }, game.Token);
        var win = await game.Blue.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal(new SkirmishResult("p2", "points"), win.SkirmishResult);
        Assert.Equal(40, Value(win, "vp-p2"));
        Assert.Equal(2, win.Round);
    }

    [Fact]
    public async Task ClaimsStayWithTheirSeatAndEachSideCanScoreTheSameInstanceOnce()
    {
        await using var game = new Game();
        await game.Join(await Package(game, new("beacon", 4, Markers: new(3, "甲标", "乙标"))));
        var redGroup = await game.Group("p1", 3);
        var red = redGroup.FigureIds.Single();
        var blueGroup = await game.Group("p2", 3);
        var blue = blueGroup.FigureIds.Single();
        await game.Red.Apply(new { type = "figure.move", figureId = red, x = 1, y = 1 }, game.Token);
        await game.Blue.Apply(new { type = "figure.move", figureId = blue, x = 4, y = 0 }, game.Token);
        var first = await game.Red.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal(8, Value(first, "vp-p1"));
        Assert.Equal(1, Value(first, "control-p1"));
        Assert.Equal(2, Value(first, "control-p2"));
        Assert.Equal("甲标", first.Tokens.Single(t => t.X == 1).Markers!.Single().Label);
        var again = await game.Blue.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal(8, Value(again, "vp-p1"));
        await game.Red.Apply(new { type = "activation.start", groupId = redGroup.Id }, game.Token);
        await game.Red.Apply(new { type = "action.move" }, game.Token);
        await game.Red.Apply(new { type = "figure.move", figureId = red, x = 1, y = 3 }, game.Token);
        await game.Red.Apply(new { type = "activation.end" }, game.Token);
        await game.Blue.Apply(new { type = "activation.start", groupId = blueGroup.Id }, game.Token);
        await game.Blue.Apply(new { type = "action.move" }, game.Token);
        await game.Blue.Apply(new { type = "figure.move", figureId = blue, x = 1, y = 1 }, game.Token);
        await game.Blue.Apply(new { type = "activation.end" }, game.Token);
        var second = await game.Red.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal(12, Value(second, "vp-p2"));
        Assert.Equal(2, second.Tokens.Single(t => t.X == 1).Markers!.Length);
        var undo = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(4, Value(undo, "vp-p2"));
        Assert.Equal(2, Value(undo, "control-p2"));
        Assert.Single(undo.Tokens.Single(t => t.X == 1).Markers!);
    }

    [Fact]
    public async Task RejectsUnknownControlTargetsAndConflictingScoringModes()
    {
        await using var game = new Game();
        using var http = game.App.CreateClient();
        foreach (var rule in new SkirmishControlRule[] { new("absent", 1), new("beacon", 2, 1, new(3, "甲", "乙")) })
        {
            var package = await Package(game, rule);
            using var result = await http.PutAsJsonAsync("/api/packages/control", package with { Id = "control" }, game.Token);
            Assert.Contains("标记控制计分无效", await result.Content.ReadAsStringAsync(game.Token));
        }
    }
}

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

    private static async Task<PackageDef> Delivery(Game game, bool atHome, SkirmishDeliveryRule rule)
    {
        var demo = await game.Demo();
        return demo with
        {
            Tokens = [.. demo.Tokens, new("cargo", "零件", "#335566", null) { Kind = "objective" }],
            Scenarios = demo.Scenarios.Select(s => s.Id != "supplies" ? s : s with
            {
                Tokens = [new("cargo", 1, 1), new("cargo", 2, 1), new("cargo", 3, 1)],
                Zones = [new("p1", "甲区", [[atHome ? 1 : 4, 1]]), new("p2", "乙区", [[atHome ? 4 : 1, 1]])],
                SkirmishDelivery = rule
            }).ToArray()
        };
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeliveryCountsCarriersAndRestoresCargoOnUndo(bool atHome)
    {
        await using var game = new Game();
        await game.Join(await Delivery(game, atHome, new("cargo", 6, 1)));
        var group = await game.Group("p1", 3);
        var figureId = group.FigureIds.Single();
        await game.Red.Apply(new { type = "figure.move", figureId, x = 1, y = 1 }, game.Token);
        var start = await game.Red.Apply(new { type = "activation.start", groupId = group.Id }, game.Token);
        int? Speed(TableView view) => view.Figures.Single(f => f.Id == figureId).Speed;
        var reduced = Speed(start) - 1;
        foreach (var token in start.Tokens.Where(t => t.X <= 2))
        {
            var pick = await game.Red.Apply(new { type = "interact", figureId,
                target = new { kind = "token", id = token.Id } }, game.Token);
            Assert.Equal(reduced, Speed(pick));
            if (pick.Action.ActionsLeft == 1)
            {
                var moved = await game.Red.Apply(new { type = "action.move" }, game.Token);
                Assert.Equal(reduced, moved.Action.MovementPoints);
                await game.Red.Apply(new { type = "undo" }, game.Token);
            }
        }
        await game.Restart();
        await game.Red.Apply(new { type = "tracker.adjust", trackerId = "vp-p1", delta = 34 }, game.Token);
        var result = await game.Red.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal(atHome ? 40 : 34, Value(result, "vp-p1"));
        Assert.Equal(atHome, result.SkirmishResult?.Winner == "p1");
        Assert.Equal(atHome ? Speed(start) : reduced, Speed(result));
        Assert.Equal(atHome ? 0 : 2, result.Tokens.Count(t => t.CarrierFigureId == figureId));
        Assert.Contains(result.Tokens, t => t.X == 3);
        var undo = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(34, Value(undo, "vp-p1"));
        Assert.Null(undo.SkirmishResult);
        Assert.Equal(2, undo.Tokens.Count(t => t.CarrierFigureId == figureId));
        Assert.Equal(reduced, Speed(undo));
    }

    [Fact]
    public async Task RejectsInvalidDeliveryRules()
    {
        await using var game = new Game();
        using var http = game.App.CreateClient();
        foreach (var rule in new SkirmishDeliveryRule[] { new("missing", 4), new("cargo", 0), new("cargo", 2, -1) })
        {
            var package = await Delivery(game, true, rule);
            using var result = await http.PutAsJsonAsync("/api/packages/delivery", package with { Id = "delivery" }, game.Token);
            Assert.Contains("运送计分无效", await result.Content.ReadAsStringAsync(game.Token));
        }
    }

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
    public async Task ScoringBackKeepsItsPublicNameInBothViewsLogAndInteractionHint()
    {
        await using var game = new Game();
        await game.Join(await Package(game, new("beacon", 6, 3)));
        var red = await game.Group("p1", 3);
        var blue = await game.Group("p2", 3);
        var actor = red.FigureIds.Single();
        await game.Red.Apply(new { type = "figure.move", figureId = actor, x = 1, y = 1 }, game.Token);
        await game.Blue.Apply(new { type = "figure.move", figureId = blue.FigureIds.Single(), x = 0, y = 4 }, game.Token);
        var start = await game.Red.Apply(new { type = "activation.start", groupId = red.Id }, game.Token);
        var id = start.Tokens.Single(t => t.X == 1).Id;

        async Task CheckBoth(TableView view, bool faceUp)
        {
            var other = await game.Blue.View(v => v.Seq == view.Seq, game.Token);
            foreach (var table in new[] { view, other })
            {
                var token = table.Tokens.Single(t => t.Id == id);
                Assert.Equal((faceUp, "信号灯"), (token.FaceUp, token.Label));
            }
        }

        await CheckBoth(start, true);
        var back = await game.Red.Apply(new { type = "interact", figureId = actor, target = new { kind = "token", id } }, game.Token);
        await CheckBoth(back, false);
        await game.Red.Apply(new { type = "activation.end" }, game.Token);
        var moved = await game.Red.Apply(new { type = "token.move", tokenId = id, x = 0, y = 2 }, game.Token);
        var active = await game.Blue.Apply(new { type = "activation.start", groupId = blue.Id }, game.Token);
        var action = Assert.Single(active.Action.Available, a => a.Type == "interact");
        Assert.Equal("附近没有能互动的东西，最近的信号灯相距 2 格", action.Reason);
        Assert.Contains("移动 信号灯", moved.Log[^1].Text);
        Assert.Contains(active.Log, entry => entry.Text == moved.Log[^1].Text);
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
        // 两面都计分的标记朝下只表示状态，对手照样认得。
        var opponent = await game.Blue.View(v => v.Seq == flipped.Seq, game.Token);
        Assert.Equal("beacon", opponent.Tokens.Single(t => t.Id == left).DefId);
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
        Assert.Equal(new SkirmishResult("p2", "points", new(0, 0)), win.SkirmishResult);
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

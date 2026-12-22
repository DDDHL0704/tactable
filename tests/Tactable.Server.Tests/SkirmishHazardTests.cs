using System.Net.Http.Json;
using Tactable.Server.Content;
using Tactable.Server.Table;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

public sealed class SkirmishHazardTests
{
    private static async Task<PackageDef> Package(Game game, SkirmishHazardRule rule)
    {
        var demo = await game.Demo();
        var mapId = demo.Scenarios.Single(s => s.Id == "supplies").MapId;
        return demo with
        {
            Tokens = [.. demo.Tokens, new("sensor", "探测器", "#345678", null) { Attackable = new(3) }],
            Dice = demo.Dice.Select(d => d with
            {
                Faces = Enumerable.Repeat(new DieFace(3, 0, 6, 0, 0, 0, null), 6).ToArray()
            }).ToArray(),
            Units = demo.Units.Select(u => u with { Health = 8, Size = new(1, 1), Figures = 1,
                Attack = u.Attack with { Type = "ranged", Dice = ["strike"], Rerolls = 0 } }).ToArray(),
            Maps = demo.Maps.Select(m => m.Id != mapId ? m : m with
            {
                Terrain = Enumerable.Repeat(new string('.', m.Width), m.Height).ToArray(), Edges = []
            }).ToArray(),
            Scenarios = demo.Scenarios.Select(s => s.Id != "supplies" ? s : s with
            {
                Tokens = [new("sensor", 2, 1), new("sensor", 2, 2)],
                Zones = [new("p1", "甲区", [[1, 1]]), new("p2", "乙区", [[3, 1]])],
                SkirmishHazard = rule
            }).ToArray()
        };
    }

    private static async Task<(GroupView Red, GroupView Blue)> Start(Game game, PackageDef? package = null)
    {
        await game.Join(package ?? await Package(game, new("sensor", 1, 2, 6)));
        var red = await game.Group("p1", 3);
        var blue = await game.Group("p2", 3);
        await game.Red.Apply(new { type = "figure.move", figureId = red.FigureIds[0], x = 1, y = 1 }, game.Token);
        await game.Blue.Apply(new { type = "figure.move", figureId = blue.FigureIds[0], x = 3, y = 1 }, game.Token);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        return (red, blue);
    }

    [Fact]
    public async Task TiedTargetsTakeDamageOnceBeforeInitiativeMovesEachToken()
    {
        await using var game = new Game();
        await Start(game);
        var far = await game.Group("p2", 3);
        await game.Blue.Apply(new { type = "figure.move", figureId = far.FigureIds[0], x = 6, y = 1 }, game.Token);
        var action = await game.Red.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal("skirmish.hazardAction", action.Action.Choice?.Kind);
        Assert.Equal(1, action.Round);
        Assert.All(action.Figures, f => Assert.Equal(f.GroupId == far.Id ? 0 : 1, f.Damage));
        var hidden = await game.Blue.View(v => v.Seq == action.Seq, game.Token);
        Assert.Null(hidden.Action.Choice!.Options);
        var first = await game.Choose(game.Red, action, "move");
        Assert.Equal(first.Tokens[0].Id, first.Action.Choice!.MovingTokenId);
        var waiting = await game.Blue.View(v => v.Seq == first.Seq, game.Token);
        Assert.Null(waiting.Action.Choice!.MovingTokenId);
        Assert.Null(waiting.Action.Choice.Options);
        Assert.Contains(first.Action.Choice.Options!, o => o.Cell is { X: 4, Y: 1 } && o.Id == "cell:4:1" && o.Label == "第 2 行第 5 列");
        Assert.DoesNotContain(first.Action.Choice.Options!, o => o.Id == "cell:5:1");
        var next = await game.Choose(game.Red, first, "cell:4:1");
        Assert.Equal(first.Tokens[1].Id, next.Action.Choice!.MovingTokenId);
        await game.Restart();
        var restored = await game.Pending(game.Red, next);
        Assert.Equal(first.Tokens[1].Id, restored.Action.Choice!.MovingTokenId);
        var done = await game.Choose(game.Red, restored, "cell:2:2");
        Assert.Equal(2, done.Round);
        Assert.Equal("p2", done.Initiative);
        Assert.Equal(4, done.Tokens[0].X);
        Assert.Equal(2, done.Tokens[1].X);
        var undo = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(1, undo.Round);
        Assert.All(undo.Figures, f => Assert.Equal(0, f.Damage));
        Assert.All(undo.Tokens, t => Assert.Equal(2, t.X));
    }

    [Fact]
    public async Task ReinforcementIsAttackableAndDefeatCreditsAttackingFigure()
    {
        await using var game = new Game();
        var (_, blue) = await Start(game);
        var end = await game.Red.Apply(new { type = "round.end" }, game.Token);
        var place = await game.Choose(game.Red, end, "deploy");
        Assert.Null(place.Action.Choice!.MovingTokenId);
        var next = await game.Choose(game.Red, place, "cell:4:1");
        var token = Assert.Single(next.Tokens, t => t.X == 4);
        Assert.Equal(3, token.Health);
        Assert.Equal(0, token.Damage);
        await game.Blue.Apply(new { type = "tracker.adjust", trackerId = "vp-p2", delta = 34 }, game.Token);
        await game.Blue.Apply(new { type = "activation.start", groupId = blue.Id }, game.Token);
        var result = await game.Blue.Apply(new { type = "attack.declare", attackerFigureId = blue.FigureIds[0],
            target = new { kind = "token", id = token.Id } }, game.Token);
        Assert.DoesNotContain(result.Tokens, t => t.Id == token.Id);
        Assert.Equal(40, result.Trackers.Single(t => t.Id == "vp-p2").Value);
        Assert.Equal("p2", result.SkirmishResult?.Winner);
        var undo = await game.Blue.Apply(new { type = "undo" }, game.Token);
        Assert.Null(undo.SkirmishResult);
        Assert.Equal(34, undo.Trackers.Single(t => t.Id == "vp-p2").Value);
        Assert.Contains(undo.Tokens, t => t.Id == token.Id);
    }

    // 标了增援区的场景，只能放在区域里能站的格子。
    [Fact]
    public async Task ReinforcementStaysInsideTheDeployRegion()
    {
        await using var game = new Game();
        var package = await Package(game, new("sensor", 1, 2, 6, "camp"));
        package = package with
        {
            Scenarios = package.Scenarios.Select(s => s.Id != "supplies" ? s : s with
            {
                Regions = [new("camp", "营地", null, [[4, 1], [4, 2], [5, 2]], null)]
            }).ToArray()
        };
        var map = package.Maps.Single(m => m.Id == package.Scenarios.Single(s => s.Id == "supplies").MapId);
        map.Terrain[2] = map.Terrain[2][..5] + "#" + map.Terrain[2][6..];
        await Start(game, package);
        var place = await game.Choose(game.Red, await game.Red.Apply(new { type = "round.end" }, game.Token), "deploy");
        Assert.Equal(["cell:4:1", "cell:4:2"], place.Action.Choice!.Options!.Select(o => o.Id));
        await game.Restart();
        var next = await game.Choose(game.Red, await game.Pending(game.Red, place), "cell:4:2");
        Assert.Single(next.Tokens, t => t is { X: 4, Y: 2 });
        var undo = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(2, undo.Tokens.Count(t => t.DefId == "sensor"));
    }

    [Fact]
    public async Task WallBlocksSightAndMovementAndEndOfRoundUsesNextInitiative()
    {
        await using var game = new Game();
        var package = await Package(game, new("sensor", 2, 1, 4));
        var mapId = package.Scenarios.Single(s => s.Id == "supplies").MapId;
        await game.Join(package with
        {
            Maps = package.Maps.Select(m => m.Id != mapId ? m : m with
            {
                Edges = [new("v:2,0", "wall", false), new("v:2,1", "wall", false),
                    new("v:2,2", "wall", false), new("v:2,3", "wall", false)]
            }).ToArray()
        });
        var red = await game.Group("p1", 3);
        var blue = await game.Group("p2", 3);
        await game.Red.Apply(new { type = "figure.move", figureId = red.FigureIds[0], x = 1, y = 1 }, game.Token);
        await game.Blue.Apply(new { type = "figure.move", figureId = blue.FigureIds[0], x = 5, y = 1 }, game.Token);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var end = await game.Red.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal(0, end.Figures.Single(f => f.GroupId == red.Id).Damage);
        Assert.Equal(2, end.Figures.Single(f => f.GroupId == blue.Id).Damage);
        var first = await game.Choose(game.Red, end, "move");
        Assert.DoesNotContain(first.Action.Choice!.Options!, o => o.Cell?.X == 1);
        var second = await game.Choose(game.Red, first, "cell:2:1");
        await game.Choose(game.Red, second, "cell:2:2");
        var next = await game.Blue.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal("skirmish.hazardAction", next.Action.Choice?.Kind);
        Assert.Equal(4, next.Figures.Single(f => f.GroupId == blue.Id).Damage);
    }

    [Theory]
    [InlineData("missing", 1, 1, 1)]
    [InlineData("sensor", 0, 1, 1)]
    [InlineData("sensor", 1, -1, 1)]
    [InlineData("sensor", 1, 1, 0)]
    public async Task InvalidRuleIsRejected(string id, int damage, int movement, int points)
    {
        await using var game = new Game();
        var package = await Package(game, new(id, damage, movement, points));
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        using var result = await http.PutAsJsonAsync("/api/packages/hazard", package with { Id = "hazard" }, game.Token);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, result.StatusCode);
        Assert.Contains("危险标记", await result.Content.ReadAsStringAsync(game.Token));
    }

    [Fact]
    public async Task UnknownDeployRegionIsRejected()
    {
        await using var game = new Game();
        var package = await Package(game, new("sensor", 1, 1, 1, "camp"));
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        using var result = await http.PutAsJsonAsync("/api/packages/hazard", package with { Id = "hazard" }, game.Token);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, result.StatusCode);
        Assert.Contains("增援区域「camp」不存在", await result.Content.ReadAsStringAsync(game.Token));
    }
}

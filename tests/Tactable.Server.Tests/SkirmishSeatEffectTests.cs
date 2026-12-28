using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

public sealed class SkirmishSeatEffectTests
{
    private const string OwnBeacons =
        """{"kind":"all","objectKind":"token","tokenDefIds":["beacon"],"controlledBy":"owner"}""";

    // 双方各可弃一个自己控制的信标得 6 分，再按剩下的信标每个 2 分。
    private const string DiscardThenScore = $$$"""
        {"type":"forEachSeat","operations":[
          {"type":"choose","choiceId":"site","prompt":"弃掉一个信标","required":false,
            "source":{"kind":"playerChoice","objectKind":"token","tokenDefIds":["beacon"],"controlledBy":"owner"}},
          {"type":"if","condition":{"type":"hasTargets","target":{"kind":"context","objectKind":"token","selector":"choice.site"}},
            "then":[
              {"type":"removeToken","target":{"kind":"context","objectKind":"token","selector":"choice.site"}},
              {"type":"score","points":6,"reason":"弃掉信标"}]},
          {"type":"score","points":2,"reason":"控制信标","per":{{{OwnBeacons}}}}]}
        """;

    private static async Task<PackageDef> Package(Game game, params string[] operations)
    {
        var demo = await game.Demo();
        return demo with
        {
            Scenarios = demo.Scenarios.Select(s => s.Id != "supplies" ? s : s with
            {
                Tokens = [new("beacon", 1, 1), new("beacon", 2, 1), new("beacon", 5, 1)]
            }).ToArray(),
            Effects = [new("mission", 1, new("scenario", "supplies"), "triggered", [RuleTiming.RoundEnd],
                operations.Select(json => JsonSerializer.Deserialize<EffectOp>(json, Database.Json)!).ToArray())]
        };
    }

    private static int Points(TableView view, string seat) => view.Trackers.Single(t => t.Id == $"vp-{seat}").Value;

    // 红方只挨着 (1,1)，蓝方只挨着 (5,1)，中间那个没有人控制。
    private static async Task<(GroupView Red, GroupView Blue)> Deploy(Game game)
    {
        var red = await game.Group("p1", 3);
        var blue = await game.Group("p2", 3);
        await game.Red.Apply(new { type = "figure.move", figureId = red.FigureIds.Single(), x = 0, y = 1 }, game.Token);
        await game.Blue.Apply(new { type = "figure.move", figureId = blue.FigureIds.Single(), x = 6, y = 1 }, game.Token);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        return (red, blue);
    }

    private static Task<TableView> EndRound(Game game) => game.Blue.Apply(new { type = "round.end" }, game.Token);

    [Theory]
    [InlineData("seat", "task", 10)]
    [InlineData("seat", "round", 12)]
    [InlineData("effect", "task", 12)]
    public async Task OpposingArmiesUseTheSameDeploymentAbilityIndependently(string per, string scope, int redPoints)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        var effect = JsonSerializer.Deserialize<EffectDef>($$"""
            {"id":"advance","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-3"},
             "mode":"triggered","timing":["round.end"],
             "conditions":{"type":"deploymentZone","zoneOwner":"opponent"},
             "operations":[{"type":"markOnce","key":"advance","scope":"{{scope}}","per":"{{per}}","limit":1},
                           {"type":"transferScore","amount":2}]}
            """, Database.Json)!;
        await game.Join(demo with
        {
            Effects = [effect],
            Units = demo.Units.Select(u => u.Id == "p1-unit-3" ? u with { Unique = true } : u).ToArray(),
            Scenarios = demo.Scenarios.Select(s => s.Id != "supplies" ? s : s with
                { Zones = [new("p1", "甲区", [[0, 0]]), new("p2", "乙区", [[2, 0]])] }).ToArray()
        });
        var red = await game.Group("p1", 3);
        var blue = await game.Blue.Apply(new { type = "group.create", owner = "p2", unitDefId = "p1-unit-3" }, game.Token);
        var id = blue.Groups.Single(g => g.Owner == "p2").FigureIds.Single();
        await game.Red.Apply(new { type = "figure.move", figureId = red.FigureIds.Single(), x = 2, y = 0 }, game.Token);
        await game.Blue.Apply(new { type = "figure.move", figureId = id, x = 1, y = 0 }, game.Token);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        foreach (var seat in new[] { "p1", "p2" })
            await game.Red.Apply(new { type = "tracker.adjust", trackerId = "vp-" + seat, delta = 10 }, game.Token);
        var first = await EndRound(game);
        Assert.Equal((12, 8), (Points(first, "p1"), Points(first, "p2")));
        await game.Restart();
        await game.Blue.Apply(new { type = "figure.move", figureId = id, x = 0, y = 0, reason = "第二轮进入对方部署区" }, game.Token);
        var second = await EndRound(game);
        Assert.Equal((redPoints, 20 - redPoints), (Points(second, "p1"), Points(second, "p2")));
    }

    [Fact]
    public async Task LosingMorePointsThanYouHaveStopsAtZero()
    {
        await using var game = new Game();
        static string Change(string seat, int delta) =>
            $$"""{"type":"resource","target":"{{seat}}","resourceId":"vp-{{seat}}","delta":{{delta}}}""";
        await game.Join(await Package(game, Change("p1", 2), Change("p1", -5), Change("p2", 5)));
        await Deploy(game);
        var view = await EndRound(game);
        Assert.Equal((0, 5), (Points(view, "p1"), Points(view, "p2")));
        await game.Restart();
        view = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal((0, 0), (Points(view, "p1"), Points(view, "p2")));
    }

    // 标记摆在阻挡格上也能控制。更里面那个隔着一格阻挡格，挨不到。
    [Fact]
    public async Task TokenOnBlockedTerrainIsControlledFromTheNextSpace()
    {
        await using var game = new Game();
        var package = await Package(game,
            $$"""{"type":"forEachSeat","operations":[{"type":"score","points":2,"reason":"控制信标","per":{{OwnBeacons}}}]}""");
        var map = package.Maps.Single(m => m.Id == package.Scenarios.Single(s => s.Id == "supplies").MapId);
        map.Terrain[1] = ".##" + map.Terrain[1][3..];
        await game.Join(package);
        await Deploy(game);
        await game.Restart();
        var view = await EndRound(game);
        Assert.Equal((2, 2), (Points(view, "p1"), Points(view, "p2")));
        view = await game.Blue.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(0, Points(view, "p1"));
    }

    [Fact]
    public async Task EachSeatChoosesOnItsOwnAcrossRestartAndUndo()
    {
        await using var game = new Game();
        await game.Join(await Package(game, DiscardThenScore));
        await Deploy(game);

        var ended = await EndRound(game);
        // 待选只发给轮到的一方，对方看不到选项。
        Assert.Null(ended.Action.Choice?.Options);
        var red = await game.Pending(game.Red, ended);
        var site = red.Tokens.Single(t => t.X == 1).Id;
        Assert.Equal([site, "@skip"], red.Action.Choice!.Options!.Select(option => option.Id));

        var chosen = await game.Choose(game.Red, red, site);
        Assert.Null(chosen.Action.Choice?.Options);
        // 轮到第二方时重启，接着问第二方，前一方的结果不丢也不重算。
        var restored = await game.Restart();
        Assert.Equal(6, Points(restored, "p1"));
        Assert.Equal([restored.Tokens.Single(t => t.X == 5).Id, "@skip"],
            restored.Action.Choice!.Options!.Select(option => option.Id));
        var next = await game.Choose(game.Blue, restored, "@skip");

        Assert.Equal(6, Points(next, "p1"));
        Assert.Equal(2, Points(next, "p2"));
        Assert.Equal([2, 5], next.Tokens.Select(t => t.X).Order());
        Assert.Equal(2, next.Round);
        Assert.Contains(next.Log, entry => entry.Text == "红方 弃掉信标，获得 6 胜利分");
        Assert.Contains(next.Log, entry => entry.Text == "蓝方 控制信标，获得 2 胜利分");

        var undone = await game.Blue.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(0, Points(undone, "p1"));
        Assert.Equal(0, Points(undone, "p2"));
        Assert.Equal(3, undone.Tokens.Count);
        Assert.Equal(1, undone.Round);
    }

    [Fact]
    public async Task SkippingDoesNotReuseTheOtherSeatsChoice()
    {
        await using var game = new Game();
        await game.Join(await Package(game, """
            {"type":"forEachSeat","operations":[
              {"type":"choose","choiceId":"site","prompt":"选一个信标","required":false,
                "source":{"kind":"playerChoice","objectKind":"token"}},
              {"type":"if","condition":{"type":"hasTargets","target":{"kind":"context","objectKind":"token","selector":"choice.site"}},
                "then":[{"type":"score","points":1}]}]}
            """));
        await Deploy(game);
        var red = await game.Pending(game.Red, await EndRound(game));
        var chosen = await game.Choose(game.Red, red, red.Tokens[0].Id);
        var next = await game.Choose(game.Blue, await game.Pending(game.Blue, chosen), "@skip");
        Assert.Equal(1, Points(next, "p1"));
        Assert.Equal(0, Points(next, "p2"));
    }

    [Theory]
    [InlineData("initiative", 1, 0)]
    [InlineData("reverse", 0, 1)]
    public async Task LimitOneLetsOnlyTheFirstSeatInOrderResolve(string order, int red, int blue)
    {
        await using var game = new Game();
        var package = await Package(game,
            $$$"""{"type":"forEachSeat","order":"{{{order}}}","limit":1,"operations":[{"type":"score","points":1}]}""");
        await game.Join(package with { Effects = [package.Effects![0] with { LogZh = "巡查结算" }] });
        await Deploy(game);
        var next = await EndRound(game);
        Assert.Contains(red == 1 ? "红方" : "蓝方", Assert.Single(next.Log, line => line.Text.Contains("巡查结算")).Text);
        Assert.Equal(red, Points(next, "p1"));
        Assert.Equal(blue, Points(next, "p2"));
    }

    [Fact]
    public async Task BothSeatsScoreBeforeTheWinnerIsDecided()
    {
        await using var game = new Game();
        await game.Join(await Package(game,
            $$$"""{"type":"forEachSeat","operations":[{"type":"score","points":2,"per":{{{OwnBeacons}}}}]}"""));
        await Deploy(game);
        await game.Red.Apply(new { type = "tracker.adjust", trackerId = "vp-p1", delta = 38 }, game.Token);
        await game.Blue.Apply(new { type = "tracker.adjust", trackerId = "vp-p2", delta = 39 }, game.Token);
        // 先手先到 40 分也要等后手算完，再按总分判胜。
        var next = await EndRound(game);
        Assert.Equal(40, Points(next, "p1"));
        Assert.Equal(41, Points(next, "p2"));
        Assert.Equal("p2", next.SkirmishResult!.Winner);
        Assert.Equal("遭遇战结束，蓝方 获胜，红方 40 : 蓝方 41", Assert.Single(next.Log, entry => entry.Text.Contains("遭遇战结束")).Text);
    }

    // 移除后放回同样数量的同种标记，日志写成移动。数量变了仍写移除和放置。
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task LogsNameTheScoringSideAndTheDestination(int beacons)
    {
        await using var game = new Game();
        var package = await Package(game,
            """
            {"type":"forEachTarget","limit":8,"target":{"kind":"all","objectKind":"token","tokenDefIds":["beacon"]},"operations":[
              {"type":"removeToken","target":{"kind":"context","objectKind":"token","selector":"iteration.target"}}]}
            """,
            """{"type":"placeToken","tokenDefId":"beacon","destination":{"kind":"region","selector":"yard","objectKind":"space"}}""",
            """{"type":"resource","target":"p2","resourceId":"vp-p2","delta":3}""",
            """
            {"type":"forEachTarget","limit":1,"target":{"kind":"all","objectKind":"figure","seat":"p1"},"operations":[
              {"type":"move","target":{"kind":"context","objectKind":"figure","selector":"iteration.target"},
                "destination":{"x":1,"y":2},"points":4}]}
            """);
        await game.Join(package with
        {
            Scenarios = [.. package.Scenarios.Select(s => s.Id != "supplies" ? s : s with
            {
                Tokens = [.. s.Tokens.Take(beacons)], Regions = [new("yard", "院子", null, [[4, 1]], null)]
            })]
        });
        await Deploy(game);
        var next = await EndRound(game);
        Assert.Equal((4, 1), Assert.Single(next.Tokens.Select(t => (t.X, t.Y))));
        var log = next.Log.Select(entry => entry.Text).ToArray();
        var name = next.Tokens[0].Label;
        Assert.Equal(beacons == 1, log.Any(text => text.EndsWith($"，{name} 从第 2 行第 2 列移到第 2 行第 5 列。", StringComparison.Ordinal)));
        Assert.Equal(beacons == 1 ? 0 : 2, log.Count(text => text.EndsWith($"移除标记物 {name}", StringComparison.Ordinal)));
        Assert.Equal(beacons != 1, log.Any(text => text.Contains($"放置了 1 枚 {name}。")));
        Assert.Contains(log, text => text.Contains("蓝方 胜利分 0 + 3，结算后 3。"));
        var move = Assert.Single(next.Log, entry => entry.Movement?.Mode == "move");
        Assert.True(move.Movement!.Cost > 0);
        Assert.EndsWith($"移动到第 3 行第 2 列，花费 {move.Movement.Cost} 点。", move.Text);
    }

    // 限次用完后不再放回，标记只是被移除，日志不能漏。
    [Fact]
    public async Task RemovedTokenIsLoggedWhenTheLimitStopsItsPlacement()
    {
        await using var game = new Game();
        var package = await Package(game,
            """
            {"type":"forEachTarget","limit":8,"target":{"kind":"all","objectKind":"token","tokenDefIds":["beacon"]},"operations":[
              {"type":"removeToken","target":{"kind":"context","objectKind":"token","selector":"iteration.target"}}]}
            """,
            """{"type":"markOnce","scope":"round","key":"once","limit":1}""",
            """{"type":"markOnce","scope":"round","key":"once","limit":1}""",
            """{"type":"placeToken","tokenDefId":"beacon","destination":{"kind":"region","selector":"yard","objectKind":"space"}}""");
        await game.Join(package with
        {
            Scenarios = [.. package.Scenarios.Select(s => s.Id != "supplies" ? s : s with
            {
                Tokens = [.. s.Tokens.Take(1)], Regions = [new("yard", "院子", null, [[4, 1]], null)]
            })]
        });
        await Deploy(game);
        var next = await EndRound(game);
        Assert.Empty(next.Tokens);
        Assert.Single(next.Log, entry => entry.Text.Contains("移除标记物"));
        Assert.DoesNotContain(next.Log, entry => entry.Text.Contains("移到"));
    }

    [Theory]
    [InlineData("""{"type":"forEachSeat","order":"red","operations":[{"type":"score","points":1}]}""", "order")]
    [InlineData("""{"type":"forEachSeat","limit":3,"operations":[{"type":"score","points":1}]}""", "limit")]
    [InlineData("""{"type":"forEachSeat","operations":[]}""", "操作序列")]
    [InlineData("""{"type":"score","points":-1}""", "points")]
    [InlineData("""{"type":"score","points":1,"per":{"kind":"playerChoice","objectKind":"token"}}""", "只数数")]
    [InlineData("""{"type":"score","points":1,"per":{"kind":"all","objectKind":"figure","controlledBy":"owner"}}""", "controlledBy")]
    [InlineData("""{"type":"removeToken","target":{"kind":"all","objectKind":"token"}}""", "不能用 all")]
    public async Task InvalidMissionScoringIsRejected(string operation, string message)
    {
        await using var game = new Game();
        using var http = game.App.CreateClient();
        var package = await Package(game, operation);
        using var result = await http.PutAsJsonAsync("/api/packages/seats", package with { Id = "seats" }, game.Token);
        Assert.False(result.IsSuccessStatusCode);
        Assert.Contains(message, await result.Content.ReadAsStringAsync(game.Token));
    }

    [Fact]
    public async Task CardsCannotScoreForBothSeats()
    {
        await using var game = new Game();
        using var http = game.App.CreateClient();
        var package = await Package(game, """{"type":"forEachSeat","operations":[{"type":"score","points":1}]}""");
        package = package with { Id = "seats", Effects = [package.Effects![0] with { Source = new("unit", "p1-unit-1") }] };
        using var result = await http.PutAsJsonAsync("/api/packages/seats", package, game.Token);
        Assert.Contains("只能用于任务来源", await result.Content.ReadAsStringAsync(game.Token));
    }
}

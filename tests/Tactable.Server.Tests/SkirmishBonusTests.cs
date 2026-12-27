using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

public sealed class SkirmishBonusTests
{
    private static readonly TargetSpec Held = new("all") { ObjectKind = "token", TokenDefIds = ["beacon"], ControlledBy = "owner" };

    // 轮末控制信标的一方，到下一轮末为止视为多 5 分。
    private const string Lease = """
        {"id":"lease","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["round.end"],"operations":[{"type":"forEachSeat","operations":[
            {"type":"resource","resourceId":"bonus","delta":{"ref":"bonus","multiplier":-1},"target":"owner"},
            {"type":"if","condition":{"type":"hasTargets","target":
              {"kind":"all","objectKind":"token","tokenDefIds":["beacon"],"controlledBy":"owner"}},
              "then":[{"type":"resource","resourceId":"bonus","delta":5,"target":"owner"}]}]}]}
        """;

    private static async Task<PackageDef> Package(Game game, SkirmishBonus bonus, ScenarioToken[] tokens, params string[] effects)
    {
        var demo = await game.Demo();
        return demo with
        {
            Scenarios = demo.Scenarios.Select(s => s.Id != "supplies" ? s : s with
            {
                Tokens = tokens,
                Trackers = [new("bonus", "Bonus", "额外胜利分", true, 0) { Bonus = bonus }, new("switch", "Switch", "开关", true, 0)]
            }).ToArray(),
            Effects = effects.Select(json => JsonSerializer.Deserialize<EffectDef>(json, Database.Json)!).ToArray()
        };
    }

    private static (int, int) Values(TableView view, string id) => (view.Trackers.Single(t => t.Id == $"{id}-p1").Value,
        view.Trackers.Single(t => t.Id == $"{id}-p2").Value);

    private static async Task<string> Place(Game game, string owner, int x, int y)
    {
        var figure = (await game.Group(owner, 3)).FigureIds.Single();
        await (owner == "p1" ? game.Red : game.Blue).Apply(new { type = "figure.move", figureId = figure, x, y }, game.Token);
        return figure;
    }

    [Fact]
    public async Task BonusFollowsTheBoardAndStaysOutOfEarnedPoints()
    {
        await using var game = new Game();
        await game.Join(await Package(game, new(6, Held), [new("beacon", 1, 1), new("beacon", 9, 1)]));
        var red = await Place(game, "p1", 1, 0);
        await Place(game, "p2", 9, 0);
        var ready = await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        Assert.Equal(((6, 6), (0, 0)), (Values(ready, "bonus"), Values(ready, "vp")));
        Assert.True(ready.Trackers.Single(t => t.Id == "bonus-p1").Bonus);
        Assert.False(ready.Trackers.Single(t => t.Id == "vp-p1").Bonus);

        // 走开就没有了，对方和重启后看到的一样，撤销回到原来的数。
        await game.Red.Apply(new { type = "activation.start", groupId = ready.Figures.Single(f => f.Id == red).GroupId }, game.Token);
        await game.Red.Apply(new { type = "action.move" }, game.Token);
        await game.Red.Apply(new { type = "figure.move", figureId = red, x = 3, y = 0,
            path = new[] { new { x = 2, y = 0 }, new { x = 3, y = 0 } } }, game.Token);
        Assert.Equal((0, 6), Values(await game.Restart(), "bonus"));
        Assert.Equal((6, 6), Values(await game.Red.Apply(new { type = "undo" }, game.Token), "bonus"));
    }

    [Theory]
    [InlineData("p1", 24, true)]
    [InlineData("p1", 25, false)]
    [InlineData("p2", 24, true)]
    [InlineData("p2", 25, false)]
    public async Task RoundCommandComparesTotalButAwardsOnlyEarnedPoints(string seat, int earned, bool offered)
    {
        await using var game = new Game();
        var card = $"{seat}-card-01";
        var effect = $$$"""
            {"id":"signal","schemaVersion":1,"source":{"kind":"card","ref":"{{{card}}}"},
             "mode":"triggered","timing":["card.commandPlay"],
             "conditions":{"type":"compare","ref":"vp-{{{seat}}}","operator":"lte","value":30},
             "operations":[{"type":"resource","resourceId":"vp-{{{seat}}}","target":"owner","delta":1}]}
            """;
        var package = await Package(game, new(6, Held), [new("beacon", 1, 1)], effect);
        await game.Join(package with
        {
            Cards = package.Cards.Select(c => c.Id == card
                ? c with { CommandWindow = "round.start", CommandRequiresMatch = true } : c).ToArray()
        });
        var actor = seat == "p1" ? game.Red : game.Blue;
        await Place(game, seat, 1, 0);
        await Place(game, seat == "p1" ? "p2" : "p1", 9, 0);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        await actor.Apply(new { type = "tracker.set", trackerId = $"vp-{seat}", value = earned }, game.Token);
        await actor.Apply(new { type = "card.add", zoneId = $"{seat}-hand", defId = card }, game.Token);
        var next = await game.Red.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal(offered, next.Action.Choice is not null);
        if (offered)
            next = await game.Choose(actor, seat == "p1" ? next : await game.Pending(actor, next), "play");
        Assert.Equal(earned + (offered ? 1 : 0), next.Trackers.Single(t => t.Id == $"vp-{seat}").Value);
        Assert.Equal(6, next.Trackers.Single(t => t.Id == $"bonus-{seat}").Value);
    }

    [Fact]
    public async Task BonusCountsTowardVictory()
    {
        await using var game = new Game();
        await game.Join(await Package(game, new(6, Held), [new("beacon", 1, 1)]));
        await Place(game, "p1", 1, 0);
        await Place(game, "p2", 9, 0);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var close = await game.Red.Apply(new { type = "tracker.adjust", trackerId = "vp-p1", delta = 33 }, game.Token);
        Assert.Null(close.SkirmishResult);
        var won = await game.Red.Apply(new { type = "tracker.adjust", trackerId = "vp-p1", delta = 1 }, game.Token);
        Assert.Equal("p1", won.SkirmishResult?.Winner);
        Assert.Equal((34, 0), Values(won, "vp"));
        Assert.Contains(won.Log, entry => entry.Text.Contains("红方 40 : 蓝方 0", StringComparison.Ordinal));
        Assert.Null((await game.Red.Apply(new { type = "undo" }, game.Token)).SkirmishResult);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 2)]
    [InlineData(2, 5)]
    [InlineData(3, 5)]
    public async Task TiersUseTheLastStepWhenThereAreMore(int beacons, int expected)
    {
        await using var game = new Game();
        await game.Join(await Package(game, new(Per: Held, Tiers: [2, 5]),
            Enumerable.Range(0, beacons).Select(x => new ScenarioToken("beacon", x, 1)).ToArray()));
        await Place(game, "p1", 1, 0);
        await Place(game, "p2", 9, 0);
        Assert.Equal((expected, 0), Values(await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token), "bonus"));
    }

    [Fact]
    public async Task ConditionIsCheckedForEachSide()
    {
        await using var game = new Game();
        await game.Join(await Package(game, new(4, Held, Condition: new("counter")
            { Ref = "switch", Operator = "gte", Value = JsonSerializer.SerializeToElement(1) }),
            [new("beacon", 1, 1), new("beacon", 9, 1)]));
        await Place(game, "p1", 1, 0);
        await Place(game, "p2", 9, 0);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        Assert.Equal((0, 4), Values(await game.Red.Apply(
            new { type = "tracker.set", trackerId = "switch-p2", value = 1 }, game.Token), "bonus"));
    }

    [Fact]
    public async Task EffectCanSetABonusUntilTheNextRoundEnds()
    {
        await using var game = new Game();
        await game.Join(await Package(game, new(), [new("beacon", 1, 1)], Lease));
        await Place(game, "p1", 1, 0);
        await Place(game, "p2", 9, 0);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var leased = await game.Red.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal((5, 0), Values(leased, "bonus"));
        Assert.Equal((5, 0), Values(await game.Red.Apply(
            new { type = "token.remove", tokenId = leased.Tokens.Single().Id }, game.Token), "bonus"));
        // 轮末先更新再判胜，这一轮没有控制就不再计入。
        await game.Red.Apply(new { type = "tracker.adjust", trackerId = "vp-p1", delta = 34 }, game.Token);
        var ended = await game.Red.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal((0, 0), Values(ended, "bonus"));
        Assert.Null(ended.SkirmishResult);
    }

    [Theory]
    [InlineData("shared")]
    [InlineData("both")]
    [InlineData("neither")]
    [InlineData("anchor")]
    [InlineData("token")]
    public async Task InvalidBonusIsRejected(string invalid)
    {
        await using var game = new Game();
        var bonus = invalid switch
        {
            "both" => new SkirmishBonus(2, Held, [1]),
            "neither" => new SkirmishBonus(0, Held),
            "anchor" => new SkirmishBonus(2, new("adjacent") { ObjectKind = "token" }),
            "token" => new SkirmishBonus(2, Held with { TokenDefIds = ["missing"] }),
            _ => new SkirmishBonus(2, Held)
        };
        var package = await Package(game, bonus, []);
        if (invalid == "shared")
            package = package with { Scenarios = package.Scenarios.Select(s => s.Trackers is null ? s
                : s with { Trackers = [s.Trackers[0] with { PerSeat = false }] }).ToArray() };
        using var http = game.App.CreateClient();
        using var response = await http.PutAsJsonAsync("/api/packages/invalid-bonus", package with { Id = "invalid-bonus" }, Database.Json, game.Token);
        Assert.False(response.IsSuccessStatusCode);
        Assert.Contains("bonus", await response.Content.ReadAsStringAsync(game.Token));
    }

    [Theory]
    [InlineData("""{"type":"score","points":1,"per":{"kind":"region","selector":"NAME","objectKind":"figure"}}""")]
    [InlineData("""{"type":"if","condition":{"type":"regionControlled","ref":"NAME","value":"owner"},"then":[{"type":"score","points":1}]}""")]
    public async Task UnknownRegionIsRejected(string operation)
    {
        await using var game = new Game();
        using var http = game.App.CreateClient();
        foreach (var (region, accepted) in new[] { ("zone.self", true), ("yard", true), ("zone.owner", false) })
        {
            var package = await Package(game, new(), [], $$"""
                {"id":"count","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
                  "mode":"triggered","timing":["round.end"],"operations":[{{operation.Replace("NAME", region)}}]}
                """);
            package = package with { Id = "region-check", Scenarios = package.Scenarios.Select(s => s.Id != "supplies" ? s
                : s with { Regions = [new("yard", "Yard", null, [[4, 1]], null)] }).ToArray() };
            using var response = await http.PutAsJsonAsync("/api/packages/region-check", package, Database.Json, game.Token);
            var text = await response.Content.ReadAsStringAsync(game.Token);
            Assert.True(accepted == response.IsSuccessStatusCode, text);
            if (!accepted)
                Assert.Contains("引用的区域 zone.owner 不存在", text);
        }
    }

    // 附近单体费用总和更高的一方得到开关。多人组按增援费算每枚。
    [Theory]
    [InlineData(8, 2, 1, 0)]
    [InlineData(8, 3, 0, 1)]
    [InlineData(9, 3, 0, 0)]
    public async Task SidesCompareTotalFigureCosts(int cost, int reinforceCost, int red, int blue)
    {
        const string near = """
            "objectKind":"figure","includeSelf":true,"nearToken":{"defIds":["beacon"],"range":1}
            """;
        await using var game = new Game();
        var package = await Package(game, new(), [new("beacon", 4, 1)], $$$"""
            {"id":"operate","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"triggered","timing":["round.end"],"operations":[{"type":"forEachSeat","operations":[
                {"type":"if","condition":{"type":"moreTargets","measure":"figureCost",
                    "target":{"kind":"all","relation":"ally",{{{near}}}},"than":{"kind":"all","relation":"enemy",{{{near}}}}},
                  "then":[{"type":"resource","resourceId":"switch","delta":1,"target":"owner"}]}]}]}
            """);
        await game.Join(package with
        {
            Units = package.Units.Select(u => u.Id == "p1-unit-3" ? u with { Cost = cost }
                : u.Id == "p2-unit-1" ? u with { ReinforceCost = reinforceCost } : u).ToArray()
        });
        await Place(game, "p1", 4, 0);
        var squad = await game.Group("p2", 1);
        foreach (var (id, x) in squad.FigureIds.Select((id, index) => (id, 3 + index)))
            await game.Blue.Apply(new { type = "figure.move", figureId = id, x, y = 2 }, game.Token);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        Assert.Equal((red, blue), Values(await game.Red.Apply(new { type = "round.end" }, game.Token), "switch"));
    }
}

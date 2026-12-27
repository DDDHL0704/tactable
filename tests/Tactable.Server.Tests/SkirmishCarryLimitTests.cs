using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

// 携带时的限制，以及跟着标记控制权走的通行和判胜。
public sealed class SkirmishCarryLimitTests
{
    private const string RoundDamage = """
        {"id":"collapse","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["round.end"],"operations":[{"type":"forEachTarget","limit":64,
            "target":{"kind":"all","objectKind":"figure"},"operations":[{"type":"damage","amount":1}]}]}
        """;

    private static async Task<PackageDef> Package(Game game, SkirmishCarryRule? carry, ScenarioToken[] tokens,
        EdgeDef[]? edges = null, SkirmishTracker[]? trackers = null, params string[] effects)
    {
        var demo = await game.Demo();
        return demo with
        {
            Tokens = [.. demo.Tokens, new("cargo", "货箱", "#808080", null)],
            Maps = demo.Maps.Select(map => map.Id != "yard" ? map : map with { Edges = [.. map.Edges, .. edges ?? []] }).ToArray(),
            Units = demo.Units.Select(unit => unit with { Defense = [] }).ToArray(),
            Scenarios = demo.Scenarios.Select(s => s.Id != "supplies" ? s : s with
            {
                Tokens = tokens, Carry = carry is null ? null : [carry], Trackers = trackers
            }).ToArray(),
            Effects = effects.Select(json => JsonSerializer.Deserialize<EffectDef>(json, Database.Json)!).ToArray()
        };
    }

    private static int Tracker(TableView view, string id) => view.Trackers.Single(t => t.Id == id).Value;

    private static async Task<string> Place(Game game, string owner, int unit, int x, int y)
    {
        var group = await game.Group(owner, unit);
        await (owner == "p1" ? game.Red : game.Blue).Apply(
            new { type = "figure.move", figureId = group.FigureIds[0], x, y }, game.Token);
        return group.FigureIds[0];
    }

    private static async Task<TableView> Activate(Game game, string figureId)
    {
        var ready = await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        return await game.Red.Apply(new { type = "activation.start",
            groupId = ready.Figures.Single(f => f.Id == figureId).GroupId }, game.Token);
    }

    private static Task<TableResult> Try(Game game, TableView view, object operation)
    {
        var fields = JsonSerializer.SerializeToNode(operation)!.AsObject();
        fields["seq"] = view.Seq;
        fields["requestId"] = Guid.NewGuid().ToString("N");
        return game.Red.Do(fields, game.Token);
    }

    private static object Attack(string attacker, string target) =>
        new { type = "attack.declare", attackerFigureId = attacker, target = new { kind = "figure", id = target } };

    [Theory]
    [InlineData(1, false)]
    [InlineData(4, true)]
    public async Task OnlyCarriersOfTheListedSizeCannotAttack(int unit, bool allowed)
    {
        await using var game = new Game();
        var package = await Package(game, new(["cargo"], NoAttackBaseSize: new(1, 1)), [new("cargo", 1, 1)]);
        package.Tokens[^1] = package.Tokens[^1] with { Kind = "objective", AllowVoluntaryDrop = true };
        await game.Join(package);
        var carrier = await Place(game, "p1", unit, 1, 2);
        var target = await Place(game, "p2", 3, 4, 1);
        var started = await Activate(game, carrier);
        var token = started.Tokens[0].Id;
        var picked = await game.Red.Apply(new { type = "token.pickup", figureId = carrier, tokenId = token }, game.Token);

        var attack = await Try(game, picked, Attack(carrier, target));
        Assert.Equal(allowed, attack.Ok);
        if (allowed)
            return;
        Assert.Contains("携带货箱时不能攻击", attack.Error);
        // 放下后立刻恢复。
        var dropped = await game.Red.Apply(new { type = "token.drop", figureId = carrier, tokenId = token }, game.Token);
        Assert.True((await Try(game, dropped, Attack(carrier, target))).Ok);
    }

    [Theory]
    [InlineData(2, 1, true, false)]
    [InlineData(2, 2, true, false)]
    [InlineData(1, 2, true, true)]
    [InlineData(2, 1, false, true)]
    public async Task ImpassableEdgesAndCornersCanSeparateTheToken(int x, int y, bool limited, bool allowed)
    {
        await using var game = new Game();
        await game.Join(await Package(game, new(["cargo"], BlockedByImpassable: limited), [new("cargo", 1, 1)],
            [new("v:2,1", "impassable", false), new("v:2,2", "impassable", false)]));
        var figure = await Place(game, "p1", 3, x, y);
        var started = await Activate(game, figure);
        var result = await Try(game, started, new { type = "token.pickup", figureId = figure, tokenId = started.Tokens[0].Id });
        Assert.Equal(allowed, result.Ok);
        if (!allowed)
            Assert.Contains("不可通行", result.Error);
    }

    [Fact]
    public async Task OpponentWinsOnlyAfterTheTokenIsDropped()
    {
        await using var game = new Game();
        var package = await Package(game, new(["cargo"], DenyOpponentVictory: true), [new("cargo", 1, 1)], effects: RoundDamage);
        package.Tokens[^1] = package.Tokens[^1] with { Kind = "objective", AllowVoluntaryDrop = true };
        await game.Join(package);
        var carrier = await Place(game, "p1", 3, 1, 2);
        var weak = await Place(game, "p1", 4, 0, 5);
        await Place(game, "p2", 3, 11, 5);
        var started = await Activate(game, carrier);
        var token = started.Tokens[0].Id;
        await game.Red.Apply(new { type = "token.pickup", figureId = carrier, tokenId = token }, game.Token);
        var units = (await game.Demo()).Units;
        await game.Red.Apply(new { type = "figure.adjust", figureId = weak, damage = units.Single(u => u.Id == "p1-unit-4").Health - 1 }, game.Token);
        await game.Red.Apply(new { type = "tracker.adjust", trackerId = "vp-p2", delta = 38 }, game.Token);

        // 轮末击败一组后已过 40 分，对方带着标记就不结束，击败分也只记一次。
        var ended = await game.Blue.Apply(new { type = "round.end" }, game.Token);
        Assert.True(ended.Figures.Single(f => f.Id == weak).Defeated);
        Assert.Equal(45, Tracker(ended, "vp-p2"));
        Assert.Null(ended.SkirmishResult);
        Assert.Equal(2, ended.Round);

        Assert.Null((await game.Restart()).SkirmishResult);
        var dropped = await game.Red.Apply(new { type = "token.drop", figureId = carrier, tokenId = token }, game.Token);
        Assert.Equal(("p2", "points"), (dropped.SkirmishResult!.Winner, dropped.SkirmishResult.Reason));
        Assert.Null((await game.Red.Apply(new { type = "undo" }, game.Token)).SkirmishResult);
    }

    [Fact]
    public async Task CarrierSideWinsEvenWithFewerPoints()
    {
        await using var game = new Game();
        await game.Join(await Package(game, new(["cargo"], DenyOpponentVictory: true), [new("cargo", 1, 1)]));
        var carrier = await Place(game, "p1", 3, 1, 2);
        await Place(game, "p2", 3, 11, 5);
        var started = await Activate(game, carrier);
        await game.Red.Apply(new { type = "token.pickup", figureId = carrier, tokenId = started.Tokens[0].Id }, game.Token);
        var ahead = await game.Red.Apply(new { type = "tracker.adjust", trackerId = "vp-p2", delta = 45 }, game.Token);
        Assert.Null(ahead.SkirmishResult);
        var won = await game.Red.Apply(new { type = "tracker.adjust", trackerId = "vp-p1", delta = 40 }, game.Token);
        Assert.Equal("p1", won.SkirmishResult!.Winner);
    }

    [Fact]
    public async Task WallOpensOnlyForTheSideControllingTheToken()
    {
        EdgePassage[] passage = [new() { TrackerId = "passage", MinValue = 1 }];
        await using var game = new Game();
        await game.Join(await Package(game, null, [new("cargo", 1, 1)],
            [.. Enumerable.Range(0, 4).Select(y => new EdgeDef($"v:3,{y}", "wall", false) { PassThrough = passage })],
            [new("passage", "控制台", null, true, 0) { ControlledTokenDefIds = ["cargo"] }]));
        var attacker = await Place(game, "p1", 3, 2, 2);
        var target = await Place(game, "p2", 3, 3, 2);
        var started = await Activate(game, attacker);
        // 自己就在旁边，控制着标记。对方那一份仍是 0。
        Assert.Equal((1, 0), (Tracker(started, "passage-p1"), Tracker(started, "passage-p2")));
        Assert.Equal(1, Tracker(await game.Restart(), "passage-p1"));

        var contested = await game.Blue.Apply(new { type = "figure.move", figureId = target, x = 0, y = 0, manual = true, reason = "调整" }, game.Token);
        Assert.Equal((0, 0), (Tracker(contested, "passage-p1"), Tracker(contested, "passage-p2")));
        var restored = await game.Blue.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(1, Tracker(restored, "passage-p1"));

        // 控制方隔墙也算相邻，能近战。
        var attack = await Try(game, restored, Attack(attacker, target));
        Assert.True(attack.Ok, attack.Error);
    }

    [Fact]
    public async Task WallStaysClosedWithoutControl()
    {
        EdgePassage[] passage = [new() { TrackerId = "passage", MinValue = 1 }];
        await using var game = new Game();
        await game.Join(await Package(game, null, [new("cargo", 9, 8)],
            [.. Enumerable.Range(0, 4).Select(y => new EdgeDef($"v:3,{y}", "wall", false) { PassThrough = passage })],
            [new("passage", "控制台", null, true, 0) { ControlledTokenDefIds = ["cargo"] }]));
        var attacker = await Place(game, "p1", 3, 2, 2);
        var target = await Place(game, "p2", 3, 3, 2);
        await Place(game, "p2", 1, 9, 9);
        var started = await Activate(game, attacker);
        Assert.Equal((0, 1), (Tracker(started, "passage-p1"), Tracker(started, "passage-p2")));
        Assert.False((await Try(game, started, Attack(attacker, target))).Ok);
    }

    [Theory]
    [InlineData(false, 0, "cargo")]
    [InlineData(true, 1, "cargo")]
    [InlineData(true, 0, "missing")]
    public async Task ControlTrackersNeedOneCopyPerSeatAndKnownTokens(bool perSeat, int value, string defId)
    {
        await using var game = new Game();
        var package = await Package(game, null, [], trackers:
            [new("passage", "控制台", null, perSeat, value) { ControlledTokenDefIds = [defId] }]);
        using var http = game.App.CreateClient();
        using var response = await http.PutAsJsonAsync("/api/packages/invalid-tracker", package with { Id = "invalid-tracker" }, game.Token);
        Assert.False(response.IsSuccessStatusCode);
        Assert.Contains("controlledTokenDefIds", await response.Content.ReadAsStringAsync(game.Token));
    }
}

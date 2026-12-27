using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

public sealed class SkirmishTokenOwnerTests
{
    // 归属方每有一座信标得 1 分。
    private const string OwnScore = """
        {"id":"own","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["round.end"],"operations":[
            {"type":"forEachSeat","operations":[{"type":"score","points":1,
              "per":{"kind":"all","objectKind":"token","relation":"ally","tokenDefIds":["beacon"]}}]}]}
        """;

    // 电池被摧毁，动手方按最后一次伤害得分，归属方的对手得 6 分，同格和相邻的棋子各受 1 点伤害。
    private const string Blast = """
        {"id":"blast","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["token.destroyed"],
          "conditions":{"type":"compare","ref":"destroyed.tokenDefId","operator":"eq","value":"battery"},
          "operations":[
            {"type":"forEachSeat","operations":[
              {"type":"if","condition":{"type":"compare","ref":"destroyed.seat","operator":"eq","value":{"ref":"source.seat"}},
                "then":[{"type":"score","points":{"ref":"destroyed.damage"}}]},
              {"type":"if","condition":{"type":"compare","ref":"destroyed.owner","operator":"neq","value":{"ref":"source.seat"}},
                "then":[{"type":"score","points":6}]}]},
            {"type":"forEachTarget","limit":64,"target":{"kind":"range","range":1,"objectKind":"figure","anchor":"destroyed.space"},
              "operations":[{"type":"damage","amount":1}]}]}
        """;

    // 拾取后换成已启用的信标并归拾取方。轮末按归属和携带各算一次分。
    private const string Claim = """
        {"id":"claim","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["interact.after"],
          "conditions":{"type":"hasTargets","target":{"kind":"context","objectKind":"token","selector":"interact.target",
            "tokenDefIds":["beacon"],"carriedBy":"interact.figure"}},
          "operations":[{"type":"changeToken","tokenDefId":"battery","owner":"owner",
            "target":{"kind":"context","objectKind":"token","selector":"interact.target"}}]}
        """;

    private const string CarriedScore = """
        {"id":"carried","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["round.end"],"operations":[
            {"type":"forEachSeat","operations":[
              {"type":"score","points":2,"per":{"kind":"all","objectKind":"token","relation":"ally","tokenDefIds":["battery"]}},
              {"type":"score","points":3,"per":{"kind":"all","objectKind":"token","tokenDefIds":["battery"],"carriedBy":"owner"}}]}]}
        """;

    // 只算旁边没有电池的信标。
    private const string Apart = """
        {"id":"apart","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["round.end"],"operations":[{"type":"forEachSeat","operations":[
            {"type":"score","points":1,"per":{"kind":"all","objectKind":"token","relation":"ally","tokenDefIds":["beacon"],
              "nearToken":{"defIds":["battery"],"range":1,"none":true}}}]}]}
        """;

    // 敌方棋子被击败时，在原地放一枚本方标记，上面记着它的单体费用。
    private const string Capture = """
        {"id":"capture","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["figure.defeated"],"operations":[{"type":"forEachSeat","operations":[
            {"type":"if","condition":{"type":"compare","ref":"defeat.figure.owner","operator":"neq","value":{"ref":"source.seat"}},"then":[
              {"type":"placeToken","tokenDefId":"beacon","owner":"owner","storeAs":"placed",
                "destination":{"kind":"range","range":0,"objectKind":"space","anchor":"defeat.origin"}},
              {"type":"changeMarker","markerId":"cost","label":"费用","delta":{"ref":"defeat.figure.cost"},
                "target":{"kind":"context","objectKind":"token","selector":"placed"}}]}]}]}
        """;

    private const string RoundDamage = """
        {"id":"collapse","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["round.end"],"operations":[{"type":"forEachTarget","limit":64,
            "target":{"kind":"all","objectKind":"figure"},"operations":[{"type":"damage","amount":1}]}]}
        """;

    private static async Task<PackageDef> Package(Game game, ScenarioToken[] tokens, SkirmishCarryRule[]? carry, params string[] effects)
    {
        var demo = await game.Demo();
        var mapId = demo.Scenarios.Single(s => s.Id == "supplies").MapId;
        return demo with
        {
            Tokens = [.. demo.Tokens, new("battery", "电池", "#345678", null) { Attackable = new(5) }],
            Dice = demo.Dice.Select(d => d with
            {
                Faces = Enumerable.Repeat(new DieFace(3, 0, 6, 0, 0, 0, null), 6).ToArray()
            }).ToArray(),
            Units = demo.Units.Select(u => u with { Health = 8, Size = new(1, 1), Figures = 1, Cost = u.Id == "p2-unit-3" ? 9 : 4,
                Attack = u.Attack with { Type = "ranged", Dice = ["strike"], Rerolls = 0 } }).ToArray(),
            Maps = demo.Maps.Select(m => m.Id != mapId ? m : m with
            {
                Terrain = Enumerable.Repeat(new string('.', m.Width), m.Height).ToArray(), Edges = []
            }).ToArray(),
            Scenarios = demo.Scenarios.Select(s => s.Id != "supplies" ? s : s with
            {
                Tokens = tokens, Carry = carry,
                Zones = [new("p1", "甲区", [[0, 0]]), new("p2", "乙区", [[11, 9]])]
            }).ToArray(),
            Effects = effects.Select(json => JsonSerializer.Deserialize<EffectDef>(json, Database.Json)!).ToArray()
        };
    }

    private static int Points(TableView view, string seat) => view.Trackers.Single(t => t.Id == $"vp-{seat}").Value;

    private static async Task<GroupView> Place(Game game, string owner, int unit, int x, int y)
    {
        var group = await game.Group(owner, unit);
        await (owner == "p1" ? game.Red : game.Blue).Apply(
            new { type = "figure.move", figureId = group.FigureIds[0], x, y }, game.Token);
        return group;
    }

    private static async Task<TableResult> TryPickUp(TableSession player, Game game, TableView view, string figureId, string tokenId) =>
        await player.Do(new { type = "token.pickup", figureId, tokenId, seq = view.Seq, requestId = Guid.NewGuid().ToString("N") }, game.Token);

    [Theory]
    [InlineData("p1")]
    [InlineData("p2")]
    public async Task TokensBelongToWhoeverChoseTheirZone(string zone)
    {
        await using var game = new Game();
        await game.JoinStandard(await Package(game, [new("beacon", 1, 1) { Zone = "p1" }, new("beacon", 2, 1) { Zone = "p1" },
            new("beacon", 5, 5) { Zone = "p2" }, new("beacon", 6, 6)], null, OwnScore));
        await game.Group("p1", 3);
        await game.Group("p2", 3);
        await game.Decks();
        await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        var initial = await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token);
        var choosing = await game.Pending(game.Blue, await game.Choose(game.Red, initial, "p2"));
        var first = await game.Choose(game.Blue, choosing, zone);
        var placed = await game.Choose(game.Blue, first, zone == "p1" ? "0,0" : "11,9");
        await game.Choose(game.Red, await game.Pending(game.Red, placed), zone == "p1" ? "11,9" : "0,0");
        await game.Restart();
        // 没写部署区的那座不属于任何人。
        var view = await game.Blue.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal(zone == "p1" ? (1, 2) : (2, 1), (Points(view, "p1"), Points(view, "p2")));
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("opponent")]
    public async Task PickupCanBeLimitedToOneSidesTokens(string side)
    {
        await using var game = new Game();
        await game.Join(await Package(game, [new("beacon", 1, 1) { Zone = "p1" }, new("beacon", 2, 1) { Zone = "p2" }],
            [new(["beacon"], TokenOwner: side)]));
        var red = await Place(game, "p1", 3, 1, 2);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var started = await game.Red.Apply(new { type = "activation.start", groupId = red.Id }, game.Token);
        var refused = await TryPickUp(game.Red, game, started, red.FigureIds[0],
            started.Tokens.Single(t => t.Owner == (side == "owner" ? "p2" : "p1")).Id);
        Assert.False(refused.Ok);
        Assert.Contains(side == "owner" ? "属于本方" : "属于对方", refused.Error);
        Assert.True((await TryPickUp(game.Red, game, started, red.FigureIds[0],
            started.Tokens.Single(t => t.Owner == (side == "owner" ? "p1" : "p2")).Id)).Ok);
    }

    [Fact]
    public async Task DestroyedTokenReportsOwnerAttackerAndCell()
    {
        await using var game = new Game();
        await game.Join(await Package(game, [new("battery", 4, 1) { Zone = "p2", Attackable = JsonSerializer.SerializeToElement(new { health = 2 }) }], null, Blast));
        var red = await Place(game, "p1", 3, 1, 1);
        var blue = await Place(game, "p2", 3, 5, 1);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var started = await game.Red.Apply(new { type = "activation.start", groupId = red.Id }, game.Token);
        var token = started.Tokens.Single();
        await game.Restart();
        var result = await game.Red.Apply(new { type = "attack.declare", attackerFigureId = red.FigureIds[0],
            target = new { kind = "token", id = token.Id } }, game.Token);

        // 这一击 3 点，电池只有 2 点生命，按 2 点算。
        Assert.Empty(result.Tokens);
        Assert.Equal((8, 0), (Points(result, "p1"), Points(result, "p2")));
        Assert.Equal(1, result.Figures.Single(f => f.Id == blue.FigureIds[0]).Damage);
        Assert.Equal(0, result.Figures.Single(f => f.Id == red.FigureIds[0]).Damage);

        var undone = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(0, undone.Tokens.Single().Damage);
        Assert.Equal((0, 0), (Points(undone, "p1"), Points(undone, "p2")));
    }

    [Fact]
    public async Task PickedUpTokenChangesSideAndCannotBeAttackedWhileCarried()
    {
        await using var game = new Game();
        await game.Join(await Package(game, [new("beacon", 1, 1)], [new(["beacon", "battery"])], Claim, CarriedScore));
        var red = await Place(game, "p1", 3, 1, 2);
        var blue = await Place(game, "p2", 3, 4, 1);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var started = await game.Red.Apply(new { type = "activation.start", groupId = red.Id }, game.Token);
        Assert.True((await TryPickUp(game.Red, game, started, red.FigureIds[0], started.Tokens.Single().Id)).Ok);
        var picked = await game.Red.View(v => v.Seq > started.Seq, game.Token);
        var token = picked.Tokens.Single();
        Assert.Equal(("battery", "p1", red.FigureIds[0]), (token.DefId, token.Owner, token.CarrierFigureId));
        Assert.Equal(5, token.Health);

        await game.Red.Apply(new { type = "activation.end" }, game.Token);
        var turn = await game.Blue.Apply(new { type = "activation.start", groupId = blue.Id }, game.Token);
        var refused = await game.Blue.Do(new { type = "attack.declare", attackerFigureId = blue.FigureIds[0],
            target = new { kind = "token", id = token.Id }, seq = turn.Seq, requestId = Guid.NewGuid().ToString("N") }, game.Token);
        Assert.False(refused.Ok);
        Assert.Contains("携带", refused.Error);

        var ended = await game.Blue.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal((5, 0), (Points(ended, "p1"), Points(ended, "p2")));
    }

    [Fact]
    public async Task AttackableTokenCanBeCarriedUnderTheRule()
    {
        await using var game = new Game();
        await game.Join(await Package(game, [new("battery", 1, 1)], [new(["battery"])]));
        var red = await Place(game, "p1", 3, 1, 2);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var started = await game.Red.Apply(new { type = "activation.start", groupId = red.Id }, game.Token);
        var picked = await game.Red.Apply(new { type = "token.pickup", figureId = red.FigureIds[0],
            tokenId = started.Tokens.Single().Id }, game.Token);
        Assert.Equal((red.FigureIds[0], 5), (picked.Tokens.Single().CarrierFigureId, picked.Tokens.Single().Health));
    }

    [Fact]
    public async Task UncarriedFilterExcludesTokensHeldByEitherSide()
    {
        const string score = """
            {"id":"ground","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"triggered","timing":["round.end"],"operations":[{"type":"forEachSeat","operations":[
                {"type":"score","points":1,"per":{"kind":"all","objectKind":"token","tokenDefIds":["battery"],
                  "carriedBy":"none"}}]}]}
            """;
        await using var game = new Game();
        await game.Join(await Package(game, [new("battery", 1, 1), new("battery", 3, 1)], [new(["battery"])], score));
        var red = await Place(game, "p1", 3, 1, 2);
        await Place(game, "p2", 3, 4, 1);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var started = await game.Red.Apply(new { type = "activation.start", groupId = red.Id }, game.Token);
        await game.Red.Apply(new { type = "token.pickup", figureId = red.FigureIds[0],
            tokenId = started.Tokens.Single(token => token.X == 1).Id }, game.Token);
        await game.Red.Apply(new { type = "activation.end" }, game.Token);
        var ended = await game.Blue.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal((1, 1), (Points(ended, "p1"), Points(ended, "p2")));
    }

    [Fact]
    public async Task TokensCanBeFilteredByNearbyTokens()
    {
        await using var game = new Game();
        await game.Join(await Package(game, [new("beacon", 1, 1) { Zone = "p1" }, new("beacon", 5, 5) { Zone = "p1" },
            new("battery", 2, 2)], null, Apart));
        await Place(game, "p1", 3, 0, 0);
        await Place(game, "p2", 3, 9, 9);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        Assert.Equal(1, Points(await game.Red.Apply(new { type = "round.end" }, game.Token), "p1"));
    }

    [Fact]
    public async Task PlacedTokenRemembersOwnerAndDefeatedFiguresCost()
    {
        await using var game = new Game();
        await game.Join(await Package(game, [], null, Capture, RoundDamage));
        var blue = await Place(game, "p2", 3, 3, 3);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        await game.Blue.Apply(new { type = "figure.adjust", figureId = blue.FigureIds[0], damage = 7 }, game.Token);
        var ended = await game.Blue.Apply(new { type = "round.end" }, game.Token);
        var token = Assert.Single(ended.Tokens);
        Assert.Equal(("p1", 3, 3), (token.Owner, token.X, token.Y));
        Assert.Equal(9, Assert.Single(token.Markers!).Count);

        var undone = await game.Blue.Apply(new { type = "undo" }, game.Token);
        Assert.Empty(undone.Tokens);
    }

    [Fact]
    public async Task TokenZoneNeedsBothDeploymentZones()
    {
        await using var game = new Game();
        var package = await Package(game, [new("beacon", 1, 1) { Zone = "north" }], null);
        using var http = game.App.CreateClient();
        using var response = await http.PutAsJsonAsync("/api/packages/invalid-zone", package with { Id = "invalid-zone" }, game.Token);
        Assert.False(response.IsSuccessStatusCode);
        Assert.Contains("zone", await response.Content.ReadAsStringAsync(game.Token));
    }
}

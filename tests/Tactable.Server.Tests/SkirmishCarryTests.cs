using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

public sealed class SkirmishCarryTests
{
    // 带着货箱走到信标旁边时，可以弃掉货箱得 10 分。
    private const string Deliver = """
        {"id":"deliver","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["figure.enterSpace"],
          "conditions":{"type":"all","all":[
            {"type":"hasTargets","target":{"kind":"context","objectKind":"figure","selector":"movement.figure",
              "carrying":{"tokenDefIds":["cargo"]}}},
            {"type":"hasTargets","target":{"kind":"adjacent","objectKind":"token","tokenDefIds":["beacon"],"anchor":"movement.figure"}}]},
          "operations":[
            {"type":"choose","choiceId":"unload","required":false,"prompt":"是否弃掉货箱",
              "source":[{"id":"deliver","label":"弃掉货箱，获得 10 分"}]},
            {"type":"if","condition":{"type":"compare","ref":"choice.unload","operator":"eq","value":"deliver"},"then":[
              {"type":"discardCarried","tokenDefIds":["cargo"],
                "target":{"kind":"context","objectKind":"figure","selector":"movement.figure"}},
              {"type":"score","points":10}]}]}
        """;

    private const string DefeatScore = """
        {"id":"defeat","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["figure.defeated"],
          "conditions":{"type":"compare","ref":"defeat.carried.cargo","operator":"gte","value":1},
          "operations":[{"type":"forEachSeat","operations":[{"type":"if","condition":{"type":"any","any":[
              {"type":"compare","seat":"p1","ref":"defeat.figure.owner","operator":"eq","value":"p2"},
              {"type":"compare","seat":"p2","ref":"defeat.figure.owner","operator":"eq","value":"p1"}]},
            "then":[{"type":"score","points":4}]}]}]}
        """;

    private const string RoundDamage = """
        {"id":"collapse","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["round.end"],"operations":[{"type":"forEachTarget","limit":64,
            "target":{"kind":"all","objectKind":"figure"},"operations":[{"type":"damage","amount":1}]}]}
        """;

    // 轮末，控制货箱的一方可以让旁边一枚棋子拾取它。
    private const string RoundPickup = """
        {"id":"claim","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["round.end"],"operations":[
            {"type":"forEachSeat","operations":[{"type":"forEachTarget","limit":16,
              "target":{"kind":"all","objectKind":"token","tokenDefIds":["cargo"],"controlledBy":"owner"},
              "operations":[{"type":"pickUpToken","token":"iteration.target","optional":true,
                "target":{"kind":"playerChoice","objectKind":"figure","relation":"ally","anchor":"iteration.target","range":1}}]}]}]}
        """;

    // 轮末弃掉带着的全部货箱，每个 4 分。
    private const string Unload = """
        {"id":"unload","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["round.end"],"operations":[
            {"type":"forEachSeat","operations":[{"type":"forEachTarget","limit":64,
              "target":{"kind":"all","objectKind":"figure","relation":"ally","includeSelf":true,"carrying":{"tokenDefIds":["cargo"],"minCount":2}},
              "operations":[
                {"type":"discardCarried","tokenDefIds":["cargo"],"count":"all","storeAs":"unloaded"},
                {"type":"score","points":{"ref":"unloaded","multiplier":4}}]}]}]}
        """;

    private static async Task<PackageDef> Package(Game game, SkirmishCarryRule carry, ScenarioToken[] tokens, params string[] effects)
    {
        var demo = await game.Demo();
        return demo with
        {
            Tokens = [.. demo.Tokens, new("cargo", "货箱", "#808080", null)],
            Scenarios = demo.Scenarios.Select(s => s.Id != "supplies" ? s : s with { Tokens = tokens, Carry = [carry] }).ToArray(),
            Effects = effects.Select(json => JsonSerializer.Deserialize<EffectDef>(json, Database.Json)!).ToArray()
        };
    }

    private static SkirmishCarryRule Cargo(int? limit = 1, int speed = 0, int health = 0, UnitSize? size = null, bool interact = true) =>
        new(["cargo"], limit, speed, health, size, interact);

    private static int Points(TableView view, string seat) => view.Trackers.Single(t => t.Id == $"vp-{seat}").Value;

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

    // 每件都减速，拾取当时还失去移动点，不够就扣到 0。
    [Theory]
    [InlineData(2, 2)]
    [InlineData(9, 9)]
    public async Task HeavyCargoStacksAndCostsMovement(int loss, int lost)
    {
        await using var game = new Game();
        await game.Join(await Package(game, Cargo(limit: null, speed: -2) with { Stack = true, MovementLoss = loss },
            [new("cargo", 1, 1), new("cargo", 2, 1)]));
        var figure = await Place(game, "p1", 3, 1, 2);
        var started = await Activate(game, figure);
        var speed = started.Figures.Single(f => f.Id == figure).Speed;
        await game.Red.Apply(new { type = "token.pickup", figureId = figure, tokenId = started.Tokens[0].Id }, game.Token);
        var moving = await game.Red.Apply(new { type = "action.move" }, game.Token);
        Assert.Equal(speed - 2, moving.Action.MovementPoints);
        await game.Red.Apply(new { type = "undo" }, game.Token);
        await game.Red.Apply(new { type = "undo" }, game.Token);

        moving = await game.Red.Apply(new { type = "action.move" }, game.Token);
        Assert.Equal(speed, moving.Action.MovementPoints);
        var picked = await game.Red.Apply(new { type = "token.pickup", figureId = figure, tokenId = started.Tokens[1].Id }, game.Token);
        Assert.Equal(speed - Math.Min(lost, speed!.Value), picked.Action.MovementPoints);
        Assert.Contains(picked.Log, entry => entry.Text.Contains($"失去 {Math.Min(lost, speed.Value)} 点移动"));
        var undone = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal((speed, speed), ((int?)undone.Action.MovementPoints, undone.Figures.Single(f => f.Id == figure).Speed));
    }

    [Fact]
    public async Task TwoHeavyItemsSlowTwice()
    {
        await using var game = new Game();
        await game.Join(await Package(game, Cargo(limit: null, speed: -2) with { Stack = true }, [new("cargo", 1, 1), new("cargo", 2, 1)]));
        var figure = await Place(game, "p1", 3, 1, 2);
        var view = await Activate(game, figure);
        var speed = view.Figures.Single(f => f.Id == figure).Speed!.Value;
        foreach (var token in view.Tokens)
            view = await game.Red.Apply(new { type = "token.pickup", figureId = figure, tokenId = token.Id }, game.Token);
        Assert.Equal(Math.Max(0, speed - 4), view.Figures.Single(f => f.Id == figure).Speed);
        Assert.Equal(Math.Max(0, speed - 4), (await game.Restart()).Figures.Single(f => f.Id == figure).Speed);
    }

    [Fact]
    public async Task CarriersFollowTheLimitAndSlowDown()
    {
        await using var game = new Game();
        await game.Join(await Package(game, Cargo(speed: -1), [new("cargo", 1, 1), new("cargo", 2, 1)]));
        var figure = await Place(game, "p1", 3, 1, 2);
        var started = await Activate(game, figure);
        var speed = started.Figures.Single(f => f.Id == figure).Speed;
        var tokens = started.Tokens.OrderBy(t => t.X).ToArray();

        var picked = await game.Red.Apply(new { type = "token.pickup", figureId = figure, tokenId = tokens[0].Id }, game.Token);
        Assert.Equal(figure, picked.Tokens.Single(t => t.Id == tokens[0].Id).CarrierFigureId);
        Assert.All(picked.Tokens, token => Assert.Equal("objective", token.Kind));
        Assert.Equal(started.Activation!.ActionsLeft - 1, picked.Activation!.ActionsLeft);
        Assert.Equal(speed - 1, picked.Figures.Single(f => f.Id == figure).Speed);

        // 已带一个，第二个既不列为互动目标，也不能直接提交。
        var refused = await game.Red.Do(new { type = "token.pickup", figureId = figure, tokenId = tokens[1].Id, seq = picked.Seq,
            requestId = Guid.NewGuid().ToString("N") }, game.Token);
        Assert.False(refused.Ok);
        Assert.Contains("最多携带 1 个", refused.Error);

        var undone = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Null(undone.Tokens.Single(t => t.Id == tokens[0].Id).CarrierFigureId);
        Assert.Equal(speed, undone.Figures.Single(f => f.Id == figure).Speed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SizeAndTaskOnlyRulesBlockPickup(bool bySize)
    {
        await using var game = new Game();
        await game.Join(await Package(game, bySize ? Cargo(size: new(1, 1)) : Cargo(interact: false), [new("cargo", 1, 1)]));
        var figure = await Place(game, "p1", bySize ? 4 : 3, 1, 2);
        var started = await Activate(game, figure);
        var refused = await game.Red.Do(new { type = "token.pickup", figureId = figure, tokenId = started.Tokens[0].Id, seq = started.Seq,
            requestId = Guid.NewGuid().ToString("N") }, game.Token);
        Assert.False(refused.Ok);
        Assert.Contains(bySize ? "体型" : "不能通过互动拾取", refused.Error);
    }

    [Fact]
    public async Task HealthBonusEndsWhenTheTokenIsDropped()
    {
        await using var game = new Game();
        var package = await Package(game, Cargo(health: 6), [new("cargo", 1, 1)], DefeatScore, RoundDamage);
        package.Tokens[^1] = package.Tokens[^1] with { Kind = "objective", AllowVoluntaryDrop = true };
        await game.Join(package);
        var figure = await Place(game, "p1", 3, 1, 2);
        var started = await Activate(game, figure);
        var tokenId = started.Tokens[0].Id;
        var before = started.Figures.Single(f => f.Id == figure);
        var printed = before.Health ?? (await game.Demo()).Units.Single(u => u.Id == before.UnitDefId).Health;

        var picked = await game.Red.Apply(new { type = "token.pickup", figureId = figure, tokenId }, game.Token);
        Assert.Equal(printed + 6, picked.Figures.Single(f => f.Id == figure).Health);

        // 伤害超过原生命仍活着。放下后加成没了，按伤害击败，这时已不带着标记，对方不额外得分。
        await game.Red.Apply(new { type = "figure.adjust", figureId = figure, damage = printed + 1 }, game.Token);
        var dropped = await game.Red.Apply(new { type = "token.drop", figureId = figure, tokenId }, game.Token);
        Assert.True(dropped.Figures.Single(f => f.Id == figure).Defeated);

        await game.Restart();
        var undone = await game.Red.Apply(new { type = "undo" }, game.Token);
        var restored = undone.Figures.Single(f => f.Id == figure);
        Assert.False(restored.Defeated);
        Assert.Equal(printed + 6, restored.Health);
        Assert.Equal(figure, undone.Tokens.Single().CarrierFigureId);

        // 带着标记被击败，标记掉在原地，对方在击败分之外多得 4 分。
        await game.Red.Apply(new { type = "figure.adjust", figureId = figure, damage = printed + 5 }, game.Token);
        var defeated = await game.Red.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal(Points(dropped, "p2") + 4, Points(defeated, "p2"));
        var fallen = Assert.Single(defeated.Tokens);
        Assert.Null(fallen.CarrierFigureId);
        Assert.Equal((1, 2), (fallen.X, fallen.Y));
    }

    [Fact]
    public async Task DeliveringNextToTheBeaconIsOptional()
    {
        await using var game = new Game();
        await game.Join(await Package(game, Cargo(), [new("cargo", 1, 1), new("beacon", 4, 2)], Deliver));
        var figure = await Place(game, "p1", 3, 1, 2);
        var started = await Activate(game, figure);
        await game.Red.Apply(new { type = "token.pickup", figureId = figure,
            tokenId = started.Tokens.Single(t => t.DefId == "cargo").Id }, game.Token);
        var drop = await game.Red.Do(new { type = "token.drop", figureId = figure,
            tokenId = started.Tokens.Single(t => t.DefId == "cargo").Id }, game.Token);
        Assert.False(drop.Ok);
        Assert.Equal("该任务标记不能主动放下", drop.Error);
        await game.Red.Apply(new { type = "action.move" }, game.Token);
        var moved = await game.Red.Apply(new { type = "figure.move", figureId = figure, x = 3, y = 2,
            path = new[] { new { x = 2, y = 2 }, new { x = 3, y = 2 } } }, game.Token);

        Assert.NotNull(moved.Action.Choice?.Options);
        var other = await game.Blue.View(v => v.Seq == moved.Seq, game.Token);
        Assert.Null(other.Action.Choice?.Options);

        await game.Restart();
        var asked = await game.Red.View(v => v.Action.Choice?.Options is not null, game.Token);
        var done = await game.Choose(game.Red, asked, "deliver");
        Assert.Equal(10, Points(done, "p1"));
        Assert.DoesNotContain(done.Tokens, t => t.DefId == "cargo");

        var undone = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(0, Points(undone, "p1"));
        Assert.Equal(figure, undone.Tokens.Single(t => t.DefId == "cargo").CarrierFigureId);
    }

    [Fact]
    public async Task ControllerLetsAnAdjacentFigurePickUpAtRoundEnd()
    {
        await using var game = new Game();
        await game.Join(await Package(game, Cargo(interact: false), [new("cargo", 1, 1), new("cargo", 2, 1)], RoundPickup));
        var first = await Place(game, "p1", 3, 1, 2);
        var second = await Place(game, "p1", 2, 2, 2);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);

        var asked = await game.Pending(game.Red, await game.Blue.Apply(new { type = "round.end" }, game.Token));
        asked = await game.Choose(game.Red, asked, first);
        // 第一枚棋子已到上限，第二个货箱只能给另一枚。
        Assert.DoesNotContain(asked.Action.Choice!.Options!, option => option.Id == first);
        var done = await game.Choose(game.Red, asked, second);
        Assert.Equal(new[] { first, second }.Order(), done.Tokens.Select(t => t.CarrierFigureId).Order());
    }

    [Fact]
    public async Task UnloadingScoresForEachCarriedToken()
    {
        await using var game = new Game();
        await game.Join(await Package(game, Cargo(limit: null), [new("cargo", 1, 1), new("cargo", 2, 1)], Unload));
        var figure = await Place(game, "p1", 3, 1, 2);
        var started = await Activate(game, figure);
        foreach (var token in started.Tokens)
            await game.Red.Apply(new { type = "token.pickup", figureId = figure, tokenId = token.Id }, game.Token);
        var ended = await game.Blue.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal(8, Points(ended, "p1"));
        Assert.Empty(ended.Tokens);
    }

    [Theory]
    [InlineData(0, "cargo")]
    [InlineData(1, "missing")]
    public async Task InvalidCarryRulesAreRejected(int limit, string tokenDefId)
    {
        await using var game = new Game();
        var package = await Package(game, new([tokenDefId], limit), [new("cargo", 1, 1)]);
        using var http = game.App.CreateClient();
        using var response = await http.PutAsJsonAsync("/api/packages/invalid-carry", package with { Id = "invalid-carry" }, game.Token);
        Assert.False(response.IsSuccessStatusCode);
        Assert.Contains("carry", await response.Content.ReadAsStringAsync(game.Token));
    }
}

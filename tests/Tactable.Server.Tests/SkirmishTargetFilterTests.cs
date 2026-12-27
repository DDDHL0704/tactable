using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

public sealed class SkirmishTargetFilterTests
{
    // 每个信标由控制方选视线内一枚敌方棋子。双方都选完后，被选中的棋子各受 2 点伤害。
    private const string CollectThenDamage = """
        [{"id":"crossfire","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["round.end"],"operations":[
            {"type":"forEachSeat","operations":[
              {"type":"forEachTarget","limit":8,
                "target":{"kind":"all","objectKind":"token","tokenDefIds":["beacon"],"controlledBy":"owner"},
                "operations":[
                  {"type":"choose","choiceId":"mark","prompt":"选择视线内的敌方棋子","required":true,
                    "source":{"kind":"playerChoice","objectKind":"figure","relation":"enemy",
                      "anchor":"iteration.target","lineOfSight":true}},
                  {"type":"collectTargets","storeAs":"marked",
                    "target":{"kind":"context","objectKind":"figure","selector":"choice.mark"}}]}]},
            {"type":"forEachTarget","limit":32,
              "target":{"kind":"context","objectKind":"figure","selector":"marked"},
              "operations":[{"type":"damage","amount":2}]}]}]
        """;

    // 进入困难地形不加移动点。没有机动的棋子每轮首次进入时受 1 点疲劳。
    private const string RoughGround = """
        [{"id":"free-steps","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "logZh":"本回合，双方所有棋子进入困难地形时免付额外移动点。",
          "mode":"triggered","timing":["skirmish.setupComplete","round.start","deploy.after"],"operations":[
            {"type":"forEachTarget","limit":64,"target":{"kind":"all","objectKind":"figure"},
              "operations":[{"type":"ignoreMovementCost","cost":"difficultTerrain","duration":{"type":"round"}}]}]},
         {"id":"rough-ground","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["figure.enterSpace"],
          "conditions":{"type":"all","all":[
            {"type":"compare","ref":"movement.figure.mobile","operator":"eq","value":false},
            {"type":"hasTargets","target":{"kind":"context","objectKind":"space",
              "selector":"movement.enteredSpaces","terrain":"~"}}]},
          "operations":[{"type":"markOnce","key":"rough-ground","scope":"round","per":"effect","limit":1,
            "targetRef":"movement.figure","onSuccess":[
              {"type":"strain","amount":1,"target":{"kind":"context","objectKind":"figure","selector":"movement.figure"}}]}]}]
        """;

    // 目标在信标 2 格内、攻击者不在同一个信标 2 格内时，减 1 点涌动。
    private const string Shielded = """
        [{"id":"shielded","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["attack.roll"],
          "conditions":{"type":"hasTargets","target":{"kind":"range","objectKind":"token","tokenDefIds":["beacon"],
            "anchor":"attack.target","range":2,"awayFrom":{"ref":"attack.attacker","range":2}}},
          "operations":[{"type":"modifyRoll","roll":"current","field":"surge","delta":-1}]}]
        """;

    private static async Task<PackageDef> Package(Game game, string effects, params ScenarioToken[] tokens)
    {
        var demo = await game.Demo();
        return demo with
        {
            Scenarios = demo.Scenarios.Select(s => s.Id != "supplies" ? s : s with { Tokens = tokens }).ToArray(),
            Effects = JsonSerializer.Deserialize<EffectDef[]>(effects, Database.Json)!
        };
    }

    private static async Task<string> Place(Game game, string owner, int x, int y)
    {
        var figure = (await game.Group(owner, 3)).FigureIds.Single();
        await (owner == "p1" ? game.Red : game.Blue).Apply(new { type = "figure.move", figureId = figure, x, y }, game.Token);
        return figure;
    }

    private static int Damage(TableView view, string figure) => view.Figures.Single(f => f.Id == figure).Damage;

    [Fact]
    public async Task CollectedTargetsAreMergedAcrossSeatsAndResolvedOnce()
    {
        await using var game = new Game();
        await game.Join(await Package(game, CollectThenDamage, new("beacon", 1, 0), new("beacon", 2, 0), new("beacon", 6, 0)));
        // 红方同时控制左边两个信标，蓝方控制右边一个。
        var red = await Place(game, "p1", 1, 0);
        var blue = await Place(game, "p2", 6, 0);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);

        var view = await game.Red.Apply(new { type = "round.end" }, game.Token);
        view = await game.Choose(game.Red, view, blue);
        view = await game.Choose(game.Red, view, blue);
        Assert.Null(view.Action.Choice?.Options);
        Assert.Equal(0, Damage(view, blue));
        // 轮到第二方时重启，第一方收进名单的棋子不能丢。
        var restored = await game.Restart();
        var done = await game.Choose(game.Blue, restored, red);
        Assert.Equal(2, Damage(done, blue));
        Assert.Equal(2, Damage(done, red));
        Assert.Equal(2, done.Round);

        var undone = await game.Blue.Apply(new { type = "undo" }, game.Token);
        Assert.All(undone.Figures, figure => Assert.Equal(0, figure.Damage));
        Assert.Equal(1, undone.Round);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RoughGroundHurtsOncePerRoundWithoutExtraMovement(bool mobile)
    {
        await using var game = new Game();
        var package = await Package(game, RoughGround);
        if (mobile)
            package = package with
            {
                Effects = [.. package.Effects!, JsonSerializer.Deserialize<EffectDef>("""
                    {"id":"hover","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-3"},
                     "mode":"triggered","timing":["activation.start"],"operations":[
                       {"type":"grantMobile","groupRef":"activation.groupId","duration":{"type":"activation"}}]}
                    """, Database.Json)!]
            };
        await game.Join(package);
        var figureId = await Place(game, "p1", 3, 1);
        var ready = await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        Assert.Single(ready.Log, entry => entry.Text == "本回合，双方所有棋子进入困难地形时免付额外移动点。");
        await game.Red.Apply(new { type = "activation.start", groupId = ready.Figures.Single(f => f.Id == figureId).GroupId }, game.Token);
        await game.Red.Apply(new { type = "action.move" }, game.Token);
        // 前两步都进困难地形。速度 3 正好走完三步，说明没有多花移动点。
        var moved = await game.Red.Apply(new { type = "figure.move", figureId, x = 5, y = 2,
            path = new[] { new { x = 4, y = 1 }, new { x = 4, y = 2 }, new { x = 5, y = 2 } } }, game.Token);
        Assert.Equal(5, moved.Figures.Single(f => f.Id == figureId).X);
        Assert.Equal(mobile ? 0 : 1, Damage(moved, figureId));
        Assert.DoesNotContain(moved.Log, entry => entry.Text.EndsWith("「任务」生效。"));

        var undone = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(0, Damage(undone, figureId));
        Assert.Equal(3, undone.Figures.Single(f => f.Id == figureId).X);
    }

    [Theory]
    [InlineData(1, 4, 1)] // 信标离目标 1 格、离攻击者 3 格
    [InlineData(1, 3, 2)] // 双方都在 2 格内
    [InlineData(1, 8, 2)] // 目标不在 2 格内
    public async Task AttackIntoShieldLosesSurgeUnlessAttackerIsAlsoInside(int attackerX, int beaconX, int surges)
    {
        await using var game = new Game();
        var package = await Package(game, Shielded, new ScenarioToken("beacon", beaconX, 0));
        await game.Join(package with
        {
            Dice = package.Dice.Select(d => d with
            {
                Faces = Enumerable.Repeat(new DieFace(0, d.Pool == "attack" ? 2 : 0, 9, 0, 0, 0, null), 6).ToArray()
            }).ToArray(),
            Units = package.Units.Select(u => u with { Attack = u.Attack with { Type = "ranged", Dice = ["strike"], Rerolls = 0 } }).ToArray()
        });
        var attacker = await Place(game, "p1", attackerX, 0);
        var target = await Place(game, "p2", 5, 0);
        var ready = await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        await game.Red.Apply(new { type = "activation.start", groupId = ready.Figures.Single(f => f.Id == attacker).GroupId }, game.Token);
        var result = await game.Red.Apply(new { type = "attack.declare", attackerFigureId = attacker,
            target = new { kind = "figure", id = target } }, game.Token);
        Assert.Equal(surges, result.Rolls[^1].Tally!.Surge);
    }

    [Theory]
    [InlineData("""{"type":"collectTargets","storeAs":"hit","target":{"kind":"playerChoice","objectKind":"figure"}}""", "收下全部")]
    [InlineData("""{"type":"collectTargets","target":{"kind":"all","objectKind":"figure"}}""", "storeAs")]
    [InlineData("""{"type":"collectTargets","storeAs":"hit","target":{"kind":"all","objectKind":"figure","awayFrom":{"ref":"","range":2}}}""", "awayFrom")]
    [InlineData("""{"type":"collectTargets","storeAs":"hit","target":{"kind":"all","objectKind":"figure","terrain":"~"}}""", "terrain")]
    public async Task InvalidConfigurationIsRejected(string operation, string expected)
    {
        await using var game = new Game();
        var package = await Package(game, $$$"""
            [{"id":"mission","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"triggered","timing":["round.end"],"operations":[{{{operation}}}]}]
            """);
        using var http = game.App.CreateClient();
        using var response = await http.PutAsJsonAsync("/api/packages/invalid-filter", package with { Id = "invalid-filter" }, game.Token);
        Assert.False(response.IsSuccessStatusCode);
        Assert.Contains(expected, await response.Content.ReadAsStringAsync(game.Token));
    }
}

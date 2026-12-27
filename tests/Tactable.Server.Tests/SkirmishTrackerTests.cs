using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

public sealed class SkirmishTrackerTests
{
    private static readonly SkirmishTracker Favor = new("favor", "Favor", "人情", true, 1);
    private static readonly SkirmishTracker Fog = new("fog", "Fog", "浓雾", false, 2);

    // 激活期间可把一枚人情交给对方，换 2 移动点。
    private const string Give = """
        {"id":"give","schemaVersion":1,"nameZh":"欠个人情",
          "source":{"kind":"scenario","ref":"supplies","activationActor":true},
          "mode":"activated","timing":["effect.activate"],"cost":{"type":"favor","amount":1},
          "operations":[{"type":"resource","resourceId":"favor","delta":1,"target":"opponent"},
            {"type":"extraMovement","points":2,"target":{"kind":"self"}}]}
        """;

    // 浓雾有几枚，攻击精度就减几。每轮末散去一枚。
    private const string Mist = """
        {"id":"mist","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["attack.roll"],"operations":[
            {"type":"modifyRoll","roll":"current","field":"accuracy","delta":{"ref":"fog","multiplier":-1}}]}
        """;

    private const string Clear = """
        {"id":"clear","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["round.end"],"conditions":{"type":"counter","ref":"fog","operator":"gte","value":1},
          "operations":[{"type":"resource","resourceId":"fog","delta":-1,"target":"owner"}]}
        """;

    private static async Task<PackageDef> Package(Game game, SkirmishTracker[] trackers, params string[] effects)
    {
        var demo = await game.Demo();
        return demo with
        {
            Scenarios = demo.Scenarios.Select(s => s.Id == "supplies" ? s with { Tokens = [], Trackers = trackers } : s).ToArray(),
            Dice = demo.Dice.Select(d => d with
            {
                Faces = Enumerable.Repeat(new DieFace(0, 0, d.Pool == "attack" ? 9 : 0, 0, 0, 0, null), 6).ToArray()
            }).ToArray(),
            Units = demo.Units.Select(u => u with { Attack = u.Attack with { Type = "ranged", Dice = ["strike"], Rerolls = 0 } }).ToArray(),
            Effects = effects.Select(json => JsonSerializer.Deserialize<EffectDef>(json, Database.Json)!).ToArray()
        };
    }

    private static int Value(TableView view, string id) => view.Trackers.Single(t => t.Id == id).Value;

    private static async Task<GroupView> Place(Game game, string owner, int x)
    {
        var group = await game.Group(owner, 3);
        await (owner == "p1" ? game.Red : game.Blue).Apply(
            new { type = "figure.move", figureId = group.FigureIds.Single(), x, y = 0 }, game.Token);
        return group;
    }

    [Fact]
    public async Task EachSideKeepsItsOwnCounterAndCanHandItOver()
    {
        await using var game = new Game();
        await game.Join(await Package(game, [Favor], Give));
        var red = await Place(game, "p1", 1);
        await Place(game, "p2", 8);
        var ready = await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        Assert.Equal(["人情", "人情"], ready.Trackers.Where(t => t.Id.StartsWith("favor", StringComparison.Ordinal)).Select(t => t.Name));
        Assert.Equal("预设计数器只能调整数值",
            (await game.Red.Do(new { type = "tracker.remove", trackerId = "favor-p1" }, game.Token)).Error);

        var active = await game.Red.Apply(new { type = "activation.start", groupId = red.Id }, game.Token);
        var effectId = active.Action.Available.Single(item => item.Type == "effect.activate").Id;
        var given = await game.Red.Apply(new { type = "effect.activate", effectId }, game.Token);
        Assert.Equal((0, 2), (Value(given, "favor-p1"), Value(given, "favor-p2")));
        Assert.Equal(active.Action.MovementPoints + 2, given.Action.MovementPoints);
        Assert.Equal(active.Action.ActionsLeft, given.Action.ActionsLeft);
        // 用完就不再提供。对方看得到双方余额和这笔变动。
        Assert.DoesNotContain(given.Action.Available, item => item.Type == "effect.activate");
        var blue = await game.Restart();
        Assert.Equal((0, 2), (Value(blue, "favor-p1"), Value(blue, "favor-p2")));
        Assert.Contains(blue.Log, entry => entry.Text.Contains("人情 1 + 1，结算后 2", StringComparison.Ordinal));

        var undone = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal((1, 1), (Value(undone, "favor-p1"), Value(undone, "favor-p2")));
    }

    [Fact]
    public async Task SharedCounterFeedsAttackResultsAndRunsOut()
    {
        await using var game = new Game();
        await game.Join(await Package(game, [Fog], Mist, Clear));
        var red = await Place(game, "p1", 1);
        var blue = await Place(game, "p2", 4);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        await game.Red.Apply(new { type = "activation.start", groupId = red.Id }, game.Token);
        var attacked = await game.Red.Apply(new { type = "attack.declare", attackerFigureId = red.FigureIds[0],
            target = new { kind = "figure", id = blue.FigureIds[0] } }, game.Token);
        Assert.Equal(7, attacked.Rolls[^1].Tally!.Accuracy);

        foreach (var expected in new[] { 1, 0, 0 })
            Assert.Equal(expected, Value(await game.Blue.Apply(new { type = "round.end" }, game.Token), "fog"));
    }

    [Fact]
    public async Task DrawnMissionBringsItsOwnCounters()
    {
        await using var game = new Game();
        var package = await Package(game, [Fog]);
        await game.JoinStandard(package with
        {
            Dice = (await game.Demo()).Dice,
            // 蓝方费用更高，固定由红方决定先手，不靠掷骰。
            Units = package.Units.Select(u => u.Id == "p2-unit-3" ? u with { Cost = 9 } : u).ToArray(),
            Scenarios =
            [
                package.Scenarios.Single(s => s.Id == "supplies") with
                    { SkirmishMissionDecks = new() { ["p1"] = ["signals"], ["p2"] = ["signals"] } },
                package.Scenarios.Single(s => s.Id == "signals") with { Tokens = [], Trackers = [Favor] }
            ]
        });
        await game.Group("p1", 3);
        await game.Group("p2", 3);
        await game.Decks();
        await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        var asked = await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token);
        var drawn = await game.Choose(game.Red, asked, asked.Action.Choice!.Options![0].Id);
        Assert.Equal(["vp-p1", "vp-p2", "favor-p1", "favor-p2"], drawn.Trackers.Select(t => t.Id));
    }

    [Theory]
    [InlineData("vp", true, 0)]
    [InlineData("threat", false, 0)]
    [InlineData("", false, 0)]
    [InlineData("fog", false, -1)]
    [InlineData("favor-p1", false, 0)] // 和每方一份的编号撞上
    public async Task InvalidCountersAreRejected(string id, bool perSeat, int value)
    {
        await using var game = new Game();
        var package = await Package(game, [Favor, new(id, "计数", null, perSeat, value)]);
        using var http = game.App.CreateClient();
        using var response = await http.PutAsJsonAsync("/api/packages/invalid-tracker", package with { Id = "invalid-tracker" }, game.Token);
        Assert.False(response.IsSuccessStatusCode);
        Assert.Contains("trackers", await response.Content.ReadAsStringAsync(game.Token));
    }
}

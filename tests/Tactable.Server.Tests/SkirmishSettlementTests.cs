using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

public sealed class SkirmishSettlementTests
{
    [Theory]
    [InlineData("damage", "p1")]
    [InlineData("damage", "p2")]
    [InlineData("defeat", "p1")]
    [InlineData("defeat", "p2")]
    public async Task OneAreaEffectSettlesBothLastLossesByPoints(string operation, string leader)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        var hit = operation == "damage"
            ? """{"type":"damage","amount":2}"""
            : """{"type":"defeat","target":{"kind":"context","objectKind":"figure","selector":"iteration.target"}}""";
        var pulse = Effect("pulse", "scenario", "supplies", $$"""
            [{"type":"forEachTarget","limit":8,"target":{"kind":"all","objectKind":"figure"},
              "operations":[{{hit}}]}]
            """);
        await game.Join(demo with
        {
            Effects = [pulse],
            Units = demo.Units.Select(u => u with { Cost = 2, Health = 2, Figures = 1, Size = new(1, 1) }).ToArray()
        });
        await Place(game, "p1", 3, 1);
        await Place(game, "p2", 3, 2);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        foreach (var seat in new[] { "p1", "p2" })
            await game.Red.Apply(new { type = "tracker.adjust", trackerId = "vp-" + seat, delta = seat == leader ? 38 : 32 }, game.Token);
        var result = await game.Red.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal("points", result.SkirmishResult?.Reason);
        Assert.Equal(leader, result.SkirmishResult?.Winner);
        Assert.Equal(40, result.Trackers.Single(t => t.Id == "vp-" + leader).Value);
        Assert.Equal(34, result.Trackers.Single(t => t.Id.StartsWith("vp-") && t.Id != "vp-" + leader).Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LastEnemyFallsBeforeTheSourceDefeatsItself(bool eliminateSource)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        var explosion = Effect("pulse", "unit", "p2-unit-3", """
            [{"type":"blast","radius":1,"amount":1,"target":{"kind":"context","selector":"source.figure","objectKind":"space"}},
             {"type":"defeat","target":{"kind":"self"}}]
            """);
        await game.Join(demo with { Effects = [explosion] });
        var target = await Place(game, "p1", 3, 1);
        await Place(game, "p2", 3, 2);
        if (!eliminateSource)
            await Place(game, "p2", 4, 5);
        var damage = demo.Units.Single(u => u.Id == "p1-unit-3").Health - 1;
        await game.Red.Apply(new { type = "figure.adjust", figureId = target, damage }, game.Token);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var result = await game.Red.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal("p2", result.SkirmishResult?.Winner);
        Assert.Equal(1, result.Round);
        Assert.Equal(eliminateSource ? 0 : 1, result.Figures.Count(f => !f.Defeated));
    }

    [Fact]
    public async Task WinningMissionScoreStopsLaterScoreTransfers()
    {
        await using var game = new Game();
        var demo = await game.Demo();
        var score = Effect("count", "scenario", "supplies", """
            [{"type":"forEachSeat","operations":[{"type":"score","points":2,"reason":"控制信标","per":{
              "kind":"all","objectKind":"token","tokenDefIds":["beacon"],"controlledBy":"owner"}}]}]
            """);
        var transfer = Effect("change", "unit", "p2-unit-3", """
            [{"type":"markOnce","key":"steal","scope":"task","per":"effect","limit":1},{"type":"transferScore","amount":2}]
            """) with { Conditions = JsonSerializer.Deserialize<ConditionExpr>(
                """{"type":"deploymentZone","zoneOwner":"opponent"}""", Database.Json) };
        await game.Join(demo with
        {
            Effects = [score, transfer],
            Scenarios = demo.Scenarios.Select(s => s.Id != "supplies" ? s : s with
            {
                Tokens = [new("beacon", 1, 1)],
                Zones = [new("p1", "甲区", [[5, 1]]), new("p2", "乙区", [[6, 1]])]
            }).ToArray()
        });
        await Place(game, "p1", 3, 1);
        await Place(game, "p2", 3, 5);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        foreach (var seat in new[] { "p1", "p2" })
            await game.Red.Apply(new { type = "tracker.adjust", trackerId = "vp-" + seat, delta = 38 }, game.Token);
        var result = await game.Red.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal("p1", result.SkirmishResult?.Winner);
        Assert.Equal(40, result.Trackers.Single(t => t.Id == "vp-p1").Value);
        Assert.Equal(38, result.Trackers.Single(t => t.Id == "vp-p2").Value);
    }

    [Theory]
    [InlineData(false, 35, "p1", "elimination")]
    [InlineData(false, 36, "p2", "points")]
    [InlineData(true, 35, "p2", "elimination")]
    [InlineData(true, 36, "p2", "elimination")]
    public async Task CounterattackSettlesBeforeOriginalDefeat(bool finalTarget, int start, string winner, string reason)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        var hit = Effect("pulse", "unit", "p1-unit-3", """
            [{"type":"blast","radius":1,"amount":1,"target":{"kind":"context","selector":"source.figure","objectKind":"space"}}]
            """);
        var reply = Effect("reply", "unit", "p2-unit-3", """
            [{"type":"extraAttack","attacker":{"kind":"self"},"weapon":"melee"}]
            """) with { Timing = [RuleTiming.FigureBeforeDefeat], Conditions = JsonSerializer.Deserialize<ConditionExpr>(
                """{"type":"compare","ref":"source.figure","operator":"eq","value":{"ref":"defeat.figure"}}""", Database.Json)! };
        await game.Join(demo with
        {
            Effects = [hit, reply],
            Units = demo.Units.Select(u => u with { Cost = 4, Health = 1, Figures = 1, Size = new(1, 1),
                Attack = new("melee", ["strike"]), Defense = [], Surges = [] }).ToArray(),
            Dice = demo.Dice.Select(d => d with { Faces = d.Faces.Select(face => face with { Damage = 1 }).ToArray() }).ToArray()
        });
        var red = await Place(game, "p1", 3, 1);
        var blue = await Place(game, "p2", 3, 2);
        if (!finalTarget) await Place(game, "p1", 4, 6);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        await game.Red.Apply(new { type = "tracker.adjust", trackerId = "vp-p2", delta = start }, game.Token);
        game.Blue.ConfirmAttacks = false;
        var ending = await game.Red.Apply(new { type = "round.end" }, game.Token);
        var choice = await game.Pending(game.Blue, ending);
        Assert.Equal("attack.confirm", choice.Action.Choice!.Kind);
        Assert.DoesNotContain(choice.Rolls, roll => roll.AttackerFigureId == blue);
        var result = await game.Choose(game.Blue, choice, "attack");
        Assert.Null(result.Action.Choice);
        Assert.Contains(result.Rolls, roll => roll.AttackerFigureId == blue);
        Assert.True(result.Figures.Single(f => f.Id == red).Defeated);
        Assert.Equal(start + 4, result.Trackers.Single(t => t.Id == "vp-p2").Value);
        Assert.Equal(winner == "p1", result.Figures.Single(f => f.Id == blue).Defeated);
        Assert.Equal(winner, result.SkirmishResult?.Winner);
        Assert.Equal(reason, result.SkirmishResult?.Reason);
    }

    private static EffectDef Effect(string id, string kind, string source, string operations) =>
        new(id, 1, new(kind, source), "triggered", [RuleTiming.RoundEnd],
            JsonSerializer.Deserialize<EffectOp[]>(operations, Database.Json)!);

    private static async Task<string> Place(Game game, string seat, int number, int x)
    {
        var figureId = (await game.Group(seat, number)).FigureIds[0];
        var player = seat == "p1" ? game.Red : game.Blue;
        await player.Apply(new { type = "figure.move", figureId, x, y = 1 }, game.Token);
        return figureId;
    }
}

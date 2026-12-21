using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class DiscardConditionOrPowerTests
{
    [Theory]
    [InlineData("condition:slow")]
    [InlineData("power.block")]
    [InlineData("skip")]
    [InlineData("empty")]
    [InlineData("depleted")]
    [InlineData("single")]
    public async Task RoundEndOffersOnlyEligibleEnemiesAndDiscardsOneItem(string mode)
    {
        await using var game = new SkirmishOpeningTests.Game();
        var demo = await game.Demo();
        static EffectOp Op(string json) => JsonSerializer.Deserialize<EffectOp>(json, Database.Json)!;
        var discard = Op("""{"type":"discardConditionOrPower","target":{"kind":"enemy","objectKind":"figure"},"optional":true}""");
        var give = Op("""{"type":"changeMarker","target":{"kind":"self"},"markerId":"power.block","delta":2}""");
        var other = Op("""{"type":"changeMarker","target":{"kind":"self"},"markerId":"charge","delta":1}""");
        await game.Join(demo with
        {
            Cards = [.. demo.Cards, new("kit", "干扰", "upgrade", 1, null, null, null) { SkirmishUpgrade = new(null, "regular") }],
            Conditions = [.. demo.Conditions, new("slow", "迟缓", "#852234") { Category = "harmful" }],
            Effects = [
                new("prepare", 1, new("unit", "p2-unit-3"), "triggered", [RuleTiming.RoundStatus],
                    mode == "empty" ? [other] : [other, give]),
                new("drain", 1, new("card", "kit"), "triggered", [RuleTiming.RoundEnd], [discard])
            ]
        });
        var home = await game.Group("p1", 3);
        var friend = home.FigureIds[0];
        var away = await game.Group("p2", 3);
        var id = away.FigureIds[0];
        await game.Red.Apply(new { type = "figure.move", figureId = friend, x = 1, y = 1 }, game.Token);
        await game.Blue.Apply(new { type = "figure.move", figureId = id, x = 2, y = 1 }, game.Token);
        var added = await game.Red.Apply(new { type = "card.add", defId = "kit", zoneId = "p1-play" }, game.Token);
        var cardId = added.Zones.Single(z => z.Id == "p1-play").Cards.Single().Id;
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        await game.Red.Apply(new { type = "activation.start", groupId = home.Id }, game.Token);
        await game.Red.Apply(new { type = "activation.end" }, game.Token);
        await game.Blue.Apply(new { type = "activation.start", groupId = away.Id }, game.Token);
        await game.Blue.Apply(new { type = "activation.end" }, game.Token);
        if (mode == "depleted")
            await game.Red.Apply(new { type = "card.exhaust", cardId, forTask = true }, game.Token);
        await game.Red.Apply(new { type = "figure.adjust", figureId = friend, conditionsAdd = new[] { "slow" } }, game.Token);
        var slow = mode is not ("empty" or "single");
        if (slow)
            await game.Blue.Apply(new { type = "figure.adjust", figureId = id, conditionsAdd = new[] { "slow" } }, game.Token);
        var view = await game.Red.Apply(new { type = "round.end" }, game.Token);
        if (mode is not ("empty" or "depleted"))
        {
            Assert.Equal([id, "@skip"], view.Action.Choice!.Options!.Select(o => o.Id));
            Assert.Equal(new Tactable.Geometry.Cell(2, 1), view.Action.Choice.Options![0].Cell);
            view = await game.Choose(game.Red, view, mode == "skip" ? "@skip" : id);
            if (mode is not ("skip" or "single"))
            {
                Assert.Equal(["condition:slow", "power.block"], view.Action.Choice!.Options!.Select(o => o.Id));
                var opponent = await game.Restart();
                Assert.Null(opponent.Action.Choice!.Options);
                view = await game.Choose(game.Red, await game.Pending(game.Red, opponent), mode);
            }
        }
        Assert.Null(view.Action.Choice);
        var target = view.Figures.Single(f => f.Id == id);
        Assert.Contains("slow", view.Figures.Single(f => f.Id == friend).Conditions);
        Assert.Equal(slow && mode != "condition:slow", target.Conditions.Contains("slow"));
        Assert.Equal(1, InstanceMarkers.Count(target.Markers, "charge"));
        Assert.Equal(mode switch { "empty" => 0, "power.block" or "single" => 1, _ => 2 },
            InstanceMarkers.Count(target.Markers, "power.block"));
        var undo = await game.Red.Apply(new { type = "undo" }, game.Token);
        var restored = undo.Figures.Single(f => f.Id == id);
        Assert.Equal(slow, restored.Conditions.Contains("slow"));
        Assert.Equal(mode == "empty" ? 0 : 2, InstanceMarkers.Count(restored.Markers, "power.block"));
    }
}

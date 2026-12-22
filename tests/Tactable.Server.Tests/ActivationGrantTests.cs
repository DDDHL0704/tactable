using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class ActivationGrantTests
{
    [Theory]
    [InlineData("move")]
    [InlineData("interact")]
    [InlineData("skip")]
    [InlineData("other")]
    [InlineData("noAbility")]
    [InlineData("noTag")]
    [InlineData("blocked")]
    public async Task StartGrantUsesActorAndOnlySuspendsMatchingAbilities(string mode)
    {
        await using var game = new SkirmishOpeningTests.Game();
        var demo = await game.Demo();
        EffectDef Grant(string id, string operation, string[]? tags) =>
            new(id, 1, new("card", "kit") { GrantTo = new("playerChoice") { ObjectKind = "figure", Tags = tags } },
                "activated", [RuleTiming.ActivationStart], [JsonSerializer.Deserialize<EffectOp>(operation, Database.Json)!])
            {
                NameZh = id == "advance" ? "前进" : "协作",
                Cost = new() { Exhaust = true }
            };
        EffectDef Block(string id, string unit) =>
            new(id, 1, new("unit", unit), "passive", [RuleTiming.InteractCheck], [new("blockInteraction")]);
        await game.Join(demo with
        {
            Cards = [.. demo.Cards, new("kit", "训练", "upgrade", 1, null, null, null) { SkirmishUpgrade = new(null, "regular") }],
            Units = demo.Units.Select(u => u.Id == "p1-unit-1"
                ? u with { Tags = mode == "noTag" ? [] : ["guard"], Figures = 1, Speed = 4 } : u).ToArray(),
            Effects = [
                Block("lock", mode == "noAbility" ? "p2-unit-1" : "p1-unit-1"),
                Block("other-lock", mode == "blocked" ? "p1-unit-1" : "p2-unit-1"),
                Grant("advance", """{"type":"extraMovement","target":{"kind":"self"},"points":{"ref":"source.speed"}}""", ["guard"]),
                Grant("assist", """{"type":"suppressAbilities","effectIds":["lock"],"duration":{"type":"activation"}}""", null)
            ]
        });
        var group = await game.Group("p1", 1);
        var figureId = group.FigureIds[0];
        if (mode == "noTag")
            await game.Red.Apply(new { type = "group.setActivationTokens", groupId = group.Id, tokens = 2 }, game.Token);
        var placed = await game.Red.Apply(new { type = "figure.move", figureId, x = 5, y = 4 }, game.Token);
        var door = Assert.Single(placed.Map.Edges, edge => edge.Kind == "door");
        var owner = mode == "other" ? "p2" : "p1";
        await (owner == "p1" ? game.Red : game.Blue).Apply(new { type = "card.add", defId = "kit", zoneId = owner + "-play" }, game.Token);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var view = await game.Red.Apply(new { type = "activation.start", groupId = group.Id }, game.Token);
        bool Exhausted(TableView v) => Assert.Single(v.Zones.Single(z => z.Id == owner + "-play").Cards).Exhausted;
        if (mode is not ("noTag" or "other"))
        {
            Assert.Contains("前进", view.Action.Choice!.Prompt);
            view = await game.Choose(game.Red, view, mode == "move" ? "activate" : "@skip");
        }
        if (mode is "interact" or "skip" or "noTag" or "blocked")
        {
            Assert.Contains("协作", view.Action.Choice!.Prompt);
            Assert.False(Exhausted(view));
            view = await game.Choose(game.Red, view, mode == "skip" ? "@skip" : "activate");
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(mode is "move" or "interact" or "noTag" or "blocked", Exhausted(view));
        Assert.Equal(mode == "move" ? 4 : 0, view.Action.MovementPoints);
        Assert.Equal(2, view.Action.ActionsLeft);
        Assert.Equal(mode is "interact" or "noTag" or "noAbility",
            Assert.Single(view.Action.Available, option => option.Type == "interact").Enabled);
        if (mode == "noTag")
        {
            await game.Red.Apply(new { type = "activation.end" }, game.Token);
            var again = await game.Red.Apply(new { type = "activation.start", groupId = group.Id }, game.Token);
            Assert.Equal(view.Round, again.Round);
            Assert.Null(again.Action.Choice);
            Assert.False(Assert.Single(again.Action.Available, option => option.Type == "interact").Enabled);
            return;
        }
        if (mode == "interact")
        {
            await game.Restart();
            var opened = await game.Red.Apply(new { type = "interact", figureId, target = new { kind = "door", id = door.Id } }, game.Token);
            Assert.True(Assert.Single(opened.Map.Edges, edge => edge.Id == door.Id).Open);
            Assert.Equal(1, opened.Action.ActionsLeft);
            await game.Red.Apply(new { type = "undo" }, game.Token);
        }
        var undo = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.False(Exhausted(undo));
    }
}

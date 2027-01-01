using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class CommandSearchDrawTests
{
    [Theory]
    [InlineData("manual")]
    [InlineData("status")]
    [InlineData("opening")]
    [InlineData("skip")]
    [InlineData("empty")]
    [InlineData("prevent")]
    [InlineData("missing")]
    [InlineData("zero")]
    [InlineData("effect")]
    [InlineData("discard")]
    [InlineData("exhausted")]
    public async Task ReplacementReducesOneDrawAndOnlyRevealsTheChosenCard(string mode)
    {
        await using var game = new SkirmishOpeningTests.Game();
        var demo = await game.Demo();
        var draw = JsonSerializer.Deserialize<EffectOp>(mode == "discard"
            ? """{"type":"drawCommands","count":2,"discardOnePrompt":"弃置一张"}"""
            : """{"type":"drawCommands","count":2}""", Database.Json)!;
        var effect = mode is "effect" or "discard";
        await game.Join(demo with
        {
            Cards = [.. demo.Cards.Select(c => c.Id is "p1-card-04" or "p1-card-05" && mode != "empty"
                ? c with { Cost = mode == "zero" ? 0 : 2, CommandUser = new(null, null, ["scout"]) } : c),
                new("kit", "联络", "upgrade", 1, null, null, null)
                { SkirmishUpgrade = new(null, "regular") { CommandDrawSearchTag = "scout" } }],
            Units = demo.Units.Select(u => u.Id == "p1-unit-3" && mode != "missing"
                ? u with { Tags = ["scout"] } : u).ToArray(),
            Effects = effect ? [new("extra", 1, new("unit", "p1-unit-3"), "triggered", [RuleTiming.ActivationStart], [draw])] : []
        });
        var group = await game.Group("p1", 3);
        var figureId = group.FigureIds[0];
        await game.Red.Apply(new { type = "figure.move", figureId, x = 1, y = 1 }, game.Token);
        var added = await game.Red.Apply(new { type = "card.add", defId = "kit", zoneId = "p1-play" }, game.Token);
        static ZoneView Zone(TableView v, string kind) => v.Zones.Single(z => z.Id == "p1-" + kind);
        if (mode == "exhausted")
            await game.Red.Apply(new { type = "card.exhaust", cardId = Zone(added, "play").Cards[0].Id }, game.Token);
        int count = mode == "opening" ? 15 : 5;
        for (var i = 1; i <= count; i++)
            await game.Red.Apply(new { type = "card.add", defId = $"p1-card-{i:00}", zoneId = "p1-deck" }, game.Token);
        if (mode != "opening")
            await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        object input = mode switch
        {
            "opening" => new { type = "skirmish.setupComplete" },
            "status" => new { type = "round.end" },
            "effect" or "discard" => new { type = "activation.start", groupId = group.Id },
            _ => new { type = "card.draw", fromZoneId = "p1-deck", toZoneId = "p1-hand", count = 2 }
        };
        var view = await game.Red.Apply(input, game.Token);
        var used = mode is not ("skip" or "missing" or "exhausted");
        if (mode is not ("missing" or "exhausted"))
        {
            Assert.Equal(0, Zone(view, "hand").Count);
            view = await game.Choose(game.Red, view, used ? "activate" : "@skip");
        }
        var normal = (mode switch { "opening" => 3, "status" => 1, _ => 2 }) - (used ? 1 : 0);
        if (used && mode != "empty")
        {
            if (mode == "manual")
            {
                Assert.Equal(normal, Zone(view, "hand").Count);
                var other = await game.Restart();
                Assert.Null(other.Action.Choice!.Options);
                Assert.DoesNotContain(other.Log.SelectMany(line => line.Changes ?? []), c => c.Kind == "reveal");
                Assert.All(Zone(other, "hand").Cards, c => Assert.Null(c.DefId));
                view = await game.Pending(game.Red, other);
            }
            // 开局先洗牌，先抽到手的匹配牌不会再出现在检索中。
            var remaining = 2 - Zone(view, "hand").Cards.Count(c => c.DefId is "p1-card-04" or "p1-card-05");
            if (remaining > 0)
            {
                var choices = Assert.IsType<ChoiceView>(view.Action.Choice).Options!;
                Assert.Equal(remaining, choices.Length);
                view = await game.Choose(game.Red, view, choices[^1].Id);
            }
            else
                Assert.Null(view.Action.Choice);
            if (mode != "zero" && view.Action.Choice is not null)
                view = await game.Choose(game.Red, view, mode == "prevent" ? "2" : "@skip");
        }
        Assert.Null(view.Action.Choice);
        var hand = Zone(view, "hand");
        if (mode == "missing")
            Assert.Equal(new[] { "p1-card-01", "p1-card-02" }, view.Log.SelectMany(entry => entry.Changes ?? [])
                .Where(c => c.Kind == "cardMove" && c.FromZoneId == "p1-deck").Select(c => c.CardId));
        Assert.Equal(used || mode == "exhausted", Zone(view, "play").Cards[0].Exhausted);
        if (mode == "opening")
        {
            Assert.InRange(hand.Count, 2, 3);
            Assert.Equal(hand.Count == 3 ? 2 : 0, view.Figures.Single().Damage);
        }
        else
        {
            var searched = used && mode != "empty";
            Assert.Equal(normal + (searched ? 1 : 0) - (mode == "discard" ? 1 : 0), hand.Count);
            if (searched)
                Assert.Contains(hand.Cards, c => c.DefId == "p1-card-05");
            Assert.Equal(searched && mode is not ("prevent" or "zero") ? 2 : 0, view.Figures.Single().Damage);
            Assert.Equal(mode switch { "prevent" => 2, "discard" => 1, _ => 0 }, Zone(view, "discard").Count);
            if (mode == "discard")
                Assert.Equal("p1-card-01", Zone(view, "discard").Cards[0].DefId);
        }
        Assert.Equal(count, hand.Count + Zone(view, "deck").Count + Zone(view, "discard").Count);
        if (mode == "status")
            Assert.Equal(2, view.Round);
        if (mode == "manual")
        {
            var other = await game.Blue.View(v => v.Seq == view.Seq, game.Token);
            Assert.Equal(2, Zone(other, "hand").Cards.Length);
            Assert.All(Zone(other, "hand").Cards, c => Assert.Null(c.DefId));
            Assert.Single(other.Log, l => l.Text.Contains("展示指令牌"));
            var reveal = Assert.Single(other.Log.SelectMany(l => l.Changes ?? []), c => c.Kind == "reveal");
            Assert.Equal("p1-card-05", reveal.CardId);
            Assert.Equal("p1-deck", reveal.FromZoneId);
            Assert.DoesNotContain(other.Log.SelectMany(l => l.Changes ?? []), c => c.Kind == "cardMove" && c.CardId == reveal.CardId && c.ToZoneId == "p1-hand");
            Assert.NotNull(reveal.RevealId);
            Assert.True(reveal.Order > 0);
            Assert.Equal("hand", reveal.Destination);
            Assert.Null(reveal.Revealed);
        }
        var undo = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(count, Zone(undo, "deck").Count);
        Assert.Equal(0, Zone(undo, "hand").Count);
        Assert.Equal(mode == "exhausted", Zone(undo, "play").Cards[0].Exhausted);
        Assert.Equal(0, undo.Figures.Single().Damage);
    }
}

using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class CommandTopScoreTests
{
    [Theory]
    [InlineData("search")]
    [InlineData("searchMany")]
    [InlineData("pass")]
    [InlineData("draw")]
    [InlineData("discard")]
    [InlineData("return")]
    [InlineData("prevent")]
    [InlineData("empty")]
    [InlineData("last")]
    [InlineData("free")]
    [InlineData("skip")]
    [InlineData("poor")]
    [InlineData("blocked")]
    public async Task RevealUsesCurrentTopAfterStrainAndSettlesOnce(string mode)
    {
        await using var game = new SkirmishOpeningTests.Game();
        var demo = await game.Demo();
        var cost = mode == "free" ? 0 : 2;
        var score = mode is "poor" or "free" ? 0 : 2;
        var operations = JsonSerializer.Deserialize<EffectOp[]>("""
            [
              {"type":"choose","source":{"kind":"ally","objectKind":"figure"},"choiceId":"payer","prompt":"选择棋子","required":false},
              {"type":"if","condition":{"type":"hasTargets","target":{"kind":"context","selector":"choice.payer","objectKind":"figure"}},
               "then":[{"type":"strain","target":{"kind":"context","selector":"choice.payer"},"amount":1},
                       {"type":"revealCommandForScore"}]}
            ]
            """, Database.Json)!;
        if (mode == "blocked")
            operations = [new("preventCommandDraw"), .. operations];
        var search = mode is "search" or "searchMany" or "pass";
        await game.Join(demo with
        {
            Units = demo.Units.Select(u => u.Id == "p1-unit-3" && search
                ? u with { Tags = ["scout"] } : u).ToArray(),
            Cards = [.. demo.Cards.Select(c => c.Id switch
            {
                "p1-card-02" when mode == "searchMany" => c with { Name = "补给", Cost = cost, CommandUser = new(null, null, ["scout"]) },
                "p1-card-02" => c with { Name = "补给", Cost = cost },
                "p1-card-03" when search => c with { Cost = 0, CommandUser = new(null, null, ["scout"]) },
                "p1-card-03" => c with { Name = "整备", Cost = 1 },
                _ => c
            }), new("kit", "联络", "upgrade", 1, null, null, null) { SkirmishUpgrade = new(null, "regular") { CommandDrawSearchTag = search ? "scout" : null } }],
            Effects = [new("offer", 1, new("card", "kit"), "triggered", [RuleTiming.RoundEnd], operations)
            {
                Conditions = new("compare") { Ref = "source.hasCommandTop", Operator = "eq", Value = JsonSerializer.SerializeToElement(true) }
            }]
        });
        var id = (await game.Group("p1", 3)).FigureIds[0];
        await game.Red.Apply(new { type = "figure.move", figureId = id, x = 1, y = 1 }, game.Token);
        await game.Red.Apply(new { type = "card.add", defId = "kit", zoneId = "p1-play" }, game.Token);
        int count = mode switch { "empty" => 1, "last" => 2, _ => 3 };
        for (var i = 1; i <= count; i++)
            await game.Red.Apply(new { type = "card.add", defId = $"p1-card-{i:00}", zoneId = "p1-deck" }, game.Token);
        if (score > 0)
            await game.Red.Apply(new { type = "tracker.adjust", trackerId = "vp-p1", delta = score }, game.Token);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var view = await game.Red.Apply(new { type = "round.end" }, game.Token);
        if (search && view.Action.Choice?.Options?.Any(o => o.Id == "activate") == true)
            view = await game.Choose(game.Red, view, "@skip");
        var prevent = mode is "prevent" or "last";
        var reveal = mode is not ("skip" or "empty" or "last");
        if (mode != "empty")
            view = await game.Choose(game.Red, view, mode == "skip" ? "@skip" : id);
        if (mode is not ("skip" or "empty"))
            view = await game.Choose(game.Red, view, prevent ? "1" : "@skip");
        var action = mode switch { "free" or "search" or "searchMany" or "pass" => "draw", "poor" or "prevent" or "blocked" => "discard", _ => mode };
        var label = prevent ? "整备" : "补给";
        static LogChange[] Shows(TableView table) => table.Log.SelectMany(l => l.Changes ?? [])
            .Where(c => c.Kind == "reveal").ToArray();
        var shown = Shows(view);
        Assert.Equal(reveal ? 1 : 0, shown.Length);
        if (reveal)
        {
            Assert.Equal(prevent ? "p1-card-03" : "p1-card-02", shown[0].CardId);
            Assert.Null(shown[0].Destination);
            Assert.NotNull(shown[0].RevealId);
            Assert.Contains(label, view.Action.Choice!.Prompt);
            Assert.Equal(mode is not ("poor" or "blocked"), view.Action.Choice.Options!.Any(o => o.Id == "draw"));
            if (mode == "draw")
            {
                var other = await game.Restart();
                Assert.Null(other.Action.Choice!.Options);
                Assert.Contains(other.Log, l => l.Text.Contains($"展示指令牌「{label}」"));
                view = await game.Pending(game.Red, other);
            }
            view = await game.Choose(game.Red, view, action);
            if (search)
            {
                Assert.Null(Assert.Single(Shows(view)).Destination);
                view = await game.Choose(game.Red, view, mode != "pass" ? "activate" : "@skip");
                if (mode != "pass")
                {
                    var pick = Assert.IsType<ChoiceView>(view.Action.Choice);
                    Assert.Equal(mode == "searchMany" ? 2 : 1, pick.Options!.Length);
                    var other = await game.Restart();
                    Assert.Null(other.Action.Choice!.Options);
                    Assert.Equal(0, other.Action.Choice.OptionCount);
                    Assert.Null(Assert.Single(Shows(other)).Destination);
                    view = await game.Pending(game.Red, other);
                    view = await game.Choose(game.Red, view, pick.Options!.Last().Id);
                }
                Assert.Null(view.Action.Choice);
                var kept = mode != "pass" ? "p1-card-03" : "p1-card-02";
                Assert.Equal(kept, Zone(view, "hand").Cards[^1].DefId);
                Assert.Equal(kept, Assert.Single(Shows(view), c => c.Destination == "hand").CardId);
                Assert.Equal(mode != "pass" ? "shuffle" : "hand",
                    Assert.Single(Shows(view), c => c.RevealId == shown[0].RevealId).Destination);
                Assert.DoesNotContain(view.Log.SelectMany(l => l.Changes ?? []),
                    c => c.Kind == "cardMove" && c.ToZoneId == "p1-hand" && c.CardId is "p1-card-02" or "p1-card-03");
                return;
            }
            var result = Assert.Single(Shows(view));
            Assert.Equal(shown[0].RevealId, result.RevealId);
            Assert.Equal(shown[0].Order, result.Order);
            Assert.Equal(action switch { "draw" => "hand", "return" => "top", _ => "discard" }, result.Destination);
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(reveal ? 1 : 0, view.Log.Count(l => l.Text.Contains("展示指令牌「")));
        static ZoneView Zone(TableView table, string kind) => table.Zones.Single(z => z.Id == $"p1-{kind}");
        static int Points(TableView table) => table.Trackers.Single(t => t.Id == "vp-p1").Value;
        var delta = action == "discard" ? (prevent ? 1 : cost) : action == "draw" ? -cost : 0;
        Assert.Equal(score + delta, Points(view));
        Assert.Equal(action == "draw" ? 2 : 1, Zone(view, "hand").Count);
        Assert.Equal((prevent ? 1 : 0) + (action == "discard" ? 1 : 0), Zone(view, "discard").Count);
        Assert.Equal(count - Zone(view, "hand").Count - Zone(view, "discard").Count, Zone(view, "deck").Count);
        Assert.Equal(!prevent && reveal ? 1 : 0, view.Figures.Single(f => f.Id == id).Damage);
        if (action is "draw" or "discard")
            Assert.Equal(prevent ? "p1-card-03" : "p1-card-02", Zone(view, action == "draw" ? "hand" : "discard").Cards[^1].DefId);
        var undo = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(score, Points(undo));
        Assert.Equal(count, Zone(undo, "deck").Count);
        Assert.Equal(0, Zone(undo, "discard").Count);
        Assert.Equal(0, Zone(undo, "hand").Count);
        Assert.Equal(0, undo.Figures.Single(f => f.Id == id).Damage);
    }
}

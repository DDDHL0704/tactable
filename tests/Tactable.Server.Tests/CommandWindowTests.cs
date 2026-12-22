using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class CommandWindowTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RoundEndCommandIsOfferedAfterDrawingBeforeAdvancing(bool skip)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var package = demo with
        {
            Id = "end-test",
            Cards = demo.Cards.Select(c => c.Id == "p1-card-01" ? c with
            {
                CommandWindow = RuleTiming.RoundEnd,
                CommandUser = new(null, null, null) { UnitDefIds = ["p1-unit-1", "p1-unit-3"] }
            } : c).ToArray()
        };
        using var imported = await http.PutAsJsonAsync("/api/packages/end-test", package, token);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        var room = await TableSession.Create(http, token, packageId: package.Id);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红队", "p1", token);
        await blue.Join(room, "蓝队", "p2", token);
        async Task<string> Place(string unitDefId, int x)
        {
            var group = (await red.Apply(new { type = "group.create", owner = "p1", unitDefId }, token)).Groups[^1];
            var figureId = group.FigureIds[0];
            await red.Apply(new { type = "figure.move", figureId, x, y = 1 }, token);
            return figureId;
        }
        var eligible = await Place("p1-unit-3", 1);
        await Place("p1-unit-2", 5);
        await red.Apply(new { type = "skirmish.setupComplete" }, token);
        await red.Apply(new { type = "card.add", defId = "p1-card-01", zoneId = "p1-deck" }, token);
        var pending = await red.Apply(new { type = "round.end" }, token);
        Assert.Equal(1, pending.Round);
        Assert.Single(pending.Zones.Single(z => z.Id == "p1-hand").Cards);
        var choice = pending.Action.Choice!;
        Assert.Equal([eligible, "@skip"], choice.Options!.Select(o => o.Id));
        var hidden = await blue.View(v => v.Seq == pending.Seq && v.Action.Choice is not null, token);
        Assert.Null(hidden.Action.Choice!.Options);
        var done = await red.Apply(new { type = "choice.resolve", choiceId = choice.Id, optionId = skip ? "@skip" : eligible,
            seq = pending.Seq, requestId = Guid.NewGuid().ToString("N") }, token);
        Assert.Equal(2, done.Round);
        Assert.Single(done.Zones.Single(z => z.Id == (skip ? "p1-hand" : "p1-discard")).Cards);
    }

    [Theory]
    [InlineData("intercept")]
    [InlineData("later")]
    [InlineData("block")]
    [InlineData("draw")]
    [InlineData("skip")]
    [InlineData("status")]
    public async Task WindowsRespectPriorityRoundLimitsAndUndo(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var intercept = mode is "intercept" or "later";
        var block = mode == "block";
        var operation = block ? "preventOpponentCommands" : "preventCommandDraw";
        var effect = new EffectDef("limit", 1, new("card", "p1-card-01"), "triggered",
            [RuleTiming.CommandCardPlay],
            [JsonSerializer.Deserialize<EffectOp>($$"""{"type":"{{operation}}"}""", Database.Json)!])
        {
            Cost = block ? new("action", 1) : null
        };
        var package = demo with
        {
            Id = "phase-test",
            Cards = demo.Cards.Select(c => c.Id == "p1-card-01" ? c with
            {
                CommandWindow = intercept ? RuleTiming.RoundStart : block ? null : RuleTiming.RoundStatus,
                CommandCancelNext = intercept,
                CommandUser = intercept ? null : new(null, null, null) { AnyFigure = true }
            } : c).ToArray(),
            Effects = intercept ? [] : [effect]
        };
        using var imported = await http.PutAsJsonAsync("/api/packages/phase-test", package, token);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        var room = await TableSession.Create(http, token, packageId: package.Id);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红队", "p1", token);
        await blue.Join(room, "蓝队", "p2", token);
        var group = (await red.Apply(new { type = "group.create", owner = "p1", unitDefId = "p1-unit-3" }, token)).Groups[^1];
        var figureId = group.FigureIds[0];
        await red.Apply(new { type = "figure.move", figureId, x = 1, y = 1 }, token);
        var hand = await red.Apply(new { type = "card.add", defId = "p1-card-01", zoneId = "p1-hand" }, token);
        var cardId = Assert.Single(Cards(hand, "p1-hand")).Id;
        var blueHand = await blue.Apply(new { type = "card.add", defId = "p2-card-01", zoneId = "p2-hand" }, token);
        var other = Assert.Single(Cards(blueHand, "p2-hand")).Id;
        await blue.Apply(new { type = "card.add", defId = "p2-card-02", zoneId = "p2-deck", count = 2 }, token);
        var start = await red.Apply(new { type = "skirmish.setupComplete" }, token);
        var play = new { type = "card.playCommands", plays = new[] { new { cardId = other } } };
        var activation = new { type = "activation.start", groupId = group.Id };
        var end = new { type = "round.end" };
        if (intercept)
        {
            var hidden = await blue.View(v => v.Seq == start.Seq && v.Action.Choice is not null, token);
            Assert.Null(hidden.Action.Choice!.Options);
            if (mode == "later")
            {
                await Resolve(start, "@skip");
                start = await red.Apply(end, token);
            }
            var active = await Resolve(start, "play");
            Assert.Equal(cardId, Assert.Single(Cards(active, "p1-play")).Id);
            var done = await blue.Apply(play, token);
            Assert.Empty(Cards(done, "p1-play"));
            Assert.Equal(cardId, Assert.Single(Cards(done, "p1-discard")).Id);
            Assert.Equal(other, Assert.Single(Cards(done, "p2-discard")).Id);
            var undo = await blue.Apply(new { type = "undo" }, token);
            Assert.Equal(cardId, Assert.Single(Cards(undo, "p1-play")).Id);
            Assert.Contains(Cards(undo, "p2-hand"), c => c.Id == other);
            return;
        }

        Assert.Null(start.Action.Choice);
        if (block)
        {
            await red.Apply(activation, token);
            var blocked = await red.Apply(new { type = "card.playCommands", plays = new[] { new { cardId, figureId } } }, token);
            Assert.Equal(1, blocked.Activation!.ActionsLeft);
            Assert.Contains("本轮不能", (await blue.Do(play, token)).Error);
            await red.Apply(new { type = "activation.end" }, token);
            await red.Apply(end, token);
            var played = await blue.Apply(play, token);
            Assert.Equal(other, Assert.Single(Cards(played, "p2-discard")).Id);
            return;
        }

        if (mode == "status")
            await red.Apply(activation, token);
        var pending = mode == "status" ? await red.Apply(new { type = "activation.end" }, token) : await red.Apply(end, token);
        var result = await Resolve(pending, mode == "skip" ? "@skip" : figureId);
        if (mode == "status")
        {
            Assert.Equal("status", result.Phase);
            var draw = new { type = "card.draw", fromZoneId = "p2-deck", toZoneId = "p2-hand", count = 1 };
            Assert.Contains("本轮不能", (await blue.Do(draw, token)).Error);
            result = await red.Apply(new { type = "round.statusDone" }, token);
        }
        Assert.Equal(2, result.Round);
        Assert.Equal(mode == "skip" ? 1 : 2, Cards(result, "p2-deck").Length);
        Assert.Equal(mode == "skip" ? 1 : 0, Cards(result, "p1-hand").Length);
        if (mode != "skip")
        {
            var next = await blue.Apply(end, token);
            Assert.Single(Cards(next, "p2-deck"));
        }

        Task<TableView> Resolve(TableView view, string optionId) =>
            red.Apply(new { type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId,
                seq = view.Seq, requestId = Guid.NewGuid().ToString("N") }, token);
        static CardView[] Cards(TableView table, string zone) => table.Zones.Single(z => z.Id == zone).Cards;
    }
}

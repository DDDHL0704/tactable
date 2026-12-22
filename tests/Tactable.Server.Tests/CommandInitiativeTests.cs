using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class CommandInitiativeTests
{
    [Theory]
    [InlineData("claim")]
    [InlineData("first")]
    [InlineData("expire")]
    [InlineData("wait")]
    [InlineData("ahead")]
    [InlineData("skip")]
    public async Task RoundCommandsControlInitiativeAndAvailableGroups(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var wait = mode is "wait" or "ahead";
        var first = mode is "first" or "expire";
        var seat = wait ? "p1" : "p2";
        var id = $"{seat}-card-01";
        static EffectOp Op(string json) => JsonSerializer.Deserialize<EffectOp>(json, Database.Json)!;
        EffectOp[] ops = wait ? [Op("""{"type":"waitForReadyLead"}""")]
            : first ? [Op("""{"type":"claimInitiative","first":"user"}""")]
            : [Op("""{"type":"claimInitiative"}"""),
                Op("""
                    {"type":"choose","choiceId":"group","required":true,"prompt":"选择部署组",
                     "source":{"kind":"playerChoice","objectKind":"deploymentGroup","relation":"ally"}}
                    """),
                Op("""{"type":"exhaustGroup","groupRef":"choice.group"}""")];
        var package = demo with
        {
            Id = "initiative-test",
            Cards = demo.Cards.Select(c => c.Id == id ? c with
            {
                CommandWindow = RuleTiming.RoundStart,
                CommandUser = first ? new(null, null, null) { AnyFigure = true } : null
            } : c).ToArray(),
            Effects = [new("signal", 1, new("card", id), "triggered", [RuleTiming.CommandCardPlay], ops)]
        };
        using var imported = await http.PutAsJsonAsync("/api/packages/initiative-test", package, token);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        var room = await TableSession.Create(http, token, packageId: package.Id);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红队", "p1", token);
        await blue.Join(room, "蓝队", "p2", token);
        var a = await Place(red, "p1", 3, 1);
        if (mode != "wait")
            await Place(red, "p1", 4, 2);
        var b = await Place(blue, "p2", 3, 3);
        var c = mode == "ahead" ? null : await Place(blue, "p2", 4, 4);
        var player = wait ? red : blue;
        await player.Apply(new { type = "card.add", zoneId = $"{seat}-hand", defId = id }, token);
        var start = await red.Apply(new { type = "skirmish.setupComplete" }, token);
        if (!wait)
        {
            Assert.Null(start.Action.Choice!.Options);
            start = await blue.View(v => v.Seq == start.Seq && v.Action.Choice?.Options is not null, token);
        }
        var view = await Resolve(start, first ? b.FigureIds[0] : mode == "skip" ? "@skip" : "play");
        if (mode == "claim")
        {
            Assert.Equal("p2", view.Initiative);
            Assert.Equal(new[] { b.Id, c!.Id }.Order(), view.Action.Choice!.Options!.Select(o => o.Id).Order());
            view = await Resolve(view, c.Id);
            Assert.True(view.Groups.Single(g => g.Id == c.Id).Activated);
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(wait || mode == "skip" ? "p1" : "p2", view.Initiative);
        Assert.Equal(mode is "skip" or "ahead" ? "p1" : "p2", view.ActivationTurn);
        if (mode == "wait")
        {
            await blue.Apply(new { type = "activation.start", groupId = b.Id }, token);
            var tie = await blue.Apply(new { type = "activation.end" }, token);
            Assert.Equal("p2", tie.ActivationTurn);
            await blue.Apply(new { type = "activation.start", groupId = c!.Id }, token);
            var lead = await blue.Apply(new { type = "activation.end" }, token);
            Assert.Equal("p1", lead.ActivationTurn);
            var tiedAgain = await blue.Apply(new { type = "group.setActivated", groupId = b.Id, activated = false }, token);
            Assert.Equal("p1", tiedAgain.ActivationTurn);
            await red.Apply(new { type = "activation.start", groupId = a.Id }, token);
            return;
        }
        if (mode is "first" or "claim" or "expire")
        {
            Assert.Equal(new[] { b.Id }, view.Action.Available.Single(o => o.Type == "activation.start").TargetIds);
            if (mode == "first")
            {
                await blue.Apply(new { type = "activation.start", groupId = b.Id }, token);
                var end = await blue.Apply(new { type = "activation.end" }, token);
                Assert.Equal("p1", end.ActivationTurn);
                return;
            }
            var next = await blue.Apply(new { type = "round.end" }, token);
            Assert.Equal("p1", next.Initiative);
            Assert.All(next.Groups, group => Assert.False(group.Activated));
            if (mode == "expire")
            {
                await red.Apply(new { type = "activation.start", groupId = a.Id }, token);
                await red.Apply(new { type = "activation.end" }, token);
                await blue.Apply(new { type = "activation.start", groupId = c!.Id }, token);
                return;
            }
            await blue.Apply(new { type = "undo" }, token);
        }
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Equal("p1", undo.Initiative);
        Assert.All(undo.Groups, group => Assert.False(group.Activated));
        Assert.Single(undo.Zones.Single(z => z.Id == $"{seat}-hand").Cards);

        async Task<GroupView> Place(TableSession side, string owner, int unit, int x)
        {
            var v = await side.Apply(new { type = "group.create", owner, unitDefId = $"{owner}-unit-{unit}" }, token);
            var group = v.Groups[^1];
            await side.Apply(new { type = "figure.move", figureId = group.FigureIds[0], x, y = 1 }, token);
            return group;
        }

        Task<TableView> Resolve(TableView v, string optionId) =>
            player.Apply(new { type = "choice.resolve", choiceId = v.Action.Choice!.Id, optionId,
                seq = v.Seq, requestId = Guid.NewGuid().ToString("N") }, token);
    }
}

using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

public sealed class SpecialActionBleedingTests
{
    [Theory]
    [InlineData("pass")]
    [InlineData("move")]
    [InlineData("attack")]
    [InlineData("self")]
    public async Task OnlyTheActingHeroBleedsOnceAfterTheWholeOrder(string response)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var order = new EffectDef("order", 1, new("unit", "p2-unit-3"), "activated", [RuleTiming.EffectActivate],
            JsonSerializer.Deserialize<EffectOp[]>(response == "self"
                ? """[{"type":"insertAction","target":{"kind":"self"},"actionKind":"attack"}]"""
                : """
                  [{"type":"choose","choiceId":"ally","source":{"kind":"range","relation":"ally","range":3,"objectKind":"figure"},
                    "required":true,"prompt":"选择友军"},
                   {"type":"insertAction","target":{"kind":"context","selector":"choice.ally"}}]
                  """, Database.Json)!) { Cost = new("action", 1) { Strain = 2 } };
        var package = demo with
        {
            Id = "special-action", Effects = [order], Conditions = [.. demo.Conditions, new("bleeding", "流血", "#bb343c")],
            Units = demo.Units.Select(u => u.Id is "p2-unit-3" or "p2-unit-4"
                ? u with { Strain = 5, Attack = new("ranged", ["strike"]), Surges = [] } : u).ToArray()
        };
        using var imported = await http.PutAsJsonAsync("/api/packages/special-action", package, token);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        var room = await TableSession.Create(http, token, "campaign", package.Id);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "指挥官方", "p1", token);
        await blue.Join(room, "英雄方", "p2", token);
        var group = await Place(blue, "p2", "p2-unit-3", 1);
        var actor = group.FigureIds[0];
        var ally = (await Place(blue, "p2", "p2-unit-4", 2)).FigureIds[0];
        await Place(red, "p1", "p1-unit-3", 4, response == "self" ? 2 : 1);
        foreach (var figureId in new[] { actor, ally })
            await blue.Apply(new { type = "figure.adjust", figureId, conditionsAdd = new[] { "bleeding" } }, token);
        var view = await blue.Apply(new { type = "activation.start", groupId = group.Id, figureId = actor }, token);
        var action = Assert.Single(view.Action.Available, a => a.Type == "effect.activate");
        view = await blue.Apply(new { type = "effect.activate", effectId = action.Id }, token);
        if (view.Action.Choice?.Kind != "action.inserted")
            view = await Choose(ally);
        Assert.Equal("action.inserted", view.Action.Choice?.Kind);
        Assert.Equal(2, view.Figures.Single(f => f.Id == actor).Strain);
        view = await Choose(response switch
        {
            "move" => view.Action.Choice!.Options!.First(o => o.Cell is not null).Id,
            "self" => "attack",
            _ => response
        });
        while (view.Action.Choice is { } choice)
        {
            Assert.Equal(2, view.Figures.Single(f => f.Id == actor).Strain);
            view = await Choose(choice.Options!.FirstOrDefault(o => o.Id == "finish")?.Id ?? choice.Options!.First().Id);
        }
        Assert.Equal(1, view.Action.ActionsLeft);
        Assert.Equal(3, view.Figures.Single(f => f.Id == actor).Strain);
        var strain = view.Log.SelectMany(line => line.Changes ?? [])
            .Where(c => c.FigureId == actor && c.Kind == "strain").ToArray();
        Assert.Null(Assert.Single(strain, c => c.Amount == 2).ConditionId);
        Assert.Equal("bleeding", Assert.Single(strain, c => c.Amount == 1).ConditionId);
        Assert.Equal(0, view.Figures.Single(f => f.Id == ally).Strain);
        if (response is "attack" or "self")
            Assert.Equal(response == "self" ? actor : ally, Assert.Single(view.Rolls).AttackerFigureId);

        Task<TableView> Choose(string optionId) => blue.Apply(new
        {
            type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId, seq = view.Seq, requestId = Guid.NewGuid().ToString("N")
        }, token);

        async Task<GroupView> Place(TableSession player, string owner, string unitDefId, int x, int y = 1)
        {
            var created = await player.Apply(new { type = "group.create", unitDefId, owner }, token);
            var placed = created.Groups[^1];
            await player.Apply(new { type = "figure.move", figureId = placed.FigureIds[0], x, y }, token);
            return placed;
        }
    }

    [Theory]
    [InlineData("command")]
    [InlineData("ability")]
    [InlineData("free")]
    public async Task PaidSpecialActionOffersOneDeckDiscard(string mode)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        const string card = "p1-card-02";
        var command = mode == "command";
        var bonus = JsonSerializer.Deserialize<EffectOp>(
            """{"type":"extraMovement","target":{"kind":"self"},"points":1}""", Database.Json)!;
        var effect = new EffectDef("advance", 1, command ? new("card", card) : new("unit", "p1-unit-1"),
            command ? "triggered" : "activated", [command ? RuleTiming.CommandCardPlay : RuleTiming.EffectActivate],
            [bonus]) { Cost = mode == "free" ? null : new("action", command ? 2 : 1) };
        await game.Join(demo with
        {
            Conditions = [.. demo.Conditions, new("bleed", "流血", "#cc0000")],
            Cards = demo.Cards.Select(c => c.Id == card ? c with
            {
                Cost = 0, CommandUser = new(null, null, null) { AnyFigure = true, DuringActivation = true }
            } : c).ToArray(),
            Effects = [effect]
        });
        var group = await game.Group("p1", 1);
        var figureId = group.FigureIds[0];
        var red = game.Red;
        var token = game.Token;
        await red.Apply(new { type = "figure.move", figureId, x = 1, y = 1 }, token);
        await red.Apply(new { type = "card.add", defId = "p1-card-01", zoneId = "p1-deck" }, token);
        await red.Apply(new { type = "figure.adjust", figureId, conditionsAdd = new[] { "bleed" } }, token);
        var view = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        if (command)
        {
            view = await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = card }, token);
            var cardId = view.Zones.Single(z => z.Id == "p1-hand").Cards.Single(c => c.DefId == card).Id;
            view = await red.Apply(new { type = "card.playCommands", plays = new[] { new { cardId, figureId } } }, token);
        }
        else
        {
            var action = Assert.Single(view.Action.Available, a => a.Type == "effect.activate");
            view = await red.Apply(new { type = "effect.activate", effectId = action.Id }, token);
        }
        if (mode != "free")
        {
            Assert.Equal(figureId, view.Action.Choice?.FigureId);
            view = await game.Choose(red, view, "1");
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(mode == "free" ? 1 : 0, view.Zones.Single(z => z.Id == "p1-deck").Count);
        Assert.Equal(0, view.Figures.Single(f => f.Id == figureId).Damage);
    }
}

using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

// 写明“某事之后使用”的指令牌，只在那件事发生后询问，不能随时打出。
public sealed class CommandAfterEventTests
{
    private const string Strike = """
        {"id":"strike","schemaVersion":1,"source":{"kind":"card","ref":"strike"},"mode":"triggered","timing":["card.commandPlay"],
          "operations":[{"type":"damage","amount":AMOUNT,"target":{"kind":"adjacent","objectKind":"figure","relation":"enemy"}}]}
        """;

    private static string Response(string timing, string conditions, string operation) => $$"""
        {"id":"after","schemaVersion":1,"source":{"kind":"card","ref":"after","commandResponse":"support"},"mode":"triggered",
          "timing":["{{timing}}"],{{conditions}}"operations":[{{operation}}]}
        """;

    private static string Award(string seat, int points) =>
        $$"""{"type":"resource","target":"{{seat}}","resourceId":"vp-{{seat}}","delta":{{points}}}""";

    private static int Points(TableView view, string seat) => view.Trackers.Single(t => t.Id == "vp-" + seat).Value;

    private static async Task<(GroupView Red, GroupView Blue, string CardId)> Start(Game game, string seat, params string[] effects)
    {
        var demo = await game.Demo();
        CardDef Card(string id) => new(id, id, "command", 0, null, null, null)
            { CommandUser = new(null, null, null) { AnyFigure = true } };
        await game.Join(demo with
        {
            Cards = [.. demo.Cards, Card("strike"), Card("after")],
            Effects = effects.Select(json => JsonSerializer.Deserialize<EffectDef>(json, Database.Json)!).ToArray()
        });
        var red = await game.Group("p1", 3);
        var blue = await game.Group("p2", 3);
        var far = await game.Group("p2", 1);
        await game.Red.Apply(new { type = "figure.move", figureId = red.FigureIds[0], x = 1, y = 1 }, game.Token);
        await game.Blue.Apply(new { type = "figure.move", figureId = blue.FigureIds[0], x = 2, y = 1 }, game.Token);
        for (var i = 0; i < far.FigureIds.Length; i++)
            await game.Blue.Apply(new { type = "figure.move", figureId = far.FigureIds[i], x = 9 - i, y = 8 }, game.Token);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        await game.Red.Apply(new { type = "card.add", defId = "strike", zoneId = "p1-hand" }, game.Token);
        var view = await (seat == "p1" ? game.Red : game.Blue).Apply(
            new { type = "card.add", defId = "after", zoneId = seat + "-hand" }, game.Token);
        return (red, blue, view.Zones.Single(z => z.Id == seat + "-hand").Cards.Single(c => c.DefId == "after").Id);
    }

    private static async Task<TableView> PlayStrike(Game game, GroupView red)
    {
        var view = await game.Red.Apply(new { type = "activation.start", groupId = red.Id }, game.Token);
        var cardId = view.Zones.Single(z => z.Id == "p1-hand").Cards.Single(c => c.DefId == "strike").Id;
        return await game.Red.Apply(new { type = "card.playCommands",
            plays = new[] { new { cardId, figureId = red.FigureIds[0] } } }, game.Token);
    }

    private static Task<TableView> Play(Game game, TableSession player, TableView view) =>
        game.Choose(player, view, view.Action.Choice!.Options!.First(o => !o.Id.StartsWith('@')).Id);

    [Theory]
    [InlineData("activation.end")]
    [InlineData("activation.groupEnd")]
    public async Task GroupCanReadyAfterItsActivationEnds(string timing)
    {
        await using var game = new Game();
        var (red, _, cardId) = await Start(game, "p1", Response(timing, "",
            """{"type":"readyGroup","target":{"kind":"self","objectKind":"figure"}}"""));
        var view = await game.Red.Apply(new { type = "activation.start", groupId = red.Id }, game.Token);
        var early = await game.Red.Do(new { type = "card.playCommands", plays = new[] { new { cardId, figureId = red.FigureIds[0] } },
            seq = view.Seq, requestId = "too-early" }, game.Token);
        Assert.False(early.Ok);

        view = await game.Red.Apply(new { type = "activation.end" }, game.Token);
        Assert.True(view.Groups.Single(g => g.Id == red.Id).Activated);
        if (view.Action.Choice?.Options is null)
            view = await game.Pending(game.Red, view);
        view = await Play(game, game.Red, view);
        Assert.False(view.Groups.Single(g => g.Id == red.Id).Activated);
        Assert.Contains(view.Zones.Single(z => z.Id == "p1-discard").Cards, c => c.Id == cardId);

        await game.Restart();
        view = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.DoesNotContain(view.Zones.Single(z => z.Id == "p1-discard").Cards, c => c.Id == cardId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SupportAtFigureEndDoesNotTakeTheRestOfTheOpposingGroupTurn(bool play)
    {
        await using var game = new Game();
        var (red, _, _) = await Start(game, "p1", Response("activation.end", "",
            """{"type":"readyGroup","target":{"kind":"self","objectKind":"figure"}}"""));
        var view = await game.Red.Apply(new { type = "activation.start", groupId = red.Id }, game.Token);
        view = await game.Red.Apply(new { type = "activation.end" }, game.Token);
        view = await game.Choose(game.Red, view, "@skip");
        Assert.Null(view.Action.Choice);

        var group = view.Groups.Single(g => g.Owner == "p2" && g.FigureIds.Length == 3);
        await game.Blue.Apply(new { type = "activation.start", groupId = group.Id, figureId = group.FigureIds[0] }, game.Token);
        for (var i = 0; i < group.FigureIds.Length; i++)
        {
            if (i > 0)
                await game.Blue.Apply(new { type = "activation.figure", figureId = group.FigureIds[i] }, game.Token);
            view = await game.Blue.Apply(new { type = "activation.end" }, game.Token);
            if (!play || i == 0)
            {
                var asked = await game.Pending(game.Red, view);
                view = play ? await Play(game, game.Red, asked) : await game.Choose(game.Red, asked, "@skip");
            }
            Assert.Null(view.Action.Choice);
            Assert.Equal(!play, view.Groups.Single(g => g.Id == red.Id).Activated);
        }
    }

    [Fact]
    public async Task EnemyDefeatOffersTheCardToTheOtherSide()
    {
        await using var game = new Game();
        var (red, blue, _) = await Start(game, "p1", Strike.Replace("AMOUNT", "99"), Response("figure.defeated",
            """
            "conditions":{"type":"compare","ref":"defeat.figure.owner","operator":"neq","value":{"ref":"source.seat"}},
            """,
            Award("p1", 4)));
        var view = await PlayStrike(game, red);
        if (view.Action.Choice?.Options is null)
            view = await game.Pending(game.Red, view);
        view = await Play(game, game.Red, view);
        var cost = (await game.Demo()).Units.Single(u => u.Id == "p2-unit-3").Cost;
        Assert.Equal(cost + 4, Points(view, "p1"));
        Assert.True(view.Figures.Single(f => f.Id == blue.FigureIds[0]).Defeated);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public async Task SufferingEnoughDamageOffersTheCard(int amount, bool offered)
    {
        await using var game = new Game();
        var (red, _, _) = await Start(game, "p2", Strike.Replace("AMOUNT", amount.ToString()), Response("figure.damageSuffered",
            """
            "conditions":{"type":"all","all":[
              {"type":"compare","ref":"damage.figure.owner","operator":"eq","value":{"ref":"source.seat"}},
              {"type":"compare","ref":"damage.amount","operator":"gte","value":2}]},
            """, Award("p2", 3)));
        var view = await PlayStrike(game, red);
        Assert.Null(view.Action.Choice?.Options);
        if (!offered)
        {
            Assert.Null(view.Action.Choice);
            return;
        }
        var asked = await game.Pending(game.Blue, view);
        // 打牌的一方只知道对方在考虑，看不到是哪张牌。
        Assert.DoesNotContain(view.Zones.SelectMany(z => z.Cards), c => c.DefId == "after");
        view = await Play(game, game.Blue, asked);
        Assert.Equal(3, Points(view, "p2"));
    }
}

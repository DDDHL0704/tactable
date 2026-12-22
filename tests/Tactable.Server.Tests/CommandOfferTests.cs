using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class CommandOfferTests
{
    [Fact]
    public async Task RoundStartListsPlayableCardsUntilTheHolderDeclines()
    {
        await using var game = await Game.Start(card => card.Id switch
        {
            "p1-card-01" or "p1-card-03" or "p2-card-01" => card with { CommandWindow = RuleTiming.RoundStart },
            "p1-card-02" => card with
            {
                CommandWindow = RuleTiming.RoundStart, CommandUser = new(null, null, null) { UnitDefIds = ["p1-unit-1"] }
            },
            _ => card
        }, []);
        var squad = await game.Place("p1", "p1-unit-1", 1, 3);
        await game.Place("p1", "p1-unit-1", 3, 3);
        var cards = new Dictionary<string, string>();
        foreach (var id in new[] { "p1-card-01", "p1-card-02", "p1-card-03" })
            cards[id] = await game.Hold("p1", id);
        await game.Hold("p1", "p1-card-01");
        await game.Hold("p2", "p2-card-01");

        var view = await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var list = view.Action.Choice!;
        // 同名牌只列一张，每项都带手牌实例。
        Assert.Equal([cards["p1-card-01"], cards["p1-card-02"], cards["p1-card-03"], "@skip"], list.Options!.Select(o => o.Id));
        Assert.Equal([cards["p1-card-01"], cards["p1-card-02"], cards["p1-card-03"], null], list.Options!.Select(o => o.CardId));
        Assert.Equal("都不打", list.Options![^1].Label);
        var hidden = await game.Blue.View(v => v.Seq == view.Seq && v.Action.Choice is not null, game.Token);
        Assert.Equal(new ChoiceView(0), hidden.Action.Choice);

        // 选了要指定棋子的牌还能回头重选。
        view = await game.Choose("p1", view, cards["p1-card-02"]);
        Assert.Contains("集中射击", view.Action.Choice!.Prompt);
        Assert.All(view.Action.Choice.Options!.SkipLast(1), o => Assert.Equal(cards["p1-card-02"], o.CardId));
        view = await game.Choose("p1", view, "@back");
        Assert.Equal(4, view.Action.Choice!.Options!.Length);
        view = await game.Choose("p1", view, cards["p1-card-02"]);
        view = await game.Choose("p1", view, squad.FigureIds[0]);
        Assert.Equal(cards["p1-card-02"], Assert.Single(Game.Cards(view, "p1-discard")).Id);
        Assert.Equal([cards["p1-card-01"], cards["p1-card-03"], "@skip"], view.Action.Choice!.Options!.Select(o => o.Id));

        // 打过的同名牌不再列出，只剩一张时直接问打不打。
        view = await game.Choose("p1", view, cards["p1-card-01"]);
        Assert.Equal(["play", "@skip"], view.Action.Choice!.Options!.Select(o => o.Id));
        Assert.Equal(cards["p1-card-03"], view.Action.Choice.Options![0].CardId);
        view = await game.Choose("p1", view, "@skip");

        var blue = await game.Blue.View(v => v.Action.Choice?.Options is not null, game.Token);
        view = await game.Choose("p2", blue, "play");
        Assert.Null(view.Action.Choice);
        Assert.Equal(2, Game.Cards(view, "p1-hand").Length);
        Assert.Single(Game.Cards(view, "p2-discard"));
    }

    [Fact]
    public async Task DecliningTheListEndsTheWindowForThatSeat()
    {
        await using var game = await Game.Start(card => card.Id is "p1-card-01" or "p1-card-03"
            ? card with { CommandWindow = RuleTiming.RoundStart } : card, []);
        await game.Hold("p1", "p1-card-01");
        await game.Hold("p1", "p1-card-03");
        var view = await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        Assert.Equal(3, view.Action.Choice!.OptionCount);
        view = await game.Choose("p1", view, "@skip");
        Assert.Null(view.Action.Choice);
        Assert.Equal(2, Game.Cards(view, "p1-hand").Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AttackResponsesShareOneListAndAskAgainAfterEachCard(bool play)
    {
        await using var game = await Game.Start(card => card.Id is "p1-card-01" or "p1-card-02" or "p1-card-03"
            ? card with { Cost = 0, CommandUser = new(null, null, null) { AnyFigure = true } } : card,
            [Response("p1-card-01", "attacker", 3), Response("p1-card-02", "attacker", 4), Response("p1-card-03", "support", 5)]);
        var attacker = await game.Place("p1", "p1-unit-3", 1, 1);
        await game.Place("p1", "p1-unit-1", 1, 3);
        var target = await game.Place("p2", "p2-unit-3", 2, 1);
        var first = await game.Hold("p1", "p1-card-01");
        var second = await game.Hold("p1", "p1-card-02");
        var support = await game.Hold("p1", "p1-card-03");
        await game.Red.Apply(new { type = "activation.start", groupId = attacker.Id }, game.Token);
        var view = await game.Red.Apply(new { type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
            target = new { kind = "figure", id = target.FigureIds[0] } }, game.Token);
        Assert.Equal([first, second, support, "@skip"], view.Action.Choice!.Options!.Select(o => o.Id));
        Assert.Equal([first, second, support, null], view.Action.Choice.Options!.Select(o => o.CardId));
        var hidden = await game.Blue.View(v => v.Seq == view.Seq && v.Action.Choice is not null, game.Token);
        Assert.Equal(new ChoiceView(0), hidden.Action.Choice! with { RollId = null });

        if (play)
        {
            // 支援牌有两枚棋子能打，先选牌再选人。
            view = await game.Choose("p1", view, support);
            Assert.Contains(attacker.FigureIds[0], view.Action.Choice!.Options!.Select(o => o.Id));
            view = await game.Choose("p1", view, "@back");
            view = await game.Choose("p1", view, support);
            view = await game.Choose("p1", view, attacker.FigureIds[0]);
            Assert.Equal([first, second, "@skip"], view.Action.Choice!.Options!.Select(o => o.Id));
            view = await game.Choose("p1", view, second);
            Assert.Equal(["play", "@skip"], view.Action.Choice!.Options!.Select(o => o.Id));
            Assert.Equal(first, view.Action.Choice.Options![0].CardId);
        }
        view = await game.Choose("p1", view, "@skip");
        if (view.Action.Choice?.Kind == "surge")
            view = await game.Choose("p1", view, "finish");
        Assert.Null(view.Action.Choice);
        Assert.Equal(play ? 9 : 0, Assert.Single(view.Rolls).Modifiers.Accuracy);
        Assert.Equal(play ? 1 : 3, Game.Cards(view, "p1-hand").Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PhaseListLeavesOutCardsThatCannotResolve(bool usable)
    {
        await using var game = await Game.Start(card => card.Id is "p1-card-01" or "p1-card-03"
            ? card with { CommandWindow = RuleTiming.RoundStart } : card,
            [new("needs-enemy", 1, new("card", "p1-card-01"), "triggered", [RuleTiming.CommandCardPlay],
                [JsonSerializer.Deserialize<EffectOp>("""{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""", Database.Json)!])
            {
                Conditions = JsonSerializer.Deserialize<ConditionExpr>(
                    """{"type":"hasTargets","target":{"kind":"enemy","objectKind":"figure"}}""", Database.Json)
            }]);
        if (usable)
            await game.Place("p2", "p2-unit-3", 2, 1);
        var limited = await game.Hold("p1", "p1-card-01");
        var free = await game.Hold("p1", "p1-card-03");
        var view = await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        // 用不上的牌不列。只剩一张能打时直接问打不打。
        Assert.Equal(usable ? [limited, free, "@skip"] : ["play", "@skip"], view.Action.Choice!.Options!.Select(o => o.Id));
        if (!usable)
            Assert.Equal(free, view.Action.Choice.Options![0].CardId);
        view = await game.Choose("p1", view, usable ? limited : "play");
        Assert.Equal(usable ? limited : free, Assert.Single(Game.Cards(view, "p1-discard")).Id);
    }

    private static EffectDef Response(string card, string role, int accuracy) =>
        new($"response-{card}", 1, new("card", card) { CommandResponse = role }, "triggered", [RuleTiming.AttackRoll],
            [JsonSerializer.Deserialize<EffectOp>($$"""{"type":"modifyRoll","roll":"current","field":"accuracy","delta":{{accuracy}}}""",
                Database.Json)!]);

    private sealed class Game : IAsyncDisposable
    {
        private readonly CancellationTokenSource timeout = new(TimeSpan.FromSeconds(60));
        private readonly TactableApp app = new();
        internal CancellationToken Token => timeout.Token;
        internal TableSession Red { get; private set; } = null!;
        internal TableSession Blue { get; private set; } = null!;

        internal static async Task<Game> Start(Func<CardDef, CardDef> change, EffectDef[] effects)
        {
            var game = new Game();
            using var http = game.app.CreateClient();
            var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", game.Token))!;
            var package = demo with { Id = "offer-test", Cards = [.. demo.Cards.Select(change)], Effects = effects };
            using var imported = await http.PutAsJsonAsync("/api/packages/offer-test", package, game.Token);
            Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(game.Token));
            var room = await TableSession.Create(http, game.Token, packageId: package.Id);
            (game.Red, game.Blue) = (new(game.app), new(game.app));
            await game.Red.Join(room, "红队", "p1", game.Token);
            await game.Blue.Join(room, "蓝队", "p2", game.Token);
            return game;
        }

        internal async Task<GroupView> Place(string owner, string unitDefId, int x, int y)
        {
            var group = (await Red.Apply(new { type = "group.create", owner, unitDefId }, Token)).Groups[^1];
            await Red.Apply(new { type = "figure.move", figureId = group.FigureIds[0], x, y }, Token);
            return group;
        }

        internal async Task<string> Hold(string seat, string defId) => Cards(await (seat == "p1" ? Red : Blue)
            .Apply(new { type = "card.add", defId, zoneId = $"{seat}-hand" }, Token), $"{seat}-hand")[^1].Id;

        internal Task<TableView> Choose(string seat, TableView view, string optionId) => (seat == "p1" ? Red : Blue).Apply(new
        {
            type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId, seq = view.Seq,
            requestId = Guid.NewGuid().ToString("N")
        }, Token);

        internal static CardView[] Cards(TableView view, string zone) => view.Zones.Single(z => z.Id == zone).Cards;

        public async ValueTask DisposeAsync()
        {
            await Red.DisposeAsync();
            await Blue.DisposeAsync();
            await app.DisposeAsync();
            timeout.Dispose();
        }
    }
}

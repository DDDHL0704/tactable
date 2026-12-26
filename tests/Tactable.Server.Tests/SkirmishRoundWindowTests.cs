using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

public sealed class SkirmishRoundWindowTests
{
    [Theory]
    [InlineData("control")]
    [InlineData("offer")]
    [InlineData("priority")]
    [InlineData("combined")]
    [InlineData("opening")]
    [InlineData("order")]
    public async Task RecheckEachSideAfterMissionAndBeforeItsOpponent(string scenario)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        var opening = scenario == "opening";
        var command = scenario is not ("control" or "order");
        var timing = opening ? RuleTiming.SkirmishSetupComplete : RuleTiming.RoundEnd;
        var effects = new List<EffectDef>();
        if (scenario != "offer")
        {
            effects.Add(Ability(scenario == "priority" ? "p2" : "p1", 3));
            if (scenario == "order")
                effects.Add(Ability("p1", 4));
        }
        if (command)
            effects.Add(Effect("response", "card", "p1-card-01", RuleTiming.CommandCardPlay,
                """[{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}]""") with
            {
                Conditions = scenario != "offer" ? null : JsonSerializer.Deserialize<ConditionExpr>("""
                    {"type":"all","all":[{"type":"compare","ref":"card.id","operator":"eq","value":{"ref":"source.card"}},
                     {"type":"compare","ref":"card.opponentScoreLead","operator":"gte","value":8}]}
                    """, Database.Json)
            });
        await game.Join(demo with
        {
            Effects = [.. effects],
            Cards = demo.Cards.Select(c => !command || c.Id != "p1-card-01" ? c : c with
            {
                CommandWindow = opening ? RuleTiming.RoundStart : RuleTiming.RoundEnd,
                CommandRequiresMatch = scenario == "offer"
            }).ToArray(),
            Scenarios = demo.Scenarios.Select(s => s.Id != "supplies" ? s : s with
            {
                Tokens = [new("beacon", scenario == "offer" ? 5 : 1, 1)],
                SkirmishControl = scenario is "offer" or "control" ? new("beacon", 2) : null
            }).ToArray()
        });
        await Place(game, "p1", 3, 1);
        // 第二组是双格底座。只有排序用例需要它，不能让它争夺另一方的计分标记。
        if (scenario == "order")
            await Place(game, "p1", 4, 3);
        await Place(game, "p2", 3, 5);
        var token = game.Token;
        if (scenario == "offer")
            await game.Red.Apply(new { type = "tracker.adjust", trackerId = "vp-p2", delta = 6 }, token);
        if (command)
            await game.Red.Apply(new { type = "card.add", defId = "p1-card-01", zoneId = "p1-hand" }, token);
        var view = await game.Red.Apply(new { type = "skirmish.setupComplete" }, token);
        if (!opening)
            view = await game.Red.Apply(new { type = "round.end" }, token);
        if (scenario == "offer")
            Assert.Equal(8, view.Trackers.Single(t => t.Id == "vp-p2").Value);
        var choice = Assert.IsType<ChoiceView>(view.Action.Choice);
        if (scenario == "control")
        {
            Assert.Equal(2, Score(view));
            var end = await game.Choose(game.Red, view, "@skip");
            Assert.Equal(2, Score(end));
            Assert.Equal(0, Score(await game.Red.Apply(new { type = "undo" }, token)));
            return;
        }
        if (scenario is "offer" or "priority")
        {
            Assert.Contains(choice.Options!, option => option.CardId is not null);
            var played = await game.Choose(game.Red, view, "play");
            Assert.Equal(1, Score(played));
            if (scenario == "priority")
                Assert.NotNull((await game.Pending(game.Blue, played)).Action.Choice!.Options);
            return;
        }
        Assert.Equal(3, choice.Options!.Length);
        Assert.Contains(choice.Options, o => o.Id == "@skip");
        if (command)
        {
            var hidden = await game.Restart();
            Assert.Null(hidden.Action.Choice!.Options);
            Assert.Equal(0, hidden.Action.Choice.OptionCount);
        }
        var ability = choice.Options.Last(o => o.CardId is null && o.Id != "@skip");
        var first = await game.Choose(game.Red, view, ability.Id);
        Assert.Equal(scenario == "order" ? 4 : 3, Score(first));
        Assert.NotNull(first.Action.Choice);
        var done = await game.Choose(game.Red, first, "@skip");
        Assert.Null(done.Action.Choice);
        Assert.Equal(Score(first), Score(done));

        EffectDef Ability(string seat, int n) => Effect($"signal-{n}", "unit", $"{seat}-unit-{n}", timing, $$$"""
            [{"type":"choose","choiceId":"go","prompt":"是否发动","source":["发动"],"required":false},
             {"type":"if","condition":{"type":"compare","ref":"choice.go","operator":"eq","value":"发动"},
              "then":[{"type":"resource","target":"p1","resourceId":"vp-p1","delta":{{{n}}}}]}]
            """) with { OrderBy = "controller" };
        static int Score(TableView table) => table.Trackers.Single(t => t.Id == "vp-p1").Value;
    }

    private static EffectDef Effect(string id, string kind, string source, string timing, string operations) =>
        new(id, 1, new(kind, source), "triggered", [timing],
            JsonSerializer.Deserialize<EffectOp[]>(operations, Database.Json)!);

    private static async Task<string> Place(Game game, string seat, int number, int x)
    {
        var figureId = (await game.Group(seat, number)).FigureIds[0];
        var player = seat == "p1" ? game.Red : game.Blue;
        await player.Apply(new { type = "figure.move", figureId, x, y = 1 }, game.Token);
        return figureId;
    }
}

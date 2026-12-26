using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

public sealed class DefeatOrderTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(true, true, true)]
    public async Task ResolveLethalDamageBeforeTheNextRoundEndAbility(bool observer, bool chain, bool nested = false)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        const string blast = """
            [{"type":"choose","choiceId":"go","prompt":"发动冲击","source":["发动"],"required":false},
             {"type":"if","condition":{"type":"compare","ref":"choice.go","operator":"eq","value":"发动"},
              "then":[{"type":"blast","target":{"kind":"context","selector":"source.figure","objectKind":"space"},
                       "radius":1,"amount":1}]}]
            """;
        var onMap = JsonSerializer.Deserialize<ConditionExpr>(
            """{"type":"hasTargets","target":{"kind":"context","selector":"source.figure","objectKind":"space"}}""", Database.Json)!;
        var dying = JsonSerializer.Deserialize<ConditionExpr>(
            """{"type":"compare","ref":"source.figure","operator":"eq","value":{"ref":"defeat.figure"}}""", Database.Json)!;
        var effects = new List<EffectDef>
        {
            Effect("first", "p1-unit-3", RuleTiming.RoundEnd, blast) with { Conditions = onMap },
            Effect("second", "p1-unit-4", RuleTiming.RoundEnd, blast) with { Conditions = onMap }
        };
        if (observer)
            effects.Add(Effect("watch", "p2-unit-3", RuleTiming.FigureBeforeDefeat,
                """[{"type":"extraAttack","attacker":{"kind":"self"}}]""") with
            {
                Cost = new("action", 0) { Optional = true }, Conditions = dying
            });
        if (chain)
        {
            effects.Add(Effect("last", "p1-unit-4", RuleTiming.FigureBeforeDefeat,
                nested ? """
                [{"type":"damage","target":{"kind":"playerChoice","relation":"ally"},"amount":1,"resolveDamageHooks":true},
                 {"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}]
                """ : """[{"type":"blast","target":{"kind":"context","selector":"source.figure","objectKind":"space"},"radius":1,"amount":1}]""")
                with { Conditions = dying });
            if (nested)
                effects.Add(Effect("respond", "p1-unit-2", RuleTiming.FigureBeforeDefeat,
                    """[{"type":"resource","target":"p1","resourceId":"vp-p1","delta":2}]""") with { Conditions = dying });
            effects.Add(Effect("third", "p1-unit-2", RuleTiming.RoundEnd, blast) with { Conditions = onMap });
        }
        await game.Join(demo with { Effects = [.. effects] });
        await Place("p1", 3, 1, 1);
        var second = await Place("p1", 4, 2, 1, true);
        var third = await Place("p1", 2, 3, 1, chain);
        var enemy = await Place("p2", 3, 2, 2);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var first = await game.Red.Apply(new { type = "round.end" }, game.Token);
        var result = await game.Choose(game.Red, first, first.Action.Choice!.Options!.First().Id);
        if (nested)
        {
            result = await game.Choose(game.Red, result, third);
            Assert.Equal(3, result.Trackers.Single(t => t.Id == "vp-p1").Value);
        }
        Assert.Null(result.Action.Choice);
        Assert.True(result.Figures.Single(f => f.Id == second).Defeated);
        Assert.Equal(chain, result.Figures.Single(f => f.Id == third).Defeated);
        Assert.Equal(chain && !nested ? 2 : 1, result.Figures.Single(f => f.Id == enemy).Damage);

        static EffectDef Effect(string id, string unit, string timing, string operations) =>
            new(id, 1, new("unit", unit), "triggered", [timing], JsonSerializer.Deserialize<EffectOp[]>(operations, Database.Json)!);

        async Task<string> Place(string seat, int number, int x, int y, bool fragile = false)
        {
            var player = seat == "p1" ? game.Red : game.Blue;
            var group = await game.Group(seat, number);
            var figureId = group.FigureIds[0];
            await player.Apply(new { type = "figure.move", figureId, x, y }, game.Token);
            if (fragile)
            {
                var damage = demo.Units.Single(u => u.Id == group.UnitDefId).Health - 1;
                await player.Apply(new { type = "figure.adjust", figureId, damage }, game.Token);
            }
            return figureId;
        }
    }
}

using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class AppliedConditionTests
{
    [Theory]
    [InlineData("replace")]
    [InlineData("skip")]
    [InlineData("single")]
    [InlineData("none")]
    [InlineData("held")]
    [InlineData("other")]
    [InlineData("beneficial")]
    [InlineData("manual")]
    public async Task OnlyNewConditionsFromTheOwnersFigureCanBeExchanged(string mode)
    {
        await using var game = new SkirmishOpeningTests.Game();
        var demo = await game.Demo();
        var id = mode == "beneficial" ? "calm" : "slow";
        var owner = mode == "other" ? "p2" : "p1";
        var apply = JsonSerializer.Deserialize<EffectOp>($$$"""
            {"type":"applyCondition","conditionId":"{{{id}}}","target":{"kind":"enemy","objectKind":"figure"}}
            """, Database.Json)!;
        var exchange = JsonSerializer.Deserialize<EffectOp>("""{"type":"replaceAppliedCondition","category":"harmful"}""", Database.Json)!;
        await game.Join(demo with
        {
            Cards = [.. demo.Cards, new("kit", "干扰", "upgrade", 1, null, null, null) { SkirmishUpgrade = new(null, "regular") }],
            Conditions = [.. demo.Conditions, new("slow", "迟缓", "#852234") { Category = "harmful" },
                new("weak", "虚弱", "#623458") { Category = "harmful" },
                new("tired", "疲惫", "#883455") { Category = "harmful" },
                new("calm", "冷静", "#887733") { Category = "beneficial" }],
            Effects = [
                new("impede", 1, new("unit", "p1-unit-3"), "triggered", [RuleTiming.ActivationStart], [apply]),
                new("replace", 1, new("card", "kit"), "activated", [RuleTiming.ConditionApplied], [exchange])
                {
                    Cost = new() { Exhaust = true },
                    Conditions = new("compare") { Ref = "condition.applier.owner", Operator = "eq",
                        Value = JsonSerializer.SerializeToElement(new { @ref = "source.seat" }) }
                }
            ]
        });
        var actor = await game.Group("p1", 3);
        var target = await game.Group("p2", 3);
        var figureId = target.FigureIds[0];
        await game.Red.Apply(new { type = "figure.move", figureId = actor.FigureIds[0], x = 1, y = 1 }, game.Token);
        await game.Blue.Apply(new { type = "figure.move", figureId, x = 2, y = 1 }, game.Token);
        await (owner == "p1" ? game.Red : game.Blue).Apply(
            new { type = "card.add", defId = "kit", zoneId = owner + "-play" }, game.Token);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        string[] held = mode switch { "held" => ["slow"], "none" => ["weak", "tired"], "single" => ["tired"], _ => [] };
        if (held.Length > 0)
            await game.Blue.Apply(new { type = "figure.adjust", figureId, conditionsAdd = held }, game.Token);
        var view = mode == "manual"
            ? await game.Blue.Apply(new { type = "figure.adjust", figureId, conditionsAdd = new[] { id } }, game.Token)
            : await game.Red.Apply(new { type = "activation.start", groupId = actor.Id }, game.Token);
        bool Exhausted(TableView v) => Assert.Single(v.Zones.Single(z => z.Id == owner + "-play").Cards).Exhausted;
        string[] Status(TableView v) => v.Figures.Single(f => f.Id == figureId).Conditions;
        Assert.Contains(id, Status(view));
        if (mode is "replace" or "skip" or "single")
        {
            Assert.False(Exhausted(view));
            view = await game.Choose(game.Red, view, mode == "skip" ? "@skip" : "activate");
            if (mode == "replace")
            {
                Assert.Equal(["weak", "tired"], view.Action.Choice!.Options!.Select(o => o.Id));
                var other = await game.Restart();
                Assert.Null(other.Action.Choice!.Options);
                view = await game.Choose(game.Red, await game.Pending(game.Red, other), "weak");
            }
        }
        Assert.Null(view.Action.Choice);
        var changed = mode is "replace" or "single";
        Assert.Equal(changed, Exhausted(view));
        Assert.Equal(held.Append(changed ? "weak" : id).Distinct().Order(), Status(view).Order());
        var undo = await (mode == "manual" ? game.Blue : game.Red).Apply(new { type = "undo" }, game.Token);
        Assert.False(Exhausted(undo));
        Assert.Equal(held.Order(), Status(undo).Order());
    }
}

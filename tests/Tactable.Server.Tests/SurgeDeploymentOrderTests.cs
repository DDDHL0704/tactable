using Tactable.Server.Content;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed partial class EffectRuntimeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SurgeDeploymentWaitsForResponsesAndReservesMinimumCost(bool reinforce)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(180));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var kind = reinforce ? "reinforce" : "deploy";
        var state = reinforce ? "deployed" : "open";
        var deploy = Effect("redeploy", "card", "p1-card-01", RuleTiming.AttackSurgeResolve,
            $$"""
            {"type":"choose","choiceId":"group","source":{"kind":"playerChoice","relation":"ally",
             "objectKind":"deploymentGroup","deploymentState":"{{state}}","surgeDeployment":"{{kind}}AtPoint"},
             "required":true,"prompt":"选组"}
            """,
            """{"type":"exhaust","card":"self"}""",
            $$"""{"type":"deployWithSurge","groupRef":"choice.group","costKind":"{{kind}}","chooseDeploymentPoint":true}""")
            with { Mode = "activated", Cost = new("surge", 1), NameZh = "调遣" };
        var watch = Effect("watch", "unit", "scout", RuleTiming.DeployAfter,
            """
            {"type":"choose","choiceId":"recipient","source":{"kind":"playerChoice","seat":"p2","objectKind":"figure"},
             "required":false,"prompt":"谁拿抗电强化？"}
            """,
            """
            {"type":"changeMarker","markerId":"power.evade","delta":1,"target":{"kind":"context","selector":"choice.recipient"}}
            """) with
        {
            Conditions = new("hasTargets")
            {
                Target = new("context")
                {
                    Selector = "deploy.figures", ObjectKind = "figure", Anchor = "source.figure", LineOfSight = true
                }
            }
        };
        var room = await Create(http, token, [deploy, watch], package => package with
        {
            Units = [.. package.Units.Select(u => u with
            {
                Figures = 1, Health = 10, Size = new(1, 1), Defense = ["guard"],
                Attack = new("ranged", ["aim", "strike", "strike"]) { Rerolls = reinforce ? 1 : 0 },
                Surges = [new(1, 2, 0, "强击")]
            }), package.Units.Single(u => u.Id == Unit) with
                { Id = "crew", Figures = reinforce ? 2 : 1, Cost = 2, ReinforceCost = reinforce ? 2 : null },
                package.Units.Single(u => u.Id == Unit) with { Id = "scout", Figures = 1 }],
            Maps = package.Maps.Select(m => m with { Edges = [] }).ToArray(),
            Scenarios = package.Scenarios.Select(s => s with
            {
                Zones = s.Zones.Select(z => z.Seat == "p1" ? z with { Cells = [[5, 4], [0, 3]] } : z).ToArray()
            }).ToArray(),
            Dice = package.Dice.Select(d => d with
            {
                Faces = Enumerable.Repeat(d.Id switch
                {
                    "aim" => new DieFace(1, reinforce ? 0 : 1, 5, 0, 0, 0, null),
                    "strike" => new DieFace(1, 1, 0, 0, 0, 0, null),
                    _ => new DieFace(0, 0, 0, 2, 0, 0, null)
                }, 6).ToArray()
            }).ToArray()
        }, mode: "campaign");
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var target = await Place(blue, "p2", 11, 2, token);
        var actor = await Place(red, "p1", 10, 2, token);
        var crew = (await red.Apply(new { type = "group.create", unitDefId = "crew", owner = "p1" }, token)).Groups[^1];
        if (reinforce)
        {
            await red.Apply(new { type = "figure.move", figureId = crew.FigureIds[0], x = 3, y = 1 }, token);
            await red.Apply(new { type = "figure.move", figureId = crew.FigureIds[1], x = 3, y = 2 }, token);
            await red.Apply(new { type = "figure.defeat", figureId = crew.FigureIds[1] }, token);
        }
        else
        {
            var scout = (await blue.Apply(new { type = "group.create", unitDefId = "scout", owner = "p2" }, token)).Groups[^1];
            await blue.Apply(new { type = "figure.move", figureId = scout.FigureIds[0], x = 6, y = 4 }, token);
        }
        await red.Apply(new { type = "card.add", zoneId = "p1-play", defId = "p1-card-01" }, token);
        await blue.Apply(new { type = "activation.start", groupId = target.Id }, token);
        await blue.Apply(new { type = "activation.end" }, token);
        await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var attack = new
        {
            type = "attack.declare", attackerFigureId = actor.FigureIds[0],
            target = new { kind = "figure", id = target.FigureIds[0] }
        };
        var view = await red.Apply(attack, token);
        if (reinforce)
        {
            Assert.Equal("attack.reroll", view.Action.Choice?.Kind);
            view = await red.Apply(Choose(view, "1"), token);
            Assert.True(Assert.Single(view.Rolls).Dice[1].Rerolled);
        }
        var choice = view.Action.Choice!;
        var id = Assert.Single(choice.Options!, o => o.SurgeLabel == "调遣").Id;
        Task<SurgePreview> Preview(params string[] surgeIds) =>
            red.Invoke<SurgePreview>("QuerySurgePreview", [new { choiceId = choice.Id, surgeIds }], token);
        var prefix = await Preview(id);
        Assert.True(prefix.Possible);
        Assert.Equal("pendingChoice", prefix.PossibleReason);
        Assert.Equal(reinforce ? 0 : 1, prefix.Estimate!.NetSurge);
        var add = Assert.Single(prefix.Options!, o => o.Id == "0");
        Assert.Equal(!reinforce, add.CanSelect);
        if (reinforce)
        {
            var option = Assert.Single((await Preview("0")).Options!, o => o.Id == id);
            Assert.False(option.CanSelect);
            Assert.Contains("还差1电", option.Reason);
            Assert.False((await Preview("0", id)).Ok);
            Assert.False((await Preview(id, "0")).Ok);
            Assert.False((await red.Do(SurgeList(view, "0", id), token)).Ok);
            var done = await PlaceCrew(view);
            var paid = Assert.Single(done.Rolls);
            Assert.True(paid.Applied);
            Assert.Single(paid.Steps!.SurgesSpent);
            Assert.Equal(2, paid.Steps.Surge.Spent);
            Assert.Equal(1, paid.Tally!.NetDamage);
            return;
        }

        Assert.Equal(3, add.Estimate!.NetDamage);
        var waiting = await PlaceCrew(view);
        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Rolls);
        await blue.View(v => !v.Rolls.Any() && v.UndoRequest is null, token);
        var replay = await red.Apply(attack, token);
        Assert.Equal(Assert.Single(view.Rolls).Dice, Assert.Single(replay.Rolls).Dice);
        var again = await PlaceCrew(replay);
        Assert.Equal(Assert.Single(waiting.Rolls).Steps!.SurgesSpent, Assert.Single(again.Rolls).Steps!.SurgesSpent);
        var response = await blue.Apply(Choose(again, target.FigureIds[0]), token);
        var result = Assert.Single(response.Rolls);
        Assert.True(result.Applied);
        Assert.Equal(2, result.Steps!.SurgesSpent.Length);
        Assert.Equal(3, result.Steps.Surge.Spent);
        Assert.Equal(3, result.Tally!.NetDamage);

        async Task<TableView> PlaceCrew(TableView offer)
        {
            var group = await red.Apply(SurgeList(offer, id, reinforce ? [] : ["0"]), token);
            var location = await red.Apply(Choose(group, crew.Id), token);
            var placed = await red.Apply(Choose(location, "cell:5:4"), token);
            if (reinforce)
                return placed;
            Assert.False(Assert.Single(placed.Rolls).Applied);
            var seen = await blue.View(v => v.Figures.Any(f => f.GroupId == crew.Id && f.X == 5 && f.Y == 4), token);
            Assert.Contains(seen.Action.Choice!.Options!, o => o.Id == target.FigureIds[0]);
            Assert.Null(seen.Action.Choice.NextSurgeIds);
            var roll = Assert.Single(seen.Rolls);
            Assert.Single(roll.Steps!.SurgesSpent);
            Assert.Equal(2, roll.Steps.Surge.Spent);
            Assert.Equal(2, roll.Modifiers.SurgeSpent);
            Assert.DoesNotContain(roll.AttackDetails!, line => line.Contains("强击"));
            Assert.Equal(1, roll.Estimate!.NetSurge);
            Assert.Equal(1, roll.Estimate.NetDamage);
            Assert.DoesNotContain(seen.Log, row => row.Text.Contains("强击") || row.Summary?.Contains("强击") == true);
            return seen;
        }
    }
}

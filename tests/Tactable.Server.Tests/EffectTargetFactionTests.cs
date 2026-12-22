using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class EffectTargetFactionTests
{
    [Fact]
    public async Task ChoiceFiltersFactionAndControllerIndependently()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var effect = new EffectDef("choose-patrol", 1, new("unit", "p1-unit-1"), "triggered",
            [RuleTiming.ActivationStart],
            [JsonSerializer.Deserialize<EffectOp>("""
                {"type":"choose","choiceId":"patrol","required":false,"prompt":"选择友方巡逻队",
                 "source":{"kind":"playerChoice","objectKind":"figure","relation":"ally","faction":"patrol"}}
                """, Database.Json)!]);
        var package = demo with
        {
            Id = "faction-target-demo",
            Effects = [effect],
            Units = demo.Units.Select(unit => unit.Id switch
            {
                "p1-unit-1" => unit with { Faction = "garrison" },
                "p1-unit-2" or "p2-unit-1" => unit with { Faction = "patrol" },
                _ => unit
            }).ToArray()
        };
        using var response = await http.PutAsJsonAsync("/api/packages/faction-target-demo", package, token);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(token));
        var room = await TableSession.Create(http, token, "skirmish", packageId: package.Id);
        await using var player = new TableSession(app);
        await player.Join(room, "守备队", "p1", token);
        var groups = new[] { ("p1-unit-1", "p1"), ("p1-unit-2", "p1"), ("p2-unit-1", "p2") };
        var groupIds = new List<string>();
        var inPlayPatrolIds = new List<string>();
        for (var i = 0; i < groups.Length; i++)
        {
            var (unit, owner) = groups[i];
            var created = await player.Apply(new { type = "group.create", unitDefId = unit, owner }, token);
            var group = created.Groups[^1];
            groupIds.Add(group.Id);
            await player.Apply(new { type = "figure.move", figureId = group.FigureIds[0], x = 1 + 2 * i, y = 1 }, token);
            if (i == 1)
                inPlayPatrolIds.Add(group.FigureIds[0]);
        }

        var view = await player.Apply(new { type = "activation.start", groupId = groupIds[0] }, token);
        Assert.Equal("effect", view.Action.Choice!.Kind);
        var target = Assert.Single(view.Action.Choice.Options!, option => option.Id != "@skip");
        Assert.Equal(Assert.Single(inPlayPatrolIds), target.Id);
    }
}

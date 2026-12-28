using Tactable.Geometry;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class GeometryIntegrationTests(TactableApp app) : IClassFixture<TactableApp>
{
    [Fact]
    public async Task QueriesAndAttacksUseCurrentMapAndKeepRollMeasurement()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var room = await TableSession.Create(http, token);
        await using var red = new TableSession(app);
        await red.Join(room, "小红", "p1", token);
        var attackerId = (await red.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token))
            .Figures[0].Id;
        var targetId = (await red.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token))
            .Figures.First(figure => figure.Owner == "p2").Id;

        Assert.Empty((await red.Invoke<ReachResponse>("QueryReach", [attackerId, 2], token)).Cells);
        await red.Apply(new { type = "figure.move", figureId = attackerId, x = 5, y = 4 }, token);
        await red.Apply(new { type = "figure.move", figureId = targetId, x = 6, y = 4 }, token);
        var from = new { figureId = attackerId };
        var to = new { figureId = targetId };
        var closed = await red.Invoke<MeasureResult>("QueryMeasure", [from, to], token);
        Assert.False(closed.Adjacent);
        Assert.False(closed.Los);
        var blocked = await red.Invoke<ReachResponse>("QueryReach", [attackerId, 3], token);
        Assert.DoesNotContain(blocked.Cells, cell => cell is { X: 6, Y: 4 });

        var openView = await red.Apply(new { type = "door.toggle", edgeId = "v:6,4" }, token);
        Assert.Contains("打开", openView.Log[^1].Text);
        Assert.EndsWith("门", openView.Log[^1].Text);
        Assert.DoesNotContain("列", openView.Log[^1].Text);
        var opened = await red.Invoke<MeasureResult>("QueryMeasure", [from, to], token);
        Assert.Equal(1, opened.Distance);
        Assert.True(opened.Adjacent);
        Assert.True(opened.Los);
        Assert.Equal(2, opened.LosLines!.Length);
        var reach = await red.Invoke<ReachResponse>("QueryReach", [attackerId, 3], token);
        Assert.Contains(reach.Cells, cell => cell is { X: 6, Y: 4, Cost: 2, CanEnd: false });

        var view = await red.Apply(new { type = "attack.roll", attackerFigureId = attackerId, targetFigureId = targetId,
            attackDice = new[] { "aim" }, defenseDice = Array.Empty<string>() }, token);
        var roll = Assert.Single(view.Rolls);
        Assert.Equal(new AttackMeasure(1, true, true), roll.Measure);
        Assert.True(roll.Tally!.Hit);

        await red.Apply(new { type = "door.toggle", edgeId = "v:6,4" }, token);
        view = await red.Apply(new { type = "roll.modify", rollId = roll.Id, accuracy = -20 }, token);
        Assert.Equal(roll.Measure, view.Rolls[0].Measure);
        Assert.False(view.Rolls[0].Tally!.Hit);
        view = await red.Apply(new { type = "attack.apply", rollId = roll.Id }, token);
        Assert.Equal(0, view.Figures.Single(figure => figure.Id == targetId).Damage);
    }

    private sealed record ReachResponse(ReachCell[] Cells);
}

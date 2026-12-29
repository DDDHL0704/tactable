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

    [Fact]
    public async Task EqualCostRoutesFollowTheSamePredecessorsAsTheMove()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var room = await TableSession.Create(http, token);
        await using var player = new TableSession(app);
        await player.Join(room, "甲", "p1", token);
        var group = await player.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var figureId = group.Figures[0].Id;
        await player.Apply(new { type = "figure.move", figureId, x = 0, y = 0 }, token);
        await player.Apply(new { type = "activation.start", groupId = group.Figures[0].GroupId, figureId }, token);
        var ready = await player.Apply(new { type = "action.move" }, token);
        var links = Assert.Single(ready.Action.Available, a => a.Type == "figure.move").MoveLinks!;
        var reach = await player.Invoke<ReachView>("QueryReach", [figureId, ready.Action.MovementPoints], token);
        Assert.Null(Assert.Single(reach.Cells, c => c is { X: 0, Y: 0 }).Previous);

        // 横走再斜走和斜走再横走都花两点。让服务端自己选路。
        var moved = await player.Apply(new { type = "figure.move", figureId, x = 2, y = 1 }, token);
        var path = Assert.Single(moved.Log, l => l.Seq == moved.Seq && l.Movement != null).Movement!.Path;
        Assert.Equal(3, path.Length);
        for (var i = 1; i < path.Length; i++)
        {
            var step = path[i];
            var prev = new Cell(path[i - 1].X!.Value, path[i - 1].Y!.Value);
            Assert.Equal(prev, Assert.Single(reach.Cells, c => c.X == step.X && c.Y == step.Y).Previous);
            Assert.Contains(links, link => link[0] == step.X && link[1] == step.Y
                && link[2] == prev.X && link[3] == prev.Y);
        }
    }

    private sealed record ReachResponse(ReachCell[] Cells);
}

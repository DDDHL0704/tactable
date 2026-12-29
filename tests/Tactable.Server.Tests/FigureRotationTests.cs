using Tactable.Server.Table;
using System.Text.Json.Nodes;

namespace Tactable.Server.Tests;

public sealed class FigureRotationTests
{
    [Fact]
    public async Task RotationInMovementPathUpdatesFootprintAndCanBeUndone()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var unit = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
        unit["size"] = new JsonObject { ["w"] = 2, ["h"] = 1 };
        unit["figures"] = 1;
        var terrain = package["maps"]![0]!["terrain"]!;
        var row = terrain[1]!.GetValue<string>();
        terrain[1] = ".~" + row[2..];
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        var roomId = await TableSession.Create(http, token, packageId: "story-test");
        await using var player = new TableSession(app);
        await player.Join(roomId, "驾驶员", "p1", token);
        var created = await player.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var figure = Assert.Single(created.Figures);
        var figureId = figure.Id;
        await player.Apply(new { type = "figure.move", figureId, x = 0, y = 0 }, token);
        await player.Apply(new { type = "activation.start", groupId = figure.GroupId, figureId }, token);
        var ready = await player.Apply(new { type = "action.move" }, token);
        var reach = await player.Invoke<ReachView>("QueryReach", [figureId, 2], token);
        Assert.Contains(reach.Cells, c => c is { X: 1, Y: 0, CanEnd: true, Previous: { X: 0, Y: 0 } });
        Assert.DoesNotContain(reach.Cells, c => c.X < 0 || c.Y < 0);
        var movement = Assert.Single(ready.Action.Available, option => option.Type == "figure.move");
        var costs = Assert.IsType<long[]>(movement.RotationCosts);
        Assert.Equal(movement.RotationOptions!.Length, costs.Length);
        Assert.Equal(1, movement.RotationDetails![Array.FindIndex(movement.RotationOptions!, cell => cell.SequenceEqual(new[] { 1, 0 }))].DifficultExtra);
        Assert.Equal(1, costs[Array.FindIndex(movement.RotationOptions!, cell => cell.SequenceEqual(new[] { 0, 0 }))]);
        Assert.Equal(2, costs[Array.FindIndex(movement.RotationOptions!, cell => cell.SequenceEqual(new[] { 1, 0 }))]);

        var rejected = await player.Do(new
        {
            type = "figure.move", figureId, x = 0, y = 2,
            path = new[] { new { x = 0, y = 0, rotate = true }, new { x = 0, y = 2, rotate = false } }
        }, token);
        Assert.False(rejected.Ok);

        var moved = await player.Apply(new
        {
            type = "figure.move", figureId, x = 0, y = 1,
            path = new[] { new { x = 0, y = 0, rotate = true }, new { x = 0, y = 1, rotate = false } }
        }, token);
        var report = Assert.Single(moved.Log, log => log.Seq == moved.Seq && log.Movement is not null).Movement!;
        Assert.Equal(figureId, report.FigureId);
        Assert.Equal("move", report.Mode);
        Assert.Equal(2, report.Cost);
        Assert.Equal([(0, 0, 2, 1), (0, 0, 1, 2), (0, 1, 1, 2)],
            report.Path.Select(s => (s.X!.Value, s.Y!.Value, s.W, s.H)));
        var turned = Assert.Single(moved.Figures);
        Assert.Equal((0, 1, 1, 2), (turned.X, turned.Y, turned.W, turned.H));
        Assert.Equal(ready.Action.MovementPoints - 2, moved.Action.MovementPoints);

        var undone = await player.Apply(new { type = "undo" }, token);
        Assert.Contains(undone.Log, log => log.Seq == moved.Seq && log.Movement is not null && log.Undone);
        var restored = Assert.Single(undone.Figures);
        Assert.Equal((0, 0, 2, 1), (restored.X, restored.Y, restored.W, restored.H));
        Assert.Equal(ready.Action.MovementPoints, undone.Action.MovementPoints);
    }
}

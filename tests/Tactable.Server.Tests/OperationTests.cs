namespace Tactable.Server.Tests;

public sealed class OperationTests(TactableApp app) : IClassFixture<TactableApp>
{
    [Fact]
    public async Task HandsAndDecksStayPrivateAndUndoRestoresBothViews()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var roomId = await TableSession.Create(http, token);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        var initial = await red.Join(roomId, "小红", "p1", token);
        Assert.NotEqual(red.PlayerId, initial.Seats["p1"].PlayerId);
        await blue.Join(roomId, "小蓝", "p2", token);

        var added = await red.Apply(new { type = "card.add", defId = "p1-card-01", zoneId = "p1-deck" }, token);
        Assert.Null(Assert.Single(added.Zones.Single(zone => zone.Id == "p1-deck").Cards).DefId);
        var drawn = await red.Apply(new { type = "card.draw", fromZoneId = "p1-deck", toZoneId = "p1-hand", count = 1 }, token);
        var card = Assert.Single(drawn.Zones.Single(zone => zone.Id == "p1-hand").Cards);
        Assert.Equal("p1-card-01", card.DefId);
        var otherView = await blue.View(view => view.Seq == drawn.Seq, token);
        var hidden = Assert.Single(otherView.Zones.Single(zone => zone.Id == "p1-hand").Cards);
        Assert.Null(hidden.DefId);
        Assert.NotEqual(card.Id, hidden.Id);
        Assert.False((await blue.Do(new { type = "card.move", cardId = card.Id, toZoneId = "p2-play" }, token)).Ok);

        var undone = await blue.Apply(new { type = "undo" }, token);
        var redUndone = await red.View(view => view.Seq == undone.Seq, token);
        Assert.Equal(0, redUndone.Zones.Single(zone => zone.Id == "p1-hand").Count);
        Assert.Equal(1, redUndone.Zones.Single(zone => zone.Id == "p1-deck").Count);
        Assert.True(redUndone.Log.Single(entry => entry.Seq == drawn.Seq).Undone);
    }

    [Fact]
    public async Task CanUndoFiftyOperations()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var roomId = await TableSession.Create(http, token);
        await using var red = new TableSession(app);
        await red.Join(roomId, "小红", "p1", token);
        var created = await red.Apply(new { type = "tracker.create", name = "测试计数", value = 0 }, token);
        var trackerId = created.Trackers.Single(tracker => tracker.Name == "测试计数").Id;

        for (var i = 0; i < 50; i++)
            Assert.True((await red.Do(new { type = "tracker.adjust", trackerId, delta = 1 }, token)).Ok);
        for (var i = 0; i < 49; i++)
            Assert.True((await red.Do(new { type = "undo" }, token)).Ok);
        var last = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(0, last.Trackers.Single(tracker => tracker.Id == trackerId).Value);
        Assert.Equal(50, last.Log.Count(entry => entry.Undone));
        Assert.False((await red.Do(new { type = "undo" }, token)).Ok);
    }
}

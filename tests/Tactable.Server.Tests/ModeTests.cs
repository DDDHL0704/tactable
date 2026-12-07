namespace Tactable.Server.Tests;

public sealed class ModeTests(TactableApp app) : IClassFixture<TactableApp>
{
    [Fact]
    public async Task SkirmishRoundResetsGroupsAndCardsAndSwapsInitiative()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var room = await TableSession.Create(http, token);
        await using var red = new TableSession(app);
        var view = await red.Join(room, "小红", "p1", token);
        Assert.Equal("p1", view.Initiative);
        Assert.Equal(new[] { "vp-p1", "vp-p2" }, view.Trackers.Select(tracker => tracker.Id));
        Assert.All(view.Trackers, tracker => Assert.Equal(0, tracker.Value));

        view = await red.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var groupId = Assert.Single(view.Groups).Id;
        await red.Apply(new { type = "group.setActivated", groupId, activated = true }, token);
        view = await red.Apply(new { type = "card.add", defId = "p1-card-01", zoneId = "p1-play" }, token);
        var cardId = Assert.Single(view.Zones.Single(zone => zone.Id == "p1-play").Cards).Id;
        await red.Apply(new { type = "card.setExhausted", cardId, exhausted = true }, token);

        view = await red.Apply(new { type = "round.end" }, token);
        Assert.Equal(2, view.Round);
        Assert.Equal("p2", view.Initiative);
        Assert.False(Assert.Single(view.Groups).Activated);
        Assert.False(Assert.Single(view.Zones.Single(zone => zone.Id == "p1-play").Cards).Exhausted);

        view = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(1, view.Round);
        Assert.Equal("p1", view.Initiative);
        Assert.True(Assert.Single(view.Groups).Activated);
        Assert.True(Assert.Single(view.Zones.Single(zone => zone.Id == "p1-play").Cards).Exhausted);
    }

    [Fact]
    public async Task CampaignRoundAddsCurrentThreatLevelAndKeepsHeroInitiative()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var room = await TableSession.Create(http, token, "campaign");
        await using var commander = new TableSession(app);
        var view = await commander.Join(room, "指挥员", "p1", token);
        Assert.Equal("指挥官", view.Seats["p1"].Label);
        Assert.Equal("p2", view.Initiative);
        Assert.Equal(1, view.Trackers.Single(tracker => tracker.Id == "threat-level").Value);
        Assert.False((await commander.Do(new { type = "initiative.set", seat = "p1" }, token)).Ok);

        await commander.Apply(new { type = "tracker.set", trackerId = "threat-level", value = 3 }, token);
        await commander.Apply(new { type = "round.end" }, token);
        view = await commander.Apply(new { type = "round.end" }, token);
        Assert.Equal(3, view.Round);
        Assert.Equal("p2", view.Initiative);
        Assert.Equal(6, view.Trackers.Single(tracker => tracker.Id == "threat").Value);
    }
}

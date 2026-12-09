using Microsoft.Data.Sqlite;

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
    public async Task CampaignStatusLetsCommanderDeployBeforeAdvancing()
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
        await using var hero = new TableSession(app);
        await hero.Join(room, "巡查队", "p2", token);
        var prepared = await hero.Apply(new { type = "group.create", unitDefId = "p2-unit-3", owner = "p2" }, token);
        await hero.Apply(new { type = "figure.move", figureId = prepared.Figures[0].Id, x = 2, y = 1 }, token);
        Assert.Equal("activation", view.Phase);
        view = await hero.Apply(new { type = "round.end" }, token);
        Assert.Equal("status", view.Phase);
        Assert.Null(view.ActivationTurn);
        Assert.Equal(1, view.Round);
        Assert.Equal(3, view.Trackers.Single(tracker => tracker.Id == "threat").Value);
        Assert.False((await hero.Do(new { type = "round.statusDone" }, token)).Ok);
        Assert.False((await commander.Do(new { type = "round.end" }, token)).Ok);

        view = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var figure = view.Figures.First(item => item.Owner == "p1");
        Assert.False((await commander.Do(new { type = "activation.start", groupId = figure.GroupId }, token)).Ok);
        Assert.False((await commander.Do(new { type = "activationTurn.set", seat = "p2" }, token)).Ok);
        await commander.Apply(new { type = "figure.move", figureId = figure.Id, x = 1, y = 1 }, token);
        await commander.Apply(new { type = "tracker.adjust", trackerId = "threat", delta = -2 }, token);

        view = await commander.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal("activation", view.Phase);
        Assert.Equal(2, view.Round);
        Assert.Equal("p2", view.Initiative);
        Assert.Equal("p2", view.ActivationTurn);
        Assert.Equal(1, view.Trackers.Single(tracker => tracker.Id == "threat").Value);
        Assert.Equal(1, view.Figures.Single(item => item.Id == figure.Id).X);

        view = await commander.Apply(new { type = "undo" }, token);
        Assert.Equal("status", view.Phase);
        Assert.Null(view.ActivationTurn);
        Assert.Equal(1, view.Round);
        Assert.Equal(1, view.Trackers.Single(tracker => tracker.Id == "threat").Value);
        Assert.Equal(1, view.Figures.Single(item => item.Id == figure.Id).X);
    }

    [Fact]
    public async Task LegacySnapshotEntersStatusAndKeepsWindowAfterRestart()
    {
        await using var storage = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        var player = Guid.NewGuid().ToString();
        string room;
        await using (var old = new TactableApp(storage.DataPath))
        {
            using var http = old.CreateClient();
            room = await TableSession.Create(http, token, "campaign");
            await using var commander = new TableSession(old, player);
            await commander.Join(room, "指挥员", "p1", token);
        }

        await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(storage.DataPath, "tactable.db")
        }.ToString()))
        {
            await connection.OpenAsync(token);
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE rooms SET snapshot = json_remove(snapshot, '$.board.phase') WHERE id = $id";
            command.Parameters.AddWithValue("$id", room);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(token));
        }

        await using (var upgraded = new TactableApp(storage.DataPath))
        {
            await using var commander = new TableSession(upgraded, player);
            var legacy = await commander.Connect(room, "指挥员", token);
            Assert.Equal("activation", legacy.Phase);
            Assert.Equal("status", (await commander.Apply(new { type = "round.end" }, token)).Phase);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var rejoined = new TableSession(restarted, player);
        var status = await rejoined.Connect(room, "指挥员", token);
        Assert.Equal("status", status.Phase);
        Assert.Equal(1, status.Round);
        Assert.Equal(1, status.Trackers.Single(tracker => tracker.Id == "threat").Value);
        Assert.Equal(2, (await rejoined.Apply(new { type = "round.statusDone" }, token)).Round);
    }
}

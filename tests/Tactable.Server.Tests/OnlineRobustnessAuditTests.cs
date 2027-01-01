using Tactable.Server.Table;
using System.Text.Json.Nodes;

namespace Tactable.Server.Tests;

public sealed class OnlineRobustnessAuditTests
{
    [Fact]
    public async Task ReconnectRestoresPendingChoiceAndItsLog()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var roomId = await TableSession.Create(http, token, "campaign");
        var playerId = Guid.NewGuid().ToString();
        await using var chooser = new TableSession(app, playerId);
        await using var waitingPlayer = new TableSession(app);
        await chooser.Join(roomId, "守卫", "p1", token);
        await waitingPlayer.Join(roomId, "运输队", "p2", token);
        await chooser.Apply(new { type = "round.end" }, token);
        var paused = await chooser.Apply(new { type = "round.statusDone", askConfirmation = true }, token);
        var waiting = await waitingPlayer.View(view => view.Seq == paused.Seq, token);

        Assert.Equal("p1", waiting.Action.WaitingFor);
        Assert.Equal(new ChoiceView(2), waiting.Action.Choice);

        await using var reconnected = new TableSession(app, playerId);
        var restored = await reconnected.Connect(roomId, "守卫", token);
        Assert.Equal(paused.Seq, restored.Seq);
        Assert.Equal(paused.Action.Choice?.Id, restored.Action.Choice?.Id);
        Assert.Equal(paused.Action.Choice?.Options, restored.Action.Choice?.Options);
        // 变化数组在重连时重新反序列化，按内容核对完整战报。
        Assert.True(JsonNode.DeepEquals(System.Text.Json.JsonSerializer.SerializeToNode(paused.Log),
            System.Text.Json.JsonSerializer.SerializeToNode(restored.Log)));
        Assert.Equal("p1", restored.You);
    }

    [Fact]
    public async Task RestartRestoresCampaignTaskPendingChoiceAndUndoSnapshot()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var heroId = Guid.NewGuid().ToString();
        var commanderId = Guid.NewGuid().ToString();
        string roomId;
        TableView paused;
        long beforeChoiceSeq;
        int initialThreat;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            using var imported = await StoryDataTests.Import(http, await StoryDataTests.StoryPackage(http));
            imported.EnsureSuccessStatusCode();
            roomId = await StoryEngineTests.Start(http, heroId, token);
            await using var player = new TableSession(app, commanderId);
            var initial = await player.Join(roomId, "守卫", "p1", token);
            initialThreat = initial.Trackers.Single(item => item.Id == "threat-level").Value;
            var changed = await player.Apply(new { type = "tracker.adjust", trackerId = "threat-level", delta = 1 }, token);
            beforeChoiceSeq = changed.Seq;
            Assert.Equal("active", changed.CampaignTaskStatus);
            await player.Apply(new { type = "round.end" }, token);
            paused = await player.Apply(new { type = "round.statusDone", askConfirmation = true }, token);
            Assert.NotNull(paused.Action.Choice);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var restored = new TableSession(restarted, commanderId);
        var resumed = await restored.Connect(roomId, "守卫", token);
        Assert.Equal("active", resumed.CampaignTaskStatus);
        Assert.Equal(paused.Seq, resumed.Seq);
        Assert.Equal(paused.Action.Choice?.Id, resumed.Action.Choice?.Id);
        Assert.Contains(resumed.Log, entry => entry.Seq == beforeChoiceSeq);

        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.Null(undone.Action.Choice);
        Assert.DoesNotContain(undone.Log, entry => entry.Seq == paused.Seq && !entry.Undone);
        Assert.All(undone.Log.Where(entry => entry.Seq == paused.Seq), entry => Assert.True(entry.Undone));
        Assert.Equal(initialThreat + 1, undone.Trackers.Single(item => item.Id == "threat-level").Value);
        var undoneEarlier = await restored.Apply(new { type = "undo" }, token);
        Assert.Equal(initialThreat + 1, undoneEarlier.Trackers.Single(item => item.Id == "threat-level").Value);
        var undoneAdjustment = await restored.Apply(new { type = "undo" }, token);
        Assert.Equal(initialThreat, undoneAdjustment.Trackers.Single(item => item.Id == "threat-level").Value);
    }

    [Fact]
    public async Task ConcurrentWritesCommitOnceAndDuplicateRequestReplaysTheResult()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var roomId = await TableSession.Create(http, token);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        var initial = await red.Join(roomId, "小红", "p1", token);
        await blue.Join(roomId, "小蓝", "p2", token);
        var operation = new { type = "tracker.adjust", trackerId = "vp-p1", delta = 1,
            requestId = "同时加分", seq = initial.Seq };

        var results = await Task.WhenAll(red.Do(operation, token), blue.Do(operation, token));
        var committed = Assert.Single(results, result => result.Ok);
        var rejected = Assert.Single(results, result => !result.Ok);
        Assert.Equal("桌面已更新，请重新操作", rejected.Error);
        Assert.Equal("staleSeq", rejected.Code);
        Assert.Equal(committed, await (results[0].Ok ? red : blue).Do(operation, token));

        var final = await red.View(view => view.Seq == committed.Seq, token);
        Assert.Equal(1, final.Trackers.Single(item => item.Id == "vp-p1").Value);
        Assert.Single(final.Log, entry => entry.Seq == committed.Seq);
    }

    [Fact]
    public async Task UndoRevertsOnlyTheLatestGlobalOperationAcrossBothSeats()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var roomId = await TableSession.Create(http, token);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(roomId, "小红", "p1", token);
        await blue.Join(roomId, "小蓝", "p2", token);
        var first = await red.Apply(new { type = "tracker.adjust", trackerId = "vp-p1", delta = 1 }, token);
        var second = await blue.Apply(new { type = "tracker.adjust", trackerId = "vp-p1", delta = 2 }, token);

        var undoLatest = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(1, undoLatest.Trackers.Single(item => item.Id == "vp-p1").Value);
        Assert.True(undoLatest.Log.Single(entry => entry.Seq == second.Seq).Undone);
        Assert.False(undoLatest.Log.Single(entry => entry.Seq == first.Seq).Undone);

        var undoPrevious = await blue.Apply(new { type = "undo" }, token);
        Assert.Equal(0, undoPrevious.Trackers.Single(item => item.Id == "vp-p1").Value);
        Assert.True(undoPrevious.Log.Single(entry => entry.Seq == first.Seq).Undone);
    }

    [Fact]
    public async Task PendingChoiceIdentifiesChooserAndLetsEitherSeatUndoTheBatch()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var roomId = await TableSession.Create(http, token, "campaign");
        await using var chooser = new TableSession(app);
        await using var waitingPlayer = new TableSession(app);
        await chooser.Join(roomId, "守卫", "p1", token);
        await waitingPlayer.Join(roomId, "运输队", "p2", token);
        await chooser.Apply(new { type = "round.end" }, token);
        var paused = await chooser.Apply(new { type = "round.statusDone", askConfirmation = true }, token);

        var waiting = await waitingPlayer.View(view => view.Seq == paused.Seq, token);
        Assert.Equal("p1", waiting.Action.WaitingFor);
        Assert.Equal(new ChoiceView(2), waiting.Action.Choice);
        var chooserBlocked = await chooser.Do(new { type = "round.end" }, token);
        var waitingBlocked = await waitingPlayer.Do(new { type = "round.statusDone" }, token);
        Assert.Equal("还有待选，请先完成选择或撤销", chooserBlocked.Error);
        Assert.Equal("choicePending", chooserBlocked.Code);
        Assert.Equal("还有待选，请先完成选择或撤销", waitingBlocked.Error);
        Assert.Equal("choicePending", waitingBlocked.Code);

        var undone = await waitingPlayer.Apply(new { type = "undo" }, token);
        Assert.Null(undone.Action.Choice);
        Assert.Equal(paused.Round, undone.Round);
        Assert.All(undone.Log.Where(entry => entry.Seq == paused.Seq), entry => Assert.True(entry.Undone));
    }

    [Fact]
    public async Task BothSeatsSeeMatchingPublicStateWhilePrivateCardsStayHidden()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var roomId = await TableSession.Create(http, token);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(roomId, "小红", "p1", token);
        await blue.Join(roomId, "小蓝", "p2", token);
        await red.Apply(new { type = "card.add", defId = "p1-card-01", zoneId = "p1-deck" }, token);
        var changed = await red.Apply(new { type = "card.draw", fromZoneId = "p1-deck", toZoneId = "p1-hand", count = 1 }, token);
        var redView = changed;
        var blueView = await blue.View(view => view.Seq == changed.Seq, token);

        Assert.Equal(redView.Seq, blueView.Seq);
        Assert.Equal(redView.Trackers, blueView.Trackers);
        Assert.Equal(redView.Tokens, blueView.Tokens);
        // 两席看到同一笔换区，只有抽到手里的那一席看得到牌号。
        Assert.Equal(redView.Log.Select(entry => entry with { Changes = null }),
            blueView.Log.Select(entry => entry with { Changes = null }));
        foreach (var (own, other) in redView.Log.Zip(blueView.Log))
        {
            var move = Assert.Single(own.Changes!);
            Assert.Equal("cardMove", move.Kind);
            Assert.Equal(own.Seq == changed.Seq ? "p1-card-01" : null, move.CardId);
            Assert.Equal(move with { CardId = null }, Assert.Single(other.Changes!));
        }
        Assert.NotNull(Assert.Single(redView.Zones.Single(zone => zone.Id == "p1-hand").Cards).DefId);
        Assert.Null(Assert.Single(blueView.Zones.Single(zone => zone.Id == "p1-hand").Cards).DefId);

        await using var storyApp = new TactableApp();
        using var storyHttp = storyApp.CreateClient();
        var package = await StoryDataTests.StoryPackage(storyHttp);
        package["scenarios"]![0]!["tokens"]!.AsArray().Add(JsonNode.Parse(
            """{"defId":"beacon","x":2,"y":2,"ref":"beacon","faceUp":false}"""));
        using var imported = await StoryDataTests.Import(storyHttp, package);
        imported.EnsureSuccessStatusCode();
        var storyRoom = await StoryEngineTests.Start(storyHttp, Guid.NewGuid().ToString(), token);
        await using var commander = new TableSession(storyApp);
        await using var hero = new TableSession(storyApp);
        var commanderView = await commander.Join(storyRoom, "守卫", "p1", token);
        var heroView = await hero.Connect(storyRoom, "运输队", token);
        var commanderHidden = commanderView.Tokens.Where(item => !item.FaceUp).ToArray();
        var heroHidden = heroView.Tokens.Where(item => !item.FaceUp).ToArray();
        Assert.Equal(commanderView.Seq, heroView.Seq);
        Assert.Equal(commanderHidden.Select(item => (item.Id, item.X, item.Y, item.FaceUp)),
            heroHidden.Select(item => (item.Id, item.X, item.Y, item.FaceUp)));
        Assert.All(commanderHidden, item => Assert.NotNull(item.DefId));
        Assert.All(heroHidden, item => Assert.Null(item.DefId));
    }
}

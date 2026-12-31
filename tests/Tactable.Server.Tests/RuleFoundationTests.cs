using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class RuleFoundationTests(TactableApp app) : IClassFixture<TactableApp>
{
    [Fact]
    public void PublicCardViewKeepsHeroId()
    {
        var zone = new ZoneState("p2-hero-scout", "p2", "hero", "英雄区", "all",
            [new CardView("card", "supply-card", true, false) { HeroId = "scout" }]);

        var view = zone.View(null, new HashSet<string>(), new HashSet<string>(), new HashSet<string>());

        Assert.Equal("scout", Assert.Single(view.Cards).HeroId);
    }

    [Fact]
    public async Task RetryingRequestReturnsFirstResultWithoutApplyingAgain()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var roomId = await TableSession.Create(http, token);
        await using var first = new TableSession(app);
        await using var second = new TableSession(app);
        await first.Join(roomId, "守卫", "p1", token);
        await second.Join(roomId, "运输队", "p2", token);
        var before = await first.Apply(new { type = "tracker.create", name = "货物", value = 0 }, token);
        var trackerId = Assert.Single(before.Trackers, tracker => tracker.Name == "货物").Id;
        var operation = new { type = "tracker.adjust", trackerId, delta = 1, requestId = "adjust-once", seq = before.Seq };

        var original = await first.Do(operation, token);
        Assert.True(original.Ok, original.Error);
        Assert.Equal(before.Seq + 1, original.Seq);
        Assert.Equal(original, await first.Do(operation, token));

        // 另一位玩家可以使用同一个 requestId。原玩家再次重试仍拿到原 seq。
        var secondResult = await second.Do(operation with { seq = original.Seq!.Value }, token);
        Assert.True(secondResult.Ok, secondResult.Error);
        Assert.Equal(before.Seq + 2, secondResult.Seq);
        Assert.Equal(original, await first.Do(operation, token));

        await using var reconnected = new TableSession(app, first.PlayerId);
        var latest = await reconnected.Connect(roomId, "守卫", token);
        Assert.Equal(secondResult.Seq, latest.Seq);
        Assert.Equal(2, Assert.Single(latest.Trackers, tracker => tracker.Id == trackerId).Value);
        Assert.Single(latest.Log, entry => entry.Seq == original.Seq);
    }

    [Fact]
    public async Task OneUndoRevertsAnOperationAndAllItsStoryActions()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storyApp = new TactableApp();
        using var http = storyApp.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["events"]![0]!["actions"] = JsonNode.Parse("""
            [
              {"type":"tracker.adjust","id":"threat","delta":2},
              {"type":"token.flip","ref":"crate"}
            ]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        var roomId = await StoryEngineTests.Start(http, Guid.NewGuid().ToString(), token);
        await using var officer = new TableSession(storyApp);
        var before = await officer.Join(roomId, "守卫", "p1", token);
        var triggered = await officer.Apply(new { type = "story.trigger", eventId = "check" }, token);
        Assert.Equal(before.Seq + 1, triggered.Seq);
        Assert.Equal(before.Trackers.Single(tracker => tracker.Id == "threat").Value + 2,
            triggered.Trackers.Single(tracker => tracker.Id == "threat").Value);
        Assert.False(before.Tokens[0].FaceUp);
        Assert.True(triggered.Tokens[0].FaceUp);
        var entries = triggered.Log.Where(entry => entry.Seq == triggered.Seq).ToArray();
        Assert.True(entries.Length >= 3);
        var batchId = Assert.Single(entries.Select(entry => entry.BatchId).Distinct());
        Assert.False(string.IsNullOrWhiteSpace(batchId));

        var undone = await officer.Apply(new { type = "undo" }, token);
        Assert.Equal(triggered.Seq + 1, undone.Seq);
        Assert.Equal(before.Trackers, undone.Trackers);
        Assert.Equal(before.Tokens, undone.Tokens);
        var undoneEntries = undone.Log.Where(entry => entry.BatchId == batchId).ToArray();
        Assert.Equal(entries.Length, undoneEntries.Length);
        Assert.All(undoneEntries, entry => Assert.True(entry.Undone));
        Assert.NotEqual(batchId, undone.Log[^1].BatchId);
    }

    [Fact]
    public async Task ActionProjectionOnlyIncludesGroupsVisibleToTheSeat()
    {
        using var http = app.CreateClient();
        var package = (await StoryDataTests.StoryPackage(http)).Deserialize<PackageDef>(JsonSerializerOptions.Web)!;
        var visible = new GroupView("visible", "p1", "p1-unit-1", "巡逻队", false, ["visible-figure"]);
        var hidden = new GroupView("hidden", "p1", "p1-unit-1", visible.Label, false, ["hidden-figure"]);
        var board = new BoardState(package.Maps[0], 1, "p1")
        {
            Story = new("depot", "crate-run", 1)
            {
                UnrevealedReserveGroups = { [hidden.Id] = hidden.FigureIds }
            },
            Groups = [hidden, visible],
            Figures =
            [
                new(visible.FigureIds[0], visible.Id, "p1", visible.UnitDefId, visible.Label, 1, 1, 1, 1, 0, 0, [], [], false),
                new(hidden.FigureIds[0], hidden.Id, "p1", hidden.UnitDefId, hidden.Label, 2, 1, 1, 1, 0, 0, [], [], false)
            ]
        };
        var officer = Guid.NewGuid();
        var hero = Guid.NewGuid();
        var room = new RoomState("room", "code", "货运站", "campaign", package, "supplies", DateTimeOffset.UtcNow,
            new() { ["p1"] = new("守卫", officer), ["p2"] = new("运输队", hero) }, board);

        // 当前位置已公开，但不能把只有起步方看到的出发点补给另一席。
        var paused = room with
        {
            PendingBatch = new("move")
            {
                Choice = new("choose", "p1", "effect", "是否继续", [new("pass", "跳过")], "effect", null),
                Movement = new(board.Map.Id, null, visible.FigureIds[0], "p1", "p1",
                    new(new(0, 1), 1, 1), [new(new(1, 1), 1, 1), new(new(2, 1), 1, 1)], NextStep: 1, Spent: 1)
            }
        };
        Assert.NotNull(paused.View(officer, []).Action.PendingMovement);
        Assert.Null(paused.View(hero, []).Action.PendingMovement);
        Assert.Null(paused.View(Guid.NewGuid(), []).Action.PendingMovement);

        var hiddenFigure = board.Figures[1];
        room = room with
        {
            Log = [new LogEntry(1, DateTimeOffset.UtcNow, "p1", "移动", false)
            {
                Movement = MovementView.Place(hiddenFigure, hiddenFigure with { X = 3 })
            }]
        };
        Assert.Null(Assert.Single(room.View(hero, []).Log).Movement);
        Assert.Null(Assert.Single(room.View(Guid.NewGuid(), []).Log).Movement);
        var ownView = room.View(officer, []);
        Assert.Equal(hiddenFigure.Id, Assert.Single(ownView.Log).Movement!.FigureId);
        Assert.Null(ownView.Groups.Single(group => group.Id == visible.Id).DisplayLabel);
        Assert.Equal($"{hidden.Label}（第 2 组）", ownView.Groups.Single(group => group.Id == hidden.Id).DisplayLabel);
        var own = ownView.Action;
        Assert.Equal("p1", own.ActiveSeat);
        Assert.Null(own.WaitingFor);
        var ownStart = Assert.Single(own.Available);
        Assert.Equal("activation.start", ownStart.Type);
        Assert.True(ownStart.Enabled);
        Assert.Equal(new[] { visible.Id }, ownStart.TargetIds);

        var otherView = room.View(hero, []);
        Assert.Null(Assert.Single(otherView.Groups).DisplayLabel);
        Assert.Null(Assert.Single(otherView.Figures).DisplayLabel);
        var other = otherView.Action;
        Assert.Equal("p1", other.ActiveSeat);
        Assert.Equal("p1", other.WaitingFor);
        var otherStart = Assert.Single(other.Available);
        Assert.False(otherStart.Enabled);
        Assert.NotNull(otherStart.Reason);
        Assert.Equal(visible.Id, Assert.Single(otherStart.TargetIds!));
        Assert.DoesNotContain(hidden.Id, JsonSerializer.Serialize(other, JsonSerializerOptions.Web));
    }

    [Fact]
    public async Task RestartKeepsOldArrayAndAllFiftyCompressedUndoPoints()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var playerId = Guid.NewGuid().ToString();
        string roomId, trackerId;
        await using (var original = new TactableApp(storage.DataPath))
        {
            using var http = original.CreateClient();
            roomId = await TableSession.Create(http, token);
            await using var player = new TableSession(original, playerId);
            await player.Join(roomId, "守卫", "p1", token);
            var view = await player.Apply(new { type = "tracker.create", name = "货物", value = 0 }, token);
            trackerId = Assert.Single(view.Trackers, tracker => tracker.Name == "货物").Id;
        }

        await using (var resumed = new TactableApp(storage.DataPath))
        {
            Assert.Single(Assert.Single(resumed.Services.GetRequiredService<RoomStore>().LoadActive()).UndoSnapshots);
            await using var player = new TableSession(resumed, playerId);
            await player.Connect(roomId, "守卫", token);
            for (var i = 0; i < 50; i++)
                await player.Apply(new { type = "tracker.adjust", trackerId, delta = 1 }, token);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        var saved = Assert.Single(restarted.Services.GetRequiredService<RoomStore>().LoadActive());
        Assert.Equal(Enumerable.Range(0, 50),
            saved.UndoSnapshots.Select(step => step.Board.Trackers.Single(t => t.Id == trackerId).Value));
        await using var rejoined = new TableSession(restarted, playerId);
        await rejoined.Connect(roomId, "守卫", token);
        var undone = await rejoined.Apply(new { type = "undo" }, token);
        Assert.Equal(49, undone.Trackers.Single(t => t.Id == trackerId).Value);
    }

    [Fact]
    public async Task LegacyRoomSnapshotLoadsWithFoundationDefaults()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var playerId = Guid.NewGuid().ToString();
        string roomId;
        await using (var original = new TactableApp(storage.DataPath))
        {
            using var http = original.CreateClient();
            roomId = await TableSession.Create(http, token);
            await using var player = new TableSession(original, playerId);
            await player.Join(roomId, "守卫", "p1", token);
            await player.Apply(new { type = "tracker.create", name = "货物", value = 3, requestId = "old-write" }, token);
        }

        await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(storage.DataPath, "tactable.db")
        }.ToString()))
        {
            await connection.OpenAsync(token);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE rooms
                SET snapshot = json_remove(snapshot, '$.undoSnapshots', '$.requestReplays', '$.log[0].batchId', '$.board.figureConditions')
                WHERE id = $id
                """;
            command.Parameters.AddWithValue("$id", roomId);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(token));
        }

        await using var restarted = new TactableApp(storage.DataPath);
        var persisted = Assert.Single(restarted.Services.GetRequiredService<RoomStore>().LoadActive());
        Assert.Empty(persisted.Board.FigureConditions.Instances);
        Assert.Empty(persisted.UndoSnapshots);
        Assert.Empty(persisted.RequestReplays);
        Assert.Null(persisted.PendingBatch);
        Assert.Null(Assert.Single(persisted.Log).BatchId);

        await using var reconnected = new TableSession(restarted, playerId);
        var view = await reconnected.Connect(roomId, "守卫", token);
        Assert.Equal("p1", view.You);
        Assert.Equal(3, Assert.Single(view.Trackers, tracker => tracker.Name == "货物").Value);
        Assert.Equal("activation", view.Action.Phase);
        Assert.Null(view.Action.ActivationId);
        Assert.Equal(0, view.Action.ActionsLeft);
        Assert.Equal(0, view.Action.MovementPoints);
        Assert.Equal(0, view.Action.StrainMoveUses);
        Assert.Null(view.Action.Choice);
    }
}

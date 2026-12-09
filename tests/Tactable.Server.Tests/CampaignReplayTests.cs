using Microsoft.Extensions.DependencyInjection;
using Tactable.Server.Storage;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class CampaignReplayTests
{
    [Fact]
    public async Task RoomFromBeforeRuleBatchesLoadsAndCanStillBePlayed()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        var playerId = Guid.NewGuid().ToString();
        await using var storage = new TactableApp();
        string roomId;

        await using (var original = new TactableApp(storage.DataPath))
        {
            using var http = original.CreateClient();
            roomId = await TableSession.Create(http, token);
            var database = original.Services.GetRequiredService<Database>();
            await using var connection = database.Open();
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE rooms SET snapshot = $snapshot WHERE id = $id";
            command.Parameters.AddWithValue("$id", roomId);
            // 按 8d3c2e3 的存档格式手写夹具，内容包仍走当时已有的 room_packages 表。
            command.Parameters.AddWithValue("$snapshot", $$"""
                {
                  "roomId": "{{roomId}}",
                  "code": "REPLAY",
                  "name": "旧货运站",
                  "mode": "skirmish",
                  "scenarioId": "supplies",
                  "updatedAt": "2026-01-01T00:00:00Z",
                  "seq": 3,
                  "seats": {
                    "p1": { "label": "守卫", "playerId": "{{playerId}}", "nickname": "哨兵" },
                    "p2": { "label": "运输队" }
                  },
                  "board": {
                    "map": { "id": "yard", "name": "货场", "width": 2, "height": 1, "terrain": [], "edges": [] },
                    "round": 2,
                    "initiative": "p1",
                    "phase": "activation",
                    "groups": [{ "id": "watch", "owner": "p1", "unitDefId": "guard", "label": "哨兵组",
                      "activated": false, "figureIds": ["guard-1"], "activationTokens": 1, "activationsUsed": 0 }],
                    "figures": [{ "id": "guard-1", "groupId": "watch", "owner": "p1", "unitDefId": "guard",
                      "label": "哨兵", "x": 0, "y": 0, "w": 1, "h": 1, "damage": 0, "strain": 0,
                      "conditions": [], "flags": {}, "defeated": false }],
                    "trackers": [{ "id": "cargo", "name": "货物", "owner": "p1", "value": 4 }]
                  },
                  "log": [{ "seq": 3, "at": "2026-01-01T00:00:00Z", "seat": "p1", "text": "货物登记", "undone": false }]
                }
                """);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(token));
        }

        await using var restarted = new TactableApp(storage.DataPath);
        var saved = Assert.Single(restarted.Services.GetRequiredService<RoomStore>().LoadActive());
        Assert.Empty(saved.UndoSnapshots);
        Assert.Empty(saved.RequestReplays);
        Assert.Null(saved.PendingBatch);
        Assert.Null(saved.Board.Attack);
        Assert.Empty(saved.Board.FigureConditions.Instances);
        Assert.Empty(saved.Board.Effects.Stats);

        await using var player = new TableSession(restarted, playerId);
        var view = await player.Connect(roomId, "哨兵", token);
        Assert.Equal("p1", view.You);
        Assert.Equal(2, view.Round);
        Assert.Equal(3, view.Seq);
        Assert.Equal("activation", view.Action.Phase);
        Assert.Equal("p1", view.Action.ActiveSeat);
        Assert.Equal(0, view.Action.MovementPoints);
        Assert.Null(view.Action.Choice);
        Assert.Empty(view.Action.Notices);
        Assert.Null(Assert.Single(view.Log).BatchId);
        Assert.Equal(4, Assert.Single(view.Trackers, tracker => tracker.Id == "cargo").Value);

        var updated = await player.Apply(new { type = "tracker.set", trackerId = "cargo", value = 5 }, token);
        Assert.Equal(4, updated.Seq);
        Assert.Equal(5, Assert.Single(updated.Trackers, tracker => tracker.Id == "cargo").Value);
    }
}

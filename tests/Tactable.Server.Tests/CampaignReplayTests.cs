using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Server.Storage;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class CampaignReplayTests
{
    [Fact]
    public async Task DepotPatrolRunsTwoRoundsAndSettlesTheMission()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenarios = package["scenarios"]!.AsArray();
        var scenario = scenarios[0]!;
        scenarios.RemoveAt(1);
        scenario["tokens"] = new JsonArray();
        scenario["zones"] = JsonNode.Parse("""[{"seat":"p2","name":"入口","cells":[[0,1],[0,2]]}]""");
        scenario["script"] = JsonNode.Parse("""
            {
              "briefing":{"text":"打开货场门并完成两轮巡查"},
              "objectives":[],
              "doors":[{"id":"gate","name":"货场门","edgeIds":["v:1,1"]}],
              "regions":[{"id":"watch","name":"岗哨","cells":[[1,1]]}],
              "setup":{"groups":[{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","regionId":"watch"}]},
              "events":[{"id":"opened","name":"货场门开启","story":{"text":"货场门开启"},"when":{"type":"door","doorId":"gate","state":"opened","count":1}}],
              "results":[{"id":"patrolled","when":{"type":"all","conditions":[
                {"type":"round","timing":"end","rounds":[2]},
                {"type":"door","doorId":"gate","state":"open"}]},"winner":"p2",
                "story":{"text":"巡查完毕"},"rewards":[{"seat":"p2","kind":"value","name":"资金","amount":3}]}]
            }
            """);
        var map = package["maps"]![0]!;
        map["terrain"] = JsonNode.Parse("""["....","....","...."]""");
        map["width"] = 4;
        map["height"] = 3;
        map["edges"] = JsonNode.Parse("""[{"id":"v:1,1","kind":"door","open":false}]""");

        var units = package["units"]!.AsArray();
        var sentry = units.Single(unit => (string?)unit?["id"] == "p1-unit-1")!;
        sentry["figures"] = 1;
        sentry["health"] = 7;
        sentry["defense"] = new JsonArray();
        var scout = units.Single(unit => (string?)unit?["id"] == "p2-unit-3")!;
        scout["attack"] = JsonNode.Parse("""{"type":"melee","dice":["strike"]}""");
        var die = package["dice"]!.AsArray().Single(item => (string?)item?["id"] == "strike")!;
        // 保留服务端掷骰路径，每个骰面给同样的伤害，让回放结果固定。
        foreach (var face in die["faces"]!.AsArray())
        {
            face!.AsObject().Clear();
            face["damage"] = 2;
        }

        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var opened = await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        Assert.Equal("打开货场门并完成两轮巡查", opened.Story?.Briefing.Text);
        Assert.Equal(1, opened.Round);
        Assert.Equal("p2", opened.Action.ActiveSeat);
        var lead = Assert.Single(opened.Figures, figure => figure.Owner == "p2" && figure.Y == 1);
        var partner = Assert.Single(opened.Figures, figure => figure.Owner == "p2" && figure.Id != lead.Id);
        var guard = Assert.Single(opened.Figures, figure => figure.Owner == "p1");
        Assert.False(Assert.Single(opened.Map.Edges).Open);

        await Start(hero, lead);
        var interacted = await hero.Apply(new { type = "interact", figureId = lead.Id, target = new { kind = "door", id = "gate" } }, token);
        Assert.Equal(1, interacted.Action.ActionsLeft);
        Assert.True(Assert.Single(interacted.Map.Edges).Open);
        Assert.Contains(interacted.Story!.Events, item => item.Id == "opened");
        var handedOff = await hero.Apply(new { type = "activation.end" }, token);
        Assert.Equal("p1", handedOff.Action.ActiveSeat);
        await Pass(officer, guard);
        var status = await Pass(hero, partner);
        Assert.Equal("status", status.Action.Phase);
        Assert.Null(status.Story!.Result);

        var next = await officer.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal(2, next.Round);
        Assert.Equal("p2", next.Action.ActiveSeat);
        Assert.All(next.Groups, group => Assert.Equal(0, group.ActivationsUsed));
        await Start(hero, lead);
        var attacked = await hero.Apply(new
        {
            type = "attack.declare", attackerFigureId = lead.Id, target = new { kind = "figure", id = guard.Id }
        }, token);
        Assert.Equal(2, Assert.Single(attacked.Figures, item => item.Id == guard.Id).Damage);
        Assert.True(Assert.Single(attacked.Rolls).Tally?.Hit);
        Assert.Equal(1, attacked.Action.ActionsLeft);
        await hero.Apply(new { type = "activation.end" }, token);
        await Pass(officer, guard);
        Assert.Equal("status", (await Pass(hero, partner)).Action.Phase);

        var ended = await officer.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal("ended", ended.Action.Phase);
        var result = ended.Story!.Result!;
        Assert.Equal("patrolled", result.Id);
        Assert.Equal("p2", result.Winner);
        var preview = result.RewardPreview!;
        Assert.Equal(3, Assert.Single(preview.Sides.P2.Values).Value);
        var settled = await hero.Apply(new { type = "campaign.settle", campaignVersion = ended.CampaignVersion, sides = preview.Sides }, token);
        Assert.Equal("settled", settled.CampaignTaskStatus);
        var campaign = (await http.GetFromJsonAsync<JsonObject>($"/api/campaigns/{settled.CampaignId}", token))!;
        Assert.Single(campaign["tasks"]!.AsArray());
        Assert.Equal(3, (int)campaign["sides"]!["p2"]!["values"]![0]!["value"]!);

        Task<TableView> Start(TableSession player, FigureView figure) =>
            player.Apply(new { type = "activation.start", groupId = figure.GroupId, figureId = figure.Id }, token);

        async Task<TableView> Pass(TableSession player, FigureView figure)
        {
            Assert.Equal(2, (await Start(player, figure)).Action.ActionsLeft);
            return await player.Apply(new { type = "activation.end" }, token);
        }
    }

    [Fact]
    public async Task RoomFromBeforeRuleBatchesLoadsAndCanStillBePlayed()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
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
        Assert.Null(Assert.Single(view.Figures).Speed);
        Assert.Null(view.Action.Choice);
        Assert.Empty(view.Action.Notices);
        Assert.Null(Assert.Single(view.Log).BatchId);
        Assert.Equal(4, Assert.Single(view.Trackers, tracker => tracker.Id == "cargo").Value);

        var updated = await player.Apply(new { type = "tracker.set", trackerId = "cargo", value = 5 }, token);
        Assert.Equal(4, updated.Seq);
        Assert.Equal(5, Assert.Single(updated.Trackers, tracker => tracker.Id == "cargo").Value);
    }
}

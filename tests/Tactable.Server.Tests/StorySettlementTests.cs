using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class StorySettlementTests
{
    [Theory]
    [InlineData(8, 0)]
    [InlineData(9, 50)]
    public async Task RewardUsesSelectedFiguresDamageAfterEvacuation(int damage, int credits)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"guard","unitDefId":"p1-unit-3","seat":"p1","regionId":"depot"},
             {"ref":"reserve","unitDefId":"p1-unit-1","seat":"p1","reserve":true}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"exit","name":"守卫撤离","mode":"manual","when":{"type":"manual"},
              "hint":{"text":"确认守卫由仓库离场"},
              "actions":[{"type":"figure.evacuate","selector":{"groupRef":"guard"},"regionId":"depot"}]}]
            """);
        script["results"] = JsonNode.Parse("""
            [{"id":"done","winner":"p1","story":{"text":"守卫离开仓库"},
              "when":{"type":"figure","selector":{"groupRef":"guard"},"state":"evacuated"},
              "rewards":[
                {"seat":"p2","kind":"value","name":"信用点","unit":"perHero","amount":25,
                 "when":{"type":"figureDamage","selector":{"groupRef":"guard","wasDeployed":true},
                         "op":"gte","value":9}},
                {"seat":"p2","kind":"value","name":"信用点","amount":60,
                 "when":{"type":"figureDamage","selector":{"groupRef":"guard","onMap":true},
                         "op":"gte","value":9}},
                {"seat":"p2","kind":"value","name":"信用点","amount":70,
                 "when":{"type":"figureDamage","selector":{"groupRef":"reserve","wasDeployed":true,"match":"all"},
                         "op":"eq","value":0}}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var start = await officer.Join(room, "指挥官", "p1", token);
        var guard = Assert.Single(start.Figures, figure => figure.Owner == "p1" && figure.X is not null);
        var damaged = await officer.Apply(new { type = "figure.adjust", figureId = guard.Id, damage }, token);
        Assert.Equal(damage, damaged.Figures.Single(figure => figure.Id == guard.Id).Damage);

        var ended = await officer.Apply(new { type = "story.trigger", eventId = "exit" }, token);
        var departed = ended.Figures.Single(figure => figure.Id == guard.Id);
        Assert.True(departed.Evacuated);
        Assert.Equal(damage, departed.Damage);
        var preview = Assert.IsType<Campaigns.RewardPreview>(ended.Story!.Result!.RewardPreview);
        Assert.Equal(credits, preview.Sides.P2.Values.Where(value => value.Name == "信用点").Sum(value => value.Value));
    }

    [Fact]
    public async Task ConfirmedResultsRunForcedQueueBeforeOpeningChosenBranch()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var book = package["storybooks"]![0]!;
        book["missions"] = JsonNode.Parse("""
            [{"id":"first","scenarioId":"supplies","kind":"intro"},
             {"id":"forced","scenarioId":"supplies","kind":"forced"},
             {"id":"last-forced","scenarioId":"supplies","kind":"forced"},
             {"id":"side-a","scenarioId":"supplies","kind":"side"},
             {"id":"side-b","scenarioId":"supplies","kind":"side"},
             {"id":"last","scenarioId":"supplies","kind":"finale"}]
            """);
        book["opening"] = JsonNode.Parse("""
            {"text":{"text":"集合"},"rewards":[{"seat":"p1","kind":"value","name":"经验值","amount":2}]}
            """);
        book["flow"] = JsonNode.Parse("""
            {"start":"opening","steps":[
              {"id":"opening","kind":"mission","missionId":"first","threatLevel":4,
               "after":{"text":"补充装备"},"byResult":{
                "done":{"next":"after-branch","epilogue":{"text":"补给抵达"},
                "rewards":[{"seat":"p1","kind":"value","name":"经验值","amount":3}]} }},
              {"id":"branches","kind":"choice","chooseBy":"p2","missionIds":["side-a","side-b"],
               "skipTo":"after-branch","byResult":{"done":{"campaignWinner":"p1","forced":["forced","last-forced","last-forced"],
                "epilogue":{"text":"仓库交回守卫"}}}},
              {"id":"after-branch","kind":"mission","missionId":"last"}
            ]}
            """);
        package["effects"] = JsonNode.Parse("""
            [
              {"id":"opening-route","schemaVersion":1,"source":{"kind":"mission","ref":"first"},
               "mode":"triggered","timing":["mission.end"],
               "operations":[{"type":"missionRoute","storybookId":"depot","forced":["forced"]}]},
              {"id":"settlement-route","schemaVersion":1,"source":{"kind":"mission","ref":"first"},
               "mode":"triggered","timing":["campaign.settle"],
               "conditions":{"type":"compare","ref":"mission.resultId","operator":"eq","value":"done"},
               "operations":[{"type":"missionRoute","storybookId":"depot","next":"branches"}]},
              {"id":"forced-route","schemaVersion":1,"source":{"kind":"mission","ref":"forced"},
               "mode":"triggered","timing":["campaign.settle"],
               "operations":[{"type":"missionRoute","storybookId":"depot","forced":["forced"]}]}
            ]
            """);
        var script = package["scenarios"]![0]!["script"]!;
        script["results"]![0]!["rewards"] = JsonNode.Parse("""
            [
              {"seat":"p2","kind":"value","name":"经验值","unit":"eachHero","amount":1},
              {"seat":"p2","kind":"value","name":"信用点","unit":"perHero","amount":5},
              {"seat":"p1","kind":"item","name":"工具箱","cardDefId":"p1-card-01","amount":1},
              {"seat":"p1","kind":"value","name":"威胁奖励","unit":"perTrackerStep","trackerId":"threat-level","step":2,"amount":4,
                 "when":{"type":"result","resultId":"done"}},
              {"seat":"p2","kind":"note","name":"清点完成"}
            ]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();
        var hooks = app.Services.GetRequiredService<RuleHooks>();
        var settleRuns = 0;
        var fail = false;
        hooks.Register(RuleTiming.CampaignSettle, RuleHookScope.Mission, 0, "test.settle", (rules, trigger) =>
        {
            var values = trigger.Data!.Value.GetProperty("values");
            Assert.Equal(rules.Room.MissionId, values.GetProperty("mission.id").GetString());
            Assert.Equal("done", values.GetProperty("mission.resultId").GetString());
            settleRuns++;
            var index = rules.Board.Trackers.FindIndex(tracker => tracker.Id == "threat");
            rules.Board.Trackers[index] = rules.Board.Trackers[index] with { Value = 13 };
            rules.Log("test.settle", "清点仓库");
            if (fail)
                throw new OperationError("清点失败");
        });
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        http.DefaultRequestHeaders.Add("X-Player-Id", hero.PlayerId);
        var side = new { values = Array.Empty<object>(), items = Array.Empty<object>() };
        using var created = await http.PostAsJsonAsync("/api/campaigns", new
        {
            name = "补给流程", packageId = "story-test", storybookId = "depot", seat = "p2", sides = new { p1 = side, p2 = side },
            heroes = StoryDataTests.Heroes(firstId: "leader")
        }, token);
        created.EnsureSuccessStatusCode();
        var id = (string)(await created.Content.ReadFromJsonAsync<JsonObject>(token))!["id"]!;
        var path = $"/api/campaigns/{id}";

        async Task<string> Start(string mission)
        {
            using var response = await http.PostAsJsonAsync("/api/rooms",
                new { name = "补给任务", mode = "campaign", campaignId = id, missionId = mission }, token);
            response.EnsureSuccessStatusCode();
            return (string)(await response.Content.ReadFromJsonAsync<JsonObject>(token))!["roomId"]!;
        }
        async Task<JsonObject> Load() => (await http.GetFromJsonAsync<JsonObject>(path, token))!;

        var roomId = await Start("first");
        var first = await hero.Connect(roomId, "英雄", token);
        await officer.Join(roomId, "指挥官", "p1", token);
        Assert.Equal(1, first.CampaignVersion);
        Assert.Equal("集合", first.Story?.Opening?.Text);
        Assert.False((await hero.Do(new { type = "campaign.settle", sides = new { p1 = side, p2 = side } }, token)).Ok);
        var ended = await officer.Apply(new { type = "story.end", resultId = "done" }, token);
        var result = Assert.IsType<Stories.StoryResultView>(ended.Story!.Result);
        Assert.Equal("补给抵达", result.Epilogue?.Text);
        Assert.Equal("补充装备", result.After?.Text);
        var preview = Assert.IsType<Campaigns.RewardPreview>(result.RewardPreview);
        Assert.Equal(2, preview.CampaignVersion);
        Assert.Equal(2, ended.CampaignVersion);
        Assert.Equal(5, preview.Sides.P1.Values.Single(value => value.Name == "经验值").Value);
        Assert.Equal(8, preview.Sides.P1.Values.Single(value => value.Name == "威胁奖励").Value);
        Assert.Equal(new[] { "巡线员", "巡查员 2" }, preview.Sides.P2.Values.Where(value => value.Name == "经验值").Select(value => value.Group));
        Assert.Equal(10, preview.Sides.P2.Values.Single(value => value.Name == "信用点").Value);
        Assert.Equal("p1-card-01", Assert.Single(preview.Sides.P1.Items).CardDefId);
        Assert.Equal("清点完成", Assert.Single(preview.Notes));
        Assert.Contains(preview.Calculations!, line => line.Text.Contains("开场奖励") && line.Text.Contains("固定 2"));
        Assert.Contains(preview.Calculations!, line => line.Text.Contains("每名英雄 5 × 2 = 10"));
        Assert.Contains(preview.Calculations!, line => line.Text.Contains("每 2 点一份") && line.Text.Contains("4 × 2 = 8"));
        Assert.NotNull((await Load())["activeRoomId"]);
        Assert.Null((await hero.Apply(new { type = "undo" }, token)).Story?.Result);
        ended = await officer.Apply(new { type = "story.end", resultId = "done" }, token);
        var before = await Load();
        var sides = ended.Story!.Result!.RewardPreview!.Sides;
        var rejected = await hero.Do(new { type = "campaign.settle", sides, campaignVersion = 1 }, token);
        Assert.False(rejected.Ok);
        Assert.Equal("campaign_version_conflict", rejected.Code);
        Assert.Equal(2, rejected.Campaign?.Version);
        Assert.Equal("p2", rejected.Campaign?.Story?.You);
        Assert.True(JsonNode.DeepEquals(before, await Load()));
        Assert.Equal(0, settleRuns);
        var settle = new { type = "campaign.settle", sides, campaignVersion = 2, notes = "确认", requestId = "settle" };
        fail = true;
        Assert.Equal("清点失败", (await hero.Do(new { type = "campaign.settle", sides, campaignVersion = 2 }, token)).Error);
        Assert.True(JsonNode.DeepEquals(before, await Load()));
        var stillEnded = await hero.Invoke<TableView>("JoinRoom", [roomId, hero.PlayerId, "英雄"], token);
        Assert.Equal(ended.Seq, stillEnded.Seq);
        Assert.DoesNotContain(stillEnded.Log, log => log.Text == "清点仓库");
        Assert.Equal(ended.Trackers, stillEnded.Trackers);
        fail = false;
        var settled = await hero.Apply(settle, token);
        Assert.Equal(2, settleRuns);
        var hookLog = Assert.Single(settled.Log, entry => entry.Text == "清点仓库");
        Assert.Single(settled.Log, entry => entry.Text.Contains("经验值 0 → 5（+5）"));
        Assert.Single(settled.Log, entry => entry.Text.Contains("工具箱 数量 0 → 1"));
        Assert.Equal(settled.Seq, hookLog.Seq);
        Assert.All(settled.Log.Where(entry => entry.Seq == settled.Seq), entry => Assert.Equal(hookLog.BatchId, entry.BatchId));
        Assert.Equal(13, settled.Trackers.Single(tracker => tracker.Id == "threat").Value);
        Assert.Equal(settled.Seq, (await hero.Do(settle, token)).Seq);
        Assert.Equal(2, settleRuns);
        Assert.Equal(ended.Seq + 1, settled.Seq);
        Assert.Equal(3, settled.CampaignVersion);
        Assert.Equal(2, settled.Story?.Result?.RewardPreview?.CampaignVersion);
        var duplicate = await hero.Do(new { type = "campaign.settle", sides, campaignVersion = 2 }, token);
        Assert.Equal("campaign_version_conflict", duplicate.Code);
        Assert.Equal(3, duplicate.Campaign?.Version);

        var progressed = await Load();
        Assert.Equal("forced", (string?)progressed["story"]?["next"]?[0]);
        Assert.Equal("forced", (string?)progressed["story"]?["nextKind"]);
        Assert.Equal("forced", (string?)Assert.Single(progressed["story"]!["forcedQueue"]!.AsArray()));
        Assert.Equal("补给抵达", (string?)progressed["tasks"]?[0]?["epilogue"]?["text"]);
        Assert.Equal("branches", (string?)progressed["tasks"]?[0]?["nextStepId"]);

        using var officerHttp = app.CreateClient();
        officerHttp.DefaultRequestHeaders.Add("X-Player-Id", officer.PlayerId);
        foreach (var (client, player, nickname, seat) in new[]
        {
            (http, hero, "英雄", "p2"),
            (officerHttp, officer, "指挥官", "p1")
        })
        {
            var campaign = (await client.GetFromJsonAsync<JsonObject>(path, token))!;
            var task = Assert.Single(campaign["tasks"]!.AsArray())!;
            Assert.Equal("settled", (string?)task["status"]);
            Assert.Equal("done", (string?)task["resultId"]);
            var reviewRoomId = (string)task["roomId"]!;
            Assert.Equal(roomId, reviewRoomId);
            var review = await player.Invoke<TableView>("JoinRoom", [reviewRoomId, player.PlayerId, nickname], token);
            Assert.Equal(seat, review.You);
            Assert.Equal(id, review.CampaignId);
            Assert.Equal("settled", review.CampaignTaskStatus);
            Assert.Equal(settled.Seq, review.Seq);
            Assert.Equal(result.Story, review.Story?.Result?.Story);
            Assert.Equal(result.After, review.Story?.Result?.After);
            Assert.NotNull(review.Story?.Result?.RewardPreview);
        }
        Assert.True(JsonNode.DeepEquals(progressed, await Load()));

        Assert.False(progressed["story"]!.AsObject().ContainsKey("skippableStepId"));
        using var forcedSkip = await http.PostAsJsonAsync($"{path}/story/skip", new { stepId = "branches" }, token);
        Assert.Equal(HttpStatusCode.Conflict, forcedSkip.StatusCode);
        var forcedRoomId = await Start("forced");
        var forcedView = await hero.Invoke<Table.TableView>("JoinRoom", [forcedRoomId, hero.PlayerId, "英雄"], token);
        await officer.Invoke<Table.TableView>("JoinRoom", [forcedRoomId, officer.PlayerId, "指挥官"], token);
        Assert.Equal(4, forcedView.Trackers.Single(tracker => tracker.Id == "threat-level").Value);
        Assert.Null(forcedView.Story?.Opening);
        Assert.NotEqual(13, forcedView.Trackers.Single(tracker => tracker.Id == "threat").Value);
        Assert.Equal(first.Map.Id, forcedView.Map.Id);
        var forced = await officer.Apply(new { type = "story.end", resultId = "done" }, token);
        await hero.Apply(new { type = "campaign.settle", sides = forced.Story!.Result!.RewardPreview!.Sides }, token);

        using var registered = await http.PutAsJsonAsync($"{path}/story/side-choices", new { missionIds = new[] { "side-b", "unavailable" } }, token);
        registered.EnsureSuccessStatusCode();
        var filtered = (await Load())["story"]!;
        Assert.Equal("side-b", (string?)Assert.Single(filtered["next"]!.AsArray()));
        Assert.Equal("side-b", (string?)Assert.Single(filtered["sideChoices"]!.AsArray()));
        using var reset = await http.PutAsJsonAsync($"{path}/story/side-choices", new { missionIds = Array.Empty<string>() }, token);
        reset.EnsureSuccessStatusCode();
        var restored = (await Load())["story"]!;
        Assert.False(restored.AsObject().ContainsKey("sideChoices"));
        Assert.Equal(new[] { "side-a", "side-b" }, restored["next"]!.AsArray().Select(id => (string?)id));
        Assert.Equal("branches", (string?)restored["skippableStepId"]);
        var choice = restored["choice"]!;
        Assert.Equal("campaign.sideMission", (string?)choice["kind"]);
        Assert.Equal(new[] { "mission:side-a", "mission:side-b", "skip" },
            choice["options"]!.AsArray().Select(option => (string?)option!["id"]));
        var officerStory = (await officerHttp.GetFromJsonAsync<JsonObject>(path, token))!["story"]!;
        Assert.Equal("p2", (string?)officerStory["waitingFor"]);
        Assert.Null(officerStory["choice"]!["id"]);
        var selection = new { choiceId = (string)choice["id"]!, optionId = "mission:side-b", version = (int)(await Load())["version"]! };
        using var denied = await officerHttp.PostAsJsonAsync($"{path}/story/choice", selection, token);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        await using (var restarted = new TactableApp(app.DataPath))
        {
            using var client = restarted.CreateClient();
            client.DefaultRequestHeaders.Add("X-Player-Id", hero.PlayerId);
            var reloaded = (await client.GetFromJsonAsync<JsonObject>(path, token))!["story"]!;
            Assert.True(JsonNode.DeepEquals(choice, reloaded["choice"]));
            await using var reconnected = new TableSession(restarted, hero.PlayerId);
            var restoredRoom = await reconnected.Connect(roomId, "英雄", token);
            Assert.Contains(restoredRoom.Log, entry => entry == hookLog);
        }

        var beforeArchive = await Load();
        using var archived = await http.PostAsync($"/api/rooms/{roomId}/archive", null, token);
        Assert.Equal(HttpStatusCode.NoContent, archived.StatusCode);
        var unavailable = await Assert.ThrowsAsync<Microsoft.AspNetCore.SignalR.HubException>(() =>
            hero.Invoke<TableView>("JoinRoom", [roomId, hero.PlayerId, "英雄"], token));
        Assert.Contains("房间不存在或已归档", unavailable.Message);
        Assert.True(JsonNode.DeepEquals(beforeArchive, await Load()));

        using var chosen = await http.PostAsJsonAsync($"{path}/story/choice", selection, token);
        chosen.EnsureSuccessStatusCode();
        var sideRoomId = (string)(await chosen.Content.ReadFromJsonAsync<JsonObject>(token))!["roomId"]!;
        using var repeatedChoice = await http.PostAsJsonAsync($"{path}/story/choice", selection, token);
        Assert.Equal(HttpStatusCode.Conflict, repeatedChoice.StatusCode);
        await hero.Invoke<Table.TableView>("JoinRoom", [sideRoomId, hero.PlayerId, "英雄"], token);
        await officer.Invoke<Table.TableView>("JoinRoom", [sideRoomId, officer.PlayerId, "指挥官"], token);
        var final = await officer.Apply(new { type = "story.end", resultId = "done" }, token);
        await hero.Apply(new { type = "campaign.settle", sides = final.Story!.Result!.RewardPreview!.Sides }, token);

        var pending = (await Load())["story"]!;
        Assert.Equal("last-forced", (string?)Assert.Single(pending["forcedQueue"]!.AsArray()));
        Assert.Equal("last-forced", (string?)pending["next"]?[0]);
        Assert.Null(pending["campaignWinner"]);
        Assert.Null(pending["epilogue"]);

        var lastRoomId = await Start("last-forced");
        await hero.Invoke<TableView>("JoinRoom", [lastRoomId, hero.PlayerId, "英雄"], token);
        await officer.Invoke<TableView>("JoinRoom", [lastRoomId, officer.PlayerId, "指挥官"], token);
        var last = await officer.Apply(new { type = "story.end", resultId = "done" }, token);
        await hero.Apply(new { type = "campaign.settle", sides = last.Story!.Result!.RewardPreview!.Sides }, token);

        var complete = await Load();
        Assert.Equal("p1", (string?)complete["story"]?["campaignWinner"]);
        Assert.Equal("epilogue", (string?)complete["story"]?["nextKind"]);
        Assert.Equal("仓库交回守卫", (string?)complete["story"]?["epilogue"]?["text"]);
        Assert.Empty(complete["story"]!["next"]!.AsArray());
        Assert.Equal(4, complete["tasks"]!.AsArray().Count);

        // 模拟尾声字段加入前的存档，胜方和尾声可从终局主线结果恢复。
        using var connection = app.Services.GetRequiredService<Database>().Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE campaigns
            SET document = json_remove(document, '$.story.epilogue', '$.story.pendingEpilogue', '$.story.campaignWinner')
            WHERE id = $id
            """;
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
        var legacy = (await Load())["story"]!;
        Assert.Equal("仓库交回守卫", (string?)legacy["epilogue"]?["text"]);
        Assert.Equal("p1", (string?)legacy["campaignWinner"]);

        // 模拟旧版本在终局结算时把已打过的强制任务重新加入队列。
        command.CommandText = """
            UPDATE campaigns SET document = json_set(document,
                '$.story.forced', json('[{"missionId":"forced","threatLevel":4}]'),
                '$.story.pendingWinner', 'p1',
                '$.story.pendingEpilogue', json('{"text":"仓库交回守卫"}'))
            WHERE id = $id
            """;
        Assert.Equal(1, command.ExecuteNonQuery());
        await using var repaired = new TactableApp(app.DataPath);
        using var repairedClient = repaired.CreateClient();
        repairedClient.DefaultRequestHeaders.Add("X-Player-Id", hero.PlayerId);
        var repairedCampaign = (await repairedClient.GetFromJsonAsync<JsonObject>(path, token))!;
        Assert.Null(repairedCampaign["story"]!["forcedQueue"]);
        Assert.Equal("epilogue", (string?)repairedCampaign["story"]!["nextKind"]);
        Assert.Equal("p1", (string?)repairedCampaign["story"]!["campaignWinner"]);
        Assert.Equal("仓库交回守卫", (string?)repairedCampaign["story"]!["epilogue"]!["text"]);
        Assert.Equal(4, repairedCampaign["tasks"]!.AsArray().Count);
    }

    [Theory]
    [InlineData("mission")]
    [InlineData("choice")]
    public async Task SettledStoryMissionCannotOpenAgainButAbandonedRoomCanReopen(string nextKind)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await using var officer = new TableSession(app);
        http.DefaultRequestHeaders.Add("X-Player-Id", officer.PlayerId);
        var package = await StoryDataTests.StoryPackage(http);
        var book = package["storybooks"]![0]!;
        book["missions"] = JsonNode.Parse("""
            [{"id":"first","scenarioId":"supplies","kind":"story"},
             {"id":"next","scenarioId":"supplies","kind":"finale"}]
            """);
        book["flow"] = JsonNode.Parse("""
            {"start":"opening","steps":[
                {"id":"opening","kind":"mission","missionId":"first","next":"repeat"},
                {"id":"repeat","kind":"mission","missionId":"first"}]}
            """);
        if (nextKind == "choice")
            book["flow"]!["steps"]![1] = JsonNode.Parse("""
                {"id":"repeat","kind":"choice","chooseBy":"p1","missionIds":["first","next"]}
                """);
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();
        var side = new { values = Array.Empty<object>(), items = Array.Empty<object>() };
        using var created = await http.PostAsJsonAsync("/api/campaigns", new
        {
            name = "补给路线", packageId = "story-test", storybookId = "depot", seat = "p1",
            sides = new { p1 = side, p2 = side }, heroes = StoryDataTests.Heroes()
        }, token);
        created.EnsureSuccessStatusCode();
        var id = (string)(await created.Content.ReadFromJsonAsync<JsonObject>(token))!["id"]!;
        var request = new { name = "补给任务", mode = "campaign", campaignId = id, missionId = "first" };

        using var firstRoom = await http.PostAsJsonAsync("/api/rooms", request, token);
        firstRoom.EnsureSuccessStatusCode();
        var abandonedId = (string)(await firstRoom.Content.ReadFromJsonAsync<JsonObject>(token))!["roomId"]!;
        using var archived = await http.PostAsync($"/api/rooms/{abandonedId}/archive", null, token);
        archived.EnsureSuccessStatusCode();
        using var reopened = await http.PostAsJsonAsync("/api/rooms", request, token);
        reopened.EnsureSuccessStatusCode();
        var roomId = (string)(await reopened.Content.ReadFromJsonAsync<JsonObject>(token))!["roomId"]!;
        await officer.Connect(roomId, "指挥官", token);
        var ended = await officer.Apply(new { type = "story.end", resultId = "done" }, token);
        await officer.Apply(new { type = "campaign.settle", sides = ended.Story!.Result!.RewardPreview!.Sides }, token);

        var campaign = (await http.GetFromJsonAsync<JsonObject>($"/api/campaigns/{id}", token))!;
        var available = campaign["story"]!["next"]!.AsArray();
        if (nextKind == "choice")
            Assert.Equal("next", (string?)Assert.Single(available));
        else
            Assert.Empty(available);
        using var denied = await http.PostAsJsonAsync("/api/rooms", request, token);
        Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
    }

}

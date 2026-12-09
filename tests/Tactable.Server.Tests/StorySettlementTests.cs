using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Tactable.Server.Tests;

public sealed class StorySettlementTests
{
    [Fact]
    public async Task ConfirmedResultsRunForcedQueueBeforeOpeningChosenBranch()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var book = package["storybooks"]![0]!;
        book["missions"] = JsonNode.Parse("""
            [{"id":"first","scenarioId":"supplies","kind":"intro"},
             {"id":"forced","scenarioId":"supplies","kind":"forced"},
             {"id":"side-a","scenarioId":"supplies","kind":"side"},
             {"id":"side-b","scenarioId":"supplies","kind":"side"},
             {"id":"last","scenarioId":"supplies","kind":"finale"}]
            """);
        book["opening"] = JsonNode.Parse("""
            {"text":{"text":"集合"},"rewards":[{"seat":"p1","kind":"value","name":"经验","amount":2}]}
            """);
        book["flow"] = JsonNode.Parse("""
            {"start":"opening","steps":[
              {"id":"opening","kind":"mission","missionId":"first","threatLevel":4,
               "after":{"text":"补充装备"},"byResult":{
                "done":{"next":"branches","forced":["forced"],"epilogue":{"text":"补给抵达"},
                "rewards":[{"seat":"p1","kind":"value","name":"经验","amount":3}]} }},
              {"id":"branches","kind":"choice","chooseBy":"p2","missionIds":["side-a","side-b"],
               "skipTo":"after-branch","byResult":{"done":{"campaignWinner":"p2"}}},
              {"id":"after-branch","kind":"mission","missionId":"last"}
            ]}
            """);
        var script = package["scenarios"]![0]!["script"]!;
        script["results"]![0]!["rewards"] = JsonNode.Parse("""
            [
              {"seat":"p2","kind":"value","name":"经验","unit":"eachHero","amount":1},
              {"seat":"p2","kind":"value","name":"补给","unit":"perHero","amount":5},
              {"seat":"p1","kind":"item","name":"工具箱","cardDefId":"p1-card-01","amount":1},
              {"seat":"p1","kind":"value","name":"威胁奖励","unit":"perTrackerStep","trackerId":"threat-level","step":2,"amount":4,
                 "when":{"type":"result","resultId":"done"}},
              {"seat":"p2","kind":"note","name":"清点完成"}
            ]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();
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
        Assert.Equal(5, preview.Sides.P1.Values.Single(value => value.Name == "经验").Value);
        Assert.Equal(8, preview.Sides.P1.Values.Single(value => value.Name == "威胁奖励").Value);
        Assert.Equal(new[] { "巡线员", "巡查员 2" }, preview.Sides.P2.Values.Where(value => value.Name == "经验").Select(value => value.Group));
        Assert.Equal(10, preview.Sides.P2.Values.Single(value => value.Name == "补给").Value);
        Assert.Equal("p1-card-01", Assert.Single(preview.Sides.P1.Items).CardDefId);
        Assert.Equal("清点完成", Assert.Single(preview.Notes));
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
        var settled = await hero.Apply(new { type = "campaign.settle", sides, campaignVersion = 2, notes = "确认" }, token);
        Assert.Equal(ended.Seq + 1, settled.Seq);
        Assert.Equal(3, settled.CampaignVersion);
        Assert.Equal(2, settled.Story?.Result?.RewardPreview?.CampaignVersion);
        var duplicate = await hero.Do(new { type = "campaign.settle", sides, campaignVersion = 2 }, token);
        Assert.Equal("campaign_version_conflict", duplicate.Code);
        Assert.Equal(3, duplicate.Campaign?.Version);

        var progressed = await Load();
        Assert.Equal("forced", (string?)progressed["story"]?["next"]?[0]);
        Assert.Equal("branches", (string?)progressed["tasks"]?[0]?["nextStepId"]);
        Assert.False(progressed["story"]!.AsObject().ContainsKey("skippableStepId"));
        using var forcedSkip = await http.PostAsJsonAsync($"{path}/story/skip", new { stepId = "branches" }, token);
        Assert.Equal(HttpStatusCode.Conflict, forcedSkip.StatusCode);
        var forcedRoomId = await Start("forced");
        var forcedView = await hero.Invoke<Table.TableView>("JoinRoom", [forcedRoomId, hero.PlayerId, "英雄"], token);
        await officer.Invoke<Table.TableView>("JoinRoom", [forcedRoomId, officer.PlayerId, "指挥官"], token);
        Assert.Equal(4, forcedView.Trackers.Single(tracker => tracker.Id == "threat-level").Value);
        Assert.Null(forcedView.Story?.Opening);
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
        using var officerHttp = app.CreateClient();
        officerHttp.DefaultRequestHeaders.Add("X-Player-Id", officer.PlayerId);
        using var denied = await officerHttp.PostAsJsonAsync("/api/rooms",
            new { name = "支线", mode = "campaign", campaignId = id, missionId = "side-b" }, token);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var sideRoomId = await Start("side-b");
        await hero.Invoke<Table.TableView>("JoinRoom", [sideRoomId, hero.PlayerId, "英雄"], token);
        await officer.Invoke<Table.TableView>("JoinRoom", [sideRoomId, officer.PlayerId, "指挥官"], token);
        var final = await officer.Apply(new { type = "story.end", resultId = "done" }, token);
        await hero.Apply(new { type = "campaign.settle", sides = final.Story!.Result!.RewardPreview!.Sides }, token);

        var complete = await Load();
        Assert.Equal("p2", (string?)complete["story"]?["campaignWinner"]);
        Assert.Empty(complete["story"]!["next"]!.AsArray());
        Assert.Equal(3, complete["tasks"]!.AsArray().Count);
    }
}

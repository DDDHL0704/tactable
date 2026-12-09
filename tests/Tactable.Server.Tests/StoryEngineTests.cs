using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Tactable.Server.Tests;

public sealed class StoryEngineTests
{
    [Fact]
    public async Task OpeningRoundCascadeAndUndoKeepStoryAndBoardInOneBatch()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        var script = scenario["script"]!;
        script["regions"] = JsonNode.Parse("""[{"id":"depot","name":"仓库","cells":[[1,1],[2,1],[3,1]]}]""");
        script["doors"] = JsonNode.Parse("""[{"id":"north","edgeIds":["v:6,4"]}]""");
        script["setup"]!["round"] = 2;
        script["setup"]!["groups"]![0]!["regionId"] = "depot";
        script["events"] = JsonNode.Parse("""
            [
              {"id":"start","name":"就位","when":{"type":"round","timing":"start","rounds":[2]},
                "actions":[{"type":"tracker.adjust","id":"threat","delta":1}]},
              {"id":"status","name":"检查","when":{"type":"round","timing":"statusStart","rounds":[2]},
                "actions":[{"type":"door.set","doorId":"north","state":"open"}]},
              {"id":"open","name":"北门开启","when":{"type":"door","state":"opened","doorId":"north","count":1},
                "actions":[{"type":"deploy","groupRef":"guard"},{"type":"event.run","eventId":"uncover"}]},
              {"id":"uncover","name":"补给到达","when":{"type":"event","eventId":"open","timing":"now"},
                "actions":[{"type":"token.flip","ref":"crate"}]},
              {"id":"end","name":"补给齐全","when":{"type":"all","conditions":[
                {"type":"round","timing":"end","rounds":[2]},{"type":"tracker","id":"threat","op":"eq","value":3}]},
                "actions":[{"type":"mission.end","resultId":"done"}]}
            ]
            """);
        package["storybooks"]![0]!["flow"]!["steps"]![0]!["threatLevel"] = 3;
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        await using var hero = new TableSession(app);
        var roomId = await Start(http, hero.PlayerId, token);
        var first = await hero.Connect(roomId, "英雄", token);
        Assert.DoesNotContain(first.Groups, group => group.Owner == "p1");
        Assert.Equal(2, first.Round);
        Assert.Equal(1, first.Trackers.Single(item => item.Id == "threat").Value);
        Assert.Equal(3, first.Trackers.Single(item => item.Id == "threat-level").Value);
        Assert.Equal("暗面标记", first.Tokens[0].Label);

        await using var officer = new TableSession(app);
        await officer.Join(roomId, "守卫", "p1", token);
        var status = await hero.Apply(new { type = "round.end" }, token);
        Assert.Equal(2, status.Round);
        Assert.Equal("status", status.Phase);
        Assert.Null(status.Story?.Result);
        Assert.Equal(4, status.Trackers.Single(item => item.Id == "threat").Value);
        Assert.True(status.Map.Edges.Single(edge => edge.Id == "v:6,4").Open);
        Assert.Single(status.Groups, group => group.Owner == "p1");
        Assert.Equal(new int?[] { 1, 2, 3 }, status.Figures.Where(figure => figure.Owner == "p1").Select(figure => figure.X));
        Assert.True(status.Tokens[0].FaceUp);
        var deployed = await officer.Apply(new { type = "tracker.adjust", trackerId = "threat", delta = -1 }, token);
        Assert.Null(deployed.Story?.Result);
        var ended = await officer.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal(2, ended.Round);
        Assert.Equal("done", ended.Story?.Result?.Id);
        Assert.Contains(ended.Log, entry => entry.Seq == ended.Seq && entry.Text.Contains("任务结束"));
        Assert.False((await hero.Do(new { type = "round.end" }, token)).Ok);
        var reopened = await hero.Apply(new { type = "undo" }, token);
        Assert.Equal("status", reopened.Phase);
        Assert.Null(reopened.Story?.Result);
        Assert.Equal(deployed.Trackers, reopened.Trackers);
        Assert.All(reopened.Log.Where(entry => entry.Seq == ended.Seq), entry => Assert.True(entry.Undone));
        await hero.Apply(new { type = "undo" }, token);
        var undone = await hero.Apply(new { type = "undo" }, token);
        Assert.Equal("activation", undone.Phase);
        Assert.Equal(first.Trackers, undone.Trackers);
        Assert.Equal(first.Tokens, undone.Tokens);
        Assert.Equal(first.Map.Edges, undone.Map.Edges);
        Assert.DoesNotContain(undone.Groups, group => group.Owner == "p1");
        var replayed = await hero.Apply(new { type = "round.end" }, token);
        Assert.Single(replayed.Groups, group => group.Owner == "p1");
    }

    [Fact]
    public async Task FailedStoryActionRollsBackUserChangeAndDoesNotAdvanceSeq()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["events"] = JsonNode.Parse("""
            [{"id":"spike","name":"警报","when":{"type":"tracker","id":"threat","op":"gte","value":1},
              "actions":[{"type":"tracker.adjust","id":"threat-level","delta":2147483647}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();
        await using var hero = new TableSession(app);
        var roomId = await Start(http, hero.PlayerId, token);
        await hero.Connect(roomId, "英雄", token);
        var failed = await hero.Do(new { type = "tracker.set", trackerId = "threat", value = 1 }, token);
        Assert.False(failed.Ok);
        Assert.Equal("数值超出范围", failed.Error);
        var safe = await hero.Apply(new { type = "tracker.adjust", trackerId = "threat", delta = -1 }, token);
        Assert.Equal(1, safe.Seq);
        Assert.Equal(0, safe.Trackers.Single(tracker => tracker.Id == "threat").Value);
        Assert.DoesNotContain(safe.Log, entry => entry.Text.Contains("警报"));
    }

    internal static async Task<string> Start(HttpClient http, string hero, CancellationToken token)
    {
        http.DefaultRequestHeaders.Add("X-Player-Id", hero);
        var side = new { values = Array.Empty<object>(), items = Array.Empty<object>() };
        using var response = await http.PostAsJsonAsync("/api/campaigns",
            new { name = "补给点行动", packageId = "story-test", storybookId = "depot", seat = "p2", heroes = StoryDataTests.Heroes(), sides = new { p1 = side, p2 = side } }, token);
        response.EnsureSuccessStatusCode();
        var campaign = (await response.Content.ReadFromJsonAsync<JsonObject>(token))!;
        using var created = await http.PostAsJsonAsync("/api/rooms", new
        {
            name = "补给任务", mode = "campaign", campaignId = (string)campaign["id"]!, missionId = "crate-run"
        }, token);
        created.EnsureSuccessStatusCode();
        return (string)(await created.Content.ReadFromJsonAsync<JsonObject>(token))!["roomId"]!;
    }
}

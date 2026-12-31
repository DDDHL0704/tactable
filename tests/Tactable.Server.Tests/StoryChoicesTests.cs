using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Tactable.Server.Tests;

public sealed class StoryChoicesTests
{
    [Theory]
    [InlineData("missing-target")]
    [InlineData("skip-cycle")]
    [InlineData("main-skip")]
    [InlineData("mission-skip")]
    [InlineData("mixed")]
    [InlineData("story-without-skip")]
    public async Task InvalidChoicesAndSkipLinksAreRejected(string invalid)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await ChoicePackage(http, "p1");
        var steps = package["storybooks"]![0]!["flow"]!["steps"]!;
        switch (invalid)
        {
            case "missing-target":
                steps[0]!["skipTo"] = "missing";
                break;
            case "skip-cycle":
                steps[1]!["skipTo"] = "optional-first";
                break;
            case "main-skip":
                steps[2]!["skipTo"] = "optional-first";
                break;
            case "mission-skip":
                steps[2]!["kind"] = "mission";
                steps[2]!["missionId"] = "main-a";
                steps[2]!["skipTo"] = "optional-first";
                break;
            case "story-without-skip":
                steps[2]!["skipStory"] = JsonNode.Parse("""{"text":"多余的跳过剧情"}""");
                break;
            case "mixed":
                steps[2]!["missionIds"]![0] = "side";
                break;
        }
        using var imported = await StoryDataTests.Import(http, package);
        Assert.Equal(HttpStatusCode.BadRequest, imported.StatusCode);
    }

    [Theory]
    [InlineData("p1", "p2")]
    [InlineData("p2", "p1")]
    public async Task SkipsOptionalStepsAndRevealsMainChoicesForEitherSeat(string chooser, string otherSeat)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        using var imported = await StoryDataTests.Import(http, await ChoicePackage(http, chooser));
        imported.EnsureSuccessStatusCode();
        await using var player = new TableSession(app);
        await using var other = new TableSession(app);
        using var otherHttp = app.CreateClient();
        otherHttp.DefaultRequestHeaders.Add("X-Player-Id", other.PlayerId);
        var campaign = await CreateCampaign(http, player.PlayerId, chooser, token);
        var id = (string)campaign["id"]!;
        var path = $"/api/campaigns/{id}";

        Assert.Equal("optional-first", (string?)campaign["story"]?["skippableStepId"]);
        Assert.False(campaign["story"]!.AsObject().ContainsKey("skipped"));
        using var unbound = await Skip(otherHttp, path, "optional-first", token);
        Assert.Equal(HttpStatusCode.Forbidden, unbound.StatusCode);
        using var opened = await Open(http, id, "side", token);
        opened.EnsureSuccessStatusCode();
        var roomId = (string)(await opened.Content.ReadFromJsonAsync<JsonObject>(token))!["roomId"]!;
        await other.Join(roomId, "协作者", otherSeat, token);
        using var active = await Skip(http, path, "optional-first", token);
        Assert.Equal(HttpStatusCode.Conflict, active.StatusCode);
        var inProgress = (await http.GetFromJsonAsync<JsonObject>(path, token))!;
        Assert.Equal(2, (int)inProgress["version"]!);
        Assert.False(inProgress["story"]!.AsObject().ContainsKey("skippableStepId"));
        using var archived = await http.PostAsync($"/api/rooms/{roomId}/archive", null, token);
        archived.EnsureSuccessStatusCode();

        using var deniedSkip = await Skip(otherHttp, path, "optional-first", token);
        Assert.Equal(HttpStatusCode.Forbidden, deniedSkip.StatusCode);
        using var registered = await otherHttp.PutAsJsonAsync($"{path}/story/side-choices",
            new { missionIds = new[] { "unavailable" }, version = 3 }, token);
        registered.EnsureSuccessStatusCode();
        var beforeSkip = (await registered.Content.ReadFromJsonAsync<JsonObject>(token))!;
        Assert.Equal(4, (int)beforeSkip["version"]!);
        Assert.Equal("abandoned", (string?)Assert.Single(beforeSkip["tasks"]!.AsArray())!["status"]);
        Assert.Empty(beforeSkip["story"]!["sideChoices"]!.AsArray());
        Assert.Empty(beforeSkip["story"]!["next"]!.AsArray());
        Assert.False(beforeSkip["story"]!.AsObject().ContainsKey("skippableStepId"));

        foreach (var (client, seat) in new[] { (http, chooser), (otherHttp, otherSeat) })
        {
            using var conflict = await Skip(client, path, "optional-first", token, version: 3);
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            var error = (await conflict.Content.ReadFromJsonAsync<JsonObject>(token))!;
            Assert.Equal("campaign_version_conflict", (string?)error["code"]);
            Assert.Equal(4, (int)error["campaign"]!["version"]!);
            var visible = error["campaign"]!["story"]!;
            Assert.Equal(seat, (string?)visible["you"]);
            Assert.Equal(seat == chooser ? "optional-first" : null, (string?)visible["skippableStepId"]);
            Assert.DoesNotContain(player.PlayerId, error.ToJsonString());
            Assert.DoesNotContain(other.PlayerId, error.ToJsonString());
        }

        using var firstSkip = await Skip(http, path, "optional-first", token, version: 4);
        firstSkip.EnsureSuccessStatusCode();
        var afterFirstSkip = (await firstSkip.Content.ReadFromJsonAsync<JsonObject>(token))!["story"]!;
        Assert.False(afterFirstSkip.AsObject().ContainsKey("sideChoices"));
        Assert.Equal("optional-second", (string?)afterFirstSkip["skippableStepId"]);
        Assert.Equal("side", (string?)Assert.Single(afterFirstSkip["next"]!.AsArray()));
        using var stale = await Skip(http, path, "optional-first", token);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var secondSkip = await Skip(http, path, "optional-second", token);
        secondSkip.EnsureSuccessStatusCode();
        using var registerOnMain = await otherHttp.PutAsJsonAsync($"{path}/story/side-choices", new { missionIds = new[] { "side" } }, token);
        Assert.Equal(HttpStatusCode.Conflict, registerOnMain.StatusCode);
        using var skipMain = await Skip(http, path, "main", token);
        Assert.Equal(HttpStatusCode.Conflict, skipMain.StatusCode);

        var updated = (await secondSkip.Content.ReadFromJsonAsync<JsonObject>(token))!;
        var otherView = (await otherHttp.GetFromJsonAsync<JsonObject>(path, token))!;
        foreach (var view in new[] { updated, otherView })
        {
            Assert.Equal(6, (int)view["version"]!);
            var story = view["story"]!;
            Assert.Equal(new[] { ("optional-first", chooser, 1), ("optional-second", chooser, 1) },
                story["skipped"]!.AsArray().Select(item => ((string)item!["stepId"]!, (string)item["by"]!, (int)item["afterTasks"]!)));
            // 写了跳过剧情的节点才带这段文字。
            Assert.False(story["skipped"]![0]!.AsObject().ContainsKey("story"));
            Assert.Equal("你们抄了近路。", (string?)story["skipped"]![1]!["story"]!["textZh"]);
            Assert.False(story.AsObject().ContainsKey("skippedSteps"));
            Assert.Equal(new[] { "main-a", "main-b" }, story["next"]!.AsArray().Select(item => (string?)item));
            Assert.Equal(chooser, (string?)story["choicesBy"]);
            Assert.False(story.AsObject().ContainsKey("skippableStepId"));
            Assert.False(story.AsObject().ContainsKey("sideChoices"));
            Assert.True(JsonNode.DeepEquals(beforeSkip["sides"], view["sides"]));
            Assert.True(JsonNode.DeepEquals(beforeSkip["tasks"], view["tasks"]));
            Assert.True(JsonNode.DeepEquals(beforeSkip["story"]!["played"], story["played"]));
            Assert.Null(view["activeRoomId"]);
            Assert.DoesNotContain("整备提示", view.ToJsonString());
            Assert.DoesNotContain("任务尾声", view.ToJsonString());
        }

        foreach (var (client, action) in new[] { (http, "chooseMission"), (otherHttp, "wait") })
        {
            var summary = Assert.Single((await client.GetFromJsonAsync<JsonArray>("/api/campaigns", token))!)!;
            Assert.Equal(0, (int)summary["settledCount"]!);
            Assert.Null(summary["lastWinner"]);
            Assert.Null(summary["lastSettledMissionId"]);
            Assert.Equal("missionSelection", (string?)summary["phase"]);
            Assert.Equal(action, (string?)summary["nextAction"]);
            Assert.DoesNotContain("main-a", summary.ToJsonString());
        }
        using var wrongSeat = await Open(otherHttp, id, "main-b", token);
        Assert.Equal(HttpStatusCode.Forbidden, wrongSeat.StatusCode);
        using var mainRoom = await Open(http, id, "main-b", token);
        Assert.Equal(HttpStatusCode.OK, mainRoom.StatusCode);
        var mainRoomId = (string)(await mainRoom.Content.ReadFromJsonAsync<JsonObject>(token))!["roomId"]!;
        using var archivedMain = await http.PostAsync($"/api/rooms/{mainRoomId}/archive", null, token);
        archivedMain.EnsureSuccessStatusCode();
        var later = (await otherHttp.GetFromJsonAsync<JsonObject>(path, token))!;
        Assert.Equal(2, later["tasks"]!.AsArray().Count);
        Assert.True(JsonNode.DeepEquals(updated["story"]!["skipped"], later["story"]!["skipped"]));
    }

    [Fact]
    public async Task ConcurrentSkipAndRoomCreationCannotBothSucceed()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await ChoicePackage(http, "p2");
        package["storybooks"]![0]!["flow"]!["steps"]![0]!["skipTo"] = "main";
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();
        var campaign = await CreateCampaign(http, Guid.NewGuid().ToString(), "p2", token);
        var id = (string)campaign["id"]!;
        var path = $"/api/campaigns/{id}";

        var opening = Task.Run(() => Open(http, id, "side", token, version: 0), token);
        var skipping = Task.Run(() => Skip(http, path, "optional-first", token, version: 0), token);
        await Task.WhenAll(opening, skipping);
        using var opened = await opening;
        using var skipped = await skipping;
        var stored = (await http.GetFromJsonAsync<JsonObject>(path, token))!;
        Assert.Equal(1, (int)stored["version"]!);
        var failed = opened.IsSuccessStatusCode ? skipped : opened;
        var error = (await failed.Content.ReadFromJsonAsync<JsonObject>(token))!;
        Assert.Equal("campaign_version_conflict", (string?)error["code"]);
        Assert.True(JsonNode.DeepEquals(stored, error["campaign"]));
        if (opened.StatusCode == HttpStatusCode.OK)
        {
            Assert.Equal(HttpStatusCode.Conflict, skipped.StatusCode);
            Assert.NotNull(stored["activeRoomId"]);
            Assert.Null(stored["story"]!["skipped"]);
        }
        else
        {
            Assert.Equal(HttpStatusCode.Conflict, opened.StatusCode);
            Assert.Equal(HttpStatusCode.OK, skipped.StatusCode);
            Assert.Null(stored["activeRoomId"]);
            var record = Assert.Single(stored["story"]!["skipped"]!.AsArray())!;
            Assert.Equal("optional-first", (string?)record["stepId"]);
            Assert.Equal("p2", (string?)record["by"]);
            Assert.Equal(0, (int)record["afterTasks"]!);
        }
        Assert.Empty(stored["tasks"]!.AsArray());
    }

    private static async Task<JsonObject> ChoicePackage(HttpClient http, string chooser)
    {
        var package = await StoryDataTests.StoryPackage(http);
        var book = package["storybooks"]![0]!;
        book["missions"] = JsonNode.Parse("""
            [
              {"id":"side","scenarioId":"supplies","kind":"side"},
              {"id":"main-a","scenarioId":"supplies","kind":"story"},
              {"id":"main-b","scenarioId":"supplies","kind":"finale"}
            ]
            """);
        book["flow"] = JsonNode.Parse($$"""
            {"start":"optional-first","steps":[
              {"id":"optional-first","kind":"choice","chooseBy":"{{chooser}}","missionIds":["side"],
               "skipTo":"optional-second","after":{"text":"整备提示"},
               "byResult":{"done":{"epilogue":{"text":"任务尾声"},
                "rewards":[{"seat":"p1","kind":"value","name":"经验","amount":3}]
               } } },
              {"id":"optional-second","kind":"choice","chooseBy":"{{chooser}}","missionIds":["side"],"skipTo":"main",
               "skipStory":{"text":"Short road","textZh":"你们抄了近路。"} },
              {"id":"main","kind":"choice","chooseBy":"{{chooser}}","missionIds":["main-a","main-b"]}
            ]}
            """);
        return package;
    }

    private static async Task<JsonObject> CreateCampaign(HttpClient http, string playerId, string seat, CancellationToken token)
    {
        http.DefaultRequestHeaders.Add("X-Player-Id", playerId);
        var side = new { values = Array.Empty<object>(), items = Array.Empty<object>() };
        using var created = await http.PostAsJsonAsync("/api/campaigns", new
        {
            name = "补给流程", packageId = "story-test", storybookId = "depot", seat, heroes = StoryDataTests.Heroes(), sides = new { p1 = side, p2 = side }
        }, token);
        created.EnsureSuccessStatusCode();
        return (await created.Content.ReadFromJsonAsync<JsonObject>(token))!;
    }

    private static Task<HttpResponseMessage> Open(HttpClient http, string campaignId, string missionId,
        CancellationToken token, int? version = null) =>
        http.PostAsJsonAsync("/api/rooms", new { name = "补给任务", mode = "campaign", campaignId, missionId, version }, token);

    private static Task<HttpResponseMessage> Skip(HttpClient http, string path, string stepId,
        CancellationToken token, int? version = null) =>
        http.PostAsJsonAsync($"{path}/story/skip", new { stepId, version }, token);
}

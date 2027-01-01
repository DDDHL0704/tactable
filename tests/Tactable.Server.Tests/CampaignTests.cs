using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Tactable.Server.Storage;

namespace Tactable.Server.Tests;

public sealed class CampaignTests
{
    // 已经分出胜负的房间在列表里标出来，撤销后恢复。
    [Fact]
    public async Task RoomListMarksDecidedRoomsUntilTheResultIsUndone()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);

        async Task<bool> Finished() =>
            Assert.Single((await http.GetFromJsonAsync<JsonArray>("/api/rooms", token))!)!["finished"] is not null;
        Assert.False(await Finished());
        var resultId = (string?)package["scenarios"]![0]!["script"]!["results"]![0]!["id"];
        await officer.Apply(new { type = "story.end", resultId }, token);
        Assert.True(await Finished());
        await officer.Apply(new { type = "undo" }, token);
        Assert.False(await Finished());
    }

    [Fact]
    public async Task SettlementRestoresHistoryAndRoomAfterRestart()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var player = Guid.NewGuid().ToString();
        string campaignId;
        string roomId;

        await using (var server = new TactableApp(storage.DataPath))
        {
            using var http = server.CreateClient();
            campaignId = await CreateCampaign(http);
            Assert.Equal(0, (int)(await ReadCampaign(http, campaignId))["version"]!);
            using var wrongMode = await http.PostAsJsonAsync("/api/rooms", Room(campaignId, mode: "skirmish"), token);
            Assert.Equal(HttpStatusCode.BadRequest, wrongMode.StatusCode);
            roomId = await CreateRoom(http, campaignId);
            using var duplicate = await http.PostAsJsonAsync("/api/rooms", Room(campaignId), token);
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
            using var blockedUpdate = await http.PutAsJsonAsync($"/api/campaigns/{campaignId}", Update(3), token);
            Assert.Equal(HttpStatusCode.Conflict, blockedUpdate.StatusCode);
            using var blockedDelete = await http.DeleteAsync($"/api/campaigns/{campaignId}", token);
            Assert.Equal(HttpStatusCode.Conflict, blockedDelete.StatusCode);

            var rooms = (await http.GetFromJsonAsync<JsonArray>("/api/rooms", token))!;
            var listed = Assert.Single(rooms)!;
            Assert.Equal(campaignId, (string?)listed["campaignId"]);
            Assert.Equal("active", (string?)listed["campaignTaskStatus"]);
        }

        await using (var server = new TactableApp(storage.DataPath))
        {
            using var http = server.CreateClient();
            var active = await ReadCampaign(http, campaignId);
            Assert.Equal(roomId, (string?)active["activeRoomId"]);
            Assert.Equal(1, (int)active["version"]!);
            await using var first = new TableSession(server, player);
            await using var second = new TableSession(server);
            var room = await first.Join(roomId, "小红", "p1", token);
            await second.Join(roomId, "小蓝", "p2", token);
            Assert.Equal(campaignId, room.CampaignId);
            Assert.Equal(1, room.CampaignVersion);
            Assert.Equal("active", room.CampaignTaskStatus);
            Assert.False((await first.Do(new { type = "campaign.settle", sides = new { p1 = new { } } }, token)).Ok);

            var settled = await first.Apply(new { type = "campaign.settle", sides = Sides(6, 3), notes = "运完补给" }, token);
            Assert.Equal(room.Seq + 1, settled.Seq);
            Assert.Equal("settled", settled.CampaignTaskStatus);
            Assert.Equal(2, settled.CampaignVersion);
            var summary = Assert.Single(settled.Log, entry => entry.Text.Contains("结算战役任务"));
            var balance = Assert.Single(settled.Log, entry => entry.Text.Contains("经验 2 → 6（+4）"));
            Assert.Equal(summary.BatchId, balance.BatchId);
            var item = Assert.Single(settled.Log, entry => entry.Text.Contains("工具箱 数量 1 → 3"));
            Assert.True(item.Changes is [{ Kind: "cardMove", CardId: "p2-card-01", Amount: 2,
                FromZoneId: "reward", ToZoneId: "owned", Seat: "p2" }]);
            Assert.Equal("settled", (await second.View(view => view.Seq == settled.Seq, token)).CampaignTaskStatus);
            Assert.Equal("任务已结算", (await second.Do(new { type = "campaign.settle", sides = Sides(9) }, token)).Error);
            Assert.Equal("任务已结算", (await first.Do(new { type = "undo" }, token)).Error);
            await first.Invoke<object?>("Ping", [0, 0], token);
            await first.Invoke<object?>("Chat", ["任务结束"], token);
            await second.View(view => view.Chat.Any(item => item.Text == "任务结束"), token);
            Assert.Empty((await http.GetFromJsonAsync<JsonArray>("/api/rooms", token))!);
        }

        var log = new RoomLog();
        await using (var server = storage.WithWebHostBuilder(builder =>
            builder.ConfigureLogging(logging => logging.AddProvider(log))))
        {
            using var http = server.CreateClient();
            Assert.Contains(log.Messages, line => line.Contains("启动加载 0 间房"));
            await using var rejoined = new TableSession(server, player);
            await using var spectator = new TableSession(server);
            var views = await Task.WhenAll(rejoined.Connect(roomId, "小红", token),
                spectator.Connect(roomId, "旁观", token));
            var room = views[0];
            Assert.Equal("settled", views[1].CampaignTaskStatus);
            Assert.Equal("p1", room.You);
            Assert.Equal("settled", room.CampaignTaskStatus);
            using var snapshot = await http.GetAsync($"/api/rooms/{roomId}/package", token);
            Assert.Equal(HttpStatusCode.OK, snapshot.StatusCode);
            Assert.Single(log.Messages, line => line.Contains("room.load") && line.Contains(roomId));
            Assert.Empty((await http.GetFromJsonAsync<JsonArray>("/api/rooms", token))!);

            var campaign = await ReadCampaign(http, campaignId);
            Assert.Equal(2, (int)campaign["version"]!);
            Assert.Equal(2, room.CampaignVersion);
            Assert.Null(campaign["activeRoomId"]);
            var task = Assert.Single((JsonArray)campaign["tasks"]!)!;
            Assert.Equal("settled", (string?)task["status"]);
            Assert.Equal(roomId, (string?)task["roomId"]);
            Assert.Equal("运完补给", (string?)task["notes"]);
            Assert.Equal(2, Experience(task["before"]));
            Assert.Equal(6, Experience(task["after"]));
            Assert.Equal(6, Experience(campaign["sides"]));
            Assert.Equal("领队", (string?)campaign["sides"]?["p1"]?["values"]?[0]?["group"]);
        }

        // 另外两个入口也能在重启后直接访问，从未有人进房。
        var path = $"/api/rooms/{roomId}";
        await using (var server = new TactableApp(storage.DataPath))
        {
            using var http = server.CreateClient();
            using var snapshot = await http.GetAsync($"{path}/package", token);
            Assert.Equal(HttpStatusCode.OK, snapshot.StatusCode);
        }
        await using (var server = new TactableApp(storage.DataPath))
        {
            using var http = server.CreateClient();
            using var archive = await http.PostAsync($"{path}/archive", null, token);
            Assert.Equal(HttpStatusCode.NoContent, archive.StatusCode);
            using var missing = await http.GetAsync($"{path}/package", token);
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }
    }

    private sealed class RoomLog : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Information;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error,
            Func<TState, Exception?, string> format) => Messages.Enqueue(format(state, error));
        public void Dispose() { }
    }

    [Fact]
    public async Task AbandonReleasesCampaignAndAllowsEditingOrDeleting()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var campaignId = await CreateCampaign(http);
        var roomId = await CreateRoom(http, campaignId);
        using var archive = await http.PostAsync($"/api/rooms/{roomId}/archive", null);
        Assert.Equal(HttpStatusCode.NoContent, archive.StatusCode);
        var afterArchive = (await http.GetFromJsonAsync<JsonObject>($"/api/campaigns/{campaignId}"))!;
        Assert.Equal(2, Experience(afterArchive["sides"]));

        using var updated = await http.PutAsJsonAsync($"/api/campaigns/{campaignId}", Update(1));
        updated.EnsureSuccessStatusCode();
        var campaign = (await updated.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(3, (int)campaign["version"]!);
        Assert.Equal("更新后的行动", (string?)campaign["name"]);
        Assert.Equal(1, Experience(campaign["sides"]));
        Assert.Null(campaign["activeRoomId"]);
        var abandoned = Assert.Single((JsonArray)campaign["tasks"]!)!;
        Assert.Equal("abandoned", (string?)abandoned["status"]);
        Assert.True(JsonNode.DeepEquals(abandoned["before"], abandoned["after"]));
        Assert.Equal(2, Experience(abandoned["after"]));
        var summary = Assert.Single((await http.GetFromJsonAsync<JsonArray>("/api/campaigns"))!)!;
        Assert.Equal(campaignId, (string?)summary["id"]);
        Assert.False(((JsonObject)summary).ContainsKey("tasks"));

        using var staleDelete = await DeleteAt(2);
        Assert.Equal(HttpStatusCode.Conflict, staleDelete.StatusCode);
        var conflict = (await staleDelete.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("campaign_version_conflict", (string?)conflict["code"]);
        Assert.True(JsonNode.DeepEquals(campaign, conflict["campaign"]));
        using var deleted = await DeleteAt(3);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using var missing = await http.GetAsync($"/api/campaigns/{campaignId}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        async Task<HttpResponseMessage> DeleteAt(int version)
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/campaigns/{campaignId}");
            request.Headers.IfMatch.ParseAdd($"\"{version}\"");
            return await http.SendAsync(request);
        }
    }

    [Fact]
    public void LegacyStoryIndexOmitsUnknownProgress()
    {
        var player = Guid.NewGuid();
        var legacy = new Campaigns.CampaignIndex("save", "行动", "demo", null, DateTimeOffset.UtcNow, 1)
        {
            Players = new() { ["p2"] = player }, StorybookId = "depot", MissionId = "first", PreparationSeat = "p1"
        };
        var summary = System.Text.Json.JsonSerializer.SerializeToNode(legacy.Summary(player), Database.Json)!.AsObject();
        Assert.Equal("opponent", (string?)summary["preparationTurn"]);
        foreach (var key in new[] { "settledCount", "lastWinner", "lastSettledMissionId", "phase", "nextAction" })
            Assert.False(summary.ContainsKey(key));
    }

    [Fact]
    public async Task ListReadsTheIndexAndRefillsItForOlderSaves()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var id = await CreateCampaign(http);
        var original = await Listed();
        Assert.Equal("货运站行动", (string?)original["name"]);

        // 存档正文暂时换成读不了的内容。列表照常返回，说明没有整份读存档。
        Sql("CREATE TABLE saved AS SELECT id, document FROM campaigns; UPDATE campaigns SET document = '读不了'");
        Assert.True(JsonNode.DeepEquals(original, await Listed()));
        Sql("UPDATE campaigns SET document = (SELECT document FROM saved WHERE saved.id = campaigns.id)");

        // 升级前的存档没有这几项，第一次读列表时补上。
        Sql("DELETE FROM campaign_index");
        Assert.True(JsonNode.DeepEquals(original, await Listed()));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM campaign_index"));

        // 退回旧版服务器改过存档，再换回来时按存档重算。
        Sql("""
            UPDATE campaigns SET updated_at = '2099-01-01 00:00:00+00:00', document = json_set(document,
                '$.name', '旧版改过的名字', '$.updatedAt', '2099-01-01T00:00:00+00:00')
            """);
        Assert.Equal("旧版改过的名字", (string?)(await Listed())["name"]);

        using var deleted = await http.DeleteAsync($"/api/campaigns/{id}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM campaign_index"));

        async Task<JsonObject> Listed() => Assert.Single((await http.GetFromJsonAsync<JsonArray>("/api/campaigns"))!)!.AsObject();

        object? Sql(string text)
        {
            using var connection = app.Services.GetRequiredService<Database>().Open();
            using var command = connection.CreateCommand();
            command.CommandText = text;
            return command.ExecuteScalar();
        }
    }

    [Fact]
    public async Task EachSaveKeepsThePackageItStartedWith()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        http.DefaultRequestHeaders.Add("X-Player-Id", Guid.NewGuid().ToString());
        var package = await StoryDataTests.StoryPackage(http);
        var ids = new List<string>();
        // 场数多过内存里留的份数，读写要在“留着”和“重新解析”之间来回换。
        for (var version = 1; version <= 4; version++)
        {
            package["version"] = version;
            using var imported = await StoryDataTests.Import(http, package);
            imported.EnsureSuccessStatusCode();
            using var created = await http.PostAsJsonAsync("/api/campaigns", new
            {
                name = $"第 {version} 场", packageId = "story-test", storybookId = "depot", seat = "p1",
                sides = Sides(version), heroes = StoryDataTests.Heroes()
            });
            created.EnsureSuccessStatusCode();
            ids.Add((string)(await created.Content.ReadFromJsonAsync<JsonObject>())!["id"]!);
        }

        var before = ids.Select(Snapshot).ToArray();
        for (var round = 0; round < 2; round++)
            for (var index = 0; index < ids.Count; index++)
            {
                using var saved = await http.PutAsJsonAsync($"/api/campaigns/{ids[index]}", Update(10 + index + round));
                saved.EnsureSuccessStatusCode();
                var campaign = await ReadCampaign(http, ids[index]);
                Assert.Equal(index + 1, (int)campaign["story"]!["packageVersion"]!);
                Assert.Equal(10 + index + round, Experience(campaign["sides"]));
            }
        Assert.Equal(before, ids.Select(Snapshot));

        string Snapshot(string id)
        {
            using var connection = app.Services.GetRequiredService<Database>().Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT json_extract(document, '$.story.package') FROM campaigns WHERE id = $id";
            command.Parameters.AddWithValue("$id", id);
            return Assert.IsType<string>(command.ExecuteScalar());
        }
    }

    private static async Task<string> CreateCampaign(HttpClient http)
    {
        using var created = await http.PostAsJsonAsync("/api/campaigns", new
        {
            name = "货运站行动", packageId = "demo", sides = Sides(2)
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (string)(await created.Content.ReadFromJsonAsync<JsonObject>())!["id"]!;
    }

    private static async Task<string> CreateRoom(HttpClient http, string campaignId)
    {
        using var created = await http.PostAsJsonAsync("/api/rooms", Room(campaignId));
        created.EnsureSuccessStatusCode();
        return (string)(await created.Content.ReadFromJsonAsync<JsonObject>())!["roomId"]!;
    }

    private static async Task<JsonObject> ReadCampaign(HttpClient http, string id) =>
        (await http.GetFromJsonAsync<JsonObject>($"/api/campaigns/{id}"))!;

    private static object Room(string campaignId, string mode = "campaign") =>
        new { name = "任务房间", mode, packageId = "demo", scenarioId = "supplies", campaignId };

    private static object Update(int experience) => new { name = "更新后的行动", sides = Sides(experience) };

    private static object Sides(int experience, int tools = 1) => new
    {
        p1 = new { values = new[] { new { name = "经验", value = experience, group = "领队" } }, items = Array.Empty<object>() },
        p2 = new
        {
            values = Array.Empty<object>(),
            items = new[] { new { name = "工具箱", count = tools, cardDefId = "p2-card-01", group = (string?)null } }
        }
    };

    private static double? Experience(JsonNode? sides) => (double?)sides?["p1"]?["values"]?[0]?["value"];
}

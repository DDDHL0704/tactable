using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Server.Content;

namespace Tactable.Server.Tests;

public sealed class StoryDataTests
{
    [Fact]
    public async Task CampaignOnlyLinksVisibleMissionsToCardsAndShowsPrintedRewards()
    {
        await using var app = new TactableApp();
        using var hero = app.CreateClient();
        using var guard = app.CreateClient();
        hero.DefaultRequestHeaders.Add("X-Player-Id", Guid.NewGuid().ToString());
        guard.DefaultRequestHeaders.Add("X-Player-Id", Guid.NewGuid().ToString());
        var package = await StoryPackage(hero);
        var book = package["storybooks"]![0]!;
        var card = package["cards"]![0]!;
        var cardId = (string)card["id"]!;
        var rewardId = (string)package["cards"]![1]!["id"]!;
        card["rewardCardDefId"] = rewardId;
        card["rewardUnitDefId"] = "p1-unit-1";
        var mission = book["missions"]![0]!;
        mission["kind"] = "story";
        mission["cardDefId"] = cardId;
        var other = mission.DeepClone();
        other["id"] = "return";
        book["missions"]!.AsArray().Add(other);
        book["flow"]!["steps"]![0]!["missionIds"]!.AsArray().Add("return");
        using var imported = await Import(hero, package);
        imported.EnsureSuccessStatusCode();
        using var created = await hero.PostAsJsonAsync("/api/campaigns", Save());
        created.EnsureSuccessStatusCode();
        var campaignId = (string)(await created.Content.ReadFromJsonAsync<JsonObject>())!["id"]!;
        var path = $"/api/campaigns/{campaignId}";
        using var joined = await guard.PostAsync($"{path}/join", null);
        joined.EnsureSuccessStatusCode();

        static JsonArray Missions(JsonObject? view) => view!["storybooks"]![0]!["missions"]!.AsArray();
        Assert.All(Missions(await hero.GetFromJsonAsync<JsonObject>("/api/packages/story-test")),
            m => Assert.False(m!.AsObject().ContainsKey("cardDefId")));
        var choices = await hero.GetFromJsonAsync<JsonObject>($"{path}/package");
        Assert.All(Missions(choices), m => Assert.Equal(cardId, (string?)m!["cardDefId"]));
        Assert.Equal(rewardId, (string?)choices!["cards"]![0]!["rewardCardDefId"]);
        Assert.Equal("p1-unit-1", (string?)choices["cards"]![0]!["rewardUnitDefId"]);
        Assert.All(Missions(await guard.GetFromJsonAsync<JsonObject>($"{path}/package")),
            m => Assert.False(m!.AsObject().ContainsKey("cardDefId")));

        using var opened = await hero.PostAsJsonAsync("/api/rooms", Start(campaignId));
        opened.EnsureSuccessStatusCode();
        foreach (var client in new[] { hero, guard })
        {
            var missions = Missions(await client.GetFromJsonAsync<JsonObject>($"{path}/package"));
            Assert.Equal(cardId, (string?)missions[0]!["cardDefId"]);
            Assert.Null(missions[1]!["cardDefId"]);
        }
    }

    [Theory]
    [InlineData("cardDefId")]
    [InlineData("rewardCardDefId")]
    [InlineData("rewardUnitDefId")]
    public async Task RejectUnknownMissionCardReferences(string field)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryPackage(http);
        var source = field == "cardDefId" ? package["storybooks"]![0]!["missions"]![0]! : package["cards"]![0]!;
        source[field] = "missing";
        using var imported = await Import(http, package);
        Assert.Equal(HttpStatusCode.BadRequest, imported.StatusCode);
    }

    [Fact]
    public async Task ImportAcceptsPackageJsonAroundFourMiBAndRejectsOverEightMiB()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();

        var package = await StoryPackage(http);
        package["padding"] = new string('x', 4 * 1024 * 1024);
        using var accepted = await Import(http, package);
        accepted.EnsureSuccessStatusCode();

        package["padding"] = new string('x', 8 * 1024 * 1024);
        using var rejected = await Import(http, package);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
    }

    [Fact]
    public async Task ZipRoundTripsScriptAndPublicEditPreservesIt()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryPackage(http);
        var plainScenario = package["scenarios"]![0]!.DeepClone().AsObject();
        plainScenario["id"] = "practice";
        plainScenario.AsObject().Remove("script");
        package["scenarios"]!.AsArray().Add(plainScenario);
        package["storybooks"]![0]!["sides"]!["p1"]!["emblem"] = "assets/guard.png";
        package["scenarios"]![0]!["tokens"]![0]!["attackable"] = JsonNode.Parse("""
            {"health":4,"attackerSeats":["p2"],"defense":{"block":1}}
            """);
        using var imported = await Import(http, package);
        imported.EnsureSuccessStatusCode();

        var visible = (await http.GetFromJsonAsync<JsonObject>("/api/packages/story-test"))!;
        var book = visible["storybooks"]![0]!.AsObject();
        Assert.False(book.ContainsKey("flow"));
        Assert.False(book.ContainsKey("opening"));
        var scenario = visible["scenarios"]![0]!.AsObject();
        Assert.False(scenario.ContainsKey("script"));
        Assert.True((bool)scenario["hasScript"]!);
        Assert.False((bool)visible["scenarios"]![1]!["hasScript"]!);
        Assert.Equal(2, scenario["tokens"]!.AsArray().Count);
        Assert.Null(scenario["tokens"]?[0]?["ref"]);
        Assert.Null(scenario["tokens"]?[0]?["defId"]);
        Assert.Null(scenario["tokens"]?[0]?["attackable"]);
        Assert.False((bool)scenario["tokens"]![0]!["faceUp"]!);
        Assert.NotEmpty(visible["maps"]!.AsArray());
        Assert.EndsWith(".png", (string?)book["sides"]?["p1"]?["emblem"]);
        using var created = await http.PostAsJsonAsync("/api/rooms",
            new { name = "练习桌", mode = "skirmish", packageId = "story-test", scenarioId = "practice" });
        created.EnsureSuccessStatusCode();
        var roomId = (string?)(await created.Content.ReadFromJsonAsync<JsonObject>())?["roomId"];
        Assert.NotNull(roomId);
        var roomPackage = await http.GetFromJsonAsync<JsonObject>($"/api/rooms/{roomId}/package");
        Assert.True(JsonNode.DeepEquals(visible, roomPackage));

        visible["name"] = "更新后的补给点";
        using var saved = await http.PutAsJsonAsync("/api/packages/story-test", visible);
        saved.EnsureSuccessStatusCode();

        var full = app.Services.GetRequiredService<PackageStore>().Get("story-test")!;
        using var exported = new MemoryStream();
        await app.Services.GetRequiredService<PackageFiles>().Export(full, exported, CancellationToken.None);
        exported.Position = 0;
        using var archive = new ZipArchive(exported, ZipArchiveMode.Read);
        using var file = archive.GetEntry("package.json")!.Open();
        var exportedPackage = (await JsonSerializer.DeserializeAsync<JsonObject>(file))!;
        Assert.Equal("更新后的补给点", (string?)exportedPackage["name"]);
        Assert.Equal("choose", (string?)exportedPackage["storybooks"]?[0]?["flow"]?["start"]);
        Assert.Equal("密令：清点补给箱", (string?)exportedPackage["scenarios"]?[0]?["script"]?["events"]?[0]?["story"]?["text"]);
        Assert.Equal("crate", (string?)exportedPackage["scenarios"]?[0]?["tokens"]?[0]?["ref"]);
        Assert.Equal(1, (int?)exportedPackage["scenarios"]?[0]?["tokens"]?[0]?["attackable"]?["defense"]?["block"]);
        Assert.NotNull(archive.GetEntry((string)exportedPackage["storybooks"]![0]!["sides"]!["p1"]!["emblem"]!));

        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(exported.ToArray()), "file", "package.zip");
        using var reimported = await http.PostAsync("/api/packages/import", form);
        reimported.EnsureSuccessStatusCode();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublicUnitEditKeepsOriginalMap(bool hidden)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryPackage(http);
        if (hidden)
            package["scenarios"]![0]!["script"]!["regions"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"wing","name":"侧厅","cells":[[1,2]],"hidden":true}
                """));
        using var imported = await Import(http, package);
        imported.EnsureSuccessStatusCode();
        const string path = "/api/packages/story-test";
        using var read = await http.GetAsync(path);
        var visible = (await read.Content.ReadFromJsonAsync<JsonObject>())!;
        if (hidden)
            Assert.Equal('_', ((string)visible["maps"]![0]!["terrain"]![2]!)[1]);
        visible["units"]![0]!["nameZh"] = "前锋";
        visible["version"] = (int)visible["version"]! + 1;
        http.DefaultRequestHeaders.Add("X-Package-Revision", read.Headers.GetValues("X-Package-Revision").Single());
        using var saved = await http.PutAsJsonAsync(path, visible);
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
        var full = app.Services.GetRequiredService<PackageStore>().Get("story-test")!;
        Assert.Equal("前锋", full.Units[0].NameZh);
        Assert.Equal((string?)package["maps"]![0]!["terrain"]![2], full.Maps[0].Terrain[2]);
        var next = await http.GetFromJsonAsync<JsonObject>(path);
        Assert.True(JsonNode.DeepEquals(visible["maps"], next!["maps"]));
    }

    [Fact]
    public async Task PackageSourcesRoundTripAndEmptySourcesAreOmitted()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string path = "/api/packages/story-test";
        var package = await StoryPackage(http);
        package["units"]![0]!["source"] = "基础补给盒";
        package["units"]![1]!["source"] = " ";
        package["storybooks"]![0]!["source"] = "基础补给盒";

        using var imported = await Import(http, package);
        imported.EnsureSuccessStatusCode();

        var visible = (await http.GetFromJsonAsync<JsonObject>(path))!;
        Assert.Equal("基础补给盒", (string?)visible["units"]![0]!["source"]);
        Assert.False(visible["units"]![1]!.AsObject().ContainsKey("source"));
        Assert.Equal("基础补给盒", (string?)visible["storybooks"]![0]!["source"]);

        visible["units"]![0]!["source"] = "仓库扩展";
        visible["storybooks"]![0]!["source"] = "仓库扩展";
        using var updated = await http.PutAsJsonAsync(path, visible);
        updated.EnsureSuccessStatusCode();

        visible = (await http.GetFromJsonAsync<JsonObject>(path))!;
        Assert.Equal("仓库扩展", (string?)visible["units"]![0]!["source"]);
        Assert.Equal("仓库扩展", (string?)visible["storybooks"]![0]!["source"]);
        var stored = app.Services.GetRequiredService<PackageStore>().Get("story-test")!;
        Assert.Equal("choose", stored.Storybooks[0].Flow?.Start);

        visible["units"]![0]!["source"] = null;
        visible["storybooks"]![0]!["source"] = "";
        using var cleared = await http.PutAsJsonAsync(path, visible);
        cleared.EnsureSuccessStatusCode();
        visible = (await http.GetFromJsonAsync<JsonObject>(path))!;
        Assert.False(visible["units"]![0]!.AsObject().ContainsKey("source"));
        Assert.False(visible["storybooks"]![0]!.AsObject().ContainsKey("source"));
    }

    [Theory]
    [InlineData("scenario")]
    [InlineData("region")]
    [InlineData("door")]
    [InlineData("group")]
    [InlineData("token")]
    [InlineData("cycle")]
    [InlineData("sightEndpoint")]
    public async Task InvalidStoryReferencesAreRejected(string field)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        var script = scenario["script"]!;
        switch (field)
        {
            case "scenario":
                package["storybooks"]![0]!["missions"]![0]!["scenarioId"] = "missing";
                break;
            case "region":
                script["regions"]![0]!["cells"]![0] = JsonNode.Parse("[999,999]");
                break;
            case "door":
                script["doors"] = JsonNode.Parse("""[{"id":"north","edgeIds":["v:999,0"]}]""");
                break;
            case "group":
                script["setup"]!["groups"]!.AsArray().Add(script["setup"]!["groups"]![0]!.DeepClone());
                break;
            case "token":
                script["events"]![0]!["actions"] = JsonNode.Parse("""[{"type":"token.place","ref":"crate"}]""");
                break;
            case "sightEndpoint":
                script["objectSightEndpointRefs"] = new JsonArray("missing");
                break;
            case "cycle":
                script["events"]![0]!["actions"] = JsonNode.Parse("""[{"type":"event.run","eventId":"check"}]""");
                break;
        }
        using var imported = await Import(http, package);
        Assert.Equal(HttpStatusCode.BadRequest, imported.StatusCode);
    }

    [Fact]
    public async Task StoryRoomUsesSnapshotAndBindingsSurviveAbandonAndRestart()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var hero = Guid.NewGuid().ToString();
        var officer = Guid.NewGuid().ToString();
        string campaignId;
        string roomId;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            using var imported = await Import(http, await StoryPackage(http));
            imported.EnsureSuccessStatusCode();
            using var visitor = app.CreateClient();
            using var refused = await visitor.PostAsJsonAsync("/api/campaigns", Save(), token);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

            http.DefaultRequestHeaders.Add("X-Player-Id", hero);
            using var created = await http.PostAsJsonAsync("/api/campaigns", Save(), token);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var campaign = (await created.Content.ReadFromJsonAsync<JsonObject>(token))!;
            campaignId = (string)campaign["id"]!;
            Assert.Equal("p2", (string?)campaign["story"]?["you"]);
            Assert.False((bool)campaign["story"]!["seats"]!["p1"]!);
            Assert.DoesNotContain(hero, campaign.ToJsonString());
            Assert.DoesNotContain("密令", campaign.ToJsonString());
            using var hidden = await visitor.GetAsync($"/api/campaigns/{campaignId}", token);
            Assert.Equal(HttpStatusCode.Forbidden, hidden.StatusCode);
            using var openWrong = await http.PostAsJsonAsync("/api/rooms", Start(campaignId, "missing"), token);
            Assert.Equal(HttpStatusCode.Conflict, openWrong.StatusCode);

            var publicBook = await http.GetFromJsonAsync<JsonObject>("/api/packages/story-test", token);
            var replacement = await StoryPackage(http);
            replacement["storybooks"] = new JsonArray();
            replacement["scenarios"]![0]!.AsObject().Remove("script");
            using var replaced = await Import(http, replacement);
            replaced.EnsureSuccessStatusCode();

            var savedBook = await http.GetFromJsonAsync<JsonObject>($"/api/campaigns/{campaignId}/package", token);
            Assert.True(JsonNode.DeepEquals(publicBook, savedBook));
            using var denied = await visitor.GetAsync($"/api/campaigns/{campaignId}/package", token);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            using var started = await http.PostAsJsonAsync("/api/rooms", Start(campaignId), token);
            started.EnsureSuccessStatusCode();
            roomId = (string)(await started.Content.ReadFromJsonAsync<JsonObject>(token))!["roomId"]!;
            await using var first = new TableSession(app, hero);
            await using var second = new TableSession(app, officer);
            Assert.Equal("p2", (await first.Connect(roomId, "英雄", token)).You);
            Assert.False((await first.Invoke<Table.TableResult>("TakeSeat", ["p1"], token)).Ok);
            await second.Connect(roomId, "指挥官", token);
            Assert.True((await second.Invoke<Table.TableResult>("TakeSeat", ["p1"], token)).Ok);
            Assert.True((await second.Invoke<Table.TableResult>("LeaveSeat", [], token)).Ok);
            await using var stranger = new TableSession(app);
            Assert.Null((await stranger.Connect(roomId, "旁观者", token)).You);
            Assert.False((await stranger.Invoke<Table.TableResult>("TakeSeat", ["p1"], token)).Ok);
            using var archiveRefused = await visitor.PostAsync($"/api/rooms/{roomId}/archive", null, token);
            Assert.Equal(HttpStatusCode.Forbidden, archiveRefused.StatusCode);
        }

        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            http.DefaultRequestHeaders.Add("X-Player-Id", officer);
            await using var rejoined = new TableSession(app, officer);
            Assert.Equal("p1", (await rejoined.Connect(roomId, "指挥官", token)).You);
            using var archived = await http.PostAsync($"/api/rooms/{roomId}/archive", null, token);
            archived.EnsureSuccessStatusCode();
            var campaign = (await http.GetFromJsonAsync<JsonObject>($"/api/campaigns/{campaignId}", token))!;
            Assert.Equal("crate-run", (string?)campaign["story"]?["played"]?[0]?["missionId"]);
            Assert.Equal("abandoned", (string?)campaign["story"]?["played"]?[0]?["status"]);
            using var registered = await http.PutAsJsonAsync($"/api/campaigns/{campaignId}/story/side-choices",
                new { missionIds = new[] { "crate-run" } }, token);
            registered.EnsureSuccessStatusCode();
            using var wrongSeat = await http.PostAsJsonAsync("/api/rooms", Start(campaignId), token);
            Assert.Equal(HttpStatusCode.Forbidden, wrongSeat.StatusCode);
            http.DefaultRequestHeaders.Remove("X-Player-Id");
            http.DefaultRequestHeaders.Add("X-Player-Id", hero);
            using var heroRegistered = await http.PutAsJsonAsync($"/api/campaigns/{campaignId}/story/side-choices",
                new { missionIds = new[] { "crate-run" } }, token);
            heroRegistered.EnsureSuccessStatusCode();
            using var reopened = await http.PostAsJsonAsync("/api/rooms", Start(campaignId), token);
            reopened.EnsureSuccessStatusCode();
        }
    }

    internal static object Heroes(int count = 2, string unitDefId = "p2-unit-3", string firstId = "scout", string firstName = "巡线员") =>
        Enumerable.Range(0, count).Select(index => new
        {
            id = index == 0 ? firstId : $"hero-{index + 1}",
            unitDefId,
            name = index == 0 ? firstName : $"巡查员 {index + 1}"
        }).ToArray();

    private static object Save()
    {
        var side = new { values = Array.Empty<object>(), items = Array.Empty<object>() };
        return new { name = "补给点行动", packageId = "story-test", storybookId = "depot", seat = "p2", heroes = StoryDataTests.Heroes(), sides = new { p1 = side, p2 = side } };
    }

    private static object Start(string campaignId, string missionId = "crate-run") =>
        new { name = "补给任务", mode = "campaign", campaignId, missionId };

    internal static async Task<JsonObject> StoryPackage(HttpClient http)
    {
        var package = (await http.GetFromJsonAsync<JsonObject>("/api/packages/demo"))!;
        package["id"] = "story-test";
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"]![0]!["ref"] = "crate";
        scenario["tokens"]![0]!["faceUp"] = false;
        scenario["script"] = JsonNode.Parse("""
            {
              "briefing": {"text":"巡视补给点"},
              "objectives": [{"id":"supply","seat":"p2","text":"找回补给箱"}],
              "regions": [{"id":"depot","name":"仓库","cells":[[1,1]]}],
              "setup": {"groups":[{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","reserve":true}]},
              "events":[{"id":"check","name":"清点","when":{"type":"manual"},"mode":"manual",
                "hint":{"text":"等候清点"},"story":{"text":"密令：清点补给箱"}}],
              "results":[{"id":"done","when":{"type":"manual"},"mode":"manual","winner":"p2","story":{"text":"补给已送达"}}]
            }
            """);
        package["storybooks"] = JsonNode.Parse("""
            [{
              "id":"depot","name":"补给点行动","intro":{"text":"补给点需要巡逻"},
              "sides":{"p1":{"name":"守卫"},"p2":{"name":"运输队"}},
              "missions":[{"id":"crate-run","scenarioId":"supplies","kind":"side"}],
              "opening":{"text":{"text":"密令：开局说明"}},
              "flow":{"start":"choose","steps":[{"id":"choose","kind":"choice","missionIds":["crate-run"],"chooseBy":"p2"}]}
            }]
            """);
        return package;
    }

    internal static async Task<HttpResponseMessage> Import(HttpClient http, JsonObject package)
    {
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var entry = archive.CreateEntry("package.json").Open())
                await JsonSerializer.SerializeAsync(entry, package);
            using var image = archive.CreateEntry("assets/guard.png").Open();
            await image.WriteAsync(Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jHRsAAAAASUVORK5CYII="));
        }
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(zip.ToArray()), "file", "package.zip");
        return await http.PostAsync("/api/packages/import", form);
    }
}

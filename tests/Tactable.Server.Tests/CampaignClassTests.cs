using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Tactable.Server.Tests;

public sealed class CampaignClassTests
{
    [Theory]
    [InlineData("p2")]
    [InlineData("p1")]
    public async Task NoRandomOfferBeforeXpIsCommitted(string seat)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var officerHttp = app.CreateClient();
        using var heroHttp = app.CreateClient();
        await using var officer = new TableSession(app);
        await using var hero = new TableSession(app);
        officerHttp.DefaultRequestHeaders.Add("X-Player-Id", officer.PlayerId);
        heroHttp.DefaultRequestHeaders.Add("X-Player-Id", hero.PlayerId);
        var package = await CampaignPreparationTests.PreparationPackage(officerHttp);
        var book = package["storybooks"]![0]!;
        package["cards"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"plan","name":"临时计划","deck":"指挥职业","cost":1,"side":"p1"}
            """));
        book["preparation"]!["decks"]![0]!["cardIds"]!.AsArray().Add("plan");
        book["preparation"]!["decks"]![2]!["cardIds"]!.AsArray().Add("shop-reserve");
        package["scenarios"]![0]!["script"]!["results"]![0]!.AsObject().Remove("rewards");
        using var imported = await StoryDataTests.Import(officerHttp, package);
        imported.EnsureSuccessStatusCode();

        var side = new { values = Array.Empty<object>(), items = Array.Empty<object>() };
        using var created = await officerHttp.PostAsJsonAsync("/api/campaigns", new
        {
            name = "补给路线", packageId = "story-test", storybookId = "depot", seat = "p1",
            sides = new { p1 = side, p2 = side }, heroes = StoryDataTests.Heroes()
        }, token);
        created.EnsureSuccessStatusCode();
        var id = (string)(await created.Content.ReadFromJsonAsync<JsonObject>(token))!["id"]!;
        var path = $"/api/campaigns/{id}";
        using var setup = await officerHttp.PostAsJsonAsync($"{path}/preparation/setup",
            new { version = 0, commanderDeckId = "commander", agendaSetIds = new[] { "agenda" } }, token);
        setup.EnsureSuccessStatusCode();
        await Settle(await Start("first"));
        if (seat == "p1")
        {
            using var confirmed = await heroHttp.PostAsJsonAsync($"{path}/preparation/finish-class",
                new { version = (int)(await Load(heroHttp))["version"]! }, token);
            confirmed.EnsureSuccessStatusCode();
            using var finished = await heroHttp.PostAsJsonAsync($"{path}/preparation/finish",
                new { version = (int)(await Load(heroHttp))["version"]! }, token);
            finished.EnsureSuccessStatusCode();
        }
        var client = seat == "p1" ? officerHttp : heroHttp;
        var before = await Load(client);
        var available = before["preparation"]!["availableCardIds"]!.AsArray().Select(c => (string)c!).ToArray();
        var skill = seat == "p1" ? "plan" : "hero-advance";
        Assert.Contains(skill, available);
        var drawn = seat == "p1" ? available.Where(id => id == "secret-agenda").ToArray()
            : before["preparation"]!["shopOffers"]!.AsArray().SelectMany(x => x!["cardDefIds"]!.AsArray()).Select(x => (string)x!).ToArray();
        using var bought = await client.PostAsJsonAsync($"{path}/preparation/buy",
            new { version = (int)before["version"]!, cardDefId = skill, heroId = seat == "p1" ? null : "scout" }, token);
        bought.EnsureSuccessStatusCode();
        Assert.Empty(drawn);
        Assert.True((bool)before["preparation"]!["classUpgradePending"]!);
        using var close = await client.PostAsJsonAsync($"{path}/preparation/finish-class",
            new { version = (int)(await Load(client))["version"]! }, token);
        close.EnsureSuccessStatusCode();
        var after = await Load(client);
        Assert.False((bool)after["preparation"]!["canUndo"]!);
        if (seat == "p1")
            Assert.Contains("secret-agenda", after["preparation"]!["availableCardIds"]!.AsArray().Select(c => (string)c!));
        else
            Assert.Single(after["preparation"]!["shopOffers"]!.AsArray());
        using var undo = await client.PostAsJsonAsync($"{path}/preparation/undo", new { version = (int)after["version"]! }, token);
        Assert.Equal(HttpStatusCode.Conflict, undo.StatusCode);
        using var again = await client.PostAsJsonAsync($"{path}/preparation/finish-class", new { version = (int)after["version"]! }, token);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        async Task<JsonObject> Load(HttpClient http) => (await http.GetFromJsonAsync<JsonObject>(path, token))!;

        async Task<string> Start(string missionId)
        {
            using var response = await officerHttp.PostAsJsonAsync("/api/rooms",
                new { name = "补给任务", mode = "campaign", campaignId = id, missionId }, token);
            response.EnsureSuccessStatusCode();
            return (string)(await response.Content.ReadFromJsonAsync<JsonObject>(token))!["roomId"]!;
        }

        async Task Settle(string roomId)
        {
            await using var officerAtTable = new TableSession(app, officer.PlayerId);
            await using var heroAtTable = new TableSession(app, hero.PlayerId);
            await officerAtTable.Connect(roomId, "指挥官方", token);
            var joined = await heroAtTable.Connect(roomId, "英雄方", token);
            if (joined.You is null)
                Assert.True((await heroAtTable.Invoke<Table.TableResult>("TakeSeat", ["p2"], token)).Ok);
            var ended = await officerAtTable.Apply(new { type = "story.end", resultId = "done" }, token);
            await officerAtTable.Apply(new { type = "campaign.settle", sides = ended.Story!.Result!.RewardPreview!.Sides }, token);
        }
    }

    [Theory]
    [InlineData("effect", 2)]
    [InlineData("price", 2)]
    [InlineData("return", 2)]
    [InlineData("starter", 2)]
    [InlineData("keep", 3)]
    [InlineData("keep", 4)]
    [InlineData("undo", 3)]
    public async Task FirstUpgradeAndNextShop(string scenario, int count)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var officerHttp = app.CreateClient();
        using var heroHttp = app.CreateClient();
        await using var officer = new TableSession(app);
        await using var hero = new TableSession(app);
        officerHttp.DefaultRequestHeaders.Add("X-Player-Id", officer.PlayerId);
        heroHttp.DefaultRequestHeaders.Add("X-Player-Id", hero.PlayerId);
        var package = await CampaignPreparationTests.PreparationPackage(officerHttp);
        var book = package["storybooks"]![0]!;
        var heroes = System.Text.Json.JsonSerializer.SerializeToNode(StoryDataTests.Heroes(count))!.AsArray();
        for (var i = 2; i <= count; i++)
        {
            var unit = package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p2-unit-3")!.DeepClone();
            var equipment = package["cards"]!.AsArray().Single(c => (string?)c!["id"] == "hero-start")!.DeepClone();
            var deck = book["preparation"]!["decks"]![1]!.DeepClone();
            unit["id"] = $"guide-{i}";
            unit["name"] = $"带路人{i}";
            equipment["id"] = $"kit-{i}";
            equipment["name"] = $"工具包{i}";
            deck["id"] = $"route-{i}";
            deck["unitDefId"] = $"guide-{i}";
            deck["cardIds"] = new JsonArray($"kit-{i}");
            deck["startingCardIds"] = new JsonArray($"kit-{i}");
            package["units"]!.AsArray().Add(unit);
            package["cards"]!.AsArray().Add(equipment);
            book["preparation"]!["decks"]!.AsArray().Add(deck);
            heroes[i - 1]!["unitDefId"] = $"guide-{i}";
        }
        var weapon = package["cards"]!.AsArray().Single(c => (string?)c!["id"] == "hero-advance")!;
        weapon["itemCategory"] = "weapon";
        weapon["preparation"] = JsonNode.Parse("""{"sellable":true}""");
        if (scenario == "effect")
        {
            book["preparation"]!["decks"]![2]!["cardIds"]!.AsArray().Add("shop-reserve");
            weapon["preparation"] = JsonNode.Parse("""{"effect":{"op":"drawExtraShopOffer","amount":1}}""");
        }
        book["preparation"]!["startingBalances"]!["heroXp"] = 4;
        book["preparation"]!["startingBalances"]!["creditsPerHero"] = 100;
        book["preparation"]!["startingUpgrade"] = JsonNode.Parse("""{"shopTiers":["1"]}""");
        package["scenarios"]![0]!["script"]!["results"]![0]!["rewards"] = JsonNode.Parse("""
            [{"seat":"p2","kind":"value","resource":"xp","unit":"eachHero","name":"经验值","amount":1},
             {"seat":"p2","kind":"value","resource":"credits","unit":"perHero","name":"信用点","amount":50}]
            """);
        using var imported = await StoryDataTests.Import(officerHttp, package);
        imported.EnsureSuccessStatusCode();

        var side = new { values = Array.Empty<object>(), items = Array.Empty<object>() };
        using var created = await officerHttp.PostAsJsonAsync("/api/campaigns", new
        {
            name = "补给路线", packageId = "story-test", storybookId = "depot", seat = "p1",
            sides = new { p1 = side, p2 = side }, heroes
        }, token);
        created.EnsureSuccessStatusCode();
        var id = (string)(await created.Content.ReadFromJsonAsync<JsonObject>(token))!["id"]!;
        var path = $"/api/campaigns/{id}";
        using var joined = await heroHttp.PostAsync($"{path}/join", null, token);
        joined.EnsureSuccessStatusCode();
        using var setup = await officerHttp.PostAsJsonAsync($"{path}/preparation/setup",
            new { version = 1, commanderDeckId = "commander", agendaSetIds = new[] { "agenda" } }, token);
        setup.EnsureSuccessStatusCode();
        var current = await Load(heroHttp);
        var original = 75 + 100 * count;
        Assert.Equal(original, Balance(current, "p2", "credits"));
        await Change(heroHttp, "buy", new { version = Version(), heroId = "scout", cardDefId = "hero-advance" });
        if ((bool?)current["preparation"]!["classUpgradePending"] == true)
            await Change(heroHttp, "finish-class", new { version = Version() });
        var soldId = scenario == "starter" ? "hero-start" : "hero-advance";
        var instance = current["ownedCards"]!.AsArray().Single(c =>
            (string?)c!["cardDefId"] == soldId && (string?)c["heroId"] == "scout")!;
        if (scenario is not ("keep" or "effect"))
            await Change(heroHttp, "sell", new { version = Version(), ownedCardId = (string)instance["id"]! });
        if (scenario == "undo")
            await Change(heroHttp, "undo", new { version = Version() });
        if (scenario is "price" or "starter")
        {
            Assert.Equal(50, Balance(current, "p2", "credits") - original);
            return;
        }
        await Change(heroHttp, "finish", new { version = Version() });
        await Change(officerHttp, "finish", new { version = Version() });
        var room = await Start("first");
        try { await Settle(room); }
        finally
        {
            using var closed = await officerHttp.PostAsync($"/api/rooms/{room}/archive", null, token);
            closed.EnsureSuccessStatusCode();
        }
        current = await Load(heroHttp);
        Assert.Equal(3, Balance(current, "p2", "xp", "scout"));
        for (var i = 2; i <= count; ++i)
            Assert.Equal(5, Balance(current, "p2", "xp", $"hero-{i}"));
        if (scenario != "return")
        {
            Assert.Equal(original + count * 50, Balance(current, "p2", "credits"));
            Assert.Contains(current["ownedCards"]!.AsArray(), c => (string?)c!["id"] == (string?)instance["id"]);
        }
        if (scenario == "effect" && (bool?)current["preparation"]!["classUpgradePending"] == true)
            await Change(heroHttp, "finish-class", new { version = Version() });
        if (scenario == "effect")
            Assert.Equal(2, current["preparation"]!["shopOffers"]![0]!["cardDefIds"]!.AsArray().Count);
        var before = current["preparation"]!["availableCardIds"]!.AsArray().Select(c => (string)c!);
        Assert.DoesNotContain("hero-advance", before);
        int Version() => (int)current["version"]!;
        async Task Change(HttpClient http, string action, object data)
        {
            using var response = await http.PostAsJsonAsync($"{path}/preparation/{action}", data, token);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(token));
            current = await Load(heroHttp);
        }
        async Task<JsonObject> Load(HttpClient http) => (await http.GetFromJsonAsync<JsonObject>(path, token))!;

        async Task<string> Start(string missionId)
        {
            using var response = await officerHttp.PostAsJsonAsync("/api/rooms",
                new { name = "补给任务", mode = "campaign", campaignId = id, missionId }, token);
            response.EnsureSuccessStatusCode();
            return (string)(await response.Content.ReadFromJsonAsync<JsonObject>(token))!["roomId"]!;
        }

        async Task Settle(string roomId)
        {
            await using var officerAtTable = new TableSession(app, officer.PlayerId);
            await using var heroAtTable = new TableSession(app, hero.PlayerId);
            await officerAtTable.Connect(roomId, "指挥官方", token);
            var joined = await heroAtTable.Connect(roomId, "英雄方", token);
            if (joined.You is null)
                Assert.True((await heroAtTable.Invoke<Table.TableResult>("TakeSeat", ["p2"], token)).Ok);
            var ended = await officerAtTable.Apply(new { type = "story.end", resultId = "done" }, token);
            await officerAtTable.Apply(new { type = "campaign.settle", sides = ended.Story!.Result!.RewardPreview!.Sides }, token);
        }
    }
    private static double Balance(JsonNode campaign, string seat, string resource, string? hero = null) =>
        (double)campaign["sides"]![seat]!["values"]!.AsArray().Single(row =>
            (string?)row!["resource"] == resource && (string?)row["heroId"] == hero)!["value"]!;
}

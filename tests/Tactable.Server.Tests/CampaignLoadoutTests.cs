using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using PreparationGame = Tactable.Server.Tests.CampaignAgendaTests.PreparationGame;

namespace Tactable.Server.Tests;

public sealed class CampaignLoadoutTests
{
    [Fact]
    public async Task TransfersAtBranchRoomOpeningAndLeavesUncarriedItemInCampaign()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            Card(package, "hero-start")["itemCategory"] = "armor";
            Card(package, "reward")["itemCategory"] = "armor";
            Card(package, "hero-start")["preparation"]!["heroMods"] = new JsonObject { ["health"] = 3 };
            var guide = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            guide["figures"] = 1;
            guide["health"] = 8;
            var book = package["storybooks"]![0]!;
            book["missions"]![0]!["kind"] = "story";
            var steps = book["flow"]!["steps"]!;
            steps[0] = JsonNode.Parse("""
                {"id":"opening","kind":"choice","chooseBy":"p2","missionIds":["first"],"next":"last"}
                """);
        });
        var current = await JoinHeroes(game);
        var item = Owned(current, "hero-start", "scout");
        var id = (string)item["id"]!;
        var reward = (string)Owned(current, "reward", "guide")["id"]!;

        using var denied = await Save(game, new { transfers = new[] { new { ownedCardId = id, heroId = "guide" } } }, game.OfficerHttp);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var saved = await Save(game, new
        {
            transfers = new[] { new { ownedCardId = id, heroId = "guide" } },
            leftBehindCardIds = new[] { id }
        });
        saved.EnsureSuccessStatusCode();
        current = (await saved.Content.ReadFromJsonAsync<JsonObject>(game.Token))!;
        Assert.Equal(++game.Version, (int)current["version"]!);
        Assert.Equal(id, (string?)Owned(current, "hero-start", "scout")["id"]);
        Assert.Equal(id, (string?)current["preparation"]!["loadout"]!["plan"]!["leftBehindCardIds"]![0]);
        Assert.False((bool)Assert.Single(current["preparation"]!["loadout"]!["items"]!.AsArray(),
            entry => (string?)entry!["ownedCardId"] == reward)!["transferable"]!);
        Assert.Null((await game.Read(game.OfficerHttp))["preparation"]!["loadout"]);

        var choice = current["story"]!["choice"]!;
        using var opened = await game.HeroHttp.PostAsJsonAsync($"{game.Path}/story/choice",
            new { version = game.Version, choiceId = (string)choice["id"]!, optionId = "mission:first" }, game.Token);
        Assert.True(opened.IsSuccessStatusCode, await opened.Content.ReadAsStringAsync(game.Token));
        var roomId = (string)(await opened.Content.ReadFromJsonAsync<JsonObject>(game.Token))!["roomId"]!;
        await using var hero = new TableSession(app, game.HeroId);
        var table = await hero.Connect(roomId, "巡线队", game.Token);
        Assert.DoesNotContain(table.Zones.SelectMany(zone => zone.Cards), card => card.OwnedCardId == id);
        Assert.Contains(table.Zones.SelectMany(zone => zone.Cards), card => card.OwnedCardId == reward);
        Assert.Null(Assert.Single(table.Figures, figure => figure.UnitDefId == "p2-unit-1").Health);
        current = await game.Read(game.HeroHttp);
        Assert.Null(current["preparation"]!["loadout"]);
        Assert.Equal(id, (string?)Owned(current, "hero-start", "guide")["id"]);

        using var archived = await game.HeroHttp.PostAsync($"/api/rooms/{roomId}/archive", null, game.Token);
        archived.EnsureSuccessStatusCode();
        current = await game.Read(game.HeroHttp);
        Assert.Null(current["preparation"]!["loadout"]!["plan"]);
        game.Version = (int)current["version"]!;
        using var blocked = await game.TryOpen(game.HeroHttp, "first");
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        using var ready = await Save(game, new { leftBehindCardIds = new[] { reward } });
        ready.EnsureSuccessStatusCode();
        game.Version++;
        var reopened = await game.Open("first", game.HeroHttp);
        await using var returningHero = new TableSession(app, game.HeroId);
        table = await returningHero.Connect(reopened, "巡线队", game.Token);
        Assert.Contains(table.Zones.Single(zone => zone.Id == "p2-hero-guide").Cards, card => card.OwnedCardId == id);
        Assert.DoesNotContain(table.Zones.SelectMany(zone => zone.Cards), card => card.OwnedCardId == reward);
        Assert.Equal(11, Assert.Single(table.Figures, figure => figure.UnitDefId == "p2-unit-1").Health);
    }

    [Theory]
    [InlineData("armor", "护甲", 1)]
    [InlineData("weapon", "武器", 2)]
    [InlineData("equipment", "装备", 3)]
    public async Task CannotSaveOrOpenWithTooManyItems(string category, string label, int limit)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package => Card(package, "shop-item")["itemCategory"] = category);
        await JoinHeroes(game);
        await game.Change(game.HeroHttp, "adjust", new
        {
            reason = "补记库房物品",
            addCards = Enumerable.Repeat(new { cardDefId = "shop-item", heroId = "scout" }, limit + 1).ToArray()
        });

        using var rejected = await Save(game, new { });
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        using var blocked = await game.TryOpen(game.OfficerHttp, "first");
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        foreach (var response in new[] { rejected, blocked })
        {
            var error = (string)(await response.Content.ReadFromJsonAsync<JsonObject>(game.Token))!["error"]!;
            Assert.Contains($"「巡线员」本关最多携带 {limit} 件{label}", error);
        }
        var current = await game.Read(game.HeroHttp);
        Assert.Equal(game.Version, (int)current["version"]!);
        Assert.Null(current["activeRoomId"]);
    }

    [Fact]
    public async Task RejectsTransferOfStartingRewardEvenWhenItHasAnItemCategory()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package => Card(package, "reward")["itemCategory"] = "equipment");
        var campaign = await JoinHeroes(game);
        var rewardId = (string)Owned(campaign, "reward", "scout")["id"]!;
        using var rejected = await Save(game,
            new { transfers = new[] { new { ownedCardId = rewardId, heroId = "guide" } } });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal("奖励牌不能转交", (string?)(await rejected.Content.ReadFromJsonAsync<JsonObject>(game.Token))!["error"]);
    }

    [Fact]
    public async Task SkipsTransfersAndKeepsUnclassifiedItemsInPlay()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup();
        var campaign = await JoinHeroes(game);
        var id = (string)Owned(campaign, "hero-start", "scout")["id"]!;
        campaign = await game.Change(game.HeroHttp, "adjust", new
        {
            reason = "补记库房物品",
            addCards = Enumerable.Repeat(new { cardDefId = "shop-item", heroId = "scout" }, 4).ToArray()
        });
        var legacyItem = Assert.Single(campaign["preparation"]!["loadout"]!["items"]!.AsArray(),
            entry => (string?)entry!["ownedCardId"] == id)!;
        Assert.True((bool)legacyItem["transferable"]!);
        Assert.Null(legacyItem["itemCategory"]);
        using var draft = await Save(game, new { transfers = new[] { new { ownedCardId = id, heroId = "guide" } } });
        draft.EnsureSuccessStatusCode();
        game.Version++;
        using var skipped = await Save(game, new { });
        skipped.EnsureSuccessStatusCode();
        game.Version++;

        var roomId = await game.Open("first");
        await using var hero = new TableSession(app, game.HeroId);
        var table = await hero.Connect(roomId, "巡线队", game.Token);
        var cards = table.Zones.Single(zone => zone.Id == "p2-hero-scout").Cards;
        Assert.Contains(cards, card => card.OwnedCardId == id);
        Assert.Equal(4, cards.Count(card => card.DefId == "shop-item"));
    }

    private static JsonNode Card(JsonObject package, string id) =>
        package["cards"]!.AsArray().Single(card => (string?)card!["id"] == id)!;

    private static JsonNode Owned(JsonNode campaign, string def, string hero) =>
        campaign["ownedCards"]!.AsArray().Single(card =>
            (string?)card!["cardDefId"] == def && (string?)card["heroId"] == hero)!;

    private static Task<HttpResponseMessage> Save(PreparationGame game, object body, HttpClient? client = null)
    {
        var request = System.Text.Json.JsonSerializer.SerializeToNode(body)!.AsObject();
        request["version"] = game.Version;
        return (client ?? game.HeroHttp).PutAsJsonAsync($"{game.Path}/preparation/loadout", request, game.Token);
    }

    private static async Task<JsonObject> JoinHeroes(PreparationGame game)
    {
        using var joined = await game.HeroHttp.PostAsync($"{game.Path}/join", null, game.Token);
        joined.EnsureSuccessStatusCode();
        var campaign = (await joined.Content.ReadFromJsonAsync<JsonObject>(game.Token))!;
        game.Version = (int)campaign["version"]!;
        return campaign;
    }
}

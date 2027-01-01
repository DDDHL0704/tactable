using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Server.Campaigns;
using Tactable.Server.Storage;
using PreparationGame = Tactable.Server.Tests.CampaignAgendaTests.PreparationGame;

namespace Tactable.Server.Tests;

public sealed class CampaignPreparationEffectTests
{
    [Theory]
    [InlineData(false, "skip", "agendaDraw", 10, 75, 4, 2)]
    [InlineData(false, "skip", "influence", 10, 75, 5, 1)]
    [InlineData(false, "pay", "agendaDraw", 10, 65, 4, 1)]
    [InlineData(true, "skip", "agendaDraw", 10, 75, 4, 2)]
    [InlineData(true, "skip", "agendaDraw", 300, 75, 4, 2)]
    [InlineData(true, "skip", "influence", 100, 75, 5, 1)]
    [InlineData(true, "pay", "agendaDraw", 75, 0, 4, 1)]
    public async Task ResolvesPaymentAndOrdersPrivateCandidatesBeforeDrawing(
        bool commanderStart, string decision, string resource, int cost, int credits, int influence, int draws)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            package["storybooks"]![0]!["preparation"]!["agenda"]!["draw"] = 1;
            var op = commanderStart ? "payToDiscardAtCommanderStart" : "payToDiscard";
            AddCards(package, $$$$"""
                [
                  {"id":"payment","name":"限期通行","deck":"议程","side":"p1",
                   "preparation":{"agendaKind":"ongoing","effect":{"op":"{{{{op}}}}","cost":{{{{cost}}}},"resource":"{{{{resource}}}}","amount":1}}},
                  {"id":"inspection","name":"登记顺序","deck":"议程","side":"p1",
                   "preparation":{"agendaKind":"ongoing","effect":{"op":"orderAgenda","amount":3}}}
                ]
                """);
        });
        await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记样例牌",
            addCards = new[] { new { cardDefId = "payment" }, new { cardDefId = "inspection" } }
        });
        await SettleOpening(app, game);

        var hero = await game.Read(game.HeroHttp);
        if (commanderStart)
        {
            Assert.Null(hero["story"]!["choice"]);
            hero = await game.Change(game.HeroHttp, "finish");
            Assert.Equal("finished", (string?)hero["preparation"]!["status"]!["p2"]);
            using var early = await game.Post(game.OfficerHttp, "finish");
            Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        }
        if (commanderStart && cost > 75)
        {
            Assert.Null(hero["story"]!["choice"]);
            Assert.Null(hero["preparation"]!["choiceRequired"]);
        }
        else
        {
            Assert.True((bool)hero["preparation"]!["choiceRequired"]!);
            var payment = Choice(hero);
            Assert.Equal(new[] { "pay", "skip" }, OptionIds(payment));
            Assert.Null(payment["agendaReturnOrder"]);
            var waiting = await game.Read(game.OfficerHttp);
            Assert.Null(waiting["story"]!["choice"]);
            if (commanderStart)
            {
                Assert.True((bool)waiting["preparation"]!["classUpgradePending"]!);
                using var earlyUpgrade = await game.Post(game.OfficerHttp, "finish-class");
                Assert.Equal(HttpStatusCode.Conflict, earlyUpgrade.StatusCode);
            }
            using var denied = await game.Post(game.HeroHttp, "finish");
            Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
            hero = await Choose(game, game.HeroHttp, payment, decision);
        }
        Assert.Equal(credits, Balance(hero, "p2", "credits"));

        if (!commanderStart)
            await game.Change(game.HeroHttp, "finish");
        var officer = await game.Read(game.OfficerHttp);
        Assert.Equal(commanderStart && decision == "skip",
            officer["ownedCards"]!.AsArray().Any(card => (string?)card!["cardDefId"] == "payment"));
        Assert.Equal(influence, Balance(officer, "p1", "influence"));
        Assert.True((bool)officer["preparation"]!["choiceRequired"]!);
        Assert.Null((await game.Read(game.HeroHttp))["story"]!["choice"]);
        Assert.True((bool)officer["preparation"]!["classUpgradePending"]!);
        using var earlyFinish = await game.Post(game.OfficerHttp, "finish-class");
        Assert.Equal(HttpStatusCode.Conflict, earlyFinish.StatusCode);
        var order = Choice(officer);
        Assert.Empty(order["agendaReturnOrder"]!.AsArray());
        var keeps = OptionIds(order).Where(id => id.StartsWith("keep:", StringComparison.Ordinal)).ToArray();
        Assert.Equal(3, keeps.Length);
        var labels = order["options"]!.AsArray().ToDictionary(
            option => (string)option!["id"]!, option => (string)option!["label"]!);
        officer = await Choose(game, game.OfficerHttp, order, keeps[1]);
        AssertReturnedOrder(Choice(officer), keeps[1]);
        Assert.DoesNotContain(keeps[1], OptionIds(Choice(officer)));
        using var stale = await game.OfficerHttp.PostAsJsonAsync($"{game.Path}/story/choice",
            new { version = game.Version - 1, choiceId = (string?)order["id"], optionId = keeps[0] }, game.Token);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        officer = await Choose(game, game.OfficerHttp, Choice(officer), keeps[0]);
        AssertReturnedOrder(Choice(officer), keeps[1], keeps[0]);
        AssertReturnedOrder(Choice(await game.Read(game.OfficerHttp)), keeps[1], keeps[0]);
        Assert.Null((await game.Read(game.HeroHttp))["story"]!["choice"]);
        officer = await Choose(game, game.OfficerHttp, Choice(officer), "done");
        static JsonNode Inspection(JsonNode view) => Assert.Single(view["preparation"]!["log"]!.AsArray(),
            row => (string?)row!["text"] == "查看 3 张议程，放回 2 张")!;
        Assert.Equal(3, Inspection(officer)["changes"]!.AsArray().Count);
        Assert.False(Inspection(await game.Read(game.HeroHttp)).AsObject().ContainsKey("changes"));

        // 只换看过但没放回的暗牌，保留流水时间和所有公开操作。
        var owner = Guid.Parse(game.OfficerId);
        var saved = app.Services.GetRequiredService<CampaignStore>().Get((string)officer["id"]!, owner)!;
        var copy = JsonSerializer.Serialize(saved, Database.Json)
            .Replace(JsonSerializer.Serialize(keeps[2]["keep:".Length..], Database.Json), "\"other-agenda\"");
        var other = JsonSerializer.Deserialize<Campaign>(copy, Database.Json)!;
        static string Read(Campaign campaign, Guid? player) =>
            JsonSerializer.Serialize(CampaignView.Create(campaign, player), Database.Json);
        Assert.NotEqual(Read(saved, owner), Read(other, owner));
        Assert.Equal(Read(saved, Guid.Parse(game.HeroId)), Read(other, Guid.Parse(game.HeroId)));
        Assert.Equal(Read(saved, null), Read(other, null));

        Assert.Null(officer["preparation"]!["choiceRequired"]);
        var agenda = Choice(officer);
        Assert.Equal("campaign.agenda", (string?)agenda["kind"]);
        Assert.Null(agenda["agendaReturnOrder"]);
        Assert.Equal(keeps.Take(2).Reverse().Take(draws).Select(id => $"agenda:{id["keep:".Length..]}").Append("finish"),
            OptionIds(agenda));

        void AssertReturnedOrder(JsonNode choice, params string[] expected)
        {
            Assert.Equal(expected.Select(id => (id["keep:".Length..], labels[id])),
                choice["agendaReturnOrder"]!.AsArray().Select(card =>
                    ((string)card!["cardDefId"]!, (string)card["label"]!)));
        }
    }

    [Theory]
    [InlineData(false, false, 10)]
    [InlineData(true, true, 10)]
    [InlineData(true, false, 10)]
    [InlineData(true, false, 50)]
    public async Task ResultShopSearchDiscountFollowsOnlyTheSelectedItem(bool eligible, bool skip, int discount)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var book = package["storybooks"]![0]!;
            var opening = book["flow"]!["steps"]![0]!;
            opening.AsObject().Remove("next");
            var results = package["scenarios"]![0]!["script"]!["results"]!.AsArray();
            var other = results[0]!.DeepClone();
            other["id"] = "other";
            results.Add(other);
            opening["byResult"] = JsonNode.Parse("""{"done":{"next":"last"},"other":{"next":"last"}}""");
            opening["preparationAfter"]!["shopSearch"] = new JsonObject
            {
                ["tier"] = "2", ["discount"] = discount, ["resultIds"] = new JsonArray(eligible ? "done" : "other")
            };
            book["preparation"]!["decks"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"second-shop","kind":"shop","tier":"2","currency":"credits","cardIds":["shop-reserve","shop-spare"]}
                """));
            AddCards(package, """
                [{"id":"shop-spare","name":"备用绳","deck":"商店","cost":10,"side":"p2"}]
                """);
        });
        await SettleOpening(app, game);
        var hero = await game.Read(game.HeroHttp);
        if (!eligible)
        {
            Assert.Null(hero["story"]!["choice"]);
            Assert.Single(hero["preparation"]!["shopOffers"]!.AsArray());
            return;
        }
        Assert.True((bool)hero["preparation"]!["choiceRequired"]!);
        Assert.Null((await game.Read(game.OfficerHttp))["story"]!["choice"]);
        Assert.Equal(["card:shop-reserve", "card:shop-spare", "skip"], OptionIds(Choice(hero)));
        hero = await Choose(game, game.HeroHttp, Choice(hero), skip ? "skip" : "card:shop-reserve");
        Assert.Null(hero["preparation"]!["choiceRequired"]);
        Assert.Null(hero["preparation"]!["firstShopDiscount"]);
        if (skip)
        {
            Assert.Single(hero["preparation"]!["shopOffers"]!.AsArray());
            Assert.Null(hero["preparation"]!["itemDiscount"]);
            return;
        }
        var items = hero["preparation"]!["shopOffers"]![1]!["cardDefIds"]!.AsArray();
        Assert.Equal("shop-reserve", (string?)Assert.Single(items));
        hero = await game.Change(game.HeroHttp, "buy", new { cardDefId = "shop-item", heroId = "scout" });
        Assert.Equal(35, Balance(hero, "p2", "credits"));
        Assert.Equal("shop-reserve", (string?)hero["preparation"]!["itemDiscount"]!["cardDefId"]);
        var buy = new { cardDefId = "shop-reserve", heroId = "guide" };
        hero = await game.Change(game.HeroHttp, "buy", buy);
        Assert.Equal(35 - Math.Max(0, 30 - discount), Balance(hero, "p2", "credits"));
        Assert.Null(hero["preparation"]!["itemDiscount"]);
        hero = await game.Change(game.HeroHttp, "undo");
        Assert.Equal(35, Balance(hero, "p2", "credits"));
        Assert.Equal(discount, (int)hero["preparation"]!["itemDiscount"]!["amount"]!);
    }

    [Fact]
    public async Task AddsAStoreCandidateAndRestoresFirstPurchaseDiscountOnUndo()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            package["storybooks"]![0]!["preparation"]!["decks"]![2]!["cardIds"]!.AsArray().Add("shop-reserve");
            AddCards(package, """
                [{"id":"store-voucher","name":"仓库凭条","deck":"奖励","side":"p2",
                  "preparation":{"effect":{"op":"addShopOffer","creditsPerHero":5}}}]
                """);
        });
        await SettleOpening(app, game);
        var hero = await game.Change(game.HeroHttp, "adjust", new
        {
            reason = "补记仓库奖励",
            addCards = new[] { new { cardDefId = "store-voucher" } }
        });
        var initialCard = (string)Assert.Single(hero["preparation"]!["shopOffers"]![0]!["cardDefIds"]!.AsArray())!;
        var menu = Choice(hero);
        hero = await Choose(game, game.HeroHttp, menu, OptionIds(menu)[0]);
        Assert.Equal(["deck:shop", "cancel"], OptionIds(Choice(hero)));
        hero = await Choose(game, game.HeroHttp, Choice(hero), "cancel");
        Assert.Null(hero["preparation"]!["choiceRequired"]);
        hero = await Choose(game, game.HeroHttp, Choice(hero), OptionIds(menu)[0]);
        hero = await Choose(game, game.HeroHttp, Choice(hero), "deck:shop");
        var candidate = initialCard == "shop-item" ? "shop-reserve" : "shop-item";
        Assert.Equal([$"card:{candidate}", "cancel"], OptionIds(Choice(hero)));
        hero = await Choose(game, game.HeroHttp, Choice(hero), $"card:{candidate}");
        Assert.Equal([initialCard, candidate], hero["preparation"]!["shopOffers"]![0]!["cardDefIds"]!.AsArray()
            .Select(node => (string)node!));
        Assert.Equal(10, (long)hero["preparation"]!["firstShopDiscount"]!);
        Assert.DoesNotContain(hero["ownedCards"]!.AsArray(), card => (string?)card!["cardDefId"] == "store-voucher");

        var price = candidate == "shop-item" ? 40 : 30;
        var purchase = new { cardDefId = candidate, heroId = "scout" };
        hero = await game.Change(game.HeroHttp, "buy", purchase);
        Assert.Equal(75 - price + 10, Balance(hero, "p2", "credits"));
        Assert.Null(hero["preparation"]!["firstShopDiscount"]);
        hero = await game.Change(game.HeroHttp, "undo");
        Assert.Equal(75, Balance(hero, "p2", "credits"));
        Assert.Equal(10, (long)hero["preparation"]!["firstShopDiscount"]!);
        hero = await game.Change(game.HeroHttp, "buy", purchase);
        Assert.Equal(75 - price + 10, Balance(hero, "p2", "credits"));
        hero = await game.Change(game.HeroHttp, "buy", new { cardDefId = initialCard, heroId = "scout" });
        Assert.Equal(15, Balance(hero, "p2", "credits"));
    }

    [Theory]
    [InlineData(true, 2, 1)]
    [InlineData(false, 1, 2)]
    public async Task ExtraShopDrawIsSharedAcrossTheRoundAndSaved(bool firstTierHasSpare, int firstCount, int secondCount)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var book = package["storybooks"]![0]!;
            var decks = book["preparation"]!["decks"]!.AsArray();
            book["flow"]!["steps"]![0]!["preparationAfter"]!["shopTiers"] = new JsonArray("1", "2");
            decks[1]!["cardIds"]!.AsArray().Add("shop-training");
            decks[1]!["startingCardIds"]!.AsArray().Add("shop-training");
            if (firstTierHasSpare)
                decks[2]!["cardIds"]!.AsArray().Add("shop-reserve");
            decks.Add(JsonNode.Parse("""
                {"id":"second-shop","kind":"shop","tier":"2","currency":"credits",
                 "cardIds":["shop-case","shop-torch"]}
                """));
            AddCards(package, """
                [{"id":"shop-training","name":"物资辨识","deck":"英雄职业","cost":0,"side":"p2",
                  "preparation":{"effect":{"op":"drawExtraShopOffer","amount":1}}},
                 {"id":"shop-case","name":"隔热箱","deck":"商店","cost":15,"side":"p2"},
                 {"id":"shop-torch","name":"防水灯","deck":"商店","cost":20,"side":"p2"}]
                """);
        });
        await game.JoinHero();
        await SettleOpening(app, game, heroAlreadyJoined: true);
        var officer = await game.Read(game.OfficerHttp);
        var offers = officer["preparation"]!["shopOffers"]!.AsArray();
        Assert.Equal(["1", "2"], offers.Select(offer => (string)offer!["tier"]!));
        Assert.Equal([firstCount, secondCount], offers.Select(offer => offer!["cardDefIds"]!.AsArray().Count));
        Assert.Equal(3, offers.SelectMany(offer => offer!["cardDefIds"]!.AsArray())
            .Select(id => (string)id!).Distinct().Count());

        await using var restarted = new TactableApp(app.DataPath);
        using var hero = restarted.CreateClient();
        hero.DefaultRequestHeaders.Add("X-Player-Id", game.HeroId);
        var restored = await game.Read(hero);
        Assert.True(JsonNode.DeepEquals(offers, restored["preparation"]!["shopOffers"]));
        Assert.Contains(restored["ownedCards"]!.AsArray(), card => (string?)card!["cardDefId"] == "shop-training");
    }

    [Fact]
    public async Task ReplacesARevealedSideMissionAndConsumesThePrivateCard()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var book = package["storybooks"]![0]!;
            var sideDeck = (JsonObject)JsonNode.Parse("""
                {"personal":[],"chosen":[],"random":[],"chooseCount":0,"randomCount":2,"drawAfterFirst":1,"drawAfterSide":1}
                """)!;
            book["preparation"]!["sideDeck"] = sideDeck;
            AddCards(package, """
                [{"id":"replacement","name":"外勤改派","deck":"议程","side":"p1",
                  "preparation":{"agendaKind":"secret","effect":{"op":"replaceSide","cost":2}}},
                 {"id":"side-a","name":"前哨巡查","deck":"支线"},
                 {"id":"side-b","name":"仓库巡查","deck":"支线"}]
                """);
            foreach (var id in new[] { "side-a", "side-b" })
            {
                book["missions"]!.AsArray().Add(new JsonObject { ["id"] = id, ["kind"] = "side", ["scenarioId"] = "supplies" });
                sideDeck["random"]!.AsArray().Add(new JsonObject { ["cardDefId"] = id, ["missionId"] = id });
            }
        });
        await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记样例牌",
            addCards = new[] { new { cardDefId = "replacement" } }
        });
        await SettleOpening(app, game);
        await game.Change(game.HeroHttp, "finish");
        var officer = await game.Read(game.OfficerHttp);
        var id = RevealedSide(officer);
        var menu = Choice(officer);
        Assert.Null((await game.Read(game.HeroHttp))["story"]!["choice"]);
        officer = await Choose(game, game.OfficerHttp, menu, OptionIds(menu)[0]);
        Assert.Equal([$"card:{id}", "cancel"], OptionIds(Choice(officer)));
        officer = await Choose(game, game.OfficerHttp, Choice(officer), $"card:{id}");
        Assert.NotEqual(id, RevealedSide(officer));
        Assert.Equal(2, Balance(officer, "p1", "influence"));
        Assert.DoesNotContain(officer["ownedCards"]!.AsArray(), card => (string?)card!["cardDefId"] == "replacement");
        var hero = await game.Read(game.HeroHttp);
        Assert.Equal(RevealedSide(officer), RevealedSide(hero));
        Assert.DoesNotContain("外勤改派", hero.ToJsonString());
    }

    // 点完成时议程超过上限，要弃到上限才算整备结束。没超过的照常结束。
    [Theory]
    [InlineData(2, 1)]
    [InlineData(1, 2)]
    [InlineData(3, 0)]
    public async Task CommanderDiscardsAgendasDownToTheLimitBeforeFinishing(int limit, int discards)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            package["storybooks"]![0]!["preparation"]!["agenda"]!["limit"] = limit;
            AddCards(package, """
                [
                  {"id":"notice-a","name":"限行通告","deck":"议程","side":"p1","preparation":{"agendaKind":"secret"}},
                  {"id":"notice-b","name":"宵禁通告","deck":"议程","side":"p1","preparation":{"agendaKind":"secret"}}
                ]
                """);
        });
        var adjusted = await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记样例牌",
            addCards = new[] { new { cardDefId = "notice-a" }, new { cardDefId = "notice-b" }, new { cardDefId = "side-agenda" } }
        });
        var agendas = adjusted["ownedCards"]!.AsArray().Where(card => (string)card!["cardDefId"]! is "notice-a" or "notice-b" or "side-agenda")
            .Select(card => (string)card!["id"]!).ToHashSet();
        Assert.Equal(3, agendas.Count);
        await SettleOpening(app, game);
        await game.Change(game.HeroHttp, "finish");

        var officer = await game.Change(game.OfficerHttp, "finish");
        for (var left = discards; left > 0; left--)
        {
            Assert.True((bool)officer["preparation"]!["choiceRequired"]!);
            var choice = Choice(officer);
            Assert.Equal($"最多留{limit}张议程，还要弃哪{left}张？", (string?)choice["prompt"]);
            Assert.True(agendas.SetEquals(OptionIds(choice)));
            Assert.Null((await game.Read(game.HeroHttp))["story"]!["choice"]);
            using var denied = await game.Post(game.OfficerHttp, "finish");
            Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
            using var early = await game.TryOpen(game.OfficerHttp, "next");
            Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
            var dropped = OptionIds(choice)[0];
            agendas.Remove(dropped);
            officer = await Choose(game, game.OfficerHttp, choice, dropped);
        }

        Assert.Equal(3 - discards, agendas.Count);
        Assert.True(agendas.IsSubsetOf(officer["ownedCards"]!.AsArray().Select(card => (string)card!["id"]!)));
        Assert.Null(officer["story"]!["choice"]);
        await game.Open("next");
    }

    // 弃牌途中议程自己少了，已经不超上限，不能留下一个“还要弃 0 张”的待选。
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AgendaDiscardClosesWhenTheHandDropsToTheLimitAnotherWay(bool forced)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            package["storybooks"]![0]!["preparation"]!["agenda"]!["limit"] = 1;
            AddCards(package, """[{"id":"notice-a","name":"限行通告","deck":"议程","side":"p1","preparation":{"agendaKind":"secret"}}]""");
        });
        var adjusted = await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记样例牌", addCards = new[] { new { cardDefId = "notice-a" }, new { cardDefId = "forced-agenda" } }
        });
        string Owned(string cardDefId) => (string)Assert.Single(adjusted["ownedCards"]!.AsArray(),
            card => (string)card!["cardDefId"]! == cardDefId)!["id"]!;
        await SettleOpening(app, game);
        await game.Change(game.HeroHttp, "finish");
        var officer = await game.Change(game.OfficerHttp, "finish");
        Assert.True(new HashSet<string> { Owned("notice-a"), Owned("forced-agenda") }.SetEquals(OptionIds(Choice(officer))));

        if (forced)
        {
            // 任务排进队列后先打任务，弃牌待选收起。
            var queued = await game.Change(game.OfficerHttp, "resolve-agenda", new { ownedCardId = Owned("forced-agenda") });
            Assert.Null(queued["story"]!["choice"]);
            await SettleOpening(app, game, heroAlreadyJoined: true, missionId: "urgent");
        }
        else
            await game.Change(game.OfficerHttp, "adjust", new { reason = "清掉样例牌", removeCardIds = new[] { Owned("forced-agenda") } });

        officer = await game.Read(game.OfficerHttp);
        // 回到买议程或完成整备的普通待选。
        Assert.Equal("campaign.agenda", (string?)Choice(officer)["kind"]);
        Assert.Null(officer["preparation"]!["choiceRequired"]);
        officer = await game.Change(game.OfficerHttp, "finish");
        Assert.Contains(officer["ownedCards"]!.AsArray(), card => (string)card!["id"]! == Owned("notice-a"));
        await game.Open("next");
    }

    private static async Task SettleOpening(TactableApp app, PreparationGame game, bool heroAlreadyJoined = false,
        string missionId = "first")
    {
        var room = await game.Open(missionId);
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        await officer.Connect(room, "守卫", game.Token);
        if (heroAlreadyJoined)
            Assert.Equal("p2", (await hero.Connect(room, "运输队", game.Token)).You);
        else
            await hero.Join(room, "运输队", "p2", game.Token);
        game.Version = (await game.Settle(officer)).CampaignVersion!.Value;
    }

    private static void AddCards(JsonObject package, string cards)
    {
        foreach (var card in JsonNode.Parse(cards)!.AsArray())
            package["cards"]!.AsArray().Add(card!.DeepClone());
    }

    private static JsonNode Choice(JsonObject campaign)
    {
        Assert.NotNull(campaign["story"]!["choice"]);
        return campaign["story"]!["choice"]!;
    }

    private static string[] OptionIds(JsonNode choice) =>
        choice["options"]!.AsArray().Select(option => (string)option!["id"]!).ToArray();

    private static string RevealedSide(JsonObject campaign) =>
        (string)Assert.Single(campaign["preparation"]!["sideDeck"]!["revealed"]!.AsArray())!["cardDefId"]!;

    private static double Balance(JsonObject campaign, string seat, string resource) =>
        (double)Assert.Single(campaign["sides"]![seat]!["values"]!.AsArray(), row => (string?)row!["resource"] == resource)!["value"]!;

    private static async Task<JsonObject> Choose(PreparationGame game, HttpClient http, JsonNode choice, string optionId)
    {
        using var response = await http.PostAsJsonAsync($"{game.Path}/story/choice",
            new { version = game.Version, choiceId = (string?)choice["id"], optionId }, game.Token);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(game.Token));
        var updated = (await response.Content.ReadFromJsonAsync<JsonObject>(game.Token))!;
        Assert.Equal(++game.Version, (int)updated["version"]!);
        return updated;
    }
}

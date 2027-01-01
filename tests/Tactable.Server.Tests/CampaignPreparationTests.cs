using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Server.Campaigns;
using Tactable.Server.Storage;

namespace Tactable.Server.Tests;

public sealed class CampaignPreparationTests
{
    internal static IEnumerable<JsonObject> CardMoves(JsonNode view) =>
        view["preparation"]!["log"]!.AsArray().SelectMany(row => row!["changes"]?.AsArray() ?? new JsonArray())
            .OfType<JsonObject>().Where(item => (string?)item["kind"] == "cardMove");

    private static void CheckMove(JsonObject view, string card, string from, string to)
    {
        var move = Assert.Single(CardMoves(view), change => (string?)change["cardId"] == card);
        Assert.Equal(from, (string?)move["fromZoneId"]);
        Assert.Equal(to, (string?)move["toZoneId"]);
        Assert.Equal(1, (int)move["amount"]!);
    }

    [Fact]
    public async Task DeckDisplayNamesRoundTripThroughImportAndPublicEdit()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string path = "/api/packages/story-test";
        var package = await PreparationPackage(http);
        var decks = package["storybooks"]![0]!["preparation"]!["decks"]!;
        decks[0]!["name"] = " Patrol Command ";
        decks[0]!["nameZh"] = "巡查指挥";
        decks[2]!["nameZh"] = "工具架";
        decks[3]!["name"] = "Supply Watch";

        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        var visible = (await http.GetFromJsonAsync<JsonObject>(path))!;
        var book = visible["storybooks"]![0]!.AsObject();
        Assert.False(book.ContainsKey("flow"));
        var preparation = book["preparation"]!;
        var publicDecks = preparation["decks"]!.AsArray();
        Assert.Equal(" Patrol Command ", (string?)publicDecks[0]!["name"]);
        Assert.Equal("巡查指挥", (string?)publicDecks[0]!["nameZh"]);
        Assert.False(publicDecks[1]!.AsObject().ContainsKey("name"));
        Assert.False(publicDecks[1]!.AsObject().ContainsKey("nameZh"));
        Assert.Equal("工具架", (string?)publicDecks[2]!["nameZh"]);
        Assert.Equal("Supply Watch", (string?)publicDecks[3]!["name"]);

        var agenda = publicDecks[3]!.DeepClone();
        agenda["name"] = null;
        agenda["nameZh"] = "补给警戒";
        agenda["cardIds"] = new JsonArray("shop-item");
        preparation["decks"] = new JsonArray(agenda);
        using var updated = await http.PutAsJsonAsync(path, visible);
        updated.EnsureSuccessStatusCode();

        var reloaded = (await http.GetFromJsonAsync<JsonObject>(path))!;
        var savedDecks = reloaded["storybooks"]![0]!["preparation"]!["decks"]!.AsArray();
        Assert.Equal(4, savedDecks.Count);
        Assert.Equal("巡查指挥", (string?)savedDecks[0]!["nameZh"]);
        Assert.False(savedDecks[3]!.AsObject().ContainsKey("name"));
        Assert.Equal("补给警戒", (string?)savedDecks[3]!["nameZh"]);
        Assert.Equal("secret-agenda", (string?)Assert.Single(savedDecks[3]!["cardIds"]!.AsArray()));
    }

    [Theory]
    [InlineData("cardIds")]
    [InlineData("shopTiers")]
    [InlineData("drawPerTier")]
    [InlineData("startingDrawPerTier")]
    [InlineData("shopSearch")]
    [InlineData("cost")]
    [InlineData("unitDefId")]
    [InlineData("startingCardIds")]
    [InlineData("prerequisites")]
    public async Task RejectsInvalidPreparationReferences(string field)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await PreparationPackage(http);
        var book = package["storybooks"]![0]!;
        var hero = book["preparation"]!["decks"]![1]!;
        switch (field)
        {
            case "cardIds":
                hero["cardIds"]![1] = "class-start";
                break;
            case "cost":
                package["cards"]!.AsArray().Single(card => (string?)card!["id"] == "hero-advance")!.AsObject().Remove("cost");
                field = "cardIds";
                break;
            case "shopSearch":
                book["flow"]!["steps"]![0]!["preparationAfter"]!["shopSearch"] = JsonNode.Parse("""
                    {"tier":"1","discount":5,"resultIds":["unknown"]}
                    """);
                break;
            case "shopTiers":
                book["flow"]!["steps"]![0]!["preparationAfter"]!["shopTiers"]![0] = "missing";
                break;
            case "drawPerTier":
                book["flow"]!["steps"]![0]!["preparationAfter"]!["drawPerTier"] = 0;
                break;
            case "startingDrawPerTier":
                book["preparation"]!["startingUpgrade"] = JsonNode.Parse("""{"shopTiers":["1"],"drawPerTier":0}""");
                field = "startingUpgrade.drawPerTier";
                break;
            case "unitDefId":
                hero["unitDefId"] = "missing";
                break;
            case "prerequisites":
                hero["prerequisites"] = JsonNode.Parse("""{"hero-advance":["hero-advance"]}""");
                break;
            case "startingCardIds":
                hero["startingCardIds"]![0] = "shop-item";
                break;
        }
        using var response = await StoryDataTests.Import(http, package);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(field, await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("unknown-unit")]
    [InlineData("conflicting-hero-id")]
    public async Task RejectsInvalidFixedRewardHero(string invalidCase)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await PreparationPackage(http);
        var reward = package["scenarios"]![0]!["script"]!["results"]![0]!["rewards"]![1]!;
        reward["chooseHero"] = null;
        reward["heroUnitDefId"] = invalidCase == "unknown-unit" ? "missing-unit" : "p2-unit-3";
        if (invalidCase == "conflicting-hero-id")
            reward["heroId"] = "scout";

        using var response = await StoryDataTests.Import(http, package);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("场景 supplies 的奖励无效", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(null, 50)]
    [InlineData(25, 25)]
    public async Task SetupRewardsAndOrderedTradesPersistAndKeepAgendaPrivate(int? sellFor, int proceeds)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        await using var app = new TactableApp(storage.DataPath);
        using var officerHttp = app.CreateClient();
        using var heroHttp = app.CreateClient();
        await using var officer = new TableSession(app);
        await using var hero = new TableSession(app);
        officerHttp.DefaultRequestHeaders.Add("X-Player-Id", officer.PlayerId);
        heroHttp.DefaultRequestHeaders.Add("X-Player-Id", hero.PlayerId);
        var package = await PreparationPackage(officerHttp);
        if (sellFor is { } price)
            package["cards"]!.AsArray().Single(card => (string?)card!["id"] == "hero-start")!["preparation"]!["sellFor"] = price;
        package["cards"]!.AsArray().Add(JsonNode.Parse(
            """{"id":"fixed-reward","name":"固定工具","deck":"奖励","cost":0,"side":"p2"}"""));
        package["scenarios"]![0]!["script"]!["results"]![0]!["rewards"]!.AsArray().Add(JsonNode.Parse(
            """{"seat":"p2","kind":"item","cardDefId":"fixed-reward","heroUnitDefId":"p2-unit-3","name":"固定工具","amount":1}"""));
        var decks = package["storybooks"]![0]!["preparation"]!["decks"]!.AsArray();
        decks[1]!["prerequisites"] = JsonNode.Parse("""{"hero-veteran":["hero-advance"]}""");
        decks.Add(JsonNode.Parse("""
            {"id":"reserve","kind":"shop","tier":"2","currency":"credits","cardIds":["shop-reserve"]}
            """));
        using var imported = await StoryDataTests.Import(officerHttp, package);
        imported.EnsureSuccessStatusCode();

        var side = new { values = Array.Empty<object>(), items = Array.Empty<object>() };
        using var creation = await officerHttp.PostAsJsonAsync("/api/campaigns", new
        {
            name = "补给点行动", packageId = "story-test", storybookId = "depot", seat = "p1", sides = new { p1 = side, p2 = side },
            heroes = StoryDataTests.Heroes()
        }, token);
        creation.EnsureSuccessStatusCode();
        var initial = (await creation.Content.ReadFromJsonAsync<JsonObject>(token))!;
        var id = (string)initial["id"]!;
        var path = $"/api/campaigns/{id}";
        var version = 0;

        Assert.False((bool)initial["preparation"]!["setupComplete"]!);
        var listed = await Summary(officerHttp);
        Assert.Null(listed["preparationTurn"]);
        Assert.Equal(0, (int)listed["settledCount"]!);
        Assert.Null(listed["lastWinner"]);
        Assert.Equal("preparation", (string?)listed["phase"]);
        Assert.Equal("prepare", (string?)listed["nextAction"]);
        Assert.Equal("depot", (string?)listed["storybookId"]);
        Assert.Equal("first", (string?)listed["missionId"]);
        Assert.Equal("commander", (string?)Assert.Single(initial["preparation"]!["commanderDeckIds"]!.AsArray()));
        using var premature = await Open("first");
        Assert.Equal(HttpStatusCode.Conflict, premature.StatusCode);
        using var unbound = await Attempt(heroHttp, "setup", new { version, commanderDeckId = "commander", agendaSetIds = new[] { "agenda" } });
        Assert.Equal(HttpStatusCode.Forbidden, unbound.StatusCode);

        var setupChoice = initial["story"]!["choice"]!;
        Assert.Equal("campaign.agendaSetup", (string?)setupChoice["kind"]);
        Assert.Equal(1, (int)initial["preparation"]!["agendaSetsToChoose"]!);
        Assert.Equal("agenda", (string?)Assert.Single(setupChoice["options"]!.AsArray())!["id"]);
        var setup = await Change(officerHttp, "setup", new
        {
            version, choiceId = (string?)setupChoice["id"], commanderDeckId = "commander", agendaSetIds = new[] { "agenda" }
        });
        Assert.True((bool)setup["preparation"]!["setupComplete"]!);
        Assert.Equal(5, setup["ownedCards"]!.AsArray().Count);
        Assert.Equal(75, Balance(setup, "p2", "credits"));
        using var replay = await Attempt(officerHttp, "setup", new { version, commanderDeckId = "commander", agendaSetIds = new[] { "agenda" } });
        Assert.Equal(HttpStatusCode.Conflict, replay.StatusCode);

        using var opened = await Open("first");
        opened.EnsureSuccessStatusCode();
        var roomId = (string)(await opened.Content.ReadFromJsonAsync<JsonObject>(token))!["roomId"]!;
        await officer.Connect(roomId, "守卫", token);
        var joined = await hero.Join(roomId, "运输队", "p2", token);
        var active = await Summary(heroHttp);
        Assert.Equal(roomId, (string?)active["activeRoomId"]);
        Assert.Null(active["preparationTurn"]);
        Assert.Equal("playing", (string?)active["phase"]);
        Assert.Equal("enterRoom", (string?)active["nextAction"]);
        version = joined.CampaignVersion!.Value;
        var ended = await officer.Apply(new { type = "story.end", resultId = "done" }, token);
        var preview = ended.Story!.Result!.RewardPreview!;
        var heroPreview = (await hero.View(view => view.Seq == ended.Seq, token)).Story!.Result!.RewardPreview!;
        Assert.DoesNotContain("secret-reward", System.Text.Json.JsonSerializer.Serialize(heroPreview));
        Assert.DoesNotContain("密封奖励提示", System.Text.Json.JsonSerializer.Serialize(heroPreview));
        Assert.Contains(preview.Calculations!, line => line.Text.Contains("保密调令"));
        Assert.DoesNotContain(heroPreview.Calculations!, line => line.Text.Contains("保密调令"));
        var fixedGrant = Assert.Single(heroPreview.CardGrants!, grant => grant.CardDefId == "fixed-reward");
        Assert.Null(fixedGrant.Note);
        var secret = Assert.Single(preview.CardGrants!, grant => grant.CardDefId == "secret-reward");
        Assert.Equal("密封奖励提示", secret.Note);
        Assert.Contains(secret.Note, preview.Notes);
        Assert.Equal("scout", fixedGrant.HeroId);
        Assert.Null(fixedGrant.ChooseHero);
        var failed = await hero.Do(new { type = "campaign.settle", campaignVersion = version, sides = preview.Sides }, token);
        Assert.False(failed.Ok);
        var settled = await hero.Apply(new
        {
            type = "campaign.settle", campaignVersion = version, sides = heroPreview.Sides,
            cardRecipients = new[] { new { grantId = Assert.Single(heroPreview.CardGrants!, grant => grant.ChooseHero == true).Id, heroId = "scout" } }
        }, token);
        Assert.DoesNotContain(settled.Log, entry => entry.Text.Contains("保密调令"));
        Assert.DoesNotContain(ended.Log.Where(line => line.Seq == ended.Seq).SelectMany(line => line.Changes ?? []),
            change => change.Resource == "xp");
        var granted = settled.Log.Where(line => line.Seq == settled.Seq).SelectMany(line => line.Changes ?? [])
            .Where(change => change.Resource == "xp" && change.Seat == "p2" && change.HeroId == "scout").ToArray();
        Assert.NotEmpty(granted);
        Assert.Equal(4d, granted.Last().After);
        var officerSettled = await officer.View(view => view.Seq == settled.Seq, token);
        foreach (var table in new[] { settled, officerSettled })
        {
            var move = Assert.Single(table.Log.SelectMany(entry => entry.Changes ?? []),
                item => item.Kind == "cardMove" && item.CardId == "fixed-reward");
            Assert.Equal("reward", move.FromZoneId);
            Assert.Equal("owned", move.ToZoneId);
        }
        Assert.DoesNotContain(settled.Log.SelectMany(entry => entry.Changes ?? []), item => item.CardId == "secret-reward");
        Assert.Contains(officerSettled.Log.SelectMany(entry => entry.Changes ?? []), item => item.CardId == "secret-reward");
        Assert.Single(officerSettled.Log, entry => entry.Text.Contains("获得「保密调令」×1"));
        version = settled.CampaignVersion!.Value;
        var heroAfter = (await heroHttp.GetFromJsonAsync<JsonObject>(path, token))!;
        var preparing = await Summary(heroHttp);
        Assert.Equal("you", (string?)preparing["preparationTurn"]);
        Assert.Equal(1, (int)preparing["settledCount"]!);
        Assert.Equal("first", (string?)preparing["lastSettledMissionId"]);
        Assert.Equal("p2", (string?)preparing["lastWinner"]);
        Assert.Equal("preparation", (string?)preparing["phase"]);
        Assert.Equal("prepare", (string?)preparing["nextAction"]);
        Assert.Equal("wait", (string?)(await Summary(officerHttp))["nextAction"]);
        Assert.DoesNotContain("secret-reward", preparing.ToJsonString());
        Assert.Equal("opponent", (string?)(await Summary(officerHttp))["preparationTurn"]);
        Assert.Equal(4, Balance(heroAfter, "p2", "xp", "scout"));
        Assert.Equal(3, heroAfter["ownedCards"]!.AsArray().Count(card => (string?)card!["cardDefId"] == "reward"));
        Assert.DoesNotContain("secret-reward", heroAfter.ToJsonString());
        Assert.DoesNotContain("secret-agenda", heroAfter.ToJsonString());
        Assert.DoesNotContain("密封奖励提示", heroAfter.ToJsonString());
        Assert.Empty(heroAfter["preparation"]!["shopOffers"]!.AsArray());
        using var blocked = await Open("next");
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);

        // 旧版允许指挥官方先结束。旧整备轮只存完成者，剩下的座位应当仍然可以继续。
        await SetLegacyFinished("""["p1"]""");
        await using var restarted = new TactableApp(storage.DataPath);
        using var restored = restarted.CreateClient();
        restored.DefaultRequestHeaders.Add("X-Player-Id", officer.PlayerId);
        var officerAfter = (await restored.GetFromJsonAsync<JsonObject>(path, token))!;
        Assert.Equal("p2", (string?)heroAfter["story"]!["waitingFor"]);
        Assert.Equal("p2", (string?)officerAfter["story"]!["waitingFor"]);
        Assert.Equal("finished", (string?)officerAfter["preparation"]!["status"]!["p1"]);
        await SetLegacyFinished("[]");
        officerAfter = (await restored.GetFromJsonAsync<JsonObject>(path, token))!;
        Assert.Equal("waiting", (string?)officerAfter["preparation"]!["status"]!["p1"]);
        Assert.Empty(officerAfter["preparation"]!["availableCardIds"]!.AsArray());
        Assert.True(JsonNode.DeepEquals(heroAfter["preparation"]!["shopOffers"], officerAfter["preparation"]!["shopOffers"]));
        using var outOfTurn = await Attempt(officerHttp, "finish", new { version });
        Assert.Equal(HttpStatusCode.Conflict, outOfTurn.StatusCode);

        var staleVersion = version;
        await Reject(heroHttp, "buy", new { version, cardDefId = "shop-reserve", heroId = "scout" }, "不在本轮可购的商店牌中");
        await Reject(heroHttp, "buy", new { version, cardDefId = "hero-veteran", heroId = "scout" }, "须先持有职业牌");
        await Reject(heroHttp, "adjust", new { version, values = new[] { new { resource = "credits", value = 0 } } },
            "请填写手动修正的理由", HttpStatusCode.BadRequest);

        var adjustedBefore = await Change(heroHttp, "adjust", new
        {
            version, reason = "更正任务结算",
            values = new[] { new { resource = "credits", heroId = (string?)null, value = 5 }, new { resource = "xp", heroId = (string?)"scout", value = 1 } }
        });
        Assert.Contains(adjustedBefore["preparation"]!["log"]!.AsArray(), line => (string?)line!["reason"] == "更正任务结算");
        await Reject(heroHttp, "buy", new { version, cardDefId = "shop-item", heroId = "scout" }, "不在本轮可购的商店牌中");
        await Reject(heroHttp, "buy", new { version, cardDefId = "hero-advance", heroId = "scout" }, "还差1经验值");
        var correctedRewards = await Change(heroHttp, "adjust", new
        {
            version, reason = "补登任务奖励",
            values = new[] { new { resource = "xp", heroId = "scout", value = 4 } },
            addCards = new[] { new { cardDefId = "shop-reserve", heroId = "scout" } }
        });
        var reserveId = (string)correctedRewards["ownedCards"]!.AsArray().Single(card =>
            (string?)card!["cardDefId"] == "shop-reserve")!["id"]!;
        await Change(heroHttp, "buy", new { version, cardDefId = "hero-advance", heroId = "scout" });
        var upgraded = await Change(heroHttp, "buy", new { version, cardDefId = "hero-veteran", heroId = "scout" });
        CheckMove(upgraded, "hero-veteran", "class", "owned");
        Assert.Equal(1, Balance(upgraded, "p2", "xp", "scout"));
        await Change(heroHttp, "undo", new { version });
        await Change(heroHttp, "undo", new { version });

        await Reject(heroHttp, "sell", new { version, ownedCardId = reserveId }, "请先完成职业升级");
        var shop = await Change(heroHttp, "finish-class", new { version });
        Assert.Equal("shop-item", (string?)Assert.Single(shop["preparation"]!["shopOffers"]![0]!["cardDefIds"]!.AsArray()));
        await Reject(heroHttp, "buy", new { version, cardDefId = "shop-item", heroId = "scout" }, "还差35信用点");
        await Change(heroHttp, "adjust", new
        {
            version, reason = "补登信用点", values = new[] { new { resource = "credits", value = 75 } }
        });
        var soldReserve = await Change(heroHttp, "sell", new { version, ownedCardId = reserveId });
        Assert.Equal(100, Balance(soldReserve, "p2", "credits"));
        await Change(heroHttp, "undo", new { version });
        var starterId = (string)setup["ownedCards"]!.AsArray().Single(card =>
            (string?)card!["cardDefId"] == "hero-start" && (string?)card["heroId"] == "scout")!["id"]!;
        var sold = await Change(heroHttp, "sell", new { version, ownedCardId = starterId });
        CheckMove(sold, "hero-start", "owned", "removed");
        CheckMove((await officerHttp.GetFromJsonAsync<JsonObject>(path, token))!, "hero-start", "owned", "removed");
        Assert.Equal(75 + proceeds, Balance(sold, "p2", "credits"));
        Assert.True((bool)sold["preparation"]!["canUndo"]!);
        Assert.DoesNotContain(sold["ownedCards"]!.AsArray(), card => (string?)card!["id"] == starterId);
        var saleUndone = await Change(heroHttp, "undo", new { version });
        Assert.DoesNotContain(CardMoves(saleUndone), move => (string?)move["cardId"] == "hero-start");
        Assert.Equal(shop["ownedCards"]!.AsArray().Select(card => (string?)card!["id"]),
            saleUndone["ownedCards"]!.AsArray().Select(card => (string?)card!["id"]));
        Assert.Equal(75, Balance(saleUndone, "p2", "credits"));
        Assert.False((bool)saleUndone["preparation"]!["canUndo"]!);
        Assert.False((bool)(await heroHttp.GetFromJsonAsync<JsonObject>(path, token))!["preparation"]!["canUndo"]!);
        Assert.Contains(saleUndone["ownedCards"]!.AsArray(), card => (string?)card!["id"] == starterId);

        var purchased = await Change(heroHttp, "buy", new { version, cardDefId = "shop-item", heroId = "scout" });
        CheckMove(purchased, "shop-item", "shopOffers", "owned");
        CheckMove((await officerHttp.GetFromJsonAsync<JsonObject>(path, token))!, "shop-item", "shopOffers", "owned");
        Assert.Equal(35, Balance(purchased, "p2", "credits"));
        var itemId = (string)purchased["ownedCards"]!.AsArray().Single(card => (string?)card!["cardDefId"] == "shop-item")!["id"]!;
        await Reject(heroHttp, "buy", new { version, cardDefId = "hero-advance", heroId = "scout" }, "已经完成职业升级");
        await Reject(heroHttp, "sell", new { version, ownedCardId = starterId }, "请在本轮购买物品前出售");
        await Reject(heroHttp, "sell", new { version, ownedCardId = itemId }, "请在本轮购买物品前出售");
        var adjusted = await Change(heroHttp, "adjust", new { version, reason = "更正英雄方余额", values = new[] { new { resource = "credits", value = 45 } } });
        Assert.Equal(45, Balance(adjusted, "p2", "credits"));
        var afterBuyUndo = await Change(heroHttp, "undo", new { version });
        Assert.DoesNotContain(CardMoves(afterBuyUndo), move => (string?)move["cardId"] == "shop-item");
        Assert.Equal(85, Balance(afterBuyUndo, "p2", "credits"));
        Assert.DoesNotContain(afterBuyUndo["ownedCards"]!.AsArray(), card => (string?)card!["id"] == itemId);
        var soldAfterUndo = await Change(heroHttp, "sell", new { version, ownedCardId = starterId });
        Assert.Equal(85 + proceeds, Balance(soldAfterUndo, "p2", "credits"));
        await Change(heroHttp, "undo", new { version });

        var finished = await Change(heroHttp, "finish", new { version });
        Assert.Equal("finished", (string?)finished["preparation"]!["status"]!["p2"]);
        Assert.Equal("inProgress", (string?)finished["preparation"]!["status"]!["p1"]);
        Assert.Equal("p1", (string?)finished["story"]!["waitingFor"]);
        Assert.Equal("opponent", (string?)(await Summary(heroHttp))["preparationTurn"]);
        Assert.Equal("you", (string?)(await Summary(officerHttp))["preparationTurn"]);
        Assert.DoesNotContain("secret-agenda", finished.ToJsonString());
        using var stillBlocked = await Open("next");
        Assert.Equal(HttpStatusCode.Conflict, stillBlocked.StatusCode);

        Assert.Null(finished["story"]!["choice"]);
        var officerTurn = (await restored.GetFromJsonAsync<JsonObject>(path, token))!;
        void CheckSecret(TactableApp server)
        {
            var owner = Guid.Parse(officer.PlayerId);
            var saved = server.Services.GetRequiredService<CampaignStore>().Get(id, owner)!;
            // 同一时刻只换暗牌定义及其引用，保留流水时间和实例编号，逐字对照整份投影。
            var copy = JsonSerializer.Serialize(saved, Database.Json).Replace("secret-agenda", "other-agenda")
                .Replace(JsonSerializer.Serialize("保密巡查", Database.Json), JsonSerializer.Serialize("私下核验", Database.Json));
            var other = JsonSerializer.Deserialize<Campaign>(copy, Database.Json)!;
            static string Read(Campaign campaign, Guid? player) =>
                JsonSerializer.Serialize(CampaignView.Create(campaign, player), Database.Json);
            Assert.NotEqual(Read(saved, owner), Read(other, owner));
            Assert.Equal(Read(saved, Guid.Parse(hero.PlayerId)), Read(other, Guid.Parse(hero.PlayerId)));
            Assert.Equal(Read(saved, null), Read(other, null));
        }
        CheckSecret(app);
        Assert.False((bool)officerTurn["preparation"]!["canUndo"]!);
        var choice = officerTurn["story"]!["choice"]!;
        Assert.Equal("campaign.agenda", (string?)choice["kind"]);
        var choiceId = (string)choice["id"]!;
        var optionId = (string)choice["options"]![0]!["id"]!;
        Assert.Equal("agenda:secret-agenda", optionId);
        await using var agendaRestart = new TactableApp(storage.DataPath);
        using var returned = agendaRestart.CreateClient();
        returned.DefaultRequestHeaders.Add("X-Player-Id", officer.PlayerId);
        var reconnected = (await returned.GetFromJsonAsync<JsonObject>(path, token))!;
        CheckSecret(agendaRestart);
        Assert.True(JsonNode.DeepEquals(choice, reconnected["story"]!["choice"]));
        await Reject(heroHttp, "choice", new { version, choiceId, optionId },
            "仅指挥官方可以选择议程", HttpStatusCode.Forbidden);
        await Reject(officerHttp, "choice", new { version, choiceId, optionId = "agenda:secret-reward" },
            "议程待选没有这个选项", HttpStatusCode.BadRequest);
        await Change(officerHttp, "adjust", new
        {
            version, reason = "更正议程余额", values = new[] { new { resource = "influence", value = 1 } }
        });
        await Reject(officerHttp, "choice", new { version, choiceId, optionId }, "还差1影响力");
        await Change(officerHttp, "adjust", new
        {
            version, reason = "补登影响力", values = new[] { new { resource = "influence", value = 4 } }
        });
        var purchase = await Change(officerHttp, "choice", new { version, choiceId, optionId });
        CheckSecret(app);
        CheckMove(purchase, "secret-agenda", "agendaOffers", "owned");
        Assert.Single(purchase["story"]!["choice"]!["options"]!.AsArray());
        Assert.Equal(2, Balance(purchase, "p1", "influence"));
        using var staleBuy = await Attempt(heroHttp, "buy", new { version = staleVersion, cardDefId = "shop-item", heroId = "scout" });
        Assert.Equal(HttpStatusCode.Conflict, staleBuy.StatusCode);
        var conflict = await staleBuy.Content.ReadFromJsonAsync<JsonObject>(token);
        Assert.Equal("campaign_version_conflict", (string?)conflict!["code"]);
        Assert.DoesNotContain("secret-agenda", conflict.ToJsonString());
        Assert.DoesNotContain("保密巡查", conflict.ToJsonString());
        var undoOfficer = await Change(officerHttp, "undo", new { version });
        Assert.Equal(4, Balance(undoOfficer, "p1", "influence"));
        Assert.Equal(85, Balance(undoOfficer, "p2", "credits"));
        Assert.True(JsonNode.DeepEquals(choice, undoOfficer["story"]!["choice"]));
        var completed = await Change(officerHttp, "choice", new { version, choiceId, optionId = "finish" });
        CheckSecret(app);
        CheckMove(completed, "secret-agenda", "agendaOffers", "agendaPool");
        Assert.DoesNotContain("secret-agenda", (await heroHttp.GetFromJsonAsync<JsonObject>(path, token))!.ToJsonString());
        Assert.Null(completed["preparation"]!["status"]);
        var ready = await Summary(heroHttp);
        Assert.Null(ready["preparationTurn"]);
        Assert.Equal("missionSelection", (string?)ready["phase"]);
        Assert.Equal("startMission", (string?)ready["nextAction"]);
        var ledger = completed["preparation"]!["log"]!.AsArray().Select(line => line!["transaction"])
            .OfType<JsonObject>().Where(entry => (string?)entry["ownedCardId"] == itemId).ToArray();
        Assert.Equal(new[] { "buy", "undo" }, ledger.Select(entry => (string?)entry["kind"]));
        Assert.Equal(new[] { -40, 40 }, ledger.Select(entry => (int)entry["delta"]!));
        var moves = completed["preparation"]!["log"]!.AsArray()
            .Where(line => (string?)line!["transaction"]?["ownedCardId"] == itemId)
            .Select(line => Assert.Single(line!["changes"]!.AsArray())!).ToArray();
        Assert.Equal(new[] { -40d, 40d }, moves.Select(entry => (double)entry["delta"]!));
        // 买入后手调增加了 10，再撤销交易时按当时的余额退回。
        Assert.Equal(new[] { 75d, 45d }, moves.Select(entry => (double)entry["before"]!));
        Assert.Equal(new[] { 35d, 85d }, moves.Select(entry => (double)entry["after"]!));
        using var next = await Open("next");
        next.EnsureSuccessStatusCode();

        async Task<JsonNode> Summary(HttpClient client) =>
            Assert.Single((await client.GetFromJsonAsync<JsonArray>("/api/campaigns", token))!)!;

        async Task Reject(HttpClient client, string kind, object body, string reason,
            HttpStatusCode status = HttpStatusCode.Conflict)
        {
            using var response = await Attempt(client, kind, body);
            Assert.Equal(status, response.StatusCode);
            var error = await response.Content.ReadFromJsonAsync<JsonObject>(token);
            Assert.Contains(reason, (string?)error!["error"]);
        }

        async Task SetLegacyFinished(string finishedSeats)
        {
            await using var connection = new SqliteConnection($"Data Source={Path.Combine(storage.DataPath, "tactable.db")}");
            await connection.OpenAsync(token);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE campaigns SET document = json_set(
                    json_remove(document, '$.preparation.round.currentSeat'),
                    '$.preparation.round.finished', json($finished)) WHERE id = $id
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$finished", finishedSeats);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(token));
        }

        Task<HttpResponseMessage> Open(string missionId) => officerHttp.PostAsJsonAsync("/api/rooms",
            new { name = "补给点", mode = "campaign", campaignId = id, missionId, version }, token);
        Task<HttpResponseMessage> Attempt(HttpClient client, string kind, object body) =>
            client.PostAsJsonAsync(kind == "choice" ? $"{path}/story/choice" : $"{path}/preparation/{kind}", body, token);
        async Task<JsonObject> Change(HttpClient client, string kind, object body)
        {
            using var response = await Attempt(client, kind, body);
            response.EnsureSuccessStatusCode();
            var campaign = (await response.Content.ReadFromJsonAsync<JsonObject>(token))!;
            Assert.Equal(++version, (int)campaign["version"]!);
            return campaign;
        }
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData(2, 2)]
    [InlineData(10, 2)]
    public async Task OpeningUpgradeStartsWithPerHeroCreditsAndKeepsAgendaForAfterFirstMission(int? drawPerTier, int offered)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await using var officer = new TableSession(app);
        using var heroHttp = app.CreateClient();
        await using var hero = new TableSession(app);
        http.DefaultRequestHeaders.Add("X-Player-Id", officer.PlayerId);
        heroHttp.DefaultRequestHeaders.Add("X-Player-Id", hero.PlayerId);
        var package = await PreparationPackage(http);
        var book = package["storybooks"]![0]!;
        book["preparation"]!["startingBalances"]!["heroXp"] = 0;
        book["preparation"]!["startingBalances"]!["creditsPerHero"] = 30;
        book["preparation"]!["startingUpgrade"] = JsonNode.Parse("""{"shopTiers":["1"]}""");
        if (drawPerTier is not null)
            book["preparation"]!["startingUpgrade"]!["drawPerTier"] = drawPerTier;
        // 牌库只有两张，平时每档抽一张。
        book["preparation"]!["decks"]![2]!["cardIds"] = new JsonArray("shop-item", "shop-reserve");
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        var side = new { values = Array.Empty<object>(), items = Array.Empty<object>() };
        using var creation = await http.PostAsJsonAsync("/api/campaigns", new
        {
            name = "首关升级", packageId = "story-test", storybookId = "depot", seat = "p1",
            sides = new { p1 = side, p2 = side }, heroes = StoryDataTests.Heroes()
        });
        creation.EnsureSuccessStatusCode();
        var campaign = (await creation.Content.ReadFromJsonAsync<JsonObject>())!;
        var id = (string)campaign["id"]!;
        using var joined = await heroHttp.PostAsync($"/api/campaigns/{id}/join", null);
        joined.EnsureSuccessStatusCode();
        var choice = campaign["story"]!["choice"]!;
        using var response = await http.PostAsJsonAsync($"/api/campaigns/{id}/preparation/setup", new
        {
            version = 1, choiceId = (string?)choice["id"], commanderDeckId = "commander", agendaSetIds = new[] { "agenda" }
        });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var setup = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        var heroView = (await heroHttp.GetFromJsonAsync<JsonObject>($"/api/campaigns/{id}"))!;

        Assert.False((bool)heroView["preparation"]!["classUpgradePending"]!);
        Assert.Equal(135, Balance(setup, "p2", "credits"));
        Assert.True((bool)setup["preparation"]!["setupComplete"]!);
        Assert.Equal("p2", (string?)setup["story"]!["waitingFor"]);
        var offers = Assert.Single(heroView["preparation"]!["shopOffers"]!.AsArray())!["cardDefIds"]!.AsArray();
        Assert.Equal(offered, offers.Select(card => (string?)card).Distinct().Count());
        Assert.Null(heroView["story"]!["choice"]);
        using var blocked = await http.PostAsJsonAsync("/api/rooms", new
        {
            name = "首关", mode = "campaign", campaignId = id, missionId = "first"
        });
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
    }

    [Theory]
    [InlineData(false, false, null)]
    [InlineData(true, false, null)]
    [InlineData(false, true, null)]
    [InlineData(false, true, "draw")]
    [InlineData(false, true, "skip")]
    public async Task ForcedQueueFinishesBeforeTheOriginalPreparation(bool legacyRound, bool agendaReward, string? drawChoice)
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
        var package = await PreparationPackage(officerHttp);
        package["storybooks"]![0]!["preparation"]!["decks"]![1]!["cardIds"] = new JsonArray("hero-start");
        var book = package["storybooks"]![0]!;
        foreach (var missionId in new[] { "forced-a", "forced-b", "last-forced" })
            book["missions"]!.AsArray().Add(new JsonObject { ["id"] = missionId, ["scenarioId"] = "supplies", ["kind"] = "forced" });
        var steps = book["flow"]!["steps"]!.AsArray();
        steps[0]!["byResult"] = JsonNode.Parse("""{"done":{"next":"last","forced":["forced-a","forced-b"]}}""");
        steps[1]!["byResult"] = JsonNode.Parse("""
            {"done":{"campaignWinner":"p2","forced":["last-forced"],"epilogue":{"text":"补给已送达"}}}
            """);
        if (agendaReward)
        {
            var agendaCards = book["preparation"]!["decks"]![3]!["cardIds"]!.AsArray();
            foreach (var (cardId, name) in new[] { ("agenda-b", "备用巡查"), ("agenda-c", "夜间守卫") })
            {
                package["cards"]!.AsArray().Add(new JsonObject
                {
                    ["id"] = cardId, ["name"] = name, ["deck"] = "议程", ["cost"] = 2, ["side"] = "p1",
                    ["preparation"] = new JsonObject { ["agendaKind"] = "secret" }
                });
                agendaCards.Add(cardId);
            }
            book["preparation"]!["agenda"]!["cardsPerSet"] = 3;
            steps[0]!["byResult"]!["done"]!["rewards"] = JsonNode.Parse("""
                [
                  {"seat":"p1","kind":"agendaDraw","name":"额外议程抽牌","amount":1,
                    "when":{"type":"tracker","id":"threat","op":"eq","value":0}},
                  {"seat":"p1","kind":"agendaDraw","name":"额外议程抽牌","amount":1,
                    "when":{"type":"tracker","id":"threat","op":"eq","value":100}}
                ]
                """);
            if (drawChoice is not null)
                steps[0]!["byResult"]!["done"]!["rewards"]![0]!["optionalAgendaDraw"] = true;
            book["missions"]![1]!["kind"] = "story";
            book["missions"]!.AsArray().Add(new JsonObject { ["id"] = "finale", ["scenarioId"] = "supplies", ["kind"] = "finale" });
            steps.Add(new JsonObject
            {
                ["id"] = "final", ["kind"] = "mission", ["missionId"] = "finale",
                ["byResult"] = steps[1]!["byResult"]!.DeepClone()
            });
            steps[1]!.AsObject().Remove("byResult");
            steps[1]!["next"] = "final";
            steps[1]!["preparationAfter"] = new JsonObject { ["shopTiers"] = new JsonArray("1") };
        }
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
        await Settle(await Start("first"), first: true);

        if (legacyRound)
        {
            // 模拟旧服务器提前发牌，且英雄方已经确认过本轮整备。
            await using var connection = new SqliteConnection($"Data Source={Path.Combine(app.DataPath, "tactable.db")}");
            await connection.OpenAsync(token);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE campaigns SET document = json_set(json_remove(document, '$.story.deferredPreparation'),
                    '$.preparation.agendaPool', json('[]'), '$.preparation.round', json($round)) WHERE id = $id
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$round", """
                {"shopOffers":[{"tier":"1","cardDefIds":["shop-item"]}],"agendaOffers":["secret-agenda"],"finished":["p2"]}
                """);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(token));
        }

        AssertQueue(await Load(officerHttp), "forced-a", "forced-b");
        var paused = Assert.Single((await officerHttp.GetFromJsonAsync<JsonArray>("/api/campaigns", token))!);
        Assert.Null(paused!["preparationTurn"]);
        Assert.Equal("missionSelection", (string?)paused["phase"]);
        Assert.Equal("startMission", (string?)paused["nextAction"]);
        using (var denied = await heroHttp.PostAsJsonAsync($"{path}/preparation/finish", new { version = (int)(await Load(officerHttp))["version"]! }, token))
            Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
        var abandonedRoom = await Start("forced-a");
        using (var archived = await officerHttp.PostAsync($"/api/rooms/{abandonedRoom}/archive", null, token))
            archived.EnsureSuccessStatusCode();
        AssertQueue(await Load(officerHttp), "forced-a", "forced-b");
        await Settle(await Start("forced-a"));

        await using (var restarted = new TactableApp(app.DataPath))
        {
            using var client = restarted.CreateClient();
            client.DefaultRequestHeaders.Add("X-Player-Id", officer.PlayerId);
            AssertQueue(await Load(client), "forced-b");
        }

        await Settle(await Start("forced-b"));
        var preparation = await Load(officerHttp);
        Assert.Null(preparation["story"]!["forcedQueue"]);
        Assert.Equal("next", (string?)Assert.Single(preparation["story"]!["next"]!.AsArray()));
        Assert.Equal(legacyRound ? "p1" : "p2", (string?)preparation["story"]!["waitingFor"]);
        Assert.Equal("shop-item", (string?)Assert.Single(preparation["preparation"]!["shopOffers"]![0]!["cardDefIds"]!.AsArray()));
        using (var blocked = await officerHttp.PostAsJsonAsync("/api/rooms",
                   new { name = "终局", mode = "campaign", campaignId = id, missionId = "next" }, token))
            Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        if (!legacyRound)
        {
            using var finishHero = await heroHttp.PostAsJsonAsync($"{path}/preparation/finish", new { version = (int)(await Load(officerHttp))["version"]! }, token);
            finishHero.EnsureSuccessStatusCode();
        }
        var agenda = (await Load(officerHttp))["story"]!["choice"]!;
        if (drawChoice is not null)
        {
            Assert.Equal("campaign.preparation", (string?)agenda["kind"]);
            Assert.Equal(["draw", "skip"], agenda["options"]!.AsArray().Select(o => (string)o!["id"]!));
            Assert.True((bool)(await Load(officerHttp))["preparation"]!["choiceRequired"]!);
            Assert.Null((await Load(heroHttp))["story"]!["choice"]?["options"]);
            await using var resumed = new TactableApp(app.DataPath);
            using var client = resumed.CreateClient();
            client.DefaultRequestHeaders.Add("X-Player-Id", officer.PlayerId);
            var saved = await Load(client);
            Assert.True(JsonNode.DeepEquals(agenda, saved["story"]!["choice"]));
            using var answer = await officerHttp.PostAsJsonAsync($"{path}/story/choice",
                new { version = (int)saved["version"]!, choiceId = (string)agenda["id"]!, optionId = drawChoice }, token);
            answer.EnsureSuccessStatusCode();
            agenda = (await Load(officerHttp))["story"]!["choice"]!;
        }
        Assert.Equal("campaign.agenda", (string?)agenda["kind"]);
        Assert.Equal(agendaReward && drawChoice != "skip" ? 2 : 1, AgendaOptions(agenda).Count());
        if (!agendaReward)
            Assert.Equal("agenda:secret-agenda", Assert.Single(AgendaOptions(agenda)));
        using (var finishOfficer = await officerHttp.PostAsJsonAsync($"{path}/preparation/finish", new { version = (int)(await Load(officerHttp))["version"]! }, token))
            finishOfficer.EnsureSuccessStatusCode();
        Assert.Null((await Load(officerHttp))["preparation"]!["status"]);

        await Settle(await Start("next"));
        if (agendaReward)
        {
            using var finishHero = await heroHttp.PostAsJsonAsync($"{path}/preparation/finish", new { version = (int)(await Load(officerHttp))["version"]! }, token);
            finishHero.EnsureSuccessStatusCode();
            Assert.Single(AgendaOptions((await Load(officerHttp))["story"]!["choice"]!));
            using var finishOfficer = await officerHttp.PostAsJsonAsync($"{path}/preparation/finish", new { version = (int)(await Load(officerHttp))["version"]! }, token);
            finishOfficer.EnsureSuccessStatusCode();
            await Settle(await Start("finale"));
        }
        var pending = await Load(officerHttp);
        AssertQueue(pending, "last-forced");
        Assert.Null(pending["story"]!["campaignWinner"]);
        Assert.Null(pending["story"]!["epilogue"]);
        await Settle(await Start("last-forced"));
        var finished = await Load(officerHttp);
        Assert.Equal("epilogue", (string?)finished["story"]!["nextKind"]);
        Assert.Equal("p2", (string?)finished["story"]!["campaignWinner"]);
        Assert.Equal("补给已送达", (string?)finished["story"]!["epilogue"]!["text"]);
        Assert.Null(finished["preparation"]!["status"]);

        static IEnumerable<string> AgendaOptions(JsonNode choice) => choice["options"]!.AsArray()
            .Select(option => (string)option!["id"]!).Where(id => id.StartsWith("agenda:", StringComparison.Ordinal));

        async Task<JsonObject> Load(HttpClient http) => (await http.GetFromJsonAsync<JsonObject>(path, token))!;

        async Task<string> Start(string missionId)
        {
            using var response = await officerHttp.PostAsJsonAsync("/api/rooms",
                new { name = "补给任务", mode = "campaign", campaignId = id, missionId }, token);
            response.EnsureSuccessStatusCode();
            return (string)(await response.Content.ReadFromJsonAsync<JsonObject>(token))!["roomId"]!;
        }

        async Task Settle(string roomId, bool first = false)
        {
            await using var officerAtTable = new TableSession(app, officer.PlayerId);
            await using var heroAtTable = new TableSession(app, hero.PlayerId);
            await officerAtTable.Connect(roomId, "指挥官", token);
            var joined = await heroAtTable.Connect(roomId, "英雄", token);
            if (joined.You is null)
                Assert.True((await heroAtTable.Invoke<Table.TableResult>("TakeSeat", ["p2"], token)).Ok);
            var ended = await officerAtTable.Apply(new { type = "story.end", resultId = "done" }, token);
            if (first)
            {
                var preview = ended.Story!.Result!.RewardPreview!;
                var other = (await heroAtTable.View(view => view.Seq == ended.Seq, token)).Story!.Result!.RewardPreview!;
                if (agendaReward)
                {
                    var draw = Assert.Single(preview.AgendaDrawGrants!);
                    Assert.Equal("p1", draw.Seat);
                    Assert.Equal(1, draw.Amount);
                    Assert.Equal("额外议程抽牌", draw.Label);
                    Assert.Equal(drawChoice is not null, draw.Optional);
                    Assert.Equal(draw, Assert.Single(other.AgendaDrawGrants!));
                }
                else
                {
                    Assert.Null(preview.AgendaDrawGrants);
                    Assert.Null(other.AgendaDrawGrants);
                }
            }
            await officerAtTable.Apply(new { type = "campaign.settle", sides = ended.Story!.Result!.RewardPreview!.Sides }, token);
        }

        static void AssertQueue(JsonObject campaign, params string[] queue)
        {
            var story = campaign["story"]!;
            Assert.Equal(queue, story["forcedQueue"]!.AsArray().Select(mission => (string?)mission));
            Assert.Equal(queue[0], (string?)Assert.Single(story["next"]!.AsArray()));
            Assert.Null(story["waitingFor"]);
            Assert.Null(story["choice"]);
            Assert.Null(campaign["preparation"]!["status"]);
            Assert.Null(campaign["preparation"]!["shopOffers"]);
        }
    }

    internal static async Task<JsonObject> PreparationPackage(HttpClient http)
    {
        var package = await StoryDataTests.StoryPackage(http);
        var cards = (JsonArray)JsonNode.Parse("""
            [
              {"id":"class-start","name":"巡查计划","deck":"指挥职业","cost":0,"side":"p1"},
              {"id":"hero-start","name":"巡线装备","deck":"英雄职业","cost":0,"side":"p2","preparation":{"sellable":true,"sellUnpriced":true}},
              {"id":"hero-advance","name":"补给训练","deck":"英雄职业","cost":2,"side":"p2"},
              {"id":"hero-veteran","name":"进阶训练","deck":"英雄职业","cost":1,"side":"p2"},
              {"id":"shop-item","name":"耐用工具","deck":"商店","cost":40,"side":"p2"},
              {"id":"shop-reserve","name":"后备工具","deck":"商店","cost":30,"side":"p2"},
              {"id":"secret-agenda","name":"保密巡查","deck":"议程","cost":2,"side":"p1","preparation":{"agendaKind":"secret"}},
              {"id":"secret-reward","name":"保密调令","deck":"奖励","cost":0,"side":"p1","preparation":{"agendaKind":"secret"}},
              {"id":"reward","name":"备用工具","deck":"奖励","cost":0,"side":"p2"}
            ]
            """)!;
        foreach (var card in cards)
            package["cards"]!.AsArray().Add(card!.DeepClone());
        var book = package["storybooks"]![0]!;
        book["missions"] = JsonNode.Parse("""
            [{"id":"first","scenarioId":"supplies","kind":"intro"},{"id":"next","scenarioId":"supplies","kind":"finale"}]
            """);
        book["flow"] = JsonNode.Parse("""
            {"start":"opening","steps":[
              {"id":"opening","kind":"mission","missionId":"first","next":"last","preparationAfter":{"shopTiers":["1"]}},
              {"id":"last","kind":"mission","missionId":"next"}
            ]}
            """);
        book["preparation"] = JsonNode.Parse("""
            {"decks":[
              {"id":"commander","kind":"commanderClass","currency":"xp","cardIds":["class-start"],"startingCardIds":["class-start"]},
              {"id":"hero","kind":"heroClass","unitDefId":"p2-unit-3","currency":"xp","cardIds":["hero-start","hero-advance","hero-veteran"],"startingCardIds":["hero-start"]},
              {"id":"shop","kind":"shop","tier":"1","currency":"credits","cardIds":["shop-item"]},
              {"id":"agenda","kind":"agenda","currency":"influence","cardIds":["secret-agenda"]}
            ],"agenda":{"setsToChoose":1,"cardsPerSet":1,"draw":1},
              "shop":{"drawPerTier":1,"sellRoundUpTo":25,"sellUnpricedFor":50},
              "startingBalances":{"heroXp":2,"commanderXp":1,"credits":75,"influence":4},
              "startingAwards":[{"heroCount":2,"eachHeroCardIds":["reward"]}]}
            """);
        package["scenarios"]![0]!["script"]!["results"]![0]!["rewards"] = JsonNode.Parse("""
            [
              {"seat":"p2","kind":"value","resource":"xp","unit":"eachHero","name":"经验值","amount":2},
              {"seat":"p2","kind":"item","cardDefId":"reward","chooseHero":true,"name":"备用工具","amount":1},
              {"seat":"p1","kind":"item","cardDefId":"secret-reward","name":"保密调令","text":"密封奖励提示","amount":1}
            ]
            """);
        return package;
    }

    private static double Balance(JsonNode campaign, string seat, string resource, string? hero = null) =>
        (double)campaign["sides"]![seat]!["values"]!.AsArray().Single(row =>
            (string?)row!["resource"] == resource && (string?)row["heroId"] == hero)!["value"]!;
}

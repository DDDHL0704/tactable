using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Tactable.Server.Tests;

public sealed class CampaignSideDeckTests
{
    [Fact]
    public async Task TimePeriodFiltersAgendaSetsAndAllThreeSideMissionPoolsAtSetup()
    {
        await using var app = new TactableApp();
        using var game = new Game(app);
        var package = await SideDeckPackage(game.Officer, 5, manualChoice: true);
        var config = package["storybooks"]![0]!["preparation"]!;
        config["timePeriod"] = 3;
        var cards = package["cards"]!.AsArray();
        JsonNode Card(string id) => cards.Single(card => (string?)card!["id"] == id)!;
        void Limit(string id, int min, int max) =>
            Card(id)["timePeriod"] = new JsonObject { ["min"] = min, ["max"] = max };

        foreach (var id in new[] { "current", "early", "common" })
        {
            var card = Card("secret-agenda").DeepClone();
            card["id"] = id;
            cards.Add(card);
        }
        config["agenda"]!["cardsPerSet"] = 2;
        var decks = config["decks"]!.AsArray();
        decks.Single(deck => (string?)deck!["id"] == "agenda")!["cardIds"]!.AsArray().Add("current");
        decks.Add(JsonNode.Parse("""
            {"id":"excluded","kind":"agenda","currency":"influence","cardIds":["early","common"]}
            """));
        Limit("current", 3, 5);
        Limit("secret-agenda", 1, 3);
        Limit("early", 1, 2);
        Limit("card-red-1", 4, 6);
        Limit("card-green-1", 1, 2);
        Limit("card-green-2", 3, 3);
        Limit("card-gray-0", 4, 5);
        config["sideDeck"]!["drawAfterFirst"] = 7;

        var start = await game.Create(package);
        Assert.Equal("agenda", (string?)Assert.Single(start["preparation"]!["agendaSetIds"]!.AsArray()));
        Assert.Equal("agenda", (string?)Assert.Single(start["story"]!["choice"]!["options"]!.AsArray())!["id"]);
        using var excluded = await game.TryPost(game.Officer, "setup",
            new { commanderDeckId = "commander", agendaSetIds = new[] { "excluded" } });
        Assert.Equal(HttpStatusCode.BadRequest, excluded.StatusCode);
        await game.Setup();
        var hero = await game.Join(game.Hero);
        Assert.Equal(new[] { "card-green-0", "card-green-2", "card-green-3" },
            Ids(Deck(hero)["chooseOptions"]!, "cardDefId"));
        var built = await game.Post(game.Hero, "side-deck",
            new { chosenCardDefIds = new[] { "card-green-0", "card-green-2" } });
        Assert.Equal(7, (int)Deck(built)["remaining"]!);
        await game.Settle(await game.Open(game.Officer, "first"));
        var revealed = Ids(Deck(await game.Read(game.Hero))["revealed"]!, "missionId");
        Assert.Equal(new[] { "gray-1", "gray-2", "gray-3", "gray-4", "green-0", "green-2", "red-4" }, revealed.Order());
    }

    [Theory]
    [InlineData("card-gray-0", 1, 2, "sideDeck")]
    [InlineData("card-green-0", 4, 5, "sideDeck")]
    [InlineData("secret-agenda", 1, 2, "agenda")]
    [InlineData("card-red-1", 4, 3, "timePeriod")]
    public async Task ImportRejectsInvertedDatesAndInsufficientEligibleDecks(string id, int min, int max, string field)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await SideDeckPackage(http);
        package["storybooks"]![0]!["preparation"]!["timePeriod"] = 3;
        package["cards"]!.AsArray().Single(card => (string?)card!["id"] == id)!["timePeriod"] =
            new JsonObject { ["min"] = min, ["max"] = max };
        using var result = await StoryDataTests.Import(http, package);
        Assert.Equal(HttpStatusCode.BadRequest, result.StatusCode);
        Assert.Contains(field, await result.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    public async Task SettlementDrawsFromTheSavedDeckAndRestrictsSideChoices(int grayPoolSize)
    {
        await using var app = new TactableApp();
        using var game = new Game(app);
        var package = await SideDeckPackage(game.Officer, grayPoolSize: grayPoolSize);
        await game.Create(package);

        var setup = await game.Setup();
        var deck = Deck(setup);
        Assert.True((bool)deck["built"]!);
        Assert.False((bool)deck["needsChoice"]!);
        Assert.Equal(10, (int)deck["remaining"]!);
        Assert.Empty(deck["revealed"]!.AsArray());
        foreach (var id in Enumerable.Range(0, 6).Select(i => $"red-{i}")
            .Concat(Enumerable.Range(0, 4).Select(i => $"green-{i}"))
            .Concat(Enumerable.Range(0, grayPoolSize).Select(i => $"gray-{i}")))
            Assert.DoesNotContain($"card-{id}", setup.ToJsonString());

        var firstRoom = await game.Open(game.Officer, "first");
        await using (var hero = new TableSession(app, game.HeroId))
        {
            var joined = await hero.Join(firstRoom, "英雄", "p2", game.Token);
            game.Version = joined.CampaignVersion!.Value;
            await game.Settle(firstRoom, retry: true, checkPreview: true);
        }

        var afterFirst = await game.Read(game.Hero);
        var afterFirstDeck = Deck(afterFirst).DeepClone();
        Assert.True(JsonNode.DeepEquals(afterFirstDeck, Deck(await game.Read(game.Officer))));
        Assert.Equal(8, (int)afterFirstDeck["remaining"]!);
        var revealed = Ids(afterFirstDeck["revealed"]!, "missionId");
        Assert.Equal(2, revealed.Length);
        Assert.Equal(revealed.Order(), Ids(afterFirst["story"]!["next"]!).Order());
        Assert.Equal("p2", (string?)afterFirst["story"]!["choicesBy"]);
        foreach (var id in Enumerable.Range(0, grayPoolSize).Select(i => $"gray-{i}").Except(revealed))
        {
            Assert.DoesNotContain(id, afterFirst.ToJsonString());
            using var blocked = await game.TryOpen(game.Hero, id);
            Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        }

        using var manualRegistration = await game.Hero.PutAsJsonAsync($"{game.Path}/story/side-choices",
            new { version = game.Version, missionIds = revealed }, game.Token);
        Assert.Equal(HttpStatusCode.Conflict, manualRegistration.StatusCode);
        Assert.Contains("支线候选由支线牌堆决定", await manualRegistration.Content.ReadAsStringAsync(game.Token));
        using var wrongSeat = await game.TryOpen(game.Officer, revealed[0]);
        Assert.Equal(HttpStatusCode.Forbidden, wrongSeat.StatusCode);

        var adjusted = await game.Post(game.Officer, "adjust", new { reason = "补记已发放的卡牌", addCards = new[] { new { cardDefId = "side-agenda" } } });
        var agendaId = (string)adjusted["ownedCards"]!.AsArray().Single(card => (string?)card!["cardDefId"] == "side-agenda")!["id"]!;
        var agenda = await game.Post(game.Officer, "resolve-agenda", new { ownedCardId = agendaId });
        Assert.Contains("agenda-side", Ids(agenda["story"]!["next"]!));
        Assert.Equal("agenda-side", Assert.Single(Ids(agenda["story"]!["agendaSideMissionIds"]!)));
        await game.Settle(await game.Open(game.Hero, "agenda-side"));
        var afterAgenda = await game.Read(game.Hero);
        Assert.True(JsonNode.DeepEquals(afterFirstDeck, Deck(afterAgenda)));
        Assert.DoesNotContain("agenda-side", Ids(afterAgenda["story"]!["next"]!));

        var completed = new HashSet<string>();
        for (var i = 0; i < 10; i++)
        {
            var current = await game.Read(game.Hero);
            var currentRevealed = Ids(Deck(current)["revealed"]!, "missionId");
            Assert.Equal(i < 9 ? 2 : 1, currentRevealed.Length);
            var mission = currentRevealed[0];
            Assert.True(completed.Add(mission));
            await game.Settle(await game.Open(game.Hero, mission), retry: i == 0);
            var updated = await game.Read(game.Hero);
            var updatedDeck = Deck(updated);
            Assert.Equal(Math.Max(7 - i, 0), (int)updatedDeck["remaining"]!);
            Assert.DoesNotContain(mission, Ids(updatedDeck["revealed"]!, "missionId"));
            Assert.DoesNotContain(mission, Ids(updated["story"]!["next"]!));
            Assert.Equal(Math.Min(i + 3, 10), updated["preparation"]!["log"]!.AsArray()
                .Count(item => ((string)item!["text"]!).StartsWith("翻开支线「补给任务 ")));
        }

        Assert.Equal(new[] { "red-1", "red-4" }, completed.Where(id => id.StartsWith("red-")).Order());
        Assert.Equal(4, completed.Count(id => id.StartsWith("green-")));
        Assert.Equal(4, completed.Count(id => id.StartsWith("gray-")));
        var empty = await game.Read(game.Hero);
        Assert.Empty(Deck(empty)["revealed"]!.AsArray());
        Assert.Empty(empty["story"]!["next"]!.AsArray());
        Assert.Equal("sides", (string?)empty["story"]!["skippableStepId"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LobbyCountsEligibleSeatsForMixedOrdinaryAndAgendaSides(bool useDeck)
    {
        await using var app = new TactableApp();
        using var game = new Game(app);
        var package = await SideDeckPackage(game.Officer);
        if (!useDeck)
        {
            var book = package["storybooks"]![0]!;
            book["preparation"]!.AsObject().Remove("sideDeck");
            book["flow"]!["steps"]!.AsArray().Single(step => (string?)step!["id"] == "sides")!["chooseBy"] = "p1";
        }
        await game.Create(package);
        await game.Join(game.Hero);
        await game.Setup();
        await game.Settle(await game.Open(game.Officer, "first"));
        Assert.Equal(useDeck ? "chooseMission" : "wait", await NextAction(game.Hero));
        Assert.Equal(useDeck ? "wait" : "chooseMission", await NextAction(game.Officer));

        var adjusted = await game.Post(game.Officer, "adjust", new
        {
            reason = "补记已发放的卡牌", addCards = new[] { new { cardDefId = "side-agenda" } }
        });
        var agendaId = (string)adjusted["ownedCards"]!.AsArray().Single(card => (string?)card!["cardDefId"] == "side-agenda")!["id"]!;
        var mixed = await game.Post(game.Officer, "resolve-agenda", new { ownedCardId = agendaId });
        var missions = Ids(mixed["story"]!["next"]!);
        Assert.Contains("agenda-side", missions);
        Assert.Contains(missions, id => id != "agenda-side");
        Assert.Equal("chooseMission", await NextAction(game.Hero));
        Assert.Equal(useDeck ? "wait" : "chooseMission", await NextAction(game.Officer));

        async Task<string?> NextAction(HttpClient client)
        {
            var summary = Assert.Single((await client.GetFromJsonAsync<JsonArray>("/api/campaigns", game.Token))!)!;
            Assert.Equal("missionSelection", (string?)summary["phase"]);
            return (string?)summary["nextAction"];
        }
    }

    [Fact]
    public async Task ThreatDeckIsRevealedSeparatelyAndLendsItsRewardWhileActive()
    {
        await using var app = new TactableApp();
        using var game = new Game(app);
        var package = await SideDeckPackage(game.Officer);
        AddThreatDeck(package);
        await game.Create(package);

        var setup = await game.Setup();
        Assert.Equal(3, (int)Threat(setup)["remaining"]!);
        Assert.DoesNotContain("threat-", setup.ToJsonString());

        var firstRoom = await game.Open(game.Officer, "first");
        await using (var hero = new TableSession(app, game.HeroId))
        {
            var joined = await hero.Join(firstRoom, "英雄", "p2", game.Token);
            game.Version = joined.CampaignVersion!.Value;
            await game.Settle(firstRoom);
        }

        // 首关后两堆各翻两张，都能选。两张奖励牌归指挥官方。
        var afterFirst = await game.Read(game.Hero);
        Assert.Equal(8, (int)Deck(afterFirst)["remaining"]!);
        Assert.Equal(1, (int)Threat(afterFirst)["remaining"]!);
        var active = Ids(Threat(afterFirst)["revealed"]!, "missionId");
        Assert.Equal(2, active.Length);
        Assert.Equal(active.Concat(Ids(Deck(afterFirst)["revealed"]!, "missionId")).Order(), Ids(afterFirst["story"]!["next"]!).Order());
        Assert.Equal(active.Select(id => $"burden-{id}").Order(), Burdens(afterFirst));

        // 指定的那一场结算后再翻一张。
        var adjusted = await game.Post(game.Officer, "adjust", new { reason = "补记已发放的卡牌", addCards = new[] { new { cardDefId = "side-agenda" } } });
        var agendaId = (string)adjusted["ownedCards"]!.AsArray().Single(card => (string?)card!["cardDefId"] == "side-agenda")!["id"]!;
        await game.Post(game.Officer, "resolve-agenda", new { ownedCardId = agendaId });
        await game.Settle(await game.Open(game.Hero, "agenda-side"));
        var afterAgenda = await game.Read(game.Hero);
        Assert.Equal(0, (int)Threat(afterAgenda)["remaining"]!);
        Assert.Equal(new[] { "burden-threat-0", "burden-threat-1", "burden-threat-2" }, Burdens(afterAgenda));

        // 打完威胁任务收回它的奖励牌，支线牌堆不补翻。
        await game.Settle(await game.Open(game.Hero, active[0]));
        var done = await game.Read(game.Hero);
        Assert.Equal(8, (int)Deck(done)["remaining"]!);
        Assert.DoesNotContain(active[0], Ids(Threat(done)["revealed"]!, "missionId"));
        Assert.DoesNotContain(active[0], Ids(done["story"]!["next"]!));
        Assert.Equal(2, Burdens(done).Length);
        Assert.DoesNotContain($"burden-{active[0]}", Burdens(done));

        static string[] Burdens(JsonNode campaign) => campaign["ownedCards"]!.AsArray()
            .Where(card => (string?)card!["seat"] == "p1").Select(card => (string)card!["cardDefId"]!)
            .Where(id => id.StartsWith("burden-")).Order().ToArray();
    }

    [Fact]
    public async Task CompletingAnAgendaRemovesItsRevealedSideCardWithoutDrawing()
    {
        await using var app = new TactableApp();
        using var game = new Game(app);
        var package = await SideDeckPackage(game.Officer);
        var step = package["storybooks"]![0]!["flow"]!["steps"]!.AsArray().Single(s => (string?)s!["id"] == "sides");
        foreach (var id in Ids(step!["missionIds"]!))
            package["cards"]!.AsArray().Add(new JsonObject
            {
                ["id"] = $"agenda-{id}", ["name"] = "调令", ["deck"] = "议程", ["cost"] = 1, ["side"] = "p1",
                ["preparation"] = new JsonObject { ["agendaKind"] = "sideMission", ["missionId"] = id }
            });
        await game.Create(package);
        await game.Setup();
        await game.Join(game.Hero);
        await game.Settle(await game.Open(game.Officer, "first"));
        var before = Deck(await game.Read(game.Hero));
        var revealed = Ids(before["revealed"]!, "missionId");
        var cardId = $"agenda-{revealed[0]}";
        var adjusted = await game.Post(game.Officer, "adjust",
            new { reason = "补记调令", addCards = new[] { new { cardDefId = cardId } } });
        var owned = adjusted["ownedCards"]!.AsArray().Single(card => (string?)card!["cardDefId"] == cardId)!;
        await game.Post(game.Officer, "resolve-agenda", new { ownedCardId = (string)owned["id"]! });
        await game.Settle(await game.Open(game.Hero, revealed[0]));
        var after = Deck(await game.Read(game.Hero));
        Assert.Equal((int)before["remaining"]!, (int)after["remaining"]!);
        Assert.Equal(revealed[1], Assert.Single(Ids(after["revealed"]!, "missionId")));
    }

    [Theory]
    [InlineData("p1", false)]
    [InlineData("p1", true)]
    [InlineData("p2", true)]
    public async Task HeroChoosesGreenCardsOnceWithEitherCreator(string creatorSeat, bool useGeneralJoin)
    {
        await using var app = new TactableApp();
        using var game = new Game(app);
        var created = await game.Create(await SideDeckPackage(game.Officer, manualChoice: true), creatorSeat);
        Assert.Equal(creatorSeat, (string?)created["story"]!["you"]);
        Assert.Equal(creatorSeat == "p1", (bool)created["story"]!["seats"]!["p1"]!);
        Assert.Equal(creatorSeat == "p2", (bool)created["story"]!["seats"]!["p2"]!);
        Assert.False((bool)created["preparation"]!["setupComplete"]!);

        var chosenCardDefIds = new[] { "card-green-0", "card-green-2" };
        if (creatorSeat == "p2")
        {
            Assert.Null(created["preparation"]!["commanderDeckIds"]);
            using var earlyOpen = await game.TryOpen(game.Hero, "first");
            Assert.Equal(HttpStatusCode.Conflict, earlyOpen.StatusCode);
            using var wrongSetup = await game.TryPost(game.Hero, "setup",
                new { commanderDeckId = "commander", agendaSetIds = new[] { "agenda" } });
            Assert.Equal(HttpStatusCode.Forbidden, wrongSetup.StatusCode);
            using var earlyChoice = await game.TryPost(game.Hero, "side-deck", new { chosenCardDefIds });
            Assert.Equal(HttpStatusCode.Conflict, earlyChoice.StatusCode);
            var officer = await game.Join(game.Officer);
            Assert.Equal("p1", (string?)officer["story"]!["you"]);
            Assert.True((bool)officer["story"]!["seats"]!["p2"]!);
            Assert.Equal("commander", Assert.Single(Ids(officer["preparation"]!["commanderDeckIds"]!)));
            Assert.False((bool)(await game.Read(game.Hero))["preparation"]!["setupComplete"]!);
            using var stillBlocked = await game.TryOpen(game.Officer, "first");
            Assert.Equal(HttpStatusCode.Conflict, stillBlocked.StatusCode);
        }

        var setup = await game.Setup();
        Assert.True((bool)setup["preparation"]!["setupComplete"]!);
        Assert.True((bool)Deck(setup)["needsChoice"]!);
        Assert.Null(Deck(setup)["chooseOptions"]);
        using var blocked = await game.TryOpen(game.Officer, "first");
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Contains("等英雄方挑支线", await blocked.Content.ReadAsStringAsync(game.Token));

        if (creatorSeat == "p1")
        {
            using var unbound = await game.TryPost(game.Hero, "side-deck", new { chosenCardDefIds });
            Assert.Equal(HttpStatusCode.Forbidden, unbound.StatusCode);
            if (useGeneralJoin)
                await game.Join(game.Hero);
            else
                await game.Post(game.Hero, "side-deck/join", new { });
        }

        using var wrongSeat = await game.TryPost(game.Officer, "side-deck", new { chosenCardDefIds });
        Assert.Equal(HttpStatusCode.Forbidden, wrongSeat.StatusCode);

        Assert.Equal(2, game.Version);
        var joined = useGeneralJoin ? await game.Join(game.Hero) : await game.Post(game.Hero, "side-deck/join", new { });
        Assert.Equal("p2", (string?)joined["story"]!["you"]);
        var recovery = await game.Hero.GetFromJsonAsync<JsonObject>($"{game.Path}/recovery-code", game.Token);
        Assert.Equal("p2", (string?)recovery!["seat"]);
        Assert.Equal(4, Deck(joined)["chooseOptions"]!.AsArray().Count);
        Assert.Equal("guide", (string?)Deck(joined)["chooseOptions"]![0]!["allyKey"]);
        Assert.Equal(2, game.Version);
        Assert.Equal("p1", (string?)(await game.Join(game.Officer))["story"]!["you"]);
        Assert.Equal(2, game.Version);
        using var visitor = app.CreateClient();
        using var noPlayer = await visitor.PostAsync($"{game.Path}/join", null, game.Token);
        Assert.Equal(HttpStatusCode.BadRequest, noPlayer.StatusCode);
        visitor.DefaultRequestHeaders.Add("X-Player-Id", Guid.NewGuid().ToString());
        using var claimed = useGeneralJoin ? await visitor.PostAsync($"{game.Path}/join", null, game.Token)
            : await game.TryPost(visitor, "side-deck/join", new { });
        Assert.Equal(HttpStatusCode.Forbidden, claimed.StatusCode);
        using var details = await visitor.GetAsync(game.Path, game.Token);
        Assert.Equal(HttpStatusCode.Forbidden, details.StatusCode);

        foreach (var invalid in new[]
        {
            new[] { "card-green-0", "card-green-1" },
            new[] { "card-green-0", "card-green-0" },
            new[] { "card-green-0", "card-gray-0" },
            new[] { "card-green-0" }
        })
        {
            using var rejected = await game.TryPost(game.Hero, "side-deck", new { chosenCardDefIds = invalid });
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        }

        var built = await game.Post(game.Hero, "side-deck", new { chosenCardDefIds });
        Assert.Equal(3, game.Version);
        Assert.Equal(8, (int)Deck(built)["remaining"]!);
        Assert.True((bool)Deck(built)["built"]!);
        Assert.False((bool)Deck(built)["needsChoice"]!);
        Assert.Null(Deck(built)["chooseOptions"]);
        using var replay = await game.TryPost(game.Hero, "side-deck", new { chosenCardDefIds });
        Assert.Equal(HttpStatusCode.Conflict, replay.StatusCode);
        using var stale = await game.Hero.PostAsJsonAsync($"{game.Path}/preparation/side-deck",
            new { version = game.Version - 1, chosenCardDefIds }, game.Token);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var conflict = (await stale.Content.ReadFromJsonAsync<JsonObject>(game.Token))!;
        Assert.Equal("campaign_version_conflict", (string?)conflict["code"]);
        Assert.True(JsonNode.DeepEquals(Deck(built), Deck(conflict["campaign"]!)));
        foreach (var cardId in chosenCardDefIds)
            Assert.DoesNotContain(cardId, conflict.ToJsonString());
        Assert.True(JsonNode.DeepEquals(Deck(built), Deck(await game.Read(game.Hero))));
        Assert.Equal(3, game.Version);
        var roomId = await game.Open(creatorSeat == "p2" ? game.Hero : game.Officer, "first");
        await using var hero = new TableSession(app, game.HeroId);
        Assert.Equal("p2", (await hero.Connect(roomId, "英雄", game.Token)).You);
        await using var commander = new TableSession(app, game.OfficerId);
        Assert.Equal("p1", (await commander.Connect(roomId, "指挥", game.Token)).You);
    }

    [Fact]
    public async Task OlderCampaignKeepsItsSnapshotAndManualRegistrationAfterPackageUpdate()
    {
        await using var app = new TactableApp();
        using var game = new Game(app);
        var old = await SideDeckPackage(game.Officer);
        old["storybooks"]![0]!["preparation"]!.AsObject().Remove("sideDeck");
        await game.Create(old);
        using var update = await StoryDataTests.Import(game.Officer, await SideDeckPackage(game.Officer));
        update.EnsureSuccessStatusCode();
        var joined = await game.Join(game.Hero);
        Assert.Equal("p2", (string?)joined["story"]!["you"]);
        Assert.Null(joined["preparation"]!["sideDeck"]);
        Assert.Null((await game.Setup())["preparation"]!["sideDeck"]);
        await game.Settle(await game.Open(game.Officer, "first"));
        var choice = await game.Read(game.Officer);
        Assert.Contains("red-0", Ids(choice["story"]!["next"]!));
        using var registration = await game.Officer.PutAsJsonAsync($"{game.Path}/story/side-choices",
            new { version = game.Version, missionIds = new[] { "green-0" } }, game.Token);
        registration.EnsureSuccessStatusCode();
        var narrowed = (await registration.Content.ReadFromJsonAsync<JsonObject>(game.Token))!;
        Assert.Equal("green-0", Assert.Single(Ids(narrowed["story"]!["next"]!)));
    }

    [Theory]
    [InlineData("card")]
    [InlineData("mission")]
    [InlineData("hero")]
    [InlineData("duplicate")]
    [InlineData("count")]
    [InlineData("allies")]
    [InlineData("threatReward")]
    [InlineData("threatMission")]
    [InlineData("threatAfter")]
    public async Task RejectsInvalidSideDeckConfigurations(string field)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await SideDeckPackage(http);
        AddThreatDeck(package);
        var deck = package["storybooks"]![0]!["preparation"]!["sideDeck"]!;
        switch (field)
        {
            case "threatReward": deck["threat"]!["cards"]![0]!["rewardCardDefId"] = "missing"; break;
            case "threatMission": deck["threat"]!["cards"]![0]!["missionId"] = "green-0"; break;
            case "threatAfter": deck["threat"]!["drawAfterMissions"]!["missing"] = 1; break;
            case "card": deck["chosen"]![0]!["cardDefId"] = "missing"; break;
            case "mission": deck["chosen"]![0]!["missionId"] = "first"; break;
            case "hero": deck["personal"]![0]!["heroUnitDefId"] = "missing"; break;
            case "duplicate": deck["random"]![0]!["missionId"] = "green-0"; break;
            case "count": deck["randomCount"] = 5; break;
            case "allies":
                deck["chosen"]![0]!["allyKey"] = "guide";
                deck["chosen"]![1]!["allyKey"] = "guide";
                break;
        }

        using var response = await StoryDataTests.Import(http, package);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("sideDeck", await response.Content.ReadAsStringAsync());
    }

    private static async Task<JsonObject> SideDeckPackage(HttpClient http, int grayPoolSize = 4, bool manualChoice = false)
    {
        var package = await CampaignPreparationTests.PreparationPackage(http);
        var book = package["storybooks"]![0]!;
        var preparation = book["preparation"]!;
        var missions = book["missions"]!.AsArray();
        var cards = package["cards"]!.AsArray();
        var units = package["units"]!.AsArray();
        var personal = new JsonArray();
        var chosen = new JsonArray();
        var random = new JsonArray();
        var sideIds = new JsonArray();
        for (var i = 0; i < 6; i++)
        {
            var hero = units.First(unit => (string?)unit!["id"] == "p2-unit-3")!.DeepClone();
            hero["id"] = $"hero-{i}";
            units.Add(hero);
            preparation["decks"]!.AsArray().Add(JsonNode.Parse($$"""
                {"id":"class-{{i}}","kind":"heroClass","currency":"xp","unitDefId":"hero-{{i}}","cardIds":[],"startingCardIds":[]}
                """));
            var card = SideCard($"red-{i}");
            card["heroUnitDefId"] = $"hero-{i}";
            personal.Add(card);
        }
        for (var i = 0; i < 4; i++)
        {
            var card = SideCard($"green-{i}");
            if (manualChoice && i < 2)
                card["allyKey"] = "guide";
            chosen.Add(card);
        }
        for (var i = 0; i < grayPoolSize; i++)
            random.Add(SideCard($"gray-{i}"));

        AddMission("agenda-side");
        sideIds.RemoveAt(sideIds.Count - 1);
        cards.Add(JsonNode.Parse("""
            {"id":"side-agenda","name":"补给调令","deck":"议程","cost":1,"side":"p1",
             "preparation":{"agendaKind":"sideMission","missionId":"agenda-side"}}
            """));
        preparation["sideDeck"] = new JsonObject
        {
            ["personal"] = personal, ["chosen"] = chosen, ["random"] = random,
            ["chooseCount"] = manualChoice ? 2 : 4, ["randomCount"] = 4, ["drawAfterFirst"] = 2, ["drawAfterSide"] = 1
        };
        var steps = book["flow"]!["steps"]!.AsArray();
        steps[0]!["next"] = "sides";
        steps[0]!.AsObject().Remove("preparationAfter");
        steps.Add(new JsonObject
        {
            ["id"] = "sides", ["kind"] = "choice", ["chooseBy"] = "p2", ["missionIds"] = sideIds,
            ["next"] = "sides", ["skipTo"] = "last"
        });
        package["scenarios"]![0]!["script"]!["results"]![0]!.AsObject().Remove("rewards");
        return package;

        JsonObject SideCard(string id)
        {
            AddMission(id);
            var cardId = $"card-{id}";
            cards.Add(new JsonObject { ["id"] = cardId, ["name"] = id, ["nameZh"] = $"补给任务 {id}", ["deck"] = "支线" });
            return new JsonObject { ["cardDefId"] = cardId, ["missionId"] = id };
        }

        void AddMission(string id)
        {
            missions.Add(new JsonObject { ["id"] = id, ["scenarioId"] = "supplies", ["kind"] = "side" });
            sideIds.Add(id);
        }
    }

    private static void AddThreatDeck(JsonObject package)
    {
        var book = package["storybooks"]![0]!;
        var cards = new JsonArray();
        for (var i = 0; i < 3; i++)
        {
            var id = $"threat-{i}";
            book["missions"]!.AsArray().Add(new JsonObject { ["id"] = id, ["scenarioId"] = "supplies", ["kind"] = "side" });
            book["flow"]!["steps"]!.AsArray().Single(step => (string?)step!["id"] == "sides")!["missionIds"]!.AsArray().Add(id);
            package["cards"]!.AsArray().Add(new JsonObject { ["id"] = $"card-{id}", ["name"] = id, ["nameZh"] = $"断供危机 {i}", ["deck"] = "支线" });
            package["cards"]!.AsArray().Add(new JsonObject { ["id"] = $"burden-{id}", ["name"] = id, ["nameZh"] = $"补给不足 {i}", ["deck"] = "奖励" });
            cards.Add(new JsonObject { ["cardDefId"] = $"card-{id}", ["missionId"] = id, ["rewardCardDefId"] = $"burden-{id}" });
        }
        book["preparation"]!["sideDeck"]!["threat"] = new JsonObject
        {
            ["cards"] = cards, ["drawAfterFirst"] = 2, ["drawAfterMissions"] = new JsonObject { ["agenda-side"] = 1 }
        };
    }

    private static JsonNode Deck(JsonNode campaign) => campaign["preparation"]!["sideDeck"]!;

    private static JsonNode Threat(JsonNode campaign) => Deck(campaign)["threat"]!;

    private static string[] Ids(JsonNode array, string? field = null) =>
        array.AsArray().Select(item => (string)(field is null ? item : item![field])!).ToArray();

    private sealed class Game(TactableApp app) : IDisposable
    {
        private readonly CancellationTokenSource timeout = new(TimeSpan.FromSeconds(60));
        public string OfficerId { get; } = Guid.NewGuid().ToString();
        public string HeroId { get; } = Guid.NewGuid().ToString();
        private string id = "";
        public HttpClient Officer { get; } = app.CreateClient();
        public HttpClient Hero { get; } = app.CreateClient();
        public int Version { get; set; }
        public string Path => $"/api/campaigns/{id}";
        public CancellationToken Token => timeout.Token;

        public async Task<JsonObject> Create(JsonObject package, string seat = "p1")
        {
            Officer.DefaultRequestHeaders.Add("X-Player-Id", OfficerId);
            Hero.DefaultRequestHeaders.Add("X-Player-Id", HeroId);
            using var imported = await StoryDataTests.Import(Officer, package);
            Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(Token));
            var side = new { values = Array.Empty<object>(), items = Array.Empty<object>() };
            var creator = seat == "p1" ? Officer : Hero;
            using var creation = await creator.PostAsJsonAsync("/api/campaigns", new
            {
                name = "补给行动", packageId = "story-test", storybookId = "depot", seat,
                sides = new { p1 = side, p2 = side },
                heroes = new[] { new { id = "scout", unitDefId = "hero-1", name = "巡线员" },
                    new { id = "guide", unitDefId = "hero-4", name = "向导" } }
            }, Token);
            Assert.True(creation.IsSuccessStatusCode, await creation.Content.ReadAsStringAsync(Token));
            var campaign = (await creation.Content.ReadFromJsonAsync<JsonObject>(Token))!;
            id = (string)campaign["id"]!;
            return campaign;
        }

        public async Task<JsonObject> Join(HttpClient client)
        {
            using var response = await client.PostAsync($"{Path}/join", null, Token);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Token));
            var campaign = (await response.Content.ReadFromJsonAsync<JsonObject>(Token))!;
            Version = (int)campaign["version"]!;
            return campaign;
        }

        public Task<JsonObject> Setup() => Post(Officer, "setup",
            new { commanderDeckId = "commander", agendaSetIds = new[] { "agenda" } });

        public Task<HttpResponseMessage> TryPost(HttpClient client, string operation, object fields)
        {
            var body = System.Text.Json.JsonSerializer.SerializeToNode(fields)!.AsObject();
            body["version"] = Version;
            return client.PostAsJsonAsync($"{Path}/preparation/{operation}", body, Token);
        }

        public async Task<JsonObject> Post(HttpClient client, string operation, object fields)
        {
            using var response = await TryPost(client, operation, fields);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Token));
            var campaign = (await response.Content.ReadFromJsonAsync<JsonObject>(Token))!;
            Version = (int)campaign["version"]!;
            return campaign;
        }

        public async Task<JsonObject> Read(HttpClient client) => (await client.GetFromJsonAsync<JsonObject>(Path, Token))!;

        public Task<HttpResponseMessage> TryOpen(HttpClient client, string missionId) => client.PostAsJsonAsync("/api/rooms",
            new { name = "补给点", mode = "campaign", campaignId = id, missionId, version = Version }, Token);

        public async Task<string> Open(HttpClient client, string missionId)
        {
            using var response = await TryOpen(client, missionId);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Token));
            return (string)(await response.Content.ReadFromJsonAsync<JsonObject>(Token))!["roomId"]!;
        }

        public async Task Settle(string roomId, bool retry = false, bool checkPreview = false)
        {
            await using var officer = new TableSession(app, OfficerId);
            var view = await officer.Connect(roomId, "指挥", Token);
            var ended = await officer.Apply(new { type = "story.end", resultId = "done" }, Token);
            var preview = ended.Story!.Result!.RewardPreview!;
            if (checkPreview)
                Assert.Equal(10, (int)Deck(await Read(Officer))["remaining"]!);
            var settlement = new { type = "campaign.settle", campaignVersion = view.CampaignVersion, sides = preview.Sides };
            var settled = await officer.Apply(settlement, Token);
            Version = settled.CampaignVersion!.Value;
            if (retry)
            {
                var repeated = await officer.Do(new { type = "campaign.settle", campaignVersion = Version, sides = preview.Sides }, Token);
                Assert.False(repeated.Ok);
            }
        }

        public void Dispose()
        {
            Officer.Dispose();
            Hero.Dispose();
            timeout.Dispose();
        }
    }
}

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Tests;

public sealed class CampaignAgendaTests
{
    [Fact]
    public async Task ConsumingCampaignRewardRemovesItFromBoardAndCampaignAndUndoRestoresIt()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            package["cards"]!.AsArray().Add(JsonNode.Parse(
                """{"id":"supply-token","name":"补给凭条","deck":"奖励","cost":0,"side":"p1"}""")!);
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"consume-supply-token","schemaVersion":1,
                 "source":{"kind":"card","ref":"supply-token"},
                 "mode":"triggered","timing":["round.end"],
                 "conditions":{"type":"round","round":1},
                 "operations":[{"type":"consumeCampaignReward"}]}
                """)!);
        });
        var adjusted = await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记奖励牌",
            addCards = new[] { new { cardDefId = "supply-token" } }
        });
        var cardId = OwnedId(adjusted, "supply-token");
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        await officer.Connect(room, "守卫", game.Token);
        await hero.Join(room, "运输队", "p2", game.Token);

        await hero.Apply(new { type = "round.end" }, game.Token);
        var consumed = await officer.Apply(new { type = "round.statusDone" }, game.Token);
        Assert.DoesNotContain(Cards(consumed, "p1-play"), card => card.OwnedCardId == cardId);
        Assert.DoesNotContain((await game.Read(game.HeroHttp))["ownedCards"]!.AsArray(),
            card => (string?)card!["id"] == cardId);

        var restored = await officer.Apply(new { type = "undo" }, game.Token);
        Assert.Contains(Cards(restored, "p1-play"), card => card.OwnedCardId == cardId);
        Assert.Equal(cardId, OwnedId(await game.Read(game.HeroHttp), "supply-token"));
    }

    [Fact]
    public async Task AttachingSecretAgendaAtDeploymentRevealsTheHeldCard()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            package["units"]![0]!["figures"] = 1;
            package["scenarios"]![0]!["script"]!["setup"]!["groups"] = JsonNode.Parse("""
                [{"ref":"patrol","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"}]
                """);
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"inspection-attachment","schemaVersion":1,
                 "source":{"kind":"card","ref":"secret-agenda","groupAttachment":"available"},
                 "mode":"triggered","timing":["deploy.after"],"operations":[{"type":"attachToGroup"}]}
                """));
        });
        var adjusted = await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记已购议程",
            addCards = new[] { new { cardDefId = "secret-agenda" } }
        });
        var cardId = OwnedId(adjusted, "secret-agenda");
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        var offered = await officer.Connect(room, "守卫", game.Token);
        Assert.Contains(Cards(offered, "p1-hand"), card => card.OwnedCardId == cardId);
        var choice = Assert.IsType<ChoiceView>(offered.Action.Choice);
        var group = Assert.Single(offered.Groups, item => item.UnitDefId == "p1-unit-1");
        var result = await officer.Do(new
        {
            type = "choice.resolve", choiceId = choice.Id, optionId = group.Id, offered.Seq, requestId = Guid.NewGuid()
        }, game.Token);
        Assert.True(result.Ok, result.Error);
        var attached = await officer.View(table => table.CampaignVersion > offered.CampaignVersion, game.Token);
        Assert.Equal(group.Id, Assert.Single(Cards(attached, "p1-play"), card => card.OwnedCardId == cardId).AttachedToGroupId);
        await using var hero = new TableSession(app, game.HeroId);
        await hero.Join(room, "运输队", "p2", game.Token);
        Assert.Equal(cardId, OwnedId(await game.Read(game.HeroHttp), "secret-agenda"));
    }

    [Theory]
    [InlineData("@skip")]
    [InlineData("discard")]
    [InlineData("shuffle")]
    [InlineData("undo-play")]
    public async Task ResolvesSecretAgendaAndSavesCampaignChanges(string action)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package => package["effects"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"night-inspection","schemaVersion":1,"source":{"kind":"card","ref":"secret-agenda","secretAgenda":true},
             "mode":"triggered","timing":["round.end"],"cost":{"type":"influence","amount":2},
             "conditions":{"type":"round","round":1},
             "operations":[{"type":"resource","target":"owner","resourceId":"threat","delta":1},
                           {"type":"finishAgenda","action":"choose"}]}
            """)));
        var adjusted = await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记已购议程",
            addCards = new[] { new { cardDefId = "secret-agenda" } }
        });
        var cardId = OwnedId(adjusted, "secret-agenda");
        await using var connection = new SqliteConnection($"Data Source={Path.Combine(app.DataPath, "tactable.db")}");
        await connection.OpenAsync(game.Token);
        await using var draw = connection.CreateCommand();
        draw.CommandText = """
            UPDATE campaigns SET document = json_set(document, '$.preparation.agendaPool', json('[]'))
            """;
        Assert.Equal(1, await draw.ExecuteNonQueryAsync(game.Token));
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        await officer.Connect(room, "守卫", game.Token);
        var initial = await hero.Join(room, "运输队", "p2", game.Token);
        await hero.Apply(new { type = "round.end" }, game.Token);
        var offered = await officer.Apply(new { type = "round.statusDone" }, game.Token);
        Assert.Contains("保密巡查", offered.Action.Choice!.Prompt);
        Assert.Equal(["play", "@skip"], offered.Action.Choice.Options!.Select(option => option.Id));
        Assert.Equal(4, await Influence());
        AssertPrivate(await hero.View(table => table.Seq == offered.Seq, game.Token));
        await using var observer = new TableSession(app);
        AssertPrivate(await observer.Connect(room, "观战者", game.Token));

        if (action == "@skip")
        {
            var skipped = await Resolve(officer, offered, action);
            Assert.Null(skipped.Action.Choice);
            Assert.Equal(initial.CampaignVersion, skipped.CampaignVersion);
            Assert.Equal(4, await Influence());
            AssertPrivate(await hero.View(table => table.Seq == skipped.Seq && table.Action.Choice is null, game.Token));
            return;
        }

        var played = await Resolve(officer, offered, "play");
        Assert.Equal(initial.CampaignVersion + 1, played.CampaignVersion);
        Assert.Equal(2, await Influence());
        Assert.Equal(cardId, OwnedId(await game.Read(game.HeroHttp), "secret-agenda"));
        var publicView = await hero.View(table => table.CampaignVersion == played.CampaignVersion, game.Token);
        Assert.Contains(Cards(publicView, "p1-play"), card => card.OwnedCardId == cardId && card.FaceUp);
        Assert.Contains(publicView.Log, line => line.Text.Contains("公开议程「保密巡查」"));

        if (action == "undo-play")
        {
            var undonePlay = await officer.Apply(new { type = "undo" }, game.Token);
            Assert.Equal(played.CampaignVersion + 1, undonePlay.CampaignVersion);
            Assert.Equal(4, await Influence());
            var revertedAgenda = Assert.Single(Cards(undonePlay, "p1-hand"), card => card.OwnedCardId == cardId);
            Assert.True(revertedAgenda.FaceUp);
            Assert.Null(revertedAgenda.SecretOwner);
            Assert.DoesNotContain(Cards(undonePlay, "p1-play"), card => card.OwnedCardId == cardId);
            Assert.Equal(cardId, OwnedId(await game.Read(game.HeroHttp), "secret-agenda"));
            return;
        }

        await using var restarted = new TactableApp(app.DataPath);
        await using var rejoined = new TableSession(restarted, game.OfficerId);
        await using var rejoinedHero = new TableSession(restarted, game.HeroId);
        await using var rejoinedObserver = new TableSession(restarted);
        var resumed = await rejoined.Connect(room, "守卫", game.Token);
        await rejoinedHero.Connect(room, "运输队", game.Token);
        await rejoinedObserver.Connect(room, "观战者", game.Token);
        Assert.Equal(["discard", "shuffle"], resumed.Action.Choice!.Options!.Select(option => option.Id));
        var finished = await Resolve(rejoined, resumed, action);
        Assert.Null(finished.Action.Choice);
        Assert.Equal(played.CampaignVersion + 1, finished.CampaignVersion);
        Assert.DoesNotContain(cardId, (await game.Read(game.HeroHttp))["ownedCards"]!.ToJsonString());
        Assert.Equal(action == "shuffle", await IsInPool());

        var undone = await rejoined.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(finished.CampaignVersion + 1, undone.CampaignVersion);
        Assert.Equal(4, await Influence());
        var restoredAgenda = Assert.Single(Cards(undone, "p1-hand"), card => card.OwnedCardId == cardId);
        Assert.True(restoredAgenda.FaceUp);
        Assert.Null(restoredAgenda.SecretOwner);
        Assert.DoesNotContain(Cards(undone, "p1-play"), card => card.OwnedCardId == cardId);
        var heroUndo = await rejoinedHero.View(table => table.Seq == undone.Seq, game.Token);
        var publicHandAgenda = Assert.Single(Cards(heroUndo, "p1-hand"), card => card.OwnedCardId == cardId);
        Assert.True(publicHandAgenda.FaceUp);
        var observerUndo = await rejoinedObserver.View(table => table.Seq == undone.Seq, game.Token);
        Assert.Contains(Cards(observerUndo, "p1-hand"), card => card.OwnedCardId == cardId && card.FaceUp);
        Assert.Equal(cardId, OwnedId(await game.Read(game.HeroHttp), "secret-agenda"));
        Assert.False(await IsInPool());

        async Task<TableView> Resolve(TableSession player, TableView view, string optionId)
        {
            var choiceId = view.Action.Choice!.Id;
            var result = await player.Do(new
            {
                type = "choice.resolve", choiceId, optionId, view.Seq, requestId = Guid.NewGuid()
            }, game.Token);
            Assert.True(result.Ok, result.Error);
            return await player.View(table => table.Seq == view.Seq && table.Action.Choice?.Id != choiceId, game.Token);
        }

        async Task<double> Influence() => (double)(await game.Read(game.OfficerHttp))["sides"]!["p1"]!["values"]!
            .AsArray().Single(value => (string?)value!["resource"] == "influence")!["value"]!;

        async Task<bool> IsInPool()
        {
            await using var query = connection.CreateCommand();
            query.CommandText = """
                SELECT COUNT(*) FROM campaigns, json_each(document, '$.preparation.agendaPool')
                WHERE value = 'secret-agenda'
                """;
            return (long)(await query.ExecuteScalarAsync(game.Token))! == 1;
        }

        void AssertPrivate(TableView table)
        {
            Assert.Null(table.Action.Choice?.Prompt);
            Assert.DoesNotContain("保密巡查", JsonSerializer.Serialize(table));
            Assert.DoesNotContain(cardId, JsonSerializer.Serialize(table));
        }
    }

    [Fact]
    public async Task PlacesHeldCardsAndKeepsSecretAgendaPrivateUntilRevealed()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup();
        var adjusted = await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记已发放的卡牌",
            addCards = new[] { new { cardDefId = "secret-agenda" }, new { cardDefId = "deployment-award" } }
        });
        var secretId = OwnedId(adjusted, "secret-agenda");

        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        await using var observer = new TableSession(app);
        var roomId = await game.Open("first");
        await officer.Connect(roomId, "守卫", game.Token);
        var joined = await hero.Join(roomId, "运输队", "p2", game.Token);
        var view = await officer.View(view => view.CampaignVersion == joined.CampaignVersion, game.Token);
        Assert.Equal(2, Cards(view, "p2-hero-scout").Length);
        Assert.Equal(new[] { "guide-start", "reward" }, Cards(view, "p2-hero-guide").Select(card => card.DefId));
        Assert.Equal("class-start", Assert.Single(Cards(view, "p1-play")).DefId);
        Assert.DoesNotContain(view.Zones.SelectMany(zone => zone.Cards), card => card.DefId == "deployment-award");
        var secret = Assert.Single(Cards(view, "p1-hand"));
        Assert.Equal(secretId, secret.OwnedCardId);

        AssertPrivate(joined);
        AssertPrivate(await observer.Connect(roomId, "观战者", game.Token));
        await using (var reconnect = new TableSession(app, game.OfficerId))
        {
            var snapshot = await reconnect.Connect(roomId, "守卫", game.Token);
            Assert.Equal(secret.Id, Assert.Single(Cards(snapshot, "p1-hand")).Id);
        }

        var rejected = await officer.Do(new { type = "card.move", cardId = secret.Id, toZoneId = "p1-play" }, game.Token);
        Assert.False(rejected.Ok);
        Assert.Contains("议程操作", rejected.Error);
        var shuffled = await officer.Apply(new { type = "card.shuffle", zoneId = "p1-hand" }, game.Token);
        AssertPrivate(await hero.View(item => item.Seq == shuffled.Seq, game.Token));

        var stale = await hero.Do(new
        {
            type = "campaign.useAgenda", campaignVersion = 0, ownedCardId = secretId, action = "reveal"
        }, game.Token);
        Assert.False(stale.Ok);
        Assert.Equal("campaign_version_conflict", stale.Code);
        Assert.DoesNotContain(secretId, JsonSerializer.Serialize(stale.Campaign));
        var denied = await hero.Do(new
        {
            type = "campaign.useAgenda", campaignVersion = view.CampaignVersion, ownedCardId = secretId, action = "reveal"
        }, game.Token);
        Assert.False(denied.Ok);

        var revealed = await officer.Apply(new
        {
            type = "campaign.useAgenda", campaignVersion = view.CampaignVersion, ownedCardId = secretId, action = "reveal"
        }, game.Token);
        Assert.Equal(view.CampaignVersion + 1, revealed.CampaignVersion);
        var publicView = await hero.View(item => item.Seq == revealed.Seq, game.Token);
        AssertPublic(publicView);
        Assert.Contains(publicView.Log, line => line.Text.Contains("公开议程「保密巡查」"));
        AssertPublic(await observer.View(item => item.Seq == revealed.Seq, game.Token));

        var undone = await officer.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(revealed.CampaignVersion, undone.CampaignVersion);
        AssertPublicInHand(undone);
        AssertPublicInHand(await officer.Apply(new { type = "undo" }, game.Token));

        var discarded = await officer.Apply(new
        {
            type = "campaign.useAgenda", campaignVersion = undone.CampaignVersion, ownedCardId = secretId, action = "discard"
        }, game.Token);
        Assert.Equal(undone.CampaignVersion + 1, discarded.CampaignVersion);
        Assert.DoesNotContain(Cards(discarded, "p1-play"), card => card.OwnedCardId == secretId);
        Assert.DoesNotContain(secretId, (await game.Read(game.HeroHttp))["ownedCards"]!.ToJsonString());
        var restored = await hero.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(discarded.CampaignVersion + 1, restored.CampaignVersion);
        AssertPublicInHand(restored);
        Assert.Equal(secretId, OwnedId(await game.Read(game.HeroHttp), "secret-agenda"));

        var settled = await game.Settle(officer);
        game.Version = settled.CampaignVersion!.Value;
        await game.Change(game.HeroHttp, "finish");
        await game.Change(game.OfficerHttp, "finish");
        var nextId = await game.Open("next");
        await using var restarted = new TactableApp(app.DataPath);
        await using var returned = new TableSession(restarted, game.HeroId);
        var next = await returned.Connect(nextId, "运输队", game.Token);
        AssertPublic(next);
        Assert.Equal(restored.Zones.Single(zone => zone.Id == "p2-hero-scout").Count,
            next.Zones.Single(zone => zone.Id == "p2-hero-scout").Count);

        void AssertPublic(TableView table)
        {
            var card = Assert.Single(Cards(table, "p1-play"), item => item.OwnedCardId == secretId);
            Assert.Equal("secret-agenda", card.DefId);
            Assert.True(card.FaceUp);
        }

        void AssertPublicInHand(TableView table)
        {
            var card = Assert.Single(Cards(table, "p1-hand"), item => item.OwnedCardId == secretId);
            Assert.Equal("secret-agenda", card.DefId);
            Assert.True(card.FaceUp);
            Assert.Null(card.SecretOwner);
        }

        void AssertPrivate(TableView table)
        {
            Assert.Equal(0, table.Zones.Single(zone => zone.Id == "p1-hand").Count);
            var serialized = JsonSerializer.Serialize(table);
            Assert.DoesNotContain(secretId, serialized);
            Assert.DoesNotContain("secret-agenda", serialized);
            Assert.DoesNotContain("保密巡查", serialized);
            Assert.DoesNotContain("洗匀", serialized);
        }
    }

    [Fact]
    public async Task AgendaTasksEnterFlowAndPreserveTheOriginalNextMission()
    {
        await using var app = new TactableApp();
        var triggered = new List<(string MissionId, string AgendaCardId)>();
        app.Services.GetRequiredService<RuleHooks>()
            .Register(RuleTiming.MissionStart, RuleHookScope.Mission, 0, "test.agenda", (context, trigger) =>
            {
                var values = EffectRuntime.ReadWindow(context, trigger).Values!;
                if (values.TryGetValue("agenda.ownedCardId", out var id))
                    triggered.Add((values["mission.id"].GetString()!, id.GetString()!));
            });
        using var game = new PreparationGame(app);
        await game.Setup(agendaMissions: true);
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        var roomId = await game.Open("first");
        await officer.Connect(roomId, "守卫", game.Token);
        await hero.Join(roomId, "运输队", "p2", game.Token);
        await officer.Apply(new { type = "tracker.set", trackerId = "threat-level", value = 4 }, game.Token);
        game.Version = (await game.Settle(officer)).CampaignVersion!.Value;

        await game.Change(game.HeroHttp, "finish");
        var boughtSide = await game.Change(game.OfficerHttp, "buy", new { cardDefId = "side-agenda" });
        var sideId = OwnedId(boughtSide, "side-agenda");
        Assert.Equal("main", (string?)Assert.Single(boughtSide["story"]!["next"]!.AsArray()));
        Assert.Equal(sideId, (string?)Assert.Single(boughtSide["story"]!["resolvedAgendaCardIds"]!.AsArray()));
        using var duplicate = await game.Post(game.OfficerHttp, "resolve-agenda", new { ownedCardId = sideId });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        var bought = await game.Change(game.OfficerHttp, "buy", new { cardDefId = "forced-agenda" });
        var forcedId = OwnedId(bought, "forced-agenda");
        Assert.Equal("urgent", (string?)Assert.Single(bought["story"]!["next"]!.AsArray()));
        Assert.Null(bought["story"]!["choice"]);
        var undone = await game.Change(game.OfficerHttp, "undo");
        Assert.DoesNotContain("urgent", undone["story"]!["next"]!.ToJsonString());
        Assert.DoesNotContain(forcedId, undone["ownedCards"]!.ToJsonString());

        bought = await game.Change(game.OfficerHttp, "buy", new { cardDefId = "forced-agenda" });
        forcedId = OwnedId(bought, "forced-agenda");
        using var blockedFinish = await game.Post(game.OfficerHttp, "finish");
        Assert.Equal(HttpStatusCode.Conflict, blockedFinish.StatusCode);
        using var blocked = await game.TryOpen(game.HeroHttp, "main");
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);

        var urgentId = await game.Open("urgent");
        var active = await game.Read(game.OfficerHttp);
        game.Version = (int)active["version"]!;
        using var cannotUndoActive = await game.Post(game.OfficerHttp, "undo");
        Assert.Equal(HttpStatusCode.Conflict, cannotUndoActive.StatusCode);
        Assert.True(JsonNode.DeepEquals(active, await game.Read(game.OfficerHttp)));
        Assert.Equal(("urgent", forcedId), Assert.Single(triggered));
        await using var urgent = new TableSession(app, game.OfficerId);
        var urgentView = await urgent.Connect(urgentId, "守卫", game.Token);
        Assert.Equal(4, urgentView.Trackers.Single(tracker => tracker.Id == "threat-level").Value);
        Assert.Equal(1, urgentView.Trackers.Single(tracker => tracker.Id == "threat").Value);
        Assert.Contains(urgentView.Log, entry => entry.Text.Contains("生效，紧急调度生效。"));
        game.Version = (await game.Settle(urgent)).CampaignVersion!.Value;
        var afterUrgent = await game.Read(game.OfficerHttp);
        Assert.DoesNotContain(forcedId, afterUrgent["ownedCards"]!.ToJsonString());
        Assert.Equal("p1", (string?)afterUrgent["story"]!["waitingFor"]);
        var remaining = afterUrgent["story"]!["choice"]!["options"]!.AsArray()
            .Select(option => (string?)option!["id"]);
        Assert.Equal(new[] { "agenda:secret-agenda", "finish" }, remaining);
        using var cannotRefund = await game.Post(game.OfficerHttp, "undo");
        Assert.Equal(HttpStatusCode.Conflict, cannotRefund.StatusCode);
        await game.Change(game.OfficerHttp, "finish");

        using var wrongStage = await game.TryOpen(game.HeroHttp, "extra");
        Assert.Equal(HttpStatusCode.Conflict, wrongStage.StatusCode);
        var mainId = await game.Open("main");
        await using var main = new TableSession(app, game.OfficerId);
        await main.Connect(mainId, "守卫", game.Token);
        game.Version = (await game.Settle(main)).CampaignVersion!.Value;

        var afterMain = await game.Read(game.HeroHttp);
        Assert.Equal("extra", (string?)Assert.Single(afterMain["story"]!["agendaSideMissionIds"]!.AsArray()));
        using var wrongChooser = await game.TryOpen(game.OfficerHttp, "extra");
        Assert.Equal(HttpStatusCode.Forbidden, wrongChooser.StatusCode);
        var abandonedId = await game.Open("extra", game.HeroHttp);
        using (var archived = await game.OfficerHttp.PostAsync($"/api/rooms/{abandonedId}/archive", null, game.Token))
            archived.EnsureSuccessStatusCode();
        var afterAbandon = await game.Read(game.HeroHttp);
        game.Version = (int)afterAbandon["version"]!;
        Assert.Equal(sideId, OwnedId(afterAbandon, "side-agenda"));
        Assert.Equal("extra", (string?)Assert.Single(afterAbandon["story"]!["agendaSideMissionIds"]!.AsArray()));

        var extraId = await game.Open("extra", game.HeroHttp);
        Assert.Equal(new[] { ("urgent", forcedId), ("extra", sideId), ("extra", sideId) }, triggered);
        await using var extra = new TableSession(app, game.OfficerId);
        await extra.Connect(extraId, "守卫", game.Token);
        game.Version = (await game.Settle(extra)).CampaignVersion!.Value;
        var afterExtra = await game.Read(game.HeroHttp);
        Assert.Equal("next", (string?)Assert.Single(afterExtra["story"]!["next"]!.AsArray()));
        Assert.DoesNotContain(sideId, afterExtra["ownedCards"]!.ToJsonString());
        using var repeat = await game.TryOpen(game.HeroHttp, "extra");
        Assert.Equal(HttpStatusCode.Conflict, repeat.StatusCode);
    }

    private static CardView[] Cards(TableView view, string zoneId) => view.Zones.Single(zone => zone.Id == zoneId).Cards;

    private static string OwnedId(JsonObject campaign, string definitionId) =>
        (string)campaign["ownedCards"]!.AsArray().Single(card => (string?)card!["cardDefId"] == definitionId)!["id"]!;

    internal sealed class PreparationGame(TactableApp app) : IDisposable
    {
        private readonly CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        private string id = "";
        public CancellationToken Token => timeout.Token;
        public string OfficerId { get; } = Guid.NewGuid().ToString();
        public string HeroId { get; } = Guid.NewGuid().ToString();
        public HttpClient OfficerHttp { get; } = app.CreateClient();
        public HttpClient HeroHttp { get; } = app.CreateClient();
        public int Version { get; set; }
        public string Path => $"/api/campaigns/{id}";

        public async Task Setup(bool agendaMissions = false, Action<JsonObject>? configure = null)
        {
            OfficerHttp.DefaultRequestHeaders.Add("X-Player-Id", OfficerId);
            HeroHttp.DefaultRequestHeaders.Add("X-Player-Id", HeroId);
            var package = await CampaignPreparationTests.PreparationPackage(OfficerHttp);
            var book = package["storybooks"]![0]!;
            var config = book["preparation"]!;
            var decks = config["decks"]!.AsArray();
            var secondHero = decks[1]!.DeepClone();
            secondHero["id"] = "guide-class";
            secondHero["unitDefId"] = "p2-unit-1";
            secondHero["cardIds"] = new JsonArray("guide-start");
            secondHero["startingCardIds"] = new JsonArray("guide-start");
            decks.Add(secondHero);
            config["startingAwards"]![0]!["heroCount"] = 2;
            config["agenda"]!["cardsPerSet"] = 3;
            config["agenda"]!["draw"] = 3;
            decks[3]!["cardIds"] = new JsonArray("secret-agenda", "forced-agenda", "side-agenda");
            var cards = package["cards"]!.AsArray();
            foreach (var card in JsonNode.Parse("""
                [
                  {"id":"guide-start","name":"路线笔记","deck":"英雄职业","cost":0,"side":"p2"},
                  {"id":"deployment-award","name":"集结口令","deck":"奖励","side":"p1","preparation":{"deploymentOnly":true}},
                  {"id":"side-agenda","name":"巡查站点","deck":"议程","cost":1,"side":"p1","preparation":{"agendaKind":"sideMission","missionId":"extra"}},
                  {"id":"forced-agenda","name":"紧急调度","deck":"议程","cost":2,"side":"p1","preparation":{"agendaKind":"forcedMission","missionId":"urgent"}}
                ]
                """)!.AsArray())
                cards.Add(card!.DeepClone());
            var missions = book["missions"]!.AsArray();
            missions.Add(JsonNode.Parse("""{"id":"extra","scenarioId":"supplies","kind":"side"}"""));
            missions.Add(JsonNode.Parse("""{"id":"urgent","scenarioId":"supplies","kind":"forced"}"""));
            if (agendaMissions)
            {
                missions.Add(JsonNode.Parse("""{"id":"main","scenarioId":"supplies","kind":"story"}"""));
                missions.Add(JsonNode.Parse("""{"id":"patrol","scenarioId":"supplies","kind":"side"}"""));
                var steps = book["flow"]!["steps"]!.AsArray();
                steps[0]!["next"] = "main-step";
                steps.Add(JsonNode.Parse("""{"id":"main-step","kind":"mission","missionId":"main","next":"side-step"}"""));
                steps.Add(JsonNode.Parse("""
                    {"id":"side-step","kind":"choice","chooseBy":"p2","missionIds":["patrol"],"next":"last"}
                    """));
            }
            package["effects"] = JsonNode.Parse("""
                [{"id":"urgent-opening","schemaVersion":1,"source":{"kind":"mission","ref":"urgent"},
                  "mode":"triggered","timing":["mission.start"],
                  "conditions":{"type":"compare","ref":"agenda.cardDefId","operator":"eq","value":"forced-agenda"},
                  "operations":[{"type":"resource","target":"owner","resourceId":"threat","delta":1}],"logZh":"紧急调度生效"}]
                """);
            package["scenarios"]![0]!["script"]!["results"]![0]!["rewards"] = new JsonArray();
            configure?.Invoke(package);
            using var imported = await StoryDataTests.Import(OfficerHttp, package);
            Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(Token));

            var side = new { values = Array.Empty<object>(), items = Array.Empty<object>() };
            using var response = await OfficerHttp.PostAsJsonAsync("/api/campaigns", new
            {
                name = "补给行动", packageId = "story-test", storybookId = "depot", seat = "p1", sides = new { p1 = side, p2 = side },
                heroes = new[]
                {
                    new { id = "scout", unitDefId = "p2-unit-3", name = "巡线员" },
                    new { id = "guide", unitDefId = "p2-unit-1", name = "引路人" }
                }
            }, Token);
            response.EnsureSuccessStatusCode();
            id = (string)(await response.Content.ReadFromJsonAsync<JsonObject>(Token))!["id"]!;
            await Change(OfficerHttp, "setup", new { commanderDeckId = "commander", agendaSetIds = new[] { "agenda" } });
        }

        public Task<HttpResponseMessage> TryOpen(HttpClient client, string missionId) => client.PostAsJsonAsync("/api/rooms",
            new { name = "补给点", mode = "campaign", campaignId = id, missionId, version = Version }, Token);

        public async Task<string> Open(string missionId, HttpClient? client = null)
        {
            using var response = await TryOpen(client ?? OfficerHttp, missionId);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Token));
            return (string)(await response.Content.ReadFromJsonAsync<JsonObject>(Token))!["roomId"]!;
        }

        public Task<HttpResponseMessage> Post(HttpClient client, string action, object? body = null)
        {
            var request = body is null ? new JsonObject() : JsonSerializer.SerializeToNode(body)!.AsObject();
            request["version"] = Version;
            return client.PostAsJsonAsync($"{Path}/preparation/{action}", request, Token);
        }

        public async Task<JsonObject> Read(HttpClient client) => (await client.GetFromJsonAsync<JsonObject>(Path, Token))!;

        public async Task<JsonObject> Change(HttpClient client, string action, object? body = null)
        {
            using var response = await Post(client, action, body);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Token));
            var campaign = (await response.Content.ReadFromJsonAsync<JsonObject>(Token))!;
            Assert.Equal(++Version, (int)campaign["version"]!);
            return campaign;
        }

        public async Task<TableView> Settle(TableSession officer)
        {
            var ended = await officer.Apply(new { type = "story.end", resultId = "done" }, Token);
            var preview = ended.Story!.Result!.RewardPreview!;
            return await officer.Apply(new { type = "campaign.settle", campaignVersion = ended.CampaignVersion, sides = preview.Sides }, Token);
        }

        public void Dispose()
        {
            OfficerHttp.Dispose();
            HeroHttp.Dispose();
            timeout.Dispose();
        }
    }
}

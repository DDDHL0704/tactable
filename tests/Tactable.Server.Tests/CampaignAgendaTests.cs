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
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task EndingSyncRebuildsPreviewBeforeSettlement(bool automatic, bool chargeInfluence)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var result = package["scenarios"]![0]!["script"]!["results"]![0]!;
            if (automatic)
            {
                result["mode"] = "auto";
                result["when"] = JsonNode.Parse("""{"type":"timing","timing":"round.status"}""");
                result["rewards"] = JsonNode.Parse("""
                    [{"seat":"p2","kind":"value","resource":"xp","chooseHero":true,"name":"经验","amount":1}]
                    """);
            }
            package["cards"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"patrol-plan","name":"值班安排","deck":"议程","side":"p1","preparation":{"agendaKind":"ongoing"}}
                """));
            var effect = JsonNode.Parse("""
                {"id":"close-patrol","schemaVersion":1,"source":{"kind":"card","ref":"patrol-plan"},
                 "mode":"triggered","timing":["mission.end"],"operations":[{"type":"finishAgenda","action":"discard"}]}
                """)!;
            if (chargeInfluence)
                effect["cost"] = JsonNode.Parse("""{"type":"influence","amount":1}""");
            package["effects"]!.AsArray().Add(effect);
        });
        await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记议程", addCards = new[] { new { cardDefId = "patrol-plan" } }
        });
        await game.JoinHero();
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        var initial = await officer.Connect(room, "守卫", game.Token);
        await hero.Connect(room, "运输队", game.Token);
        async Task<TableView> End()
        {
            var ended = automatic
                ? await hero.Apply(new { type = "round.end" }, game.Token)
                : await officer.Apply(new { type = "story.end", resultId = "done" }, game.Token);
            Assert.Equal(ended.CampaignVersion, ended.Story!.Result!.RewardPreview!.CampaignVersion);
            if (automatic)
                ended = await Choose(hero, ended, ended.Action.Choice!.Options!.First().Id, game.Token);
            Assert.Null(ended.Action.Choice);
            return ended;
        }

        var first = await End();
        Assert.Equal(initial.CampaignVersion + 1, first.CampaignVersion);
        var undone = await officer.Apply(new { type = "undo" }, game.Token);
        Assert.Null(undone.Story!.Result);
        Assert.Contains(Cards(undone, "p1-play"), card => card.DefId == "patrol-plan");
        var final = await End();
        var preview = final.Story!.Result!.RewardPreview!;
        Assert.Equal(chargeInfluence ? 3 : 4, preview.Sides.P1.Values.Single(v => v.Resource == "influence").Value);
        await using var restarted = new TactableApp(app.DataPath);
        await using var returning = new TableSession(restarted, game.HeroId);
        var restored = await returning.Connect(room, "运输队", game.Token);
        Assert.Equal(preview.CampaignVersion, restored.Story!.Result!.RewardPreview!.CampaignVersion);
        await returning.Apply(new { type = "campaign.settle", campaignVersion = preview.CampaignVersion, sides = preview.Sides }, game.Token);
        Assert.DoesNotContain((await game.Read(game.OfficerHttp))["ownedCards"]!.AsArray(),
            card => (string?)card!["cardDefId"] == "patrol-plan");
    }

    [Fact]
    public async Task EndingSyncIncludesCreditPaymentWhenOpeningAlsoEndsTheMission()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var result = package["scenarios"]![0]!["script"]!["results"]![0]!;
            result["mode"] = "auto";
            result["when"] = JsonNode.Parse("""{"type":"timing","timing":"round.start"}""");
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"opening-fee","schemaVersion":1,"source":{"kind":"mission","ref":"first"},
                 "mode":"triggered","timing":["mission.start"],"operations":[
                   {"type":"chooseCampaignCreditPayment","amount":25,"prompt":"支付费用吗？",
                    "onDeclined":[{"type":"resource","target":"owner","resourceId":"threat","delta":1}]}]}
                """));
        });
        await game.JoinHero();
        await using var hero = new TableSession(app, game.HeroId);
        var start = await hero.Connect(await game.Open("first"), "运输队", game.Token);
        var ended = await Pick(hero, start, "pay", game.Token);
        var preview = ended.Story!.Result!.RewardPreview!;
        Assert.Equal(50, preview.Sides.P2.Values.Single(v => v.Resource == "credits").Value);
        Assert.Equal(ended.CampaignVersion, preview.CampaignVersion);
        await hero.Apply(new { type = "campaign.settle", campaignVersion = preview.CampaignVersion, sides = preview.Sides }, game.Token);
    }

    [Fact]
    public async Task EndingSyncIncludesSeatBoundAfterMissionEnd()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup();
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await officer.Connect(room, "守卫", game.Token);
        var ended = await officer.Apply(new { type = "story.end", resultId = "done" }, game.Token);
        await using var hero = new TableSession(app, game.HeroId);
        var joined = await hero.Join(room, "运输队", "p2", game.Token);
        var preview = joined.Story!.Result!.RewardPreview!;
        Assert.Equal(ended.CampaignVersion + 1, preview.CampaignVersion);
        await hero.Apply(new { type = "campaign.settle", campaignVersion = preview.CampaignVersion, sides = preview.Sides }, game.Token);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StaleSettlementIsRejectedButReloadRebuildsActivePreview(bool restart)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
            package["scenarios"]![0]!["script"]!["results"]![0]!["rewards"] = JsonNode.Parse("""
                [{"seat":"p1","kind":"value","resource":"influence","name":"增援","amount":1}]
                """));
        await game.JoinHero();
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        await officer.Connect(room, "守卫", game.Token);
        await hero.Connect(room, "运输队", game.Token);
        var ended = await officer.Apply(new { type = "story.end", resultId = "done" }, game.Token);
        var before = ended.Story!.Result!.RewardPreview!;
        game.Version = before.CampaignVersion!.Value;
        await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记影响力", values = new[] { new { resource = "influence", value = 6 } }
        });
        if (restart)
        {
            // 模拟升级前已经留下旧预览的房间，不先用一次提交触发在线刷新。
            await using var restarted = new TactableApp(app.DataPath);
            await using var returning = new TableSession(restarted, game.OfficerId);
            var restored = await returning.Connect(room, "守卫", game.Token);
            await returning.Apply(Confirm(restored), game.Token);
        }
        else
        {
            var rejected = await officer.Do(new
            {
                type = "campaign.settle", requestId = "old-preview", campaignVersion = before.CampaignVersion, sides = before.Sides
            }, game.Token);
            Assert.Equal("campaign_version_conflict", rejected.Code);
            bool Refreshed(TableView view) => view.Story?.Result?.RewardPreview?.CampaignVersion == game.Version;
            var first = await officer.View(Refreshed, game.Token);
            var second = await hero.View(Refreshed, game.Token);
            await hero.Apply(Confirm(second), game.Token);
            Assert.False((await officer.Do(Confirm(first), game.Token)).Ok);
        }
        var saved = await game.Read(game.OfficerHttp);
        Assert.Single(saved["tasks"]!.AsArray());
        Assert.Equal(7, (double)saved["sides"]!["p1"]!["values"]!.AsArray()
            .Single(item => (string?)item!["resource"] == "influence")!["value"]!);

        object Confirm(TableView view)
        {
            var preview = view.Story!.Result!.RewardPreview!;
            Assert.Equal(game.Version, preview.CampaignVersion);
            Assert.Equal(7, preview.Sides.P1.Values.Single(v => v.Resource == "influence").Value);
            return new { type = "campaign.settle", campaignVersion = preview.CampaignVersion, sides = preview.Sides };
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemovingLastFollowUpMakesDeferredRewardsClaimableBeforeEpilogue(bool beforeSettlement)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var book = package["storybooks"]![0]!;
            book["preparation"]!["agenda"]!["cardsPerSet"] = 1;
            book["preparation"]!["agenda"]!["draw"] = 1;
            book["preparation"]!["decks"]![3]!["cardIds"] = new JsonArray("forced-agenda");
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"opening-agenda","schemaVersion":1,"source":{"kind":"mission","ref":"first"},
                 "mode":"triggered","timing":["mission.start"],"operations":[{"type":"drawCampaignAgenda"}]}
                """));
            var step = book["flow"]!["steps"]![0]!.AsObject();
            step.Remove("next");
            step.Remove("preparationAfter");
            step["byResult"] = JsonNode.Parse("""{"done":{"campaignWinner":"p2","epilogue":{"text":"已送达"}}}""");
            var result = package["scenarios"]![0]!["script"]!["results"]![0]!;
            result["mode"] = "auto";
            result["when"] = JsonNode.Parse("""{"type":"timing","timing":"round.status"}""");
            result["rewards"] = JsonNode.Parse("""
                [{"seat":"p2","kind":"item","cardDefId":"reward","chooseHero":true,"mayDefer":true,"name":"工具","amount":1},
                 {"seat":"p2","kind":"value","resource":"xp","chooseHero":true,"mayDefer":true,"name":"经验","amount":2},
                 {"seat":"p2","kind":"value","resource":"credits","mayDefer":true,"name":"点数","amount":25}]
                """);
        });
        await game.JoinHero();
        await using var hero = new TableSession(app, game.HeroId);
        await hero.Connect(await game.Open("first"), "巡查队", game.Token);
        var ended = await hero.Apply(new { type = "round.end" }, game.Token);
        for (var i = 0; i < 3; ++i)
            ended = await Choose(hero, ended, "defer", game.Token);
        Assert.Null(ended.Action.Choice);
        game.Version = ended.CampaignVersion!.Value;
        var id = OwnedId(await game.Read(game.OfficerHttp), "forced-agenda");
        Task Remove() => game.Change(game.OfficerHttp, "adjust", new { reason = "取消调度", removeCardIds = new[] { id } });
        if (beforeSettlement)
            await Remove();
        var settled = await hero.Apply(new { type = "campaign.settle", campaignVersion = game.Version,
            sides = ended.Story!.Result!.RewardPreview!.Sides }, game.Token);
        game.Version = settled.CampaignVersion!.Value;
        if (!beforeSettlement)
            await Remove();

        var waiting = (await game.Read(game.OfficerHttp))["story"]!;
        Assert.Null(waiting["campaignWinner"]);
        Assert.Null(waiting["epilogue"]);
        Assert.Equal("p2", (string?)waiting["waitingFor"]);
        Assert.Null(waiting["choice"]);
        var current = await game.Read(game.HeroHttp);
        var list = await game.HeroHttp.GetFromJsonAsync<JsonArray>("/api/campaigns", game.Token);
        var due = Assert.Single(list!)!;
        Assert.Equal("you", (string?)due["preparationTurn"]);
        Assert.Equal("preparation", (string?)due["phase"]);
        Assert.Equal("claimReward", (string?)due["nextAction"]);
        var other = Assert.Single((await game.OfficerHttp.GetFromJsonAsync<JsonArray>("/api/campaigns", game.Token))!)!;
        Assert.Equal("wait", (string?)other["nextAction"]);
        Assert.Null(other["campaignWinner"]);
        foreach (var recipient in new[] { "scout", "guide" })
        {
            Assert.True((bool)current["preparation"]!["choiceRequired"]!);
            var choice = current["story"]!["choice"]!;
            Assert.DoesNotContain(choice["options"]!.AsArray(), option => (string?)option!["id"] == "defer");
            var body = new { choiceId = (string?)choice["id"], optionId = "hero:" + recipient, version = game.Version };
            using var result = await game.HeroHttp.PostAsJsonAsync(game.Path + "/story/choice", body, game.Token);
            Assert.True(result.IsSuccessStatusCode, await result.Content.ReadAsStringAsync(game.Token));
            current = (await result.Content.ReadFromJsonAsync<JsonObject>(game.Token))!;
            Assert.Equal(++game.Version, (int)current["version"]!);
            using var duplicate = await game.HeroHttp.PostAsJsonAsync(game.Path + "/story/choice", body, game.Token);
            Assert.Equal(System.Net.HttpStatusCode.Conflict, duplicate.StatusCode);
        }
        Assert.Equal("p2", (string?)current["story"]!["campaignWinner"]);
        Assert.NotNull(current["story"]!["epilogue"]);
        var review = Assert.Single((await game.HeroHttp.GetFromJsonAsync<JsonArray>("/api/campaigns", game.Token))!)!;
        Assert.Equal("finished", (string?)review["phase"]);
        Assert.Equal("review", (string?)review["nextAction"]);
        Assert.Null(current["story"]!["choice"]);
        Assert.Equal(2, current["ownedCards"]!.AsArray().Count(card =>
            (string?)card!["cardDefId"] == "reward" && (string?)card["heroId"] == "scout"));
        var values = current["sides"]!["p2"]!["values"]!.AsArray();
        Assert.Equal(100, (double)values.Single(v => (string?)v!["resource"] == "credits")!["value"]!);
        Assert.Equal(4, (double)values.Single(v => (string?)v!["resource"] == "xp"
            && (string?)v["heroId"] == "guide")!["value"]!);
    }

    [Theory]
    [InlineData("secret-agenda", "p1-hand", false)]
    [InlineData("ongoing-agenda", "p1-play", true)]
    [InlineData("side-agenda", null, true)]
    [InlineData("forced-agenda", null, true)]
    public async Task DrawingCampaignAgendaUsesItsKindAndKeepsTheCurrentMissionRoute(
        string cardDefId, string? zoneId, bool isPublic)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(agendaMissions: true, configure: package =>
        {
            package["cards"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"ongoing-agenda","name":"例行巡逻","deck":"议程","side":"p1","preparation":{"agendaKind":"ongoing"}}
                """));
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"opening-agenda","schemaVersion":1,"source":{"kind":"mission","ref":"first"},
                 "mode":"triggered","timing":["mission.start"],
                 "operations":[{"type":"drawCampaignAgenda"},{"type":"drawCampaignAgenda"}]}
                """));
        });
        await SetAgendaPool(app, game.Token, cardDefId);
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        var officerView = await officer.Connect(room, "守卫", game.Token);
        var heroView = await hero.Join(room, "运输队", "p2", game.Token);
        var saved = await game.Read(game.OfficerHttp);
        var ownedId = OwnedId(saved, cardDefId);
        Assert.Equal(isPublic, (await game.Read(game.HeroHttp))["ownedCards"]!.ToJsonString().Contains(ownedId));
        Assert.Equal(isPublic, heroView.Log.Any(entry => entry.Text.Contains("获得议程")));
        if (zoneId is not null)
        {
            var drawn = Assert.Single(Cards(officerView, zoneId), card => card.OwnedCardId == ownedId);
            Assert.Equal(isPublic, drawn.FaceUp);
        }
        Assert.Equal(zoneId is not null && isPublic,
            heroView.Zones.SelectMany(zone => zone.Cards).Any(card => card.OwnedCardId == ownedId));

        await game.Settle(officer);
        var after = await game.Read(game.OfficerHttp);
        var next = (string?)Assert.Single(after["story"]!["next"]!.AsArray());
        Assert.Equal(cardDefId == "forced-agenda" ? "urgent" : "main", next);
        if (cardDefId is "side-agenda" or "forced-agenda")
            Assert.Contains(ownedId, after["story"]!["resolvedAgendaCardIds"]!.ToJsonString());
        if (cardDefId == "forced-agenda")
        {
            game.Version = (int)after["version"]!;
            await using var urgent = new TableSession(app, game.OfficerId);
            await urgent.Connect(await game.Open("urgent"), "守卫", game.Token);
            await game.Settle(urgent);
            var afterUrgent = await game.Read(game.OfficerHttp);
            Assert.Equal("main", (string?)Assert.Single(afterUrgent["story"]!["next"]!.AsArray()));
            Assert.DoesNotContain(ownedId, afterUrgent["ownedCards"]!.ToJsonString());
        }
    }

    [Theory]
    [InlineData("active", false)]
    [InlineData("queue", false)]
    [InlineData("queue", true)]
    public async Task RemovingTheOnlyForcedAgendaRestoresTheUnderlyingRoute(string stage, bool terminal)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var book = package["storybooks"]![0]!;
            book["preparation"]!["agenda"]!["cardsPerSet"] = 1;
            book["preparation"]!["agenda"]!["draw"] = 1;
            book["preparation"]!["decks"]![3]!["cardIds"] = new JsonArray("forced-agenda");
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"opening-agenda","schemaVersion":1,"source":{"kind":"mission","ref":"first"},
                 "mode":"triggered","timing":["mission.start"],"operations":[{"type":"drawCampaignAgenda"}]}
                """));
            if (terminal)
            {
                var step = book["flow"]!["steps"]![0]!.AsObject();
                step.Remove("next");
                step.Remove("preparationAfter");
                step["byResult"] = JsonNode.Parse("""{"done":{"campaignWinner":"p2","epilogue":{"text":"已送达"}}}""");
            }
        });
        await game.JoinHero();
        await using var officer = new TableSession(app, game.OfficerId);
        await officer.Connect(await game.Open("first"), "守卫", game.Token);
        var opened = await game.Read(game.OfficerHttp);
        game.Version = (int)opened["version"]!;
        var id = OwnedId(opened, "forced-agenda");
        if (stage == "queue")
        {
            game.Version = (await game.Settle(officer)).CampaignVersion!.Value;
            Assert.Equal("urgent", (string?)(await game.Read(game.OfficerHttp))["story"]!["next"]![0]);
        }
        await game.Change(game.OfficerHttp, "adjust", new { reason = "取消紧急调度", removeCardIds = new[] { id } });
        if (stage == "active")
            game.Version = (await game.Settle(officer)).CampaignVersion!.Value;
        var after = await game.Read(game.HeroHttp);
        Assert.Null(after["story"]!["forcedQueue"]);
        if (terminal)
        {
            Assert.Equal("p2", (string?)after["story"]!["campaignWinner"]);
            Assert.NotNull(after["story"]!["epilogue"]);
            return;
        }
        Assert.Equal("inProgress", (string?)after["preparation"]!["status"]!["p2"]);
        await game.Change(game.HeroHttp, "finish");
        await game.Change(game.OfficerHttp, "finish");
        await game.Open("next");
    }

    [Fact]
    public async Task DrawingCampaignAgendaRestoresTheTopCardOnUndo()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            package["cards"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"dispatch-token","name":"调度凭条","deck":"奖励","cost":0,"side":"p1"}
                """));
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"later-agenda","schemaVersion":1,"source":{"kind":"card","ref":"dispatch-token"},
                 "mode":"triggered","timing":["round.end"],"conditions":{"type":"round","round":1},
                 "operations":[{"type":"drawCampaignAgenda"}]}
                """));
        });
        await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记奖励牌",
            addCards = new[] { new { cardDefId = "dispatch-token" } }
        });
        await SetAgendaPool(app, game.Token, "secret-agenda", "side-agenda");
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        await officer.Connect(room, "守卫", game.Token);
        await hero.Join(room, "运输队", "p2", game.Token);
        await hero.Apply(new { type = "round.end" }, game.Token);
        var drawn = await officer.Apply(new { type = "round.statusDone" }, game.Token);
        Assert.Equal("secret-agenda", Assert.Single(Cards(drawn, "p1-hand")).DefId);
        var undone = await officer.Apply(new { type = "undo" }, game.Token);
        Assert.Empty(Cards(undone, "p1-hand"));
        var saved = await game.Read(game.OfficerHttp);
        Assert.DoesNotContain("secret-agenda", saved["ownedCards"]!.ToJsonString());
        var redrawn = await officer.Apply(new { type = "round.statusDone" }, game.Token);
        Assert.Equal("secret-agenda", Assert.Single(Cards(redrawn, "p1-hand")).DefId);
    }

    private static async Task SetAgendaPool(TactableApp app, CancellationToken token, params string[] cardDefIds)
    {
        await using var connection = new SqliteConnection($"Data Source={Path.Combine(app.DataPath, "tactable.db")}");
        await connection.OpenAsync(token);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE campaigns SET document = json_set(document, '$.preparation.agendaPool', json($cards))
            """;
        command.Parameters.AddWithValue("$cards", JsonSerializer.Serialize(cardDefIds));
        Assert.Equal(1, await command.ExecuteNonQueryAsync(token));
    }

    [Theory]
    [InlineData("card")]
    [InlineData("campaignHero")]
    public async Task AgendaChoiceCanFollowTheSameHeroIntoANewRoom(string remember)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(agendaMissions: true, configure: package =>
        {
            package["cards"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"assignment","name":"任务分配","deck":"议程","side":"p1","preparation":{"agendaKind":"ongoing"}}
                """));
            package["effects"]!.AsArray().Add(JsonNode.Parse($$$"""
                {"id":"assign","schemaVersion":1,"source":{"kind":"card","ref":"assignment"},
                 "mode":"triggered","timing":["mission.start"],"operations":[
                   {"type":"choose","choiceId":"recipient","source":{"kind":"playerChoice","seat":"p2","objectKind":"hero"},
                    "required":true,"remember":"{{{remember}}}","prompt":"选择英雄"},
                   {"type":"card.move","card":"source.card","destinationHero":{"kind":"context","selector":"choice.recipient"}}]}
                """));
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"assigned-limit","schemaVersion":1,"source":{"kind":"card","ref":"assignment"},
                 "mode":"triggered","timing":["activation.start"],
                 "conditions":{"type":"compare","ref":"source.cardChoice.recipient","operator":"eq","value":{"ref":"activation.figure"}},
                 "operations":[{"type":"limitActivationActions","actions":1}]}
                """));
        });
        var adjusted = await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记议程", addCards = new[] { new { cardDefId = "assignment" } }
        });
        var ownedId = OwnedId(adjusted, "assignment");
        await game.JoinHero();
        await using var officer = new TableSession(app, game.OfficerId);
        var start = await officer.Connect(await game.Open("first"), "守卫", game.Token);
        var figureId = Assert.Single(start.Groups, group => group.UnitDefId == "p2-unit-3").FigureIds.Single();
        var assigned = await Pick(officer, start, figureId, game.Token);
        Assert.Contains(Cards(assigned, "p2-hero-scout"), card => card.OwnedCardId == ownedId);
        game.Version = (await game.Settle(officer)).CampaignVersion!.Value;
        await game.Change(game.HeroHttp, "finish");
        await game.Change(game.OfficerHttp, "finish");

        await using var next = new TableSession(app, game.OfficerId);
        var secondRoom = await game.Open("main");
        var second = await next.Connect(secondRoom, "守卫", game.Token);
        var newId = Assert.Single(second.Groups, group => group.UnitDefId == "p2-unit-3").FigureIds.Single();
        Assert.NotEqual(figureId, newId);
        if (remember == "card")
            Assert.Contains(second.Action.Choice!.Options!, option => option.Id == newId);
        else
        {
            Assert.Null(second.Action.Choice);
            Assert.Contains(Cards(second, "p2-hero-scout"), card => card.OwnedCardId == ownedId);
            await using var hero = new TableSession(app, game.HeroId);
            await hero.Connect(secondRoom, "运输队", game.Token);
            var groupId = second.Groups.Single(group => group.FigureIds.Contains(newId)).Id;
            var activated = await hero.Apply(new { type = "activation.start", groupId }, game.Token);
            Assert.Equal(1, activated.Action.BaseActions);
        }
    }

    [Fact]
    public async Task OngoingAgendaAddsAnOpenGroupAfterMissionSetup()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            package["cards"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"support-agenda","name":"支援名额","deck":"议程","side":"p1","preparation":{"agendaKind":"ongoing"}}
                """));
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"dispatch-support","schemaVersion":1,"source":{"kind":"card","ref":"support-agenda"},
                 "mode":"triggered","timing":["mission.start"],
                 "operations":[{"type":"addOpenDeploymentGroup","prompt":"加入支援组","unitDefIds":["p1-unit-2"]}]}
                """));
        });
        await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记已购议程", addCards = new[] { new { cardDefId = "support-agenda" } }
        });
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        var opening = await officer.Connect(room, "守卫", game.Token);
        Assert.Null(opening.Action.Choice);
        Assert.Contains(Cards(opening, "p1-play"), card => card.DefId == "support-agenda" && card.FaceUp);
        var group = Assert.Single(opening.Groups, item => item.Owner == "p1" && item.UnitDefId == "p1-unit-2");
        Assert.All(opening.Figures.Where(figure => figure.GroupId == group.Id), figure => Assert.Null(figure.X));

        await using var hero = new TableSession(app, game.HeroId);
        var heroView = await hero.Join(room, "运输队", "p2", game.Token);
        Assert.DoesNotContain(heroView.Groups, item => item.Id == group.Id);
    }

    [Fact]
    public async Task OpeningHeroBonusesStayVisibleWhileOfficerChoosesAfterAllyPlacement()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var units = package["units"]!.AsArray().ToDictionary(u => (string)u!["id"]!, u => u!);
            foreach (var id in new[] { "p2-unit-1", "p2-unit-3" })
            {
                units[id]["figures"] = 1;
                units[id]["health"] = id == "p2-unit-1" ? 10 : 12;
                units[id]["strain"] = 4;
                units[id]["speed"] = 4;
            }
            units["p2-unit-2"]["figures"] = 1;
            var cards = package["cards"]!.AsArray();
            cards.Single(c => (string?)c!["id"] == "reward")!["preparation"] = JsonNode.Parse(
                """{"heroMods":{"health":10,"activation":"extra"}}""");
            cards.Add(JsonNode.Parse("""
                {"id":"ally-pass","name":"巡查通行证","deck":"奖励","side":"p2",
                 "preparation":{"deploymentOnly":true,"allyUnitDefId":"p2-unit-2"}}
                """));
            var effects = package["effects"]!.AsArray();
            effects.Add(JsonNode.Parse("""
                {"id":"dispatch","schemaVersion":1,"source":{"kind":"card","ref":"secret-agenda","secretAgenda":true},
                 "mode":"triggered","timing":["mission.start"],"operations":[
                   {"type":"addOpenDeploymentGroup","prompt":"选择巡逻组","unitDefIds":["p1-unit-2","p1-unit-3"]}]}
                """));
            effects.Add(JsonNode.Parse("""
                {"id":"finish-dispatch","schemaVersion":1,"source":{"kind":"card","ref":"secret-agenda"},
                 "mode":"triggered","timing":["mission.end"],"operations":[{"type":"finishAgenda","action":"choose"}]}
                """));
            effects.Add(JsonNode.Parse("""
                {"id":"opening-bonus","schemaVersion":1,"source":{"kind":"card","ref":"reward"},
                 "mode":"passive","timing":["mission.start"],"operations":[
                   {"type":"modifyStat","stat":"health","delta":10,"target":{"kind":"self"},"duration":{"type":"task"}},
                   {"type":"modifyStat","stat":"speed","delta":1,"target":{"kind":"self"},"duration":{"type":"task"}},
                   {"type":"modifyStat","stat":"strain","delta":2,"target":{"kind":"self"},"duration":{"type":"task"}},
                   {"type":"extraActivation","action":"grant","target":{"kind":"self"}}]}
                """));
        });
        await game.JoinHero();
        await game.Change(game.HeroHttp, "adjust", new
        {
            reason = "补记已获盟友", addCards = new[] { new { cardDefId = "ally-pass" } }
        });
        await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记已购议程", addCards = new[] { new { cardDefId = "secret-agenda" } }
        });
        var room = await game.Open("first");
        await using var hero = new TableSession(app, game.HeroId);
        var opening = await hero.Connect(room, "运输队", game.Token);
        var placing = await Pick(hero, opening, "unit:p2-unit-2", game.Token);
        Check(placing);
        Check(await Pick(hero, placing, placing.Action.Choice!.Options![0].Id, game.Token));
        await using var officer = new TableSession(app, game.OfficerId);
        var offer = await officer.Connect(room, "守卫", game.Token);
        Check(offer);
        var choosing = await Pick(officer, offer, "play", game.Token);
        Check(choosing);
        Check(await hero.View(v => v.Seq == choosing.Seq, game.Token));
        Check(await Pick(officer, choosing, "p1-unit-2", game.Token));

        static void Check(TableView view)
        {
            foreach (var id in new[] { "p2-unit-1", "p2-unit-3" })
            {
                var hero = Assert.Single(view.Figures, f => f.UnitDefId == id);
                Assert.Equal(id == "p2-unit-1" ? 20 : 22, hero.Health);
                Assert.Equal(0, hero.Damage);
                Assert.Equal(5, hero.Speed);
                Assert.Equal(6, hero.Endurance);
                Assert.Equal(2, view.Groups.Single(g => g.Id == hero.GroupId).ActivationTokens);
            }
        }
    }

    [Theory]
    [InlineData(false, 3)]
    [InlineData(true, 3)]
    [InlineData(true, 2)]
    public async Task SecretAgendaFirstDeploymentDiscountFollowsItsScopeAndSurvivesUndo(bool share, int cost)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var effect = JsonNode.Parse("""
                {"id":"scout-dispatch","schemaVersion":1,"source":{"kind":"card","ref":"secret-agenda","secretAgenda":true},
                 "mode":"triggered","timing":["mission.start"],"operations":[
                   {"type":"addOpenDeploymentGroup","prompt":"选择巡逻组","unitDefIds":["p1-unit-2","p1-unit-3"],
                    "firstDeployDiscount":2}]}
                """)!;
            if (share)
            {
                effect["operations"]![0]!["shareFirstDeployDiscount"] = true;
                package["effects"]!.AsArray().Add(JsonNode.Parse("""
                    {"id":"select-patrol-roster","schemaVersion":1,"source":{"kind":"mission","ref":"first"},
                     "mode":"triggered","timing":["mission.start"],"operations":[
                       {"type":"selectOpenDeploymentGroups","prompt":"选择自选组","unitDefIds":["p1-unit-3"],"count":1}]}
                    """));
                effect["operations"]![0]!["maxCopies"] = 2;
                var reserveUnit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p1-unit-3")!;
                reserveUnit["unique"] = false;
                reserveUnit["cost"] = cost;
                reserveUnit["figures"] = 1;
            }
            package["effects"]!.AsArray().Add(effect);
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"scout-dispatch-finish","schemaVersion":1,"source":{"kind":"card","ref":"secret-agenda"},
                 "mode":"triggered","timing":["mission.end"],"operations":[{"type":"finishAgenda","action":"choose"}]}
                """));
            var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p1-unit-2")!;
            unit["cost"] = 3;
            unit["unique"] = false;
            unit["figures"] = 1;
            package["scenarios"]![0]!["script"]!["setup"]!["actions"] = JsonNode.Parse("""
                [{"type":"tracker.set","id":"threat","value":12},{"type":"deploy.openWindow"}]
                """);
        });
        var adjusted = await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记已购议程", addCards = new[] { new { cardDefId = "secret-agenda" } }
        });
        var cardId = OwnedId(adjusted, "secret-agenda");
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        var opening = await officer.Connect(room, "守卫", game.Token);
        if (share)
            opening = await Pick(officer, opening, "unit:p1-unit-3", game.Token);
        var choosing = await Pick(officer, opening, "play", game.Token);
        Assert.Equal(["p1-unit-2", "p1-unit-3"], choosing.Action.Choice!.Options!.Select(option => option.Id));
        var added = await Pick(officer, choosing, "p1-unit-2", game.Token);
        var discounted = Assert.Single(added.Groups, group => group.UnitDefId == "p1-unit-2");
        Assert.Contains(Cards(added, "p1-play"), card => card.OwnedCardId == cardId && card.FaceUp);

        var staged = share ? added
            : await officer.Apply(new { type = "group.create", owner = "p1", unitDefId = "p1-unit-2" }, game.Token);
        var other = Assert.Single(staged.Groups, group => group.UnitDefId == (share ? "p1-unit-3" : "p1-unit-2")
            && group.Id != discounted.Id);
        if (share)
            Assert.Contains(opening.Groups, group => group.Id == other.Id);
        var quote = Assert.Single(staged.StatusDeployment!.Candidates, item => item.GroupId == other.Id && item.Kind == "deploy");
        Assert.Equal(cost, quote.BaseCost);
        Assert.False(quote.CostPending);
        var expected = share ? cost - 2 : cost;
        Assert.Equal(expected, quote.ActualCost);
        Assert.Equal(0, quote.Shortfall);
        var normal = await officer.Apply(new { type = "status.deploy", groupId = other.Id }, game.Token);
        Assert.Equal(Threat(staged) - expected, Threat(normal));
        if (share)
        {
            var restored = await officer.Apply(new { type = "undo" }, game.Token);
            Assert.Equal(Threat(staged), Threat(restored));
            normal = await officer.Apply(new { type = "status.deploy", groupId = other.Id }, game.Token);
            Assert.Equal(Threat(staged) - expected, Threat(normal));
        }

        var first = await officer.Apply(new { type = "status.deploy", groupId = discounted.Id }, game.Token);
        var remainingCost = share ? 3 : 1;
        Assert.Equal(Threat(normal) - remainingCost, Threat(first));
        var undone = await officer.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(Threat(normal), Threat(undone));
        var retried = await officer.Apply(new { type = "status.deploy", groupId = discounted.Id }, game.Token);
        Assert.Equal(Threat(normal) - remainingCost, Threat(retried));

        Assert.Contains(Cards(retried, "p1-play"), card => card.OwnedCardId == cardId && card.FaceUp);
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public async Task RequiredOpeningAllyOnlyLoansWhenNoneOwnedAndSplitsCost(bool owned, bool disabled, bool split)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var scenario = package["scenarios"]!.AsArray().Single(item => (string?)item!["id"] == "supplies")!;
            scenario["script"]!["openingAlly"] = JsonNode.Parse(disabled ? """{"disabled":true}""" : """
                {"requiredUnitDefIds":["p2-unit-2","p2-unit-4"],"loanIfUnowned":true,"splitCost":true,"storybookId":"depot"}
                """);
            if (!disabled && !split)
            {
                var ally = scenario["script"]!["openingAlly"]!.AsObject();
                ally.Remove("storybookId");
                ally["splitCostStorybookId"] = "other";
                var other = package["storybooks"]![0]!.DeepClone();
                other["id"] = "other";
                package["storybooks"]!.AsArray().Add(other);
            }
            package["cards"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"scout-pass","name":"巡查许可","deck":"部署","side":"p2",
                 "preparation":{"deploymentOnly":true,"allyUnitDefId":"p2-unit-2"}}
                """));
            var unit = package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p2-unit-2")!;
            unit["cost"] = 5;
            unit["cardId"] = "scout-pass";
        });
        await game.JoinHero();
        if (owned)
            await game.Change(game.HeroHttp, "adjust", new
            {
                reason = "补记巡查许可", addCards = new[] { new { cardDefId = "scout-pass" } }
            });
        var room = await game.Open("first");
        await using var hero = new TableSession(app, game.HeroId);
        await using var officer = new TableSession(app, game.OfficerId);
        var table = await hero.Connect(room, "运输队", game.Token);
        if (disabled)
        {
            Assert.Null(table.Action.Choice);
            return;
        }
        string[] expected = owned ? ["unit:p2-unit-2"] : ["unit:p2-unit-2", "unit:p2-unit-4"];
        Assert.Equal(expected, table.Action.Choice!.Options!.Select(o => o.Id));
        table = await Pick(hero, table, expected[0], game.Token);
        while (table.Action.Choice is { Kind: "story.placeCell" } cell)
            table = await Pick(hero, table, cell.Options![0].Id, game.Token);
        Assert.Equal(split ? 3 : 5, Threat(table));
        await officer.Connect(room, "守卫", game.Token);
        await officer.Apply(new { type = "status.deployDone" }, game.Token);
        await hero.Apply(new { type = "tracker.set", trackerId = "threat-level", value = 1 }, game.Token);
        var status = await hero.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal(6, Threat(status));
    }

    [Fact]
    public async Task SettledAllyIsExcludedFromNextUnusedSelection()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            package["storybooks"]![0]!["flow"]!["steps"]![0]!.AsObject().Remove("preparationAfter");
            package["scenarios"]![0]!["script"]!["openingAlly"] = JsonNode.Parse("""
                {"requiredUnitDefIds":["p2-unit-2","p2-unit-4"],"loanIfUnowned":true,"unusedOnly":true}
                """);
        });
        await game.JoinHero();
        var room = await game.Open("first");
        await using var hero = new TableSession(app, game.HeroId);
        await using var officer = new TableSession(app, game.OfficerId);
        var table = await hero.Connect(room, "运输队", game.Token);
        table = await Pick(hero, table, "unit:p2-unit-2", game.Token);
        while (table.Action.Choice is { Kind: "story.placeCell" } cell)
            table = await Pick(hero, table, cell.Options![0].Id, game.Token);
        await officer.Connect(room, "守卫", game.Token);
        await officer.Apply(new { type = "status.deployDone" }, game.Token);
        game.Version = (await game.Settle(officer)).CampaignVersion!.Value;
        var saved = await game.Read(game.HeroHttp);
        Assert.Equal("p2-unit-2", (string?)saved["tasks"]![0]!["openingAllyUnitDefId"]);
        await using var next = new TableSession(app, game.HeroId);
        var opening = await next.Connect(await game.Open("next"), "运输队", game.Token);
        Assert.Equal("unit:p2-unit-4", Assert.Single(opening.Action.Choice!.Options!).Id);
    }

    [Theory]
    [InlineData("p2-unit-2", "p2-unit-4")]
    [InlineData("p2-unit-4", "p2-unit-2")]
    [InlineData("both", null)]
    public async Task OpeningAllyAppliesMissionExclusionsToEachAwardVariant(string excluded, string? allowed)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            package["cards"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"scout-pass","name":"巡查许可","deck":"奖励","side":"p2",
                 "preparation":{"deploymentOnly":true,"allyUnitDefId":"p2-unit-2","allyEliteUnitDefId":"p2-unit-4"}}
                """));
            var scenario = package["scenarios"]!.AsArray().Single(item => (string?)item!["id"] == "supplies")!;
            scenario["script"]!["rosterExclusions"] = new JsonObject
            {
                ["p2"] = excluded == "both" ? new JsonArray("p2-unit-2", "p2-unit-4") : new JsonArray(excluded)
            };
        });
        await game.JoinHero();
        // 两次奖励同时解锁普通和精英，剧本按单位编号分别限制。
        for (var i = 0; i < 2; i++)
            await game.Change(game.HeroHttp, "adjust", new
            {
                reason = "补记巡查许可", addCards = new[] { new { cardDefId = "scout-pass" } }
            });

        var room = await game.Open("first");
        await using var hero = new TableSession(app, game.HeroId);
        var opening = await hero.Connect(room, "运输队", game.Token);
        if (allowed is null)
        {
            Assert.Null(opening.Action.Choice);
            Assert.DoesNotContain(opening.Groups, group => group.UnitDefId is "p2-unit-2" or "p2-unit-4");
            return;
        }
        Assert.Equal("story.openingAlly", opening.Action.Choice!.Kind);
        Assert.Contains("费用会加到对方威胁上", opening.Action.Choice.Prompt);
        Assert.Equal(["unit:" + allowed, "skip"], opening.Action.Choice.Options!.Select(option => option.Id));
        var selected = await Pick(hero, opening, "unit:" + allowed, game.Token);
        while (selected.Action.Choice is { Kind: "story.placeCell" } placement)
            selected = await Pick(hero, selected, placement.Options![0].Id, game.Token);
        Assert.DoesNotContain(selected.Groups, group => group.UnitDefId == excluded);
        var ally = Assert.Single(selected.Groups, group => group.UnitDefId == allowed);
        Assert.All(ally.FigureIds, id => Assert.NotNull(selected.Figures.Single(figure => figure.Id == id).X));
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(false, 3)]
    [InlineData(true, 2)]
    public async Task OpeningAllyPlacesTheWholeGroupBeforeAddingThreatAndCanBeUndoneAfterRestart(bool secondAward, int size)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p2-unit-2")!["figures"] = size;
            package["cards"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"survey-crew-clearance","name":"测绘队通行证","deck":"奖励","side":"p2",
                 "preparation":{"deploymentOnly":true,"allyUnitDefId":"p2-unit-2","allyEliteUnitDefId":"p2-unit-4"}}
                """));
            package["cards"]!.AsArray().Add(JsonNode.Parse(
                """{"id":"supply-grant","name":"运输补贴","deck":"奖励","side":"p2"}"""));
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"opening-discount","schemaVersion":1,"source":{"kind":"card","ref":"supply-grant"},
                 "mode":"triggered","timing":["deploy.cost"],
                 "conditions":{"type":"compare","ref":"deploy.seat","operator":"eq","value":"p2"},
                 "operations":[{"type":"modifyCost","costKind":"deploy","delta":-4,"limit":4,
                                "target":{"kind":"playerChoice","selector":"deploy.figure"}}]}
                """));
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"opening-threat","schemaVersion":1,"source":{"kind":"mission","ref":"first"},
                 "mode":"triggered","timing":["round.start"],
                 "operations":[{"type":"resource","target":"p1","resourceId":"threat","delta":1}]}
                """));
        });
        await game.JoinHero();
        var adjusted = await game.Change(game.HeroHttp, "adjust", new
        {
            reason = "补记已获盟友",
            addCards = new[] { new { cardDefId = "survey-crew-clearance" }, new { cardDefId = "supply-grant" } }
        });
        var award = OwnedId(adjusted, "survey-crew-clearance");
        if (secondAward)
            await game.Change(game.HeroHttp, "adjust", new
            {
                reason = "补记第二次获得盟友",
                addCards = new[] { new { cardDefId = "survey-crew-clearance" } }
            });
        var room = await game.Open("first");
        string groupId;
        string choiceId;
        await using (var hero = new TableSession(app, game.HeroId))
        {
            var opening = await hero.Connect(room, "运输队", game.Token);
            string[] expected = secondAward ? ["unit:p2-unit-2", "unit:p2-unit-4", "skip"] : ["unit:p2-unit-2", "skip"];
            Assert.Equal(expected, opening.Action.Choice!.Options!.Select(option => option.Id));
            Assert.DoesNotContain(Cards(opening, "p2-play"), card => card.OwnedCardId == award);
            if (secondAward)
            {
                var skipped = await Pick(hero, opening, "skip", game.Token);
                Assert.Null(skipped.Action.Choice);
                Assert.Null(skipped.Action.DeploymentWindowSeat);
                Assert.DoesNotContain(skipped.Groups, group => group.UnitDefId is "p2-unit-2" or "p2-unit-4");
                Assert.Equal(1, Threat(skipped));
                return;
            }
            var pending = await Pick(hero, opening, "unit:p2-unit-2", game.Token);
            var group = Assert.Single(pending.Groups, item => item.UnitDefId == "p2-unit-2");
            groupId = group.Id;
            Assert.Equal("story.placeCell", pending.Action.Choice!.Kind);
            // 最后一格确认后就会结算费用，在此之前核对撤销范围。
            for (var i = 1; i < size; i++)
                pending = await Pick(hero, pending, pending.Action.Choice!.Options![0].Id, game.Token);
            Assert.Equal("story.placeCell", pending.Action.Choice!.Kind);
            choiceId = pending.Action.Choice.Id!;
            Assert.Equal(0, Threat(pending));
            Assert.All(pending.Figures.Where(figure => figure.GroupId == groupId), figure => Assert.Null(figure.X));
            await using var other = new TableSession(app, game.OfficerId);
            await other.Connect(room, "守卫", game.Token);
            Assert.Equal("requested", (await hero.Do(new { type = "undo" }, game.Token)).UndoStatus);
            var request = (await other.View(v => v.UndoRequest != null, game.Token)).UndoRequest!;
            Assert.Equal($"回到第 {request.Seq} 步之前，已为{group.Label}选好 {size - 1} 枚棋子的落点，撤销后重新选盟友", request.Summary);
            Assert.Equal(request, (await hero.View(v => v.UndoRequest != null, game.Token)).UndoRequest);
            if (size == 3)
            {
                var accepted = await other.Apply(new { type = "undo.answer", undoRequestId = request.RequestId, accept = true }, game.Token);
                var reset = await hero.View(v => v.Seq == accepted.Seq, game.Token);
                Assert.Equal("story.openingAlly", reset.Action.Choice!.Kind);
                Assert.DoesNotContain(reset.Groups, item => item.Id == groupId);
                Assert.Equal(0, Threat(reset));
                return;
            }
            Assert.True((await hero.Do(new { type = "undo.cancel", undoRequestId = request.RequestId }, game.Token)).Ok);
        }

        await using var restarted = new TactableApp(app.DataPath);
        await using var restored = new TableSession(restarted, game.HeroId);
        await using var officer = new TableSession(restarted, game.OfficerId);
        var resumed = await restored.Connect(room, "运输队", game.Token);
        Assert.Equal(choiceId, resumed.Action.Choice!.Id);
        var deployed = await Pick(restored, resumed, resumed.Action.Choice.Options![0].Id, game.Token);
        Assert.Null(deployed.Action.Choice);
        Assert.Equal(2, Threat(deployed));
        Assert.Equal("p1", deployed.Action.DeploymentWindowSeat);
        Assert.Equal(2, deployed.Figures.Where(figure => figure.GroupId == groupId)
            .Select(figure => (figure.X!.Value, figure.Y!.Value)).Distinct().Count());
        var undone = await restored.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(0, Threat(undone));
        Assert.DoesNotContain(undone.Groups, item => item.Id == groupId);
        Assert.Equal("story.openingAlly", undone.Action.Choice!.Kind);
        var selectedAgain = await Pick(restored, undone, "unit:p2-unit-2", game.Token);
        Assert.Equal(deployed.UndoTarget!.BatchId, selectedAgain.UndoTarget!.BatchId);
        Assert.NotEqual(deployed.UndoTarget.Id, selectedAgain.UndoTarget.Id);
        var staleUndo = await restored.Do(new
        {
            type = "undo", undoTargetId = deployed.UndoTarget.Id, seq = selectedAgain.Seq
        }, game.Token);
        Assert.Equal("staleUndoTarget", staleUndo.Code);
        while (selectedAgain.Action.Choice is { } choice)
            selectedAgain = await Pick(restored, selectedAgain, choice.Options![0].Id, game.Token);
        await officer.Connect(room, "守卫", game.Token);
        var closed = await officer.Apply(new { type = "status.deployDone" }, game.Token);
        Assert.Equal(3, Threat(closed));
        Assert.Null(closed.Action.DeploymentWindowSeat);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeploymentRewardIsConsumedOnlyWhenItsCostModifierIsUsed(bool useReward)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            package["cards"]!.AsArray().Add(JsonNode.Parse(
                """{"id":"dispatch-slip","name":"调度凭条","deck":"奖励","side":"p1"}"""));
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"dispatch-discount","schemaVersion":1,"source":{"kind":"card","ref":"dispatch-slip"},
                 "mode":"triggered","timing":["deploy.cost"],
                 "conditions":{"type":"compare","ref":"deploy.unitDefId","operator":"eq","value":"p1-unit-1"},
                 "operations":[
                   {"type":"choose","choiceId":"discount","source":[{"id":"use","label":"使用调度凭条"},{"id":"skip","label":"保留"}],
                    "required":true,"prompt":"是否使用调度凭条？"},
                   {"type":"if","condition":{"type":"compare","ref":"choice.discount","operator":"eq","value":"use"},
                    "then":[{"type":"modifyCost","costKind":"deploy","delta":-4,"limit":4,
                             "target":{"kind":"context","selector":"deploy.figure"}}]}]}
                """));
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"dispatch-settle","schemaVersion":1,"source":{"kind":"card","ref":"dispatch-slip"},
                 "mode":"triggered","timing":["deploy.after"],
                 "conditions":{"type":"all","all":[
                   {"type":"compare","ref":"deploy.unitDefId","operator":"eq","value":"p1-unit-1"},
                   {"type":"compare","ref":"source.card","operator":"in","value":{"ref":"deploy.costCards"}}
                 ]},
                 "operations":[
                   {"type":"consumeCampaignReward"},
                   {"type":"forEachTarget","limit":8,"target":{"kind":"context","selector":"deploy.figures"},
                    "operations":[{"type":"applyCondition","conditionId":"stun"}]}]}
                """));
            package["units"]![0]!["notes"] = "patrol";
            package["units"]![1]!["notes"] = "patrol";
            package["units"]![1]!["cost"] = 3;
            package["scenarios"]![0]!["script"]!["setup"]!["actions"] = JsonNode.Parse("""
                [{"type":"tracker.set","id":"threat","value":8},{"type":"deploy.openWindow"}]
                """);
            package["conditions"] = JsonNode.Parse("""[{"id":"stun","name":"迟滞"}]""");
        });
        var adjusted = await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记奖励牌",
            addCards = new[] { new { cardDefId = "dispatch-slip" } }
        });
        var cardId = OwnedId(adjusted, "dispatch-slip");
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        var ready = await officer.Connect(room, "守卫", game.Token);
        await officer.Apply(new { type = "group.create", owner = "p1", unitDefId = "p1-unit-1" }, game.Token);
        var staged = await officer.Apply(new { type = "group.create", owner = "p1", unitDefId = "p1-unit-2" }, game.Token);
        var groupId = staged.Groups.Single(group => group.UnitDefId == "p1-unit-1").Id;
        var pending = await officer.Apply(new { type = "status.deploy", groupId }, game.Token);
        Assert.Equal(Threat(ready), Threat(pending));
        Assert.Contains(Cards(pending, "p1-play"), card => card.OwnedCardId == cardId);
        var deployed = await Pick(officer, pending, useReward ? "use" : "skip", game.Token);
        Assert.Equal(Threat(ready) - (useReward ? 1 : 5), Threat(deployed));
        Assert.Equal(!useReward, Cards(deployed, "p1-play").Any(card => card.OwnedCardId == cardId));
        Assert.All(deployed.Figures.Where(figure => figure.GroupId == groupId), figure =>
            Assert.Equal(useReward, figure.Conditions.Contains("stun")));
        var campaign = await game.Read(game.OfficerHttp);
        Assert.Equal(!useReward, campaign["ownedCards"]!.AsArray().Any(card => (string?)card!["id"] == cardId));
        var undone = await officer.Apply(new { type = "undo" }, game.Token);
        Assert.Contains(Cards(undone, "p1-play"), card => card.OwnedCardId == cardId);
        Assert.Equal(cardId, OwnedId(await game.Read(game.OfficerHttp), "dispatch-slip"));

        var otherGroupId = staged.Groups.Single(group => group.UnitDefId == "p1-unit-2").Id;
        var otherDeployment = await officer.Apply(new { type = "status.deploy", groupId = otherGroupId }, game.Token);
        Assert.Null(otherDeployment.Action.Choice);
        Assert.Equal(Threat(ready) - 3, Threat(otherDeployment));
        Assert.Contains(Cards(otherDeployment, "p1-play"), card => card.OwnedCardId == cardId);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task ExtraAllySpendsOnlyItsRewardAndPreservesOrdinaryDeployment(bool regular, bool useReward)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var cards = package["cards"]!.AsArray();
            cards.Add(JsonNode.Parse("""
                {"id":"escort","name":"随行队","deck":"奖励","side":"p2",
                 "preparation":{"deploymentOnly":true,"allyUnitDefId":"p2-unit-2"}}
                """));
            cards.Add(JsonNode.Parse("""
                {"id":"pass","name":"通行证","deck":"奖励","side":"p2",
                 "preparation":{"extraAllyUnitDefIds":["p2-unit-2","p2-unit-4"]}}
                """));
            var unit = package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p2-unit-2")!;
            unit["unique"] = true;
            unit["figures"] = 1;
            unit["cost"] = 5;
        });
        await game.JoinHero();
        await game.Change(game.HeroHttp, "adjust", new
        {
            reason = "补记已获援军", addCards = new[] { new { cardDefId = "escort" }, new { cardDefId = "pass" } }
        });
        var room = await game.Open("first");
        await using var hero = new TableSession(app, game.HeroId);
        var table = await hero.Connect(room, "运输队", game.Token);
        table = await Pick(hero, table, regular ? "unit:p2-unit-2" : "skip", game.Token);
        while (table.Action.Choice is { Kind: "story.placeCell" } cell)
            table = await Pick(hero, table, cell.Options![0].Id, game.Token);
        Assert.Equal("story.openingAlly", table.Action.Choice?.Kind);
        Assert.Equal(!regular, table.Action.Choice!.Options!.Any(o => o.Id == "unit:p2-unit-2"));
        table = await Pick(hero, table, useReward ? "unit:p2-unit-4" : "skip", game.Token);
        while (table.Action.Choice is { Kind: "story.placeCell" } extra)
            table = await Pick(hero, table, extra.Options![0].Id, game.Token);
        Assert.Null(table.Action.Choice);
        Assert.Equal(regular ? 5 : 0, Threat(table));
        Assert.Equal(regular, table.Figures.Any(f => f.UnitDefId == "p2-unit-2" && f.X != null));
        Assert.Equal(useReward, table.Figures.Any(f => f.UnitDefId == "p2-unit-4" && f.X != null));
        var owned = (await game.Read(game.HeroHttp))["ownedCards"]!.AsArray();
        Assert.Equal(!useReward, owned.Any(c => (string?)c!["cardDefId"] == "pass"));
        Assert.Contains(owned, c => (string?)c!["cardDefId"] == "escort");
        Assert.Equal(regular ? "p1" : null, table.Action.DeploymentWindowSeat);
        if (useReward)
        {
            var undone = await hero.Apply(new { type = "undo" }, game.Token);
            Assert.Equal("story.openingAlly", undone.Action.Choice?.Kind);
            Assert.DoesNotContain(undone.Groups, g => g.UnitDefId == "p2-unit-4");
            Assert.Equal(regular ? 5 : 0, Threat(undone));
            Assert.Contains((await game.Read(game.HeroHttp))["ownedCards"]!.AsArray(),
                c => (string?)c!["cardDefId"] == "pass");
        }
    }

    private static Task<TableView> Pick(TableSession session, TableView view, string optionId, CancellationToken token) =>
        session.Apply(new { type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId,
            view.Seq, requestId = Guid.NewGuid() }, token);

    private static int Threat(TableView view) => view.Trackers.Single(tracker => tracker.Id == "threat").Value;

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
        Assert.Single(consumed.Log.SelectMany(l => l.Changes ?? []), c => c.Kind == "cardMove"
            && c.FromZoneId == "p1-play" && c.ToZoneId == "removed" && c.CardId == "supply-token");
        Assert.DoesNotContain((await game.Read(game.HeroHttp))["ownedCards"]!.AsArray(),
            card => (string?)card!["id"] == cardId);

        var restored = await officer.Apply(new { type = "undo" }, game.Token);
        Assert.Contains(Cards(restored, "p1-play"), card => card.OwnedCardId == cardId);
        Assert.Equal(cardId, OwnedId(await game.Read(game.HeroHttp), "supply-token"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SecretAgendaRemembersTheSelectedHeroForAttacksAndDiscard(bool woundHero)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var units = package["units"]!.AsArray();
            units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!["figures"] = 1;
            var scout = units.Single(unit => (string?)unit!["id"] == "p2-unit-3")!;
            scout["health"] = 12;
            scout["wounded"] = JsonNode.Parse("""{"speed":3,"health":12}""");
            var guard = units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
            guard["figures"] = 1;
            guard["attack"]!["dice"] = JsonNode.Parse("""["aim"]""");
            guard["surges"] = new JsonArray();
            var aim = package["dice"]!.AsArray().Single(die => (string?)die!["id"] == "aim")!;
            foreach (var face in aim["faces"]!.AsArray())
            {
                face!["accuracy"] = 5;
                face["surge"] = 0;
            }
            var script = package["scenarios"]![0]!["script"]!;
            script["setup"]!["groups"] = JsonNode.Parse("""
                [{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"}]
                """);
            script["events"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"falling-crate","name":"货箱滑落","mode":"manual","when":{"type":"manual"},
                 "hint":{"text":"结算货箱伤害"},
                 "actions":[{"type":"figure.adjust","chooseSeat":"p1","selector":{"unitDefId":"p2-unit-3","seat":"p2"},"damage":20}]}
                """));
            foreach (var definition in JsonNode.Parse("""
                [
                  {"id":"assign-sensor","schemaVersion":1,
                   "source":{"kind":"card","ref":"secret-agenda","secretAgenda":true},
                   "mode":"triggered","timing":["mission.start"],"operations":[
                     {"type":"choose","choiceId":"tracked","source":{"kind":"playerChoice","objectKind":"hero"},
                      "required":true,"remember":"card","prompt":"选择观察目标"}]},
                  {"id":"sensor-accuracy","schemaVersion":1,"source":{"kind":"card","ref":"secret-agenda"},
                   "mode":"triggered","timing":["attack.declare"],
                   "conditions":{"type":"compare","ref":"attack.target","operator":"eq","value":{"ref":"source.cardChoice.tracked"}},
                   "operations":[{"type":"modifyRoll","roll":"attack","field":"accuracy","delta":2}]},
                  {"id":"sensor-sight","schemaVersion":1,"source":{"kind":"card","ref":"secret-agenda"},
                   "mode":"activated","timing":["attack.targeting"],
                   "conditions":{"type":"compare","ref":"attack.target","operator":"eq","value":{"ref":"source.cardChoice.tracked"}},
                   "operations":[{"type":"modifyAttackSight","ignoreFigures":true},{"type":"exhaust","card":"source.card"}]},
                  {"id":"lose-sensor","schemaVersion":1,"source":{"kind":"card","ref":"secret-agenda"},
                   "mode":"triggered","timing":["figure.defeated"],
                   "conditions":{"type":"all","all":[
                     {"type":"compare","ref":"defeat.kind","operator":"eq","value":"wounded"},
                     {"type":"compare","ref":"defeat.figure","operator":"eq","value":{"ref":"source.cardChoice.tracked"}}]},
                   "operations":[{"type":"finishAgenda","action":"discard"}]},
                  {"id":"finish-sensor","schemaVersion":1,"source":{"kind":"card","ref":"secret-agenda"},
                   "mode":"triggered","timing":["mission.end"],
                   "conditions":{"type":"compare","ref":"source.cardChoice.tracked","operator":"neq","value":"unassigned"},
                   "operations":[{"type":"finishAgenda","action":"discard"}]}
                ]
                """)!.AsArray())
                package["effects"]!.AsArray().Add(definition!.DeepClone());
        });
        var ownedId = await HoldSecretAgenda(game);
        await game.JoinHero();
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        var pending = await officer.Connect(room, "守卫", game.Token);
        var opponent = await hero.Connect(room, "运输队", game.Token);
        while (pending.Action.Choice is { Kind: "story.placeCell" } placement)
            pending = await Choose(officer, pending, placement.Options![0].Id, game.Token);

        Assert.Contains(Cards(pending, "p1-hand"), card => card.OwnedCardId == ownedId && !card.FaceUp);
        Assert.DoesNotContain(Cards(opponent, "p1-hand"), card => card.OwnedCardId == ownedId);
        Assert.Equal("secret-agenda", pending.Action.Choice!.Source?.Id);
        if (opponent.Seq != pending.Seq)
            opponent = await hero.View(view => view.Seq == pending.Seq, game.Token);
        Assert.NotNull(opponent.Action.Choice);
        Assert.Null(opponent.Action.Choice.Source);
        pending = await Choose(officer, pending, "play", game.Token);
        opponent = await hero.View(view => view.Seq == pending.Seq, game.Token);
        Assert.Equal(pending.Action.Choice!.Source, opponent.Action.Choice!.Source);
        var tracked = Assert.Single(pending.Groups, group => group.Owner == "p2" && group.UnitDefId == "p2-unit-3");
        var publicCard = Assert.Single(Cards(pending, "p1-play"), card => card.OwnedCardId == ownedId);
        Assert.True(publicCard.FaceUp);
        Assert.Equal(2, pending.Action.Choice!.Options!.Length);
        var trackedId = Assert.Single(tracked.FigureIds);
        var ready = await Choose(officer, pending, trackedId, game.Token);
        Assert.Null(ready.Action.Choice);
        Assert.Contains(Cards(ready, "p1-play"), card => card.Id == publicCard.Id);

        var blocker = Assert.Single(ready.Groups, group => group.UnitDefId == "p2-unit-1");
        var attacker = Assert.Single(ready.Groups, group => group.UnitDefId == "p1-unit-1");
        var attackerId = Assert.Single(attacker.FigureIds);
        await Place(officer, attackerId, 1);
        await Place(hero, Assert.Single(blocker.FigureIds), 3);
        await Place(hero, trackedId, 5);
        await hero.Apply(new { type = "activation.start", groupId = blocker.Id }, game.Token);
        await hero.Apply(new { type = "activation.end" }, game.Token);
        await officer.Apply(new { type = "activation.start", groupId = attacker.Id }, game.Token);
        var declaring = await officer.Apply(new
        {
            type = "attack.declare", attackerFigureId = attackerId, target = new { kind = "figure", id = trackedId }
        }, game.Token);
        Assert.Equal("effect", declaring.Action.Choice!.Kind);
        var resolved = await Choose(officer, declaring, "activate", game.Token);
        while (resolved.Action.Choice is { } position)
        {
            Assert.Equal("attack.cell", position.Kind);
            resolved = await Choose(officer, resolved, position.Options![0].Id, game.Token);
        }

        var roll = Assert.Single(resolved.Rolls);
        Assert.True(roll.Measure!.Los);
        Assert.Equal(2, roll.Modifiers.Accuracy);
        Assert.True(Assert.Single(Cards(resolved, "p1-play"), card => card.Id == publicCard.Id).Exhausted);
        await officer.Apply(new { type = "activation.end" }, game.Token);

        if (woundHero)
        {
            var wounded = await officer.Apply(new { type = "story.trigger", eventId = "falling-crate" }, game.Token);
            Assert.True(Assert.Single(wounded.Figures, figure => figure.Id == trackedId).IsWounded);
            Assert.DoesNotContain(Cards(wounded, "p1-play"), card => card.Id == publicCard.Id);
        }
        else
        {
            await game.Settle(officer);
        }
        Assert.DoesNotContain(ownedId, (await game.Read(game.OfficerHttp))["ownedCards"]!.ToJsonString());

        Task<TableView> Place(TableSession session, string figureId, int x) =>
            session.Apply(new { type = "figure.move", figureId, x, y = 0, reason = "布置观察范围" }, game.Token);
    }

    [Fact]
    public async Task CampaignRewardMovesToChosenHeroAndLimitsOnlyTheirFirstActivation()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var guideUnit = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            guideUnit["figures"] = 1;
            var guardUnit = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
            guardUnit["figures"] = 1;
            package["scenarios"]![0]!["script"]!["setup"]!["groups"] = JsonNode.Parse("""
                [{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"}]
                """);
            package["cards"]!.AsArray().Add(JsonNode.Parse(
                """{"id":"false-orders","name":"假指令","deck":"奖励","cost":0,"side":"p1"}""")!);
            foreach (var definition in JsonNode.Parse("""
                [
                  {"id":"plant-orders","schemaVersion":1,"source":{"kind":"card","ref":"false-orders"},
                   "mode":"triggered","timing":["mission.start"],"operations":[
                     {"type":"card.move","card":"source.card","destinationHero":{"kind":"playerChoice","objectKind":"hero"}}]},
                  {"id":"read-orders","schemaVersion":1,"source":{"kind":"card","ref":"false-orders"},
                   "mode":"triggered","timing":["activation.start"],
                   "conditions":{"type":"compare","ref":"source.cardZone","operator":"eq","value":{"ref":"activation.heroPlayZone"}},
                   "operations":[{"type":"limitActivationActions","actions":1},
                     {"type":"card.move","card":"source.card","destination":"p1-play"}]}
                ]
                """)!.AsArray())
                package["effects"]!.AsArray().Add(definition!.DeepClone());
        });
        var adjusted = await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记奖励牌",
            addCards = new[] { new { cardDefId = "false-orders" } }
        });
        var ownedId = OwnedId(adjusted, "false-orders");
        await game.JoinHero();
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        var setup = await officer.Connect(room, "守卫", game.Token);
        var joined = await hero.Connect(room, "运输队", game.Token);
        Assert.Equal("p2", joined.You);
        var scout = Assert.Single(joined.Groups, group => group.Owner == "p2" && group.UnitDefId == "p2-unit-3");
        var guide = Assert.Single(joined.Groups, group => group.Owner == "p2" && group.UnitDefId == "p2-unit-1");
        var guard = Assert.Single(setup.Groups, group => group.Owner == "p1" && group.UnitDefId == "p1-unit-1");
        var reward = Assert.Single(Cards(setup, "p1-play"), card => card.OwnedCardId == ownedId);
        while (setup.Action.Choice is { Kind: "story.placeCell" } placement)
            setup = await Choose(officer, setup, placement.Options![0].Id, game.Token);
        Assert.Equal("effect", setup.Action.Choice!.Kind);
        Assert.Equal(new[] { guide.FigureIds[0], scout.FigureIds[0] }.Order(),
            setup.Action.Choice.Options!.Select(option => option.Id).Order());
        var placed = await Choose(officer, setup, scout.FigureIds[0], game.Token);
        Assert.Null(placed.Action.Choice);
        var rewardZone = Assert.Single(placed.Zones, zone => zone.Cards.Any(card => card.Id == reward.Id));
        Assert.Equal("p2-hero-scout", rewardZone.Id);
        Assert.Contains(rewardZone.Cards, card => card.Id == reward.Id && card.OwnedCardId == ownedId);

        var other = await hero.Apply(new { type = "activation.start", groupId = guide.Id }, game.Token);
        Assert.Equal(2, other.Action.ActionsLeft);
        Assert.Contains(Cards(other, "p2-hero-scout"), card => card.Id == reward.Id);
        await hero.Apply(new { type = "activation.end" }, game.Token);
        await officer.Apply(new { type = "activation.start", groupId = guard.Id, figureId = guard.FigureIds[0] }, game.Token);
        await officer.Apply(new { type = "activation.end" }, game.Token);

        var limited = await hero.Apply(new { type = "activation.start", groupId = scout.Id }, game.Token);
        Assert.Equal(1, limited.Action.BaseActions);
        Assert.Equal(1, limited.Action.ActionsLeft);
        Assert.Contains(Cards(limited, "p1-play"), card => card.Id == reward.Id);
        var undone = await hero.Apply(new { type = "undo" }, game.Token);
        Assert.Contains(Cards(undone, "p2-hero-scout"), card => card.Id == reward.Id);
        var repeated = await hero.Apply(new { type = "activation.start", groupId = scout.Id }, game.Token);
        Assert.Equal(1, repeated.Action.ActionsLeft);
        var moved = await hero.Apply(new { type = "action.move" }, game.Token);
        Assert.Equal(0, moved.Action.ActionsLeft);
        Assert.Equal("本次激活的行动已用完", (await hero.Do(new { type = "action.move" }, game.Token)).Error);
        var ended = await hero.Apply(new { type = "activation.end" }, game.Token);
        Assert.Equal("status", ended.Action.Phase);
        await officer.Apply(new { type = "round.statusDone" }, game.Token);
        var nextRound = await hero.Apply(new { type = "activation.start", groupId = scout.Id }, game.Token);
        Assert.Equal(2, nextRound.Action.ActionsLeft);
        Assert.Contains(Cards(nextRound, "p1-play"), card => card.Id == reward.Id);
        Assert.Equal(ownedId, OwnedId(await game.Read(game.OfficerHttp), "false-orders"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task OngoingAgendaUsesCurrentThreatLevelAndUndoRestoresTheResource(bool endsMission, bool adjustsThreat)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var scout = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-3")!;
            scout["figures"] = 1;
            scout["health"] = 5;
            scout["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            scout["wounded"] = JsonNode.Parse("""{"speed":4,"health":4}""");
            package["cards"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"alarm-agenda","name":"警戒通报","deck":"议程","side":"p1","preparation":{"agendaKind":"ongoing"}}
                """));
            var grant = JsonNode.Parse("""
                {"id":"alarm-casualty","schemaVersion":1,"source":{"kind":"card","ref":"alarm-agenda"},
                 "mode":"triggered","timing":["figure.defeated"],"cost":{"exhaustForTask":true},
                 "conditions":{"type":"all","all":[
                   {"type":"compare","ref":"defeat.figure.owner","operator":"eq","value":"p2"},
                   {"type":"any","any":[
                     {"type":"compare","ref":"defeat.kind","operator":"eq","value":"wounded"},
                     {"type":"compare","ref":"defeat.kind","operator":"eq","value":"withdrawn"}
                   ]}
                 ]},
                 "operations":[{"type":"grantCampaignResource","resource":"influence",
                                "amount":{"ref":"threat-level","multiplier":2}}]}
                """)!;
            if (adjustsThreat)
                grant["operations"] = JsonNode.Parse("""
                    [{"type":"resource","target":"p1","resourceId":"threat","delta":{"ref":"threat-level"}}]
                    """);
            grant["recordDefeatAtMissionEnd"] = endsMission;
            package["effects"]!.AsArray().Add(grant);
            var script = package["scenarios"]![0]!["script"]!;
            if (endsMission)
            {
                script["results"]![0]!.AsObject().Remove("mode");
                script["results"]![0]!["when"] = JsonNode.Parse("""
                    {"type":"figure","selector":{"unitDefId":"p2-unit-3","seat":"p2"},"state":"wounded"}
                    """);
            }
            var events = script["events"]!.AsArray();
            events.Add(Hazard("first-hazard", "第一次落石"));
            events.Add(Hazard("second-hazard", "第二次落石"));
        });
        await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记议程",
            addCards = new[] { new { cardDefId = "alarm-agenda" } }
        });
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        await officer.Connect(room, "守卫", game.Token);
        var initial = await hero.Join(room, "运输队", "p2", game.Token);
        var scoutGroup = Assert.Single(initial.Groups, group => group.UnitDefId == "p2-unit-3");
        var scoutId = Assert.Single(scoutGroup.FigureIds);
        var levelSet = await officer.Apply(new { type = "tracker.set", trackerId = "threat-level", value = 3 }, game.Token);
        var before = await ResourceValue(levelSet);
        var expected = before + (adjustsThreat ? 3 : 6);

        var first = await officer.Apply(new { type = "story.trigger", eventId = "first-hazard" }, game.Token);
        Assert.True(Assert.Single(first.Figures, figure => figure.Id == scoutId).IsWounded);
        Assert.Equal(endsMission, first.Story!.Result is not null);
        Assert.Equal(expected, await ResourceValue(first));
        // 任务结束会清除本关耗尽状态，结局同批的资源变化仍须结算。
        Assert.Equal(!endsMission, Assert.Single(Cards(first, "p1-play"), card => card.DefId == "alarm-agenda").ExhaustedForTask);

        var undone = await officer.Apply(new { type = "undo" }, game.Token);
        Assert.Null(undone.Story!.Result);
        Assert.Equal(before, await ResourceValue(undone));
        Assert.False(Assert.Single(Cards(undone, "p1-play"), card => card.DefId == "alarm-agenda").ExhaustedForTask);
        var repeated = await officer.Apply(new { type = "story.trigger", eventId = "first-hazard" }, game.Token);
        Assert.Equal(endsMission, repeated.Story!.Result is not null);
        Assert.Equal(expected, await ResourceValue(repeated));

        if (!endsMission)
        {
            var second = await officer.Apply(new { type = "story.trigger", eventId = "second-hazard" }, game.Token);
            Assert.True(Assert.Single(second.Figures, figure => figure.Id == scoutId).IsWithdrawn);
            Assert.Equal(expected, await ResourceValue(second));
        }

        async Task<double> ResourceValue(TableView view) => adjustsThreat
            ? view.Trackers.Single(item => item.Id == "threat").Value
            : (double)(await game.Read(game.OfficerHttp))["sides"]!["p1"]!["values"]!
                .AsArray().Single(item => (string?)item!["resource"] == "influence")!["value"]!;

        static JsonNode? Hazard(string id, string name) => JsonNode.Parse($$"""
            {"id":"{{id}}","name":"{{name}}","mode":"manual","when":{"type":"manual"},"hint":{"text":"结算地形伤害"},
             "actions":[{"type":"figure.adjust","chooseSeat":"p1","selector":{"unitDefId":"p2-unit-3","seat":"p2"},"damage":20}]}
            """);
    }

    [Theory]
    [InlineData(2, "pay", 1, 1)]
    [InlineData(2, "@skip", 2, 0)]
    [InlineData(0, null, 0, 0)]
    public async Task OngoingAgendaCanSpendInfluenceDuringSetup(int starting, string? decision, int remaining, int markers)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            package["storybooks"]![0]!["preparation"]!["startingBalances"]!["influence"] = starting;
            package["cards"]!.AsArray().Add(JsonNode.Parse(
                """{"id":"paid-upgrade","name":"付费改造","deck":"议程","side":"p1","preparation":{"agendaKind":"ongoing"}}""")!);
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"pay-upgrade","schemaVersion":1,"source":{"kind":"card","ref":"paid-upgrade"},
                 "mode":"triggered","timing":["mission.start"],"cost":{"type":"influence","amount":1,"optional":true},
                 "operations":[{"type":"changeMarker","card":"source.card","markerId":"upgraded","label":"已改造","delta":1}]}
                """)!);
        });
        await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记议程",
            addCards = new[] { new { cardDefId = "paid-upgrade" } }
        });
        await game.JoinHero();
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        await hero.Connect(room, "运输队", game.Token);
        var view = await officer.Connect(room, "守卫", game.Token);
        if (decision is not null)
        {
            Assert.Equal(["pay", "@skip"], view.Action.Choice!.Options!.Select(option => option.Id));
            Assert.Equal("花1影响力并使用", view.Action.Choice.Options![0].Label);
            view = await Pick(officer, view, decision, game.Token);
        }

        Assert.Null(view.Action.Choice);
        Assert.Equal(remaining, (double)(await game.Read(game.OfficerHttp))["sides"]!["p1"]!["values"]!
            .AsArray().Single(value => (string?)value!["resource"] == "influence")!["value"]!);
        var card = Assert.Single(Cards(view, "p1-play"), item => item.DefId == "paid-upgrade");
        Assert.Equal(markers, card.Markers?.Sum(marker => marker.Count) ?? 0);
    }

    [Theory]
    [InlineData(100, "pay", 0, 0)]
    [InlineData(100, "@skip", 100, 2)]
    [InlineData(75, null, 75, 2)]
    public async Task OpeningCreditPaymentChargesTheTeamOrAppliesTheDeclinedEffects(
        int startingCredits, string? decision, int remainingCredits, int strain)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            package["storybooks"]![0]!["preparation"]!["startingBalances"]!["credits"] = startingCredits;
            foreach (var hero in package["units"]!.AsArray().Where(unit => (string?)unit!["id"] is "p2-unit-1" or "p2-unit-3"))
            {
                hero!["figures"] = 1;
                hero["strain"] = 4;
            }
            package["cards"]!.AsArray().Add(JsonNode.Parse(
                """{"id":"resupply-fee","name":"补给费用","deck":"奖励","cost":0,"side":"p1"}""")!);
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"choose-resupply-fee","schemaVersion":1,"source":{"kind":"card","ref":"resupply-fee"},
                 "mode":"triggered","timing":["mission.start"],"operations":[
                  {"type":"chooseCampaignCreditPayment","amount":100,"prompt":"现在支付补给费用吗？",
                   "onDeclined":[{"type":"forEachTarget","target":{"kind":"enemy","objectKind":"hero"},
                     "limit":8,"operations":[{"type":"strain","amount":2}]}]}]}
                """)!);
        });
        await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记奖励牌",
            addCards = new[] { new { cardDefId = "resupply-fee" } }
        });
        await game.JoinHero();
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        var officerView = await officer.Connect(room, "守卫", game.Token);
        var view = await hero.Connect(room, "运输队", game.Token);
        if (decision is not null)
        {
            Assert.Equal("p2", officerView.Action.WaitingFor);
            Assert.Null(officerView.Action.Choice!.Options);
            Assert.Equal(["pay", "@skip"], view.Action.Choice!.Options!.Select(option => option.Id));
            Assert.Equal(startingCredits, await Credits());
            view = await Pick(hero, view, decision, game.Token);
        }

        Assert.Null(view.Action.Choice);
        Assert.Equal(remainingCredits, await Credits());
        Assert.Equal([strain, strain], view.Figures.Where(figure => figure.Owner == "p2").Select(figure => figure.Strain));

        async Task<double> Credits() => (double)(await game.Read(game.HeroHttp))["sides"]!["p2"]!["values"]!
            .AsArray().Single(value => (string?)value!["resource"] == "credits")!["value"]!;
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(3, 2)]
    public async Task MissionEndCanTurnCardMarkersIntoCampaignInfluence(int markers, int expectedInfluence)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            package["cards"]!.AsArray().Add(JsonNode.Parse(
                """{"id":"field-report","name":"巡逻记录","deck":"议程","side":"p1","preparation":{"agendaKind":"ongoing"}}""")!);
            var effects = package["effects"]!.AsArray();
            effects.Add(JsonNode.Parse($$"""
                {"id":"record-patrol","schemaVersion":1,"source":{"kind":"card","ref":"field-report"},
                 "mode":"triggered","timing":["mission.start"],"operations":[
                   {"type":"changeMarker","card":"source.card","markerId":"report","delta":{{markers}} }
                 ]}
                """)!);
            effects.Add(JsonNode.Parse("""
                {"id":"file-report","schemaVersion":1,"source":{"kind":"card","ref":"field-report"},
                 "mode":"triggered","timing":["mission.end"],"operations":[
                   {"type":"readMarker","card":"source.card","markerId":"report","storeAs":"reports"},
                   {"type":"if","condition":{"type":"compare","ref":"reports","operator":"gte","value":3},
                    "then":[{"type":"grantCampaignResource","resource":"influence","amount":2}]},
                   {"type":"changeMarker","card":"source.card","markerId":"report",
                    "delta":{"ref":"reports","multiplier":-1}}
                 ]}
                """)!);
        });
        await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记巡逻记录",
            addCards = new[] { new { cardDefId = "field-report" } }
        });
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        await officer.Connect(room, "守卫", game.Token);
        await hero.Join(room, "运输队", "p2", game.Token);
        var before = await Influence();

        var ended = await officer.Apply(new { type = "story.end", resultId = "done" }, game.Token);
        var preview = ended.Story!.Result!.RewardPreview!;
        Assert.Equal(expectedInfluence, (preview.ResourceGrants ?? [])
            .Where(grant => grant.Seat == "p1" && grant.Resource == "influence").Sum(grant => grant.Amount));
        Assert.Empty(CardMarkers(ended));
        Assert.Equal(before, await Influence());

        var undone = await officer.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(markers, Assert.Single(CardMarkers(undone)).Count);
        Assert.Equal(before, await Influence());

        await game.Settle(officer);
        Assert.Equal(before + expectedInfluence, await Influence());

        InstanceMarkerView[] CardMarkers(TableView view) =>
            Cards(view, "p1-play").Single(card => card.DefId == "field-report").Markers ?? [];

        async Task<double> Influence() => (double)(await game.Read(game.OfficerHttp))["sides"]!["p1"]!["values"]!
            .AsArray().Single(item => (string?)item!["resource"] == "influence")!["value"]!;
    }

    [Theory]
    [InlineData(1, "fixed", 3)]
    [InlineData(2, "fixed", 3)]
    [InlineData(3, "fixed", 4)]
    [InlineData(1, "perHero", 3)]
    public async Task MissionInfluenceCountsTaskAndResultGrantsBeforeCheckingThreshold(int bonus, string unit, int expected)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var script = package["scenarios"]![0]!["script"]!;
            script["rewards"] = JsonNode.Parse("""
                [{"seat":"p1","kind":"value","resource":"influence","name":"基础","amount":1},
                 {"seat":"p1","kind":"value","resource":"influence","name":"其他路线","amount":2,
                  "when":{"type":"not","condition":{"type":"storybook","storybookId":"depot"}}}]
                """);
            script["results"]![0]!["rewards"] = JsonNode.Parse("""
                [{"seat":"p1","kind":"value","resource":"influence","name":"追加","amount":1}]
                """);
            var reward = script["results"]![0]!["rewards"]![0]!;
            reward["amount"] = bonus;
            reward["unit"] = unit;
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"balance-bonus","schemaVersion":1,"source":{"kind":"mission","ref":"first"},
                 "mode":"triggered","timing":["mission.end"],
                 "conditions":{"type":"compare","ref":"mission.influence","operator":"lt","value":3},
                 "operations":[{"type":"grantCampaignResource","resource":"influence","amount":1}]}
                """));
        });
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        await officer.Connect(room, "守卫", game.Token);
        await hero.Join(room, "运输队", "p2", game.Token);

        var ended = await officer.Apply(new { type = "story.end", resultId = "done" }, game.Token);
        var preview = ended.Story!.Result!.RewardPreview!;
        Assert.Equal(expected, (preview.ResourceGrants ?? [])
            .Where(grant => grant.Seat == "p1" && grant.Resource == "influence")
            .Sum(grant => grant.Amount));
    }

    [Theory]
    [InlineData("pay")]
    [InlineData("@skip")]
    public async Task MissionInfluenceIgnoresOpeningExpenses(string decision)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            package["scenarios"]![0]!["script"]!["rewards"] = JsonNode.Parse("""
                [{"seat":"p1","kind":"value","resource":"influence","name":"完成任务","amount":3}]
                """);
            package["scenarios"]![0]!["script"]!["results"]![0]!["rewards"] = new JsonArray();
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"balance-bonus","schemaVersion":1,"source":{"kind":"mission","ref":"first"},
                 "mode":"triggered","timing":["mission.end"],
                 "conditions":{"type":"compare","ref":"mission.influence","operator":"lt","value":3},
                 "operations":[{"type":"grantCampaignResource","resource":"influence","amount":1}]}
                """));
            package["storybooks"]![0]!["preparation"]!["startingBalances"]!["influence"] = 1;
            package["cards"]!.AsArray().Add(JsonNode.Parse(
                """{"id":"paid-upgrade","name":"付费改造","deck":"议程","side":"p1","preparation":{"agendaKind":"ongoing"}}""")!);
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"pay-upgrade","schemaVersion":1,"source":{"kind":"card","ref":"paid-upgrade"},
                 "mode":"triggered","timing":["mission.start"],"cost":{"type":"influence","amount":1,"optional":true},
                 "operations":[{"type":"changeMarker","card":"source.card","markerId":"upgraded","label":"已改造","delta":1}]}
                """)!);
        });
        await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记议程",
            addCards = new[] { new { cardDefId = "paid-upgrade" } }
        });
        await game.JoinHero();
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        await hero.Connect(room, "运输队", game.Token);
        var view = await officer.Connect(room, "守卫", game.Token);
        view = await Pick(officer, view, decision, game.Token);
        Assert.Null(view.Action.Choice);

        var ended = await officer.Apply(new { type = "story.end", resultId = "done" }, game.Token);
        var preview = ended.Story!.Result!.RewardPreview!;
        Assert.Equal(3, (preview.ResourceGrants ?? [])
            .Where(grant => grant.Seat == "p1" && grant.Resource == "influence")
            .Sum(grant => grant.Amount));
    }

    [Fact]
    public async Task MissionInfluenceReferenceIncludesPendingEffectRewards()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            package["cards"]!.AsArray().Add(JsonNode.Parse(
                """{"id":"influence-ledger","name":"影响力账本","deck":"议程","side":"p1","preparation":{"agendaKind":"ongoing"}}""")!);
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"ledger-reward","schemaVersion":1,"source":{"kind":"card","ref":"influence-ledger"},
                 "mode":"triggered","timing":["mission.end"],"operations":[
                   {"type":"grantCampaignResource","resource":"influence","amount":2},
                   {"type":"if","condition":{"type":"compare","ref":"mission.influence","operator":"lt","value":3},
                    "then":[{"type":"grantCampaignResource","resource":"influence","amount":1}] }]}
                """)!);
        });
        await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记影响力账本",
            addCards = new[] { new { cardDefId = "influence-ledger" } }
        });
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        await officer.Connect(room, "守卫", game.Token);
        await hero.Join(room, "运输队", "p2", game.Token);

        var ended = await officer.Apply(new { type = "story.end", resultId = "done" }, game.Token);
        var preview = ended.Story!.Result!.RewardPreview!;
        Assert.Equal(3, (preview.ResourceGrants ?? [])
            .Where(grant => grant.Seat == "p1" && grant.Resource == "influence")
            .Sum(grant => grant.Amount));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task ConfirmingSettlementRemovesOnlyExistingCopiesOfTheSpecifiedReward(int copies)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var cards = package["cards"]!.AsArray();
            cards.Add(JsonNode.Parse("""{"id":"temporary-pass","name":"临时通行证","deck":"奖励","side":"p1"}"""));
            cards.Add(JsonNode.Parse("""{"id":"permanent-pass","name":"长期通行证","deck":"奖励","side":"p1"}"""));
            package["scenarios"]![0]!["script"]!["results"]![0]!["rewards"] = JsonNode.Parse("""
                [{"seat":"p1","kind":"item","cardDefId":"temporary-pass","name":"新通行证","amount":1}]
                """);
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"return-temp-pass","schemaVersion":1,"source":{"kind":"mission","ref":"first"},
                 "mode":"triggered","timing":["campaign.settle"],"operations":[
                   {"type":"removeCampaignReward","seat":"p1","cardDefId":"temporary-pass"}
                 ]}
                """));
        });
        var added = await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记通行证",
            addCards = Enumerable.Repeat(new { cardDefId = "temporary-pass" }, copies)
                .Append(new { cardDefId = "permanent-pass" }).ToArray()
        });
        var oldIds = Passes(added);
        var keep = OwnedId(added, "permanent-pass");
        Assert.Equal(copies, oldIds.Length);

        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        await officer.Connect(room, "守卫", game.Token);
        await hero.Join(room, "运输队", "p2", game.Token);
        var ended = await officer.Apply(new { type = "story.end", resultId = "done" }, game.Token);
        Assert.Equal(oldIds, Passes(await game.Read(game.OfficerHttp)));
        Assert.All(oldIds, id => Assert.Contains(ended.Zones.SelectMany(zone => zone.Cards), card => card.OwnedCardId == id));

        var preview = ended.Story!.Result!.RewardPreview!;
        var settled = await officer.Apply(new
        {
            type = "campaign.settle", campaignVersion = ended.CampaignVersion, sides = preview.Sides
        }, game.Token);
        var saved = await game.Read(game.OfficerHttp);
        Assert.DoesNotContain(Assert.Single(Passes(saved)), oldIds);
        Assert.Equal(keep, OwnedId(saved, "permanent-pass"));
        Assert.DoesNotContain(settled.Zones.SelectMany(zone => zone.Cards), card =>
            card.OwnedCardId is { } ownedId && oldIds.Contains(ownedId));

        static string[] Passes(JsonObject campaign) => campaign["ownedCards"]!.AsArray()
            .Where(card => (string?)card!["cardDefId"] == "temporary-pass")
            .Select(card => (string)card!["id"]!).Order().ToArray();
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 1)]
    public async Task DefeatThatEndsMissionCanRecordItsCardMarkerBeforeSettlement(bool recordAtEnd, int expectedGrants)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var script = package["scenarios"]![0]!["script"]!;
            script["regions"]![0]!["cells"] = JsonNode.Parse("[[1,1],[2,1]]");
            script["setup"]!["groups"] = JsonNode.Parse("""
                [{"ref":"north","unitDefId":"p1-unit-3","seat":"p1","regionId":"depot"},
                 {"ref":"south","unitDefId":"p1-unit-3","seat":"p1","regionId":"depot"}]
                """);
            script["events"] = JsonNode.Parse("""
                [{"id":"hit-north","name":"击中北侧守卫","mode":"manual","when":{"type":"manual"},"hint":{"text":"结算北侧落石"},
                  "actions":[{"type":"figure.adjust","groupRef":"north","damage":20}]},
                 {"id":"hit-south","name":"击中南侧守卫","mode":"manual","when":{"type":"manual"},"hint":{"text":"结算南侧落石"},
                  "actions":[{"type":"figure.adjust","groupRef":"south","damage":20}]}]
                """);
            script["results"]![0]!.AsObject().Remove("mode");
            script["results"]![0]!["when"] = JsonNode.Parse("""
                {"type":"figure","selector":{"seat":"p1","wasDeployed":true,"match":"all"},"state":"defeated"}
                """);
            var effects = package["effects"]!.AsArray();
            var record = JsonNode.Parse("""
                {"id":"record-defeat","schemaVersion":1,"source":{"kind":"card","ref":"class-start"},
                 "mode":"triggered","timing":["figure.defeated"],
                 "conditions":{"type":"all","all":[
                   {"type":"compare","ref":"defeat.lastInGroup","operator":"eq","value":true},
                   {"type":"compare","ref":"defeat.figure.owner","operator":"eq","value":"p1"}]},
                 "operations":[{"type":"changeMarker","card":"source.card","markerId":"report","delta":1}]}
                """)!;
            record["recordDefeatAtMissionEnd"] = recordAtEnd;
            effects.Add(record);
            effects.Add(JsonNode.Parse("""
                {"id":"file-defeats","schemaVersion":1,"source":{"kind":"card","ref":"class-start"},
                 "mode":"triggered","timing":["mission.end"],"operations":[
                   {"type":"readMarker","card":"source.card","markerId":"report","storeAs":"reports"},
                   {"type":"grantCampaignResource","resource":"influence","amount":{"ref":"reports"}},
                   {"type":"changeMarker","card":"source.card","markerId":"report",
                    "delta":{"ref":"reports","multiplier":-1}}]}
                """)!);
        });
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        var initial = await officer.Connect(room, "守卫", game.Token);
        var targets = initial.Figures.Where(figure => figure.Owner == "p1" && figure.X is not null)
            .Select(figure => figure.Id).ToArray();
        Assert.Equal(2, targets.Length);

        var first = await officer.Apply(new { type = "story.trigger", eventId = "hit-north" }, game.Token);
        Assert.Null(first.Story!.Result);
        Assert.Equal(1, Assert.Single(ReportMarkers(first)).Count);

        var ended = await officer.Apply(new { type = "story.trigger", eventId = "hit-south" }, game.Token);
        var preview = ended.Story!.Result!.RewardPreview!;
        Assert.Equal(expectedGrants, (preview.ResourceGrants ?? [])
            .Where(grant => grant.Seat == "p1" && grant.Resource == "influence").Sum(grant => grant.Amount));
        Assert.Empty(ReportMarkers(ended));

        static InstanceMarkerView[] ReportMarkers(TableView view) =>
            Cards(view, "p1-play").Single(card => card.DefId == "class-start").Markers ?? [];
    }

    [Theory]
    [InlineData("discard", true)]
    [InlineData("shuffle", true)]
    [InlineData("discard", false)]
    public async Task SecretAgendaGrantsAnActionUntilRoundEndsAfterLeavingPlay(string finish, bool hasDeploymentCard)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        var token = game.Token;
        await game.Setup(configure: package =>
        {
            var patrol = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
            patrol["figures"] = 1;
            patrol["tags"] = new JsonArray("巡逻");
            if (!hasDeploymentCard)
                patrol["hasDeploymentCard"] = false;
            package["scenarios"]![0]!["script"]!["setup"]!["groups"] = JsonNode.Parse("""
                [{"ref":"patrol","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"}]
                """);
            foreach (var effect in JsonNode.Parse("""
                [{"id":"issue-retreat-order","schemaVersion":1,
                  "source":{"kind":"card","ref":"secret-agenda","secretAgenda":true},
                  "mode":"triggered","timing":["round.start"],"conditions":{"type":"round","round":2},
                  "operations":[{"type":"grantRoundAction","effectId":"retreat-order"},
                                {"type":"finishAgenda","action":"choose"}]},
                 {"id":"retreat-order","schemaVersion":1,"name":"请求撤离",
                  "source":{"kind":"card","ref":"secret-agenda","roundGrant":true,
                            "grantTo":{"kind":"ally","objectKind":"figure","tags":["巡逻"],"hasDeploymentCard":true}},
                  "mode":"activated","timing":["effect.activate"],"cost":{"type":"action","amount":1},
                  "operations":[{"type":"resource","target":"owner","resourceId":"threat","delta":2},
                                {"type":"defeat","target":{"kind":"self"}}]}]
                """)!.AsArray())
                package["effects"]!.AsArray().Add(effect!.DeepClone());
        });
        var adjusted = await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记议程",
            addCards = new[] { new { cardDefId = "secret-agenda" } }
        });
        var ownedId = OwnedId(adjusted, "secret-agenda");
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        var initial = await officer.Connect(room, "守卫", token);
        var joined = await hero.Join(room, "运输队", "p2", token);
        var patrolGroup = initial.Groups.Single(group => group.UnitDefId == "p1-unit-1");
        var heroGroup = joined.Groups.First(group => group.Owner == "p2");
        await hero.Apply(new { type = "activation.passTurn", seat = "p1", reason = "验证轮次" }, token);
        var first = await officer.Apply(new { type = "activation.start", groupId = patrolGroup.Id }, token);
        Assert.DoesNotContain(first.Action.Available, IsRetreat);
        await officer.Apply(new { type = "activation.end" }, token);

        await hero.Apply(new { type = "round.end" }, token);
        var offered = await officer.Apply(new { type = "round.statusDone" }, token);
        var play = await Choose(officer, offered, "play", token);
        var finished = await Choose(officer, play, finish, token);
        Assert.DoesNotContain(finished.Zones.SelectMany(zone => zone.Cards), card => card.OwnedCardId == ownedId);

        var opposing = await hero.Apply(new { type = "activation.start", groupId = heroGroup.Id }, token);
        Assert.DoesNotContain(opposing.Action.Available, IsRetreat);
        await hero.Apply(new { type = "activation.end" }, token);
        var eligible = await officer.Apply(new { type = "activation.start", groupId = patrolGroup.Id }, token);
        if (!hasDeploymentCard)
        {
            Assert.DoesNotContain(eligible.Action.Available, IsRetreat);
            return;
        }

        var action = Assert.Single(eligible.Action.Available, IsRetreat);
        if (finish == "discard")
        {
            var withdrawn = await officer.Apply(new { type = "effect.activate", effectId = action.Id }, token);
            Assert.True(Assert.Single(withdrawn.Figures, figure => figure.GroupId == patrolGroup.Id).Defeated);
            Assert.Equal(Threat(eligible) + 2, Threat(withdrawn));
            return;
        }

        await officer.Apply(new { type = "activation.end" }, token);
        await hero.Apply(new { type = "round.end" }, token);
        await officer.Apply(new { type = "round.statusDone" }, token);
        await hero.Apply(new { type = "activation.passTurn", seat = "p1", reason = "验证轮次" }, token);
        var later = await officer.Apply(new { type = "activation.start", groupId = patrolGroup.Id }, token);
        Assert.DoesNotContain(later.Action.Available, IsRetreat);

        static bool IsRetreat(ActionOptionView option) =>
            option.Type == "effect.activate" && option.Id!.Contains("retreat-order", StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SpentActivationWaitsForFreeAbilitiesButNotForSecretAgendas(bool secret)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        var token = game.Token;
        await game.Setup(configure: package =>
        {
            package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!["figures"] = 1;
            package["scenarios"]![0]!["script"]!["setup"]!["groups"] = JsonNode.Parse("""
                [{"ref":"patrol","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"}]
                """);
            var source = secret ? """{"kind":"card","ref":"secret-agenda","secretAgenda":true}"""
                : """{"kind":"unit","ref":"p1-unit-1"}""";
            foreach (var effect in JsonNode.Parse($$"""
                [{"id":"drill","schemaVersion":1,"name":"操练","source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"activated","timing":["effect.activate"],"cost":{"type":"action","amount":2},
                  "operations":[{"type":"resource","target":"owner","resourceId":"threat","delta":1}]},
                 {"id":"signal","schemaVersion":1,"name":"发送信号","source":{{source}},
                  "mode":"activated","timing":["effect.activate"],"limits":{"perActivation":1},
                  "operations":[{"type":"resource","target":"owner","resourceId":"threat","delta":3}]}]
                """)!.AsArray())
                package["effects"]!.AsArray().Add(effect!.DeepClone());
        });
        await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记议程",
            addCards = new[] { new { cardDefId = "secret-agenda" } }
        });
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        var initial = await officer.Connect(room, "守卫", token);
        await hero.Join(room, "运输队", "p2", token);
        await hero.Apply(new { type = "activation.passTurn", seat = "p1", reason = "验证收尾" }, token);
        var started = await officer.Apply(new { type = "activation.start",
            groupId = initial.Groups.Single(group => group.UnitDefId == "p1-unit-1").Id }, token);
        Assert.Single(started.Action.Available, option => Is(option, "signal"));

        var spent = await officer.Apply(new { type = "effect.activate",
            effectId = started.Action.Available.Single(option => Is(option, "drill")).Id }, token);
        if (secret)
        {
            // 对方看到激活迟迟不结束，就会猜到还有暗牌可用。
            Assert.Null(spent.Activation);
            return;
        }

        Assert.Equal(0, spent.Activation?.ActionsLeft);
        var signal = spent.Action.Available.Single(option => Is(option, "signal"));
        var used = await officer.Apply(new { type = "effect.activate", effectId = signal.Id }, token);
        Assert.Equal(Threat(spent) + 3, Threat(used));
        Assert.Null(used.Activation);
        var undone = await officer.Apply(new { type = "undo" }, token);
        Assert.Equal(0, undone.Activation?.ActionsLeft);
        Assert.Contains(undone.Action.Available, option => Is(option, "signal"));

        static bool Is(ActionOptionView option, string id) =>
            option.Type == "effect.activate" && option.Id!.Contains(id, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SecretAgendaGrantsActionOnlyToTheCurrentFigureForItsActivation(bool useAction)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        var token = game.Token;
        await game.Setup(configure: package =>
        {
            var units = package["units"]!.AsArray();
            var patrol = units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
            patrol["figures"] = 2;
            patrol["tags"] = new JsonArray("巡逻");
            units.Single(unit => (string?)unit!["id"] == "p1-unit-2")!["figures"] = 1;
            package["scenarios"]![0]!["script"]!["regions"]![0]!["cells"] = JsonNode.Parse("[[1,1],[2,1],[3,1]]");
            package["scenarios"]![0]!["script"]!["setup"]!["groups"] = JsonNode.Parse("""
                [{"ref":"patrol","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"},
                 {"ref":"reserve","unitDefId":"p1-unit-2","seat":"p1","regionId":"depot"}]
                """);
            foreach (var effect in JsonNode.Parse("""
                [{"id":"issue-signal-order","schemaVersion":1,
                  "source":{"kind":"card","ref":"secret-agenda","secretAgenda":true},
                  "mode":"activated","timing":["effect.activate"],
                  "conditions":{"type":"hasTargets","target":{"kind":"context","selector":"activation.figure",
                                                             "objectKind":"figure","tagsAny":["巡逻","通讯"]}},
                  "operations":[{"type":"grantActivationAction","effectId":"send-signal"}]},
                 {"id":"send-signal","schemaVersion":1,"name":"发送信号",
                  "source":{"kind":"card","ref":"secret-agenda","activationGrant":true},
                  "mode":"activated","timing":["effect.activate"],"cost":{"type":"action","amount":1},
                  "limits":{"perActivation":1},
                  "operations":[{"type":"resource","target":"owner","resourceId":"threat","delta":1},
                                {"type":"finishAgenda","action":"discard"}]}]
                """)!.AsArray())
                package["effects"]!.AsArray().Add(effect!.DeepClone());
        });
        var adjusted = await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记已购议程",
            addCards = new[] { new { cardDefId = "secret-agenda" } }
        });
        var ownedId = OwnedId(adjusted, "secret-agenda");
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        var initial = await officer.Connect(room, "守卫", token);
        await hero.Join(room, "运输队", "p2", token);
        var patrolGroup = initial.Groups.Single(group => group.UnitDefId == "p1-unit-1");
        var reserveGroup = initial.Groups.Single(group => group.UnitDefId == "p1-unit-2");
        Assert.DoesNotContain(initial.Action.Available, IsIssue);
        await hero.Apply(new { type = "activation.passTurn", seat = "p1", reason = "验证候选" }, token);
        var ineligible = await officer.Apply(new { type = "activation.start", groupId = reserveGroup.Id }, token);
        Assert.DoesNotContain(ineligible.Action.Available, IsIssue);
        await officer.Apply(new { type = "activation.end" }, token);
        await hero.Apply(new { type = "activation.passTurn", seat = "p1", reason = "验证授权" }, token);
        var first = await officer.Apply(new { type = "activation.start", groupId = patrolGroup.Id,
            figureId = patrolGroup.FigureIds[0] }, token);
        Assert.DoesNotContain(first.Action.Available, IsSignal);
        var issue = Assert.Single(first.Action.Available, IsIssue);
        var granted = await officer.Apply(new { type = "effect.activate", effectId = issue.Id }, token);
        Assert.Contains(Cards(granted, "p1-play"), card => card.OwnedCardId == ownedId);
        Assert.Equal(first.Action.ActionsLeft, granted.Action.ActionsLeft);
        Assert.DoesNotContain(granted.Action.Available, IsIssue);
        var signal = Assert.Single(granted.Action.Available, IsSignal);

        if (useAction)
        {
            var spent = await officer.Apply(new { type = "effect.activate", effectId = signal.Id }, token);
            Assert.Equal(granted.Action.ActionsLeft - 1, spent.Action.ActionsLeft);
            Assert.Equal(Threat(granted) + 1, Threat(spent));
            Assert.DoesNotContain(spent.Action.Available, IsSignal);
            Assert.DoesNotContain(Cards(spent, "p1-play"), card => card.OwnedCardId == ownedId);
            Assert.DoesNotContain((await game.Read(game.OfficerHttp))["ownedCards"]!.AsArray(),
                card => (string?)card!["id"] == ownedId);

            var undone = await officer.Apply(new { type = "undo" }, token);
            Assert.Contains(Cards(undone, "p1-play"), card => card.OwnedCardId == ownedId);
            Assert.Equal(signal.Id, Assert.Single(undone.Action.Available, IsSignal).Id);
        }
        else
        {
            var returned = await officer.Apply(new { type = "undo" }, token);
            Assert.DoesNotContain(returned.Action.Available, IsSignal);
            var retry = Assert.Single(returned.Action.Available, IsIssue);
            var replayed = await officer.Apply(new { type = "effect.activate", effectId = retry.Id }, token);
            Assert.Single(replayed.Action.Available, IsSignal);
            var card = Assert.Single(Cards(replayed, "p1-play"), item => item.OwnedCardId == ownedId);
            var moved = await officer.Apply(new
            {
                type = "card.move", cardId = card.Id, toZoneId = "p1-hand", faceUp = true
            }, token);
            Assert.DoesNotContain(moved.Action.Available, IsIssue);
            await officer.Apply(new { type = "undo" }, token);
        }
        var sibling = await officer.Apply(new { type = "activation.figure", figureId = patrolGroup.FigureIds[1] }, token);
        Assert.DoesNotContain(sibling.Action.Available, IsSignal);
        Assert.Contains(Cards(sibling, "p1-play"), card => card.OwnedCardId == ownedId);

        static bool IsIssue(ActionOptionView option) =>
            option.Type == "effect.activate" && option.Id!.Contains("issue-signal-order", StringComparison.Ordinal);
        static bool IsSignal(ActionOptionView option) =>
            option.Type == "effect.activate" && option.Id!.Contains("send-signal", StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("play", 1)]
    [InlineData("@skip", 0)]
    public async Task AttackAfterReadsFlagFromTheSameRevealedAgenda(string response, int expectedDamage)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var attacker = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-3")!;
            attacker["attack"] = JsonNode.Parse("""{"type":"melee","dice":["strike"]}""");
            attacker["surges"] = new JsonArray();
            var strike = package["dice"]!.AsArray().Single(die => (string?)die!["id"] == "strike")!;
            foreach (var face in strike["faces"]!.AsArray())
                face!["surge"] = 0;
            var guard = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
            guard["figures"] = 1;
            guard["health"] = 20;
            package["scenarios"]![0]!["script"]!["setup"]!["groups"] = JsonNode.Parse("""
                [{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"}]
                """);
            var effects = package["effects"]!.AsArray();
            effects.Add(JsonNode.Parse("""
                {"id":"play-defense-response","schemaVersion":1,
                 "source":{"kind":"card","ref":"secret-agenda","secretAgenda":true},
                 "mode":"triggered","timing":["defense.resolve"],
                 "operations":[{"type":"recordAttackFlag","key":"response-played"}]}
                """));
            effects.Add(JsonNode.Parse("""
                {"id":"resolve-defense-response","schemaVersion":1,"source":{"kind":"card","ref":"secret-agenda"},
                 "mode":"triggered","timing":["attack.after"],
                 "conditions":{"type":"compare","ref":"attack.flag.response-played","operator":"eq","value":true},
                 "operations":[{"type":"damage","target":{"kind":"attacker"},"amount":1}]}
                """));
        });
        var adjusted = await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记已购议程",
            addCards = new[] { new { cardDefId = "secret-agenda" } }
        });
        var ownedId = OwnedId(adjusted, "secret-agenda");
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        var initial = await officer.Connect(room, "守卫", game.Token);
        var held = Assert.Single(Cards(initial, "p1-hand"), card => card.OwnedCardId == ownedId);
        var defender = Assert.Single(initial.Figures, figure => figure.Owner == "p1");
        var joined = await hero.Join(room, "运输队", "p2", game.Token);
        var attackerFigure = Assert.Single(joined.Figures, figure => figure.UnitDefId == "p2-unit-3");
        await hero.Apply(new { type = "figure.move", figureId = attackerFigure.Id, x = 2, y = 1, reason = "布置棋子" }, game.Token);
        await hero.Apply(new { type = "activation.start", groupId = attackerFigure.GroupId }, game.Token);
        var attacking = await hero.Apply(new
        {
            type = "attack.declare", attackerFigureId = attackerFigure.Id, target = new { kind = "figure", id = defender.Id }
        }, game.Token);
        var offered = await officer.View(table => table.Seq == attacking.Seq && table.Action.Choice?.Options is not null,
            game.Token);
        var choice = Assert.IsType<ChoiceView>(offered.Action.Choice);
        Assert.Equal("effect", choice.Kind);
        Assert.Equal(["play", "@skip"], choice.Options!.Select(option => option.Id));
        var resolved = await officer.Apply(new
        {
            type = "choice.resolve", choiceId = choice.Id, optionId = response, offered.Seq, requestId = Guid.NewGuid()
        }, game.Token);

        Assert.Null(resolved.Action.Choice);
        Assert.Equal(expectedDamage, resolved.Figures.Single(figure => figure.Id == attackerFigure.Id).Damage);
        Assert.Contains(Cards(resolved, response == "play" ? "p1-play" : "p1-hand"), card => card.Id == held.Id);
    }

    [Theory]
    [InlineData(null, true, "attach", 4)]
    [InlineData(1, true, "attach", 3)]
    [InlineData(1, true, "@skip", 4)]
    [InlineData(5, true, null, 4)]
    [InlineData(1, false, null, 4)]
    [InlineData(1, true, null, 4, 2)]
    [InlineData(null, true, "attach", 4, 1, "melee")]
    [InlineData(null, true, null, 4, 1, "ranged")]
    public async Task AttachingSecretAgendaAtDeploymentRevealsTheHeldCard(
        int? cost, bool qualifies, string? response, double expectedInfluence, int requiredWidth = 1,
        string? unitAttackType = null)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            package["units"]![0]!["figures"] = 1;
            package["scenarios"]![0]!["script"]!["setup"]!["groups"] = JsonNode.Parse("""
                [{"ref":"patrol","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"}]
                """);
            var effect = JsonNode.Parse("""
                {"id":"inspection-attachment","schemaVersion":1,
                 "source":{"kind":"card","ref":"secret-agenda","groupAttachment":"available"},
                 "mode":"triggered","timing":["deploy.after"],"operations":[{"type":"attachToGroup"}]}
                """)!;
            effect["operations"]![0]!["baseSize"] = JsonSerializer.SerializeToNode(new { w = requiredWidth, h = 1 });
            if (unitAttackType is not null)
            {
                package["units"]![0]!["attack"]!["type"] = unitAttackType;
                effect["operations"]![0]!["attackType"] = "melee";
            }
            if (cost is { } influence)
                effect["operations"]![0]!["influenceCost"] = influence;
            if (!qualifies)
                effect["operations"]![0]!["tags"] = new JsonArray("维修");
            var effects = package["effects"]!.AsArray();
            effects.Add(effect);
            effects.Add(JsonNode.Parse("""
                {"id":"training-defeat","schemaVersion":1,"source":{"kind":"card","ref":"class-start"},
                 "mode":"activated","timing":["effect.activate"],
                 "operations":[{"type":"damage","target":{"kind":"context","selector":"activation.figure"},"amount":3}]}
                """));
            effects.Add(JsonNode.Parse("""
                {"id":"close-inspection","schemaVersion":1,
                 "source":{"kind":"card","ref":"secret-agenda","groupAttachment":"attached"},
                 "mode":"triggered","timing":["figure.defeated"],
                 "conditions":{"type":"all","all":[
                   {"type":"compare","ref":"defeat.lastInGroup","operator":"eq","value":true},
                   {"type":"compare","ref":"defeat.groupId","operator":"eq","value":{"ref":"source.attachedGroup"}}]},
                 "operations":[{"type":"finishAgenda","action":"choose"}]}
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
        Assert.Equal(4, await Influence());
        if (response is null)
        {
            Assert.Null(offered.Action.Choice);
            Assert.Contains(Cards(offered, "p1-hand"), card => card.OwnedCardId == cardId && !card.FaceUp);
            return;
        }
        var choice = Assert.IsType<ChoiceView>(offered.Action.Choice);
        var group = Assert.Single(offered.Groups, item => item.UnitDefId == "p1-unit-1");
        if (cost is { } paid)
            Assert.Contains(choice.Options!, option => option.Id == group.Id && option.Label.Contains($"支付 {paid} 点影响力"));
        var resolved = await officer.Apply(new
        {
            type = "choice.resolve", choiceId = choice.Id, optionId = response == "attach" ? group.Id : response,
            offered.Seq, requestId = Guid.NewGuid()
        }, game.Token);
        Assert.Equal(expectedInfluence, await Influence());
        if (response == "@skip")
        {
            Assert.Contains(Cards(resolved, "p1-hand"), card => card.OwnedCardId == cardId && !card.FaceUp);
            return;
        }

        Assert.Equal(group.Id, Assert.Single(Cards(resolved, "p1-play"), card => card.OwnedCardId == cardId).AttachedToGroupId);
        var reveal = Assert.Single(resolved.Log.SelectMany(l => l.Changes ?? []), c => c.Kind == "reveal");
        Assert.Equal("secret-agenda", reveal.CardId);
        Assert.Equal(("p1-hand", "attach", group.Id), (reveal.FromZoneId, reveal.Event, reveal.GroupId));
        Assert.Equal("stay", reveal.Destination);
        Assert.NotNull(reveal.RevealId);
        Assert.True(reveal.Order > 0);
        await using var hero = new TableSession(app, game.HeroId);
        await hero.Join(room, "运输队", "p2", game.Token);
        Assert.Equal(cardId, OwnedId(await game.Read(game.HeroHttp), "secret-agenda"));
        var seen = await hero.Apply(new { type = "activation.passTurn", seat = "p1", reason = "核对议程" }, game.Token);
        var shown = Assert.Single(seen.Log.SelectMany(l => l.Changes ?? []), c => c.RevealId == reveal.RevealId);
        Assert.Equal(("owned", "attach", group.Id), (shown.FromZoneId, shown.Event, shown.GroupId));
        var active = await officer.Apply(new { type = "activation.start", groupId = group.Id }, game.Token);
        var effect = Assert.Single(active.Action.Available, item => item.Type == "effect.activate");
        var defeated = await officer.Apply(new { type = "effect.activate", effectId = effect.Id }, game.Token);
        Assert.True(defeated.Figures.Single(item => item.GroupId == group.Id).Defeated);
        var finish = Assert.IsType<ChoiceView>(defeated.Action.Choice);
        Assert.Equal(["discard", "shuffle"], finish.Options!.Select(item => item.Id));
        var finished = await Choose(officer, defeated, "discard", game.Token);
        Assert.DoesNotContain(Cards(finished, "p1-play"), card => card.OwnedCardId == cardId);

        async Task<double> Influence() => (double)(await game.Read(game.OfficerHttp))["sides"]!["p1"]!["values"]!
            .AsArray().Single(value => (string?)value!["resource"] == "influence")!["value"]!;
    }

    [Fact]
    public async Task ActiveSecretAgendaUsesOnlyItsOwnMarkerAtItsCurrentCell()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        var token = game.Token;
        await game.Setup(configure: package =>
        {
            package["units"]![0]!["figures"] = 1;
            package["scenarios"]![0]!["script"]!["setup"]!["groups"] = JsonNode.Parse("""
                [{"ref":"patrol","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"}]
                """);
            package["dice"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"training","name":"训练骰","color":"#008844","pool":"attack",
                 "faces":[{"damage":1},{"damage":1},{"damage":1},{"damage":1},{"damage":1},{"damage":1}]}
                """));
            package["effects"] = JsonNode.Parse("""
                [
                  {"id":"place-signal","schemaVersion":1,
                   "source":{"kind":"card","ref":"secret-agenda","secretAgenda":true},
                   "mode":"activated","timing":["effect.activate"],
                   "conditions":{"type":"tag","ref":"activation.figure","tag":"操作员"},
                   "operations":[{"type":"placeToken","tokenDefId":"crate","linkToCard":true,
                     "destination":{"kind":"range","anchor":"activation.figure","range":1,"objectKind":"space"}}]},
                  {"id":"signal-pulse","schemaVersion":1,"source":{"kind":"card","ref":"secret-agenda"},
                   "mode":"triggered","timing":["round.end"],
                   "conditions":{"type":"hasTargets","target":{"kind":"context","selector":"source.placedToken","objectKind":"token"}},
                   "operations":[{"type":"roll","dice":["training"],"storeAs":"pulse","visibility":"all"},
                     {"type":"forEachTarget","target":{"kind":"range","anchor":"source.placedToken","range":1,"objectKind":"figure"},
                      "limit":16,"operations":[{"type":"damage","amount":{"ref":"pulse.damage"}}]}]}
                ]
                """);
            package["units"]![0]!["tags"] = new JsonArray("操作员");
        });
        var cardId = await HoldSecretAgenda(game);
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        await officer.Connect(room, "守卫", token);
        var initial = await hero.Join(room, "运输队", "p2", token);
        Assert.DoesNotContain(initial.Action.Available, option => option.Id.Contains("place-signal"));
        var group = Assert.Single(initial.Groups, item => item.UnitDefId == "p1-unit-1");
        await hero.Apply(new { type = "activation.passTurn", seat = "p1", reason = "核对议程" }, token);
        var active = await officer.Apply(new { type = "activation.start", groupId = group.Id, figureId = group.FigureIds[0] }, token);
        var effect = Assert.Single(active.Action.Available, option => option.Type == "effect.activate");
        var other = await hero.View(view => view.Seq == active.Seq, token);
        Assert.DoesNotContain(other.Action.Available, option => option.Id == effect.Id);
        Assert.DoesNotContain(Cards(other, "p1-hand"), card => card.OwnedCardId == cardId);
        var placing = await officer.Apply(new { type = "effect.activate", effectId = effect.Id }, token);
        var existingIds = initial.Tokens.Select(item => item.Id).ToHashSet();
        var placed = await Choose(officer, placing, placing.Action.Choice!.Options![0].Id, token);
        var marker = Assert.Single(placed.Tokens, item => !existingIds.Contains(item.Id));
        Assert.Contains(Cards(placed, "p1-play"), card => card.OwnedCardId == cardId && card.FaceUp);

        var nearbyFigures = placed.Figures.Where(item => item.Owner == "p2").Take(2).Select(item => item.Id).ToArray();
        Assert.Equal(2, nearbyFigures.Length);
        await hero.Apply(new { type = "figure.move", figureId = nearbyFigures[0], x = 10, y = 8, reason = "布置演习" }, token);
        await hero.Apply(new { type = "figure.move", figureId = nearbyFigures[1], x = 10, y = 9, reason = "布置演习" }, token);
        await officer.Apply(new { type = "token.move", tokenId = marker.Id, x = 10, y = 8 }, token);
        await officer.Apply(new { type = "round.end" }, token);
        var ended = await officer.Apply(new { type = "round.statusDone" }, token);
        Assert.Single(ended.Rolls);
        Assert.All(ended.Figures, item => Assert.Equal(nearbyFigures.Contains(item.Id) ? 1 : 0, item.Damage));

        await officer.Apply(new { type = "token.remove", tokenId = marker.Id }, token);
        await hero.Apply(new { type = "round.end" }, token);
        var later = await officer.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal(ended.Rolls.Select(roll => roll.Id), later.Rolls.Select(roll => roll.Id));
        Assert.All(later.Figures, item => Assert.Equal(nearbyFigures.Contains(item.Id) ? 1 : 0, item.Damage));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task DefeatResponseRefreshesOnlyAnEliminatedGroup(bool last, bool restricted = false)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        var token = game.Token;
        await game.Setup(configure: package =>
        {
            package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p2-unit-1")!["figures"] = 1;
            var patrol = package["units"]![0]!;
            patrol["figures"] = 2;
            patrol["reinforceCost"] = 2;
            patrol["tags"] = new JsonArray("守备");
            var script = package["scenarios"]![0]!["script"]!;
            script["regions"] = JsonNode.Parse("""
                [{"id":"depot","name":"仓库","cells":[[3,0],[4,0]]},
                 {"id":"parking","name":"停靠区","cells":[[0,0]]},
                 {"id":"arrival","name":"入口","cells":[[0,0]],"deployment":{"seat":"p1","active":true}}]
                """);
            script["setup"]!["groups"] = JsonNode.Parse("""
                [{"ref":"patrol","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"},
                 {"ref":"blocker","unitDefId":"p1-unit-2","seat":"p1","regionId":"parking"}]
                """);
            package["units"]![1]!["figures"] = 1;
            if (restricted)
                script["setup"]!["groups"]![0]![last ? "noRedeploy" : "noReinforce"] = true;
            package["effects"] = JsonNode.Parse("""
                [
                  {"id":"equipment","schemaVersion":1,"source":{"kind":"card","ref":"class-start","groupAttachment":"available"},
                   "mode":"triggered","timing":["deploy.after"],"operations":[{"type":"attachToGroup","tags":["守备"]}]},
                  {"id":"training-hit","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                   "mode":"activated","timing":["effect.activate"],
                   "conditions":{"type":"compare","ref":"activation.figure","operator":"eq","value":{"ref":"source.figure"}},
                   "operations":[{"type":"damage","target":{"kind":"self"},"amount":3}]},
                  {"id":"return-patrol","schemaVersion":1,
                   "source":{"kind":"card","ref":"secret-agenda","secretAgenda":true},
                   "mode":"triggered","timing":["figure.defeated"],
                   "conditions":{"type":"all","all":[
                     {"type":"compare","ref":"defeat.figure.reinforceCost","operator":"lte","value":3},
                     {"type":"tag","ref":"defeat.figure","tag":"守备"},
                     {"type":"compare","ref":"defeat.canRedeploy","operator":"eq","value":true}]},
                   "operations":[{"type":"choose","choiceId":"back","required":true,
                     "source":[{"id":"return","label":"调回"},{"id":"leave","label":"离场"}],"prompt":"是否调回"},
                     {"type":"if","condition":{"type":"compare","ref":"choice.back","operator":"eq","value":"return"},
                     "then":[{"type":"redeployDefeatedFigure"}]},{"type":"finishAgenda","action":"discard"}]}
                ]
                """);
        });
        await HoldSecretAgenda(game);
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        var view = await officer.Connect(room, "守卫", token);
        var group = Assert.Single(view.Groups, item => item.UnitDefId == "p1-unit-1");
        Task<TableView> Answer(TableView step, string id) => Choose(officer, step, id, token);
        static string? Attachment(TableView step) => step.Zones.Single(z => z.Id == "p1-play")
            .Cards.Single(c => c.DefId == "class-start").AttachedToGroupId;
        view = await Answer(view, group.Id);
        Assert.Equal(group.Id, Attachment(view));
        var heroes = await hero.Join(room, "运输队", "p2", token);
        var guide = heroes.Groups.Single(g => g.UnitDefId == "p2-unit-1");
        await hero.Apply(new { type = "activation.start", groupId = guide.Id }, token);
        await hero.Apply(new { type = "activation.end" }, token);
        var ids = group.FigureIds;
        view = await officer.Apply(new { type = "activation.start", groupId = group.Id, figureId = ids[0] }, token);
        async Task<TableView> Hit(TableView active)
        {
            var effect = Assert.Single(active.Action.Available, option => option.Type == "effect.activate");
            return await officer.Apply(new { type = "effect.activate", effectId = effect.Id }, token);
        }
        view = await Hit(view);
        if (last)
        {
            view = await Answer(view, "@skip");
            Assert.True(view.Figures.Single(f => f.Id == ids[0]).Defeated);
            view = await officer.Apply(new { type = "activation.figure", figureId = ids[1] }, token);
            view = await Hit(view);
        }
        var target = last ? ids[1] : ids[0];
        Assert.True(view.Figures.Single(f => f.Id == target).Defeated);
        if (restricted)
        {
            Assert.Null(view.Action.Choice);
            return;
        }
        view = await Answer(view, "play");
        view = await Answer(view, "return");
        while (view.Action.Choice is { } choice && !choice.Options!.Any(option => option.Id == group.Id))
            view = await Answer(view, choice.Options![0].Id);
        if (last)
        {
            Assert.Null(Attachment(view));
            Assert.Contains(view.Action.Choice!.Options!, option => option.Id == group.Id);
            view = await Answer(view, "@skip");
        }
        Assert.Null(view.Action.Choice);
        var returned = view.Figures.Single(f => f.Id == target);
        Assert.False(returned.Defeated);
        Assert.NotNull(returned.X);
        var result = view.Groups.Single(g => g.Id == group.Id);
        Assert.Equal(0, result.ActivationsUsed);
        Assert.False(result.Activated);
        Assert.Equal(last ? null : group.Id, Attachment(view));
        if (!last)
            Assert.Contains(target, view.Activation!.DoneFigureIds);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DefeatResponseRedeploysTheSameFigureOnlyWhenAnActivePointCanFitIt(bool activePoint)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        var token = game.Token;
        await game.Setup(configure: package =>
        {
            package["units"]![0]!["size"]!["w"] = 2;
            package["units"]![0]!["figures"] = 2;
            package["units"]![0]!["reinforceCost"] = 2;
            package["units"]![0]!["tags"] = new JsonArray("守备");
            var script = package["scenarios"]![0]!["script"]!;
            script["regions"] = JsonNode.Parse("""
                [{"id":"depot","name":"仓库","cells":[[3,0],[4,0],[5,0],[6,0]]},
                 {"id":"parking","name":"停靠区","cells":[[0,0]]},
                 {"id":"arrival","name":"入口","cells":[[0,0]],"deployment":{"seat":"p1","active":true}}]
                """);
            script["regions"]![2]!["deployment"]!["active"] = activePoint;
            script["setup"]!["groups"] = JsonNode.Parse("""
                [{"ref":"patrol","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"},
                 {"ref":"blocker","unitDefId":"p1-unit-2","seat":"p1","regionId":"parking"}]
                """);
            package["units"]![1]!["figures"] = 1;
            package["effects"] = JsonNode.Parse("""
                [
                  {"id":"training-hit","schemaVersion":1,"source":{"kind":"card","ref":"class-start"},
                   "mode":"activated","timing":["effect.activate"],
                   "conditions":{"type":"tag","ref":"activation.figure","tag":"守备"},
                   "operations":[{"type":"damage","target":{"kind":"context","selector":"activation.figure"},"amount":3}]},
                  {"id":"return-patrol","schemaVersion":1,
                   "source":{"kind":"card","ref":"secret-agenda","secretAgenda":true},
                   "mode":"triggered","timing":["figure.defeated"],
                   "conditions":{"type":"all","all":[
                     {"type":"compare","ref":"defeat.figure.reinforceCost","operator":"lte","value":3},
                     {"type":"tag","ref":"defeat.figure","tag":"守备"}]},
                   "operations":[{"type":"redeployDefeatedFigure"},{"type":"finishAgenda","action":"discard"}]}
                ]
                """);
        });
        var cardId = await HoldSecretAgenda(game);
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        var initial = await officer.Connect(room, "守卫", token);
        await hero.Join(room, "运输队", "p2", token);
        var group = Assert.Single(initial.Groups, item => item.UnitDefId == "p1-unit-1");
        var figureId = group.FigureIds[0];
        await hero.Apply(new { type = "activation.passTurn", seat = "p1", reason = "核对议程" }, token);
        var before = await officer.Apply(new { type = "activation.start", groupId = group.Id, figureId }, token);
        var effect = Assert.Single(before.Action.Available, option => option.Type == "effect.activate");
        var defeat = await officer.Apply(new { type = "effect.activate", effectId = effect.Id }, token);
        Assert.True(defeat.Figures.Single(item => item.Id == figureId).Defeated);
        if (!activePoint)
        {
            Assert.Null(defeat.Action.Choice);
            Assert.Contains(Cards(defeat, "p1-hand"), card => card.OwnedCardId == cardId && !card.FaceUp);
            Assert.NotEqual(figureId, defeat.Action.FigureId);
            return;
        }

        var returned = await Choose(officer, defeat, "play", token);
        while (returned.Action.Choice is { } choice)
            returned = await Choose(officer, returned, choice.Options![0].Id, token);

        var figure = Assert.Single(returned.Figures, item => item.Id == figureId);
        Assert.Equal(group.Id, figure.GroupId);
        Assert.False(figure.Defeated);
        Assert.Equal(0, figure.Damage);
        Assert.Equal(2, figure.W);
        Assert.True(figure.X > 0 || figure.Y > 0);
        Assert.Null(returned.Action.FigureId);
        Assert.Equal(figureId, Assert.Single(returned.Activation!.DoneFigureIds));
        Assert.Equal(before.Trackers.Single(item => item.Id == "threat").Value,
            returned.Trackers.Single(item => item.Id == "threat").Value);
        Assert.DoesNotContain(Cards(returned, "p1-play"), card => card.OwnedCardId == cardId);

        var undone = await officer.Apply(new { type = "undo" }, token);
        Assert.NotNull(undone.Action.Choice);
        Assert.Null(undone.Figures.Single(item => item.Id == figureId).X);
        undone = await officer.Apply(new { type = "undo" }, token);
        Assert.Equal(before.Figures.Single(item => item.Id == figureId).X,
            undone.Figures.Single(item => item.Id == figureId).X);
        Assert.Equal(figureId, undone.Action.FigureId);
        Assert.Contains(Cards(undone, "p1-hand"), card => card.OwnedCardId == cardId);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(1, "@skip")]
    [InlineData(1, "play")]
    [InlineData(1, "skip-both")]
    [InlineData(1, "skip-empty-agenda")]
    public async Task SecretAgendaPaysThreatOnlyAfterConfirmation(int threat, string? decision)
    {
        var order = decision is "skip-both" or "skip-empty-agenda";
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            package["units"]![0]!["figures"] = 1;
            package["scenarios"]![0]!["script"]!["setup"]!["groups"] = JsonNode.Parse("""
                [{"ref":"patrol","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"}]
                """);
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"signal-patrol","schemaVersion":1,
                 "source":{"kind":"card","ref":"secret-agenda","secretAgenda":true},
                 "mode":"triggered","timing":["activation.start"],"cost":{"type":"threat","amount":1},
                 "conditions":{"type":"compare","ref":"activation.seat","operator":"eq","value":"p1"},
                 "operations":[{"type":"changeMarker","target":{"kind":"context","selector":"activation.figure"},
                   "markerId":"signal","delta":1}]}
                """));
            if (order)
            {
                var agenda = package["effects"]!.AsArray().Last()!;
                agenda["orderBy"] = "controller";
                if (decision == "skip-empty-agenda")
                    agenda["operations"] = JsonNode.Parse("""
                        [{"type":"readyCard","zone":"p1-play","deckKind":"commanderClass"},
                         {"type":"finishAgenda","action":"choose"}]
                        """);
                package["effects"]!.AsArray().Add(JsonNode.Parse("""
                    {"id":"retire","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                     "mode":"triggered","timing":["activation.start"],"orderBy":"controller",
                     "operations":[{"type":"choose","choiceId":"leave","source":["发动"],"required":false,"prompt":"是否发动"},
                       {"type":"if","condition":{"type":"compare","ref":"choice.leave","operator":"eq","value":"发动"},
                        "then":[{"type":"defeat","target":{"kind":"self"}}]}]}
                    """));
            }
        });
        var cardId = await HoldSecretAgenda(game);
        var room = await game.Open("first");
        var token = game.Token;
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        var initial = await officer.Connect(room, "守卫", token);
        await hero.Join(room, "运输队", "p2", token);
        var influence = await Influence();
        if (Threat(initial) != threat)
            await officer.Apply(new { type = "tracker.set", trackerId = "threat", value = threat }, token);
        var group = Assert.Single(initial.Groups, item => item.UnitDefId == "p1-unit-1");
        var figureId = Assert.Single(group.FigureIds);
        await hero.Apply(new { type = "activation.passTurn", seat = "p1", reason = "核对议程" }, token);
        var offered = await officer.Apply(new { type = "activation.start", groupId = group.Id, figureId }, token);
        Assert.Equal(threat, Threat(offered));
        var other = await hero.View(view => view.Seq == offered.Seq, token);
        Assert.DoesNotContain(Cards(other, "p1-hand"), card => card.OwnedCardId == cardId);
        Assert.Null(other.Action.Choice?.Options);
        if (decision is null)
        {
            Assert.Null(offered.Action.Choice);
            Assert.Contains(Cards(offered, "p1-hand"), card => card.OwnedCardId == cardId && !card.FaceUp);
            return;
        }

        if (order)
        {
            var options = offered.Action.Choice!.Options!;
            Assert.Equal(3, options.Length);
            Assert.Single(options, option => option.Label.Contains("立即自毁"));
            Assert.Single(options, option => option.Id == "@skip");
            var skipped = await Choose(officer, offered, "@skip", token);
            Assert.Null(skipped.Action.Choice);
            Assert.Equal(threat, Threat(skipped));
            Assert.False(skipped.Figures.Single(item => item.Id == figureId).Defeated);
            Assert.Contains(Cards(skipped, "p1-hand"), card => card.OwnedCardId == cardId && !card.FaceUp);
            return;
        }

        var option = Assert.Single(offered.Action.Choice!.Options!, item => item.Id == "play");
        Assert.Contains("支付 1 点威胁", option.Label);
        var resolved = await Choose(officer, offered, decision, token);
        Assert.Equal(influence, await Influence());
        if (decision == "@skip")
        {
            Assert.Equal(threat, Threat(resolved));
            Assert.Contains(Cards(resolved, "p1-hand"), card => card.OwnedCardId == cardId && !card.FaceUp);
            return;
        }

        Assert.Equal(threat - 1, Threat(resolved));
        Assert.Contains(Cards(resolved, "p1-play"), card => card.OwnedCardId == cardId && card.FaceUp);
        Assert.Contains(resolved.Figures.Single(item => item.Id == figureId).Markers!, marker => marker.Id == "signal");
        var undone = await officer.Apply(new { type = "undo" }, token);
        Assert.Equal(threat, Threat(undone));
        Assert.Contains(Cards(undone, "p1-hand"), card => card.OwnedCardId == cardId);
        var retry = await officer.Apply(new { type = "activation.start", groupId = group.Id, figureId }, token);
        Assert.Contains(Assert.IsType<ChoiceView>(retry.Action.Choice).Options!, option => option.Id == "play");
        var replayed = await Choose(officer, retry, "play", token);
        Assert.Equal(threat - 1, Threat(replayed));
        Assert.Equal(1, Assert.Single(replayed.Figures.Single(item => item.Id == figureId).Markers!,
            marker => marker.Id == "signal").Count);

        async Task<double> Influence() => (double)(await game.Read(game.OfficerHttp))["sides"]!["p1"]!["values"]!
            .AsArray().Single(value => (string?)value!["resource"] == "influence")!["value"]!;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SecretAgendaRequiresAValidPairBeforeRevealing(bool adjacent)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            foreach (var unit in package["units"]!.AsArray().Where(unit =>
                         (string?)unit!["id"] is "p1-unit-1" or "p2-unit-1" or "p2-unit-3"))
                unit!["figures"] = 1;
            package["scenarios"]![0]!["script"]!["setup"]!["groups"] = JsonNode.Parse("""
                [{"ref":"patrol","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"}]
                """);
            var pairStart = JsonNode.Parse("""
                {"kind":"playerChoice","objectKind":"hero","seat":"p2",
                 "nearFigure":{"kind":"adjacent","objectKind":"hero","seat":"p2"}}
                """)!;
            var effect = JsonNode.Parse("""
                {"id":"relay-signal","schemaVersion":1,
                 "source":{"kind":"card","ref":"secret-agenda","secretAgenda":true},
                 "mode":"triggered","timing":["activation.start"],
                 "conditions":{"type":"hasTargets"},
                 "operations":[
                   {"type":"choose","choiceId":"first","required":true,"prompt":"选择第一位信号员"},
                   {"type":"choose","choiceId":"second","required":true,"prompt":"选择相邻信号员",
                    "source":{"kind":"adjacent","objectKind":"hero","seat":"p2","anchor":"choice.first"}},
                   {"type":"changeMarker","target":{"kind":"context","selector":"choice.second"},
                    "markerId":"signal","delta":1}]}
                """)!;
            effect["conditions"]!["target"] = pairStart;
            effect["operations"]![0]!["source"] = pairStart.DeepClone();
            package["effects"]!.AsArray().Add(effect);
        });
        var cardId = await HoldSecretAgenda(game);
        var room = await game.Open("first");
        var token = game.Token;
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        var initial = await officer.Connect(room, "守卫", token);
        await hero.Join(room, "运输队", "p2", token);
        var heroes = initial.Figures.Where(item => item.Owner == "p2").Select(item => item.Id).ToArray();
        Assert.Equal(2, heroes.Length);
        await hero.Apply(new { type = "figure.move", figureId = heroes[0], x = 10, y = 8, reason = "布置信号员" }, token);
        await hero.Apply(new { type = "figure.move", figureId = heroes[1], x = 10, y = adjacent ? 9 : 6, reason = "布置信号员" }, token);
        var patrol = Assert.Single(initial.Groups, item => item.UnitDefId == "p1-unit-1");
        await hero.Apply(new { type = "activation.passTurn", seat = "p1", reason = "核对议程" }, token);
        var offered = await officer.Apply(new { type = "activation.start", groupId = patrol.Id, figureId = patrol.FigureIds[0] }, token);
        Assert.Contains(Cards(offered, "p1-hand"), card => card.OwnedCardId == cardId && !card.FaceUp);
        if (!adjacent)
        {
            Assert.Null(offered.Action.Choice);
            return;
        }

        var choosingFirst = await Choose(officer, offered, "play", token);
        Assert.Contains(Cards(choosingFirst, "p1-play"), card => card.OwnedCardId == cardId && card.FaceUp);
        Assert.Equal(heroes.Order(), choosingFirst.Action.Choice!.Options!.Select(option => option.Id).Order());
        var choosingSecond = await Choose(officer, choosingFirst, heroes[0], token);
        Assert.Equal(heroes[1], Assert.Single(choosingSecond.Action.Choice!.Options!).Id);
        var resolved = await Choose(officer, choosingSecond, heroes[1], token);
        Assert.Contains(resolved.Figures.Single(item => item.Id == heroes[1]).Markers!, marker => marker.Id == "signal");
    }

    [Theory]
    [InlineData("discard")]
    [InlineData("shuffle")]
    public async Task UndoRestoresPrivatePlayChoiceForPublicHandAgenda(string finish)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        var token = game.Token;
        await game.Setup(configure: package => package["effects"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"repeat-watch","schemaVersion":1,
             "source":{"kind":"card","ref":"secret-agenda","secretAgenda":true},
             "mode":"triggered","timing":["round.end"],"cost":{"type":"influence","amount":1},
             "operations":[{"type":"resource","target":"owner","resourceId":"threat","delta":1},
                           {"type":"finishAgenda","action":"choose"}]}
            """)));
        var cardId = await HoldSecretAgenda(game);
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        await officer.Connect(room, "守卫", token);
        await hero.Join(room, "运输队", "p2", token);
        await hero.Apply(new { type = "round.end" }, token);
        var balance = await Influence();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var offered = await officer.Apply(new { type = "round.statusDone" }, token);
            var choice = Assert.IsType<ChoiceView>(offered.Action.Choice);
            Assert.Equal(["play", "@skip"], choice.Options!.Select(item => item.Id));
            var other = await hero.View(view => view.Seq == offered.Seq, token);
            Assert.Null(other.Action.Choice?.Options);
            var played = await Choose(officer, offered, "play", token);
            Assert.Equal(Threat(offered) + 1, Threat(played));
            Assert.Equal(balance - 1, await Influence());
            var finished = await Choose(officer, played, finish, token);
            Assert.DoesNotContain(Cards(finished, "p1-play"), card => card.OwnedCardId == cardId);
            var undone = await officer.Apply(new { type = "undo" }, token);
            Assert.Equal(balance, await Influence());
            Assert.Equal(Threat(offered), Threat(undone));
            var visible = await hero.View(view => view.Seq == undone.Seq, token);
            Assert.Contains(Cards(visible, "p1-hand"), card => card.OwnedCardId == cardId && card.FaceUp);
        }

        async Task<double> Influence() => (double)(await game.Read(game.OfficerHttp))["sides"]!["p1"]!["values"]!
            .AsArray().Single(value => (string?)value!["resource"] == "influence")!["value"]!;
    }

    [Theory]
    [InlineData("ready")]
    [InlineData("reserve")]
    [InlineData("open")]
    [InlineData("initial")]
    [InlineData("missingLink")]
    [InlineData("noPoint")]
    public async Task TemporaryDeploymentChecksRosterLinkAndSpaceBeforeRevealing(string scenario)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var units = package["units"]!.AsArray();
            var leader = units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
            leader["figures"] = 1;
            if (scenario != "missingLink")
                leader["tags"] = new JsonArray("Commander");
            var guest = units.Single(unit => (string?)unit!["id"] == "p1-unit-2")!;
            guest["figures"] = 1;
            guest["cost"] = 9;
            var script = package["scenarios"]![0]!["script"]!;
            script["statusPlacementAnywhere"] = scenario != "noPoint";
            if (scenario == "noPoint")
                script["regions"]!.AsArray().Add(JsonNode.Parse("""
                    {"id":"inactive","name":"封闭区","cells":[[2,0]],"deployment":{"seat":"p1","active":false}}
                    """));
            var groups = JsonNode.Parse("""
                [{"ref":"patrol","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"}]
                """)!.AsArray();
            if (scenario is "initial" or "reserve")
            {
                var group = new JsonObject { ["ref"] = "guest", ["unitDefId"] = "p1-unit-2", ["seat"] = "p1" };
                if (scenario == "reserve")
                    group["reserve"] = true;
                else
                    group["cells"] = JsonNode.Parse("[[0,0]]");
                groups.Add(group);
            }
            script["setup"]!["groups"] = groups;
            script["events"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"end-patrol","name":"演练结束","mode":"manual","when":{"type":"manual"},
                 "hint":{"text":"结算巡逻组伤害"},"actions":[{"type":"figure.adjust","groupRef":"patrol","damage":20}]}
                """));
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"dispatch","schemaVersion":1,"source":{"kind":"card","ref":"secret-agenda","secretAgenda":true},
                 "mode":"triggered","timing":["round.end"],"operations":[
                   {"type":"deployTemporaryUnit","unitDefId":"p1-unit-2","prompt":"选择关联棋子",
                    "linkTo":{"kind":"ally","objectKind":"figure","tags":["Commander"]}}]}
                """));
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"dispatch-end","schemaVersion":1,"source":{"kind":"card","ref":"secret-agenda"},
                 "mode":"triggered","timing":["figure.defeated"],
                 "conditions":{"type":"compare","ref":"defeat.figure","operator":"eq","value":{"ref":"source.deploymentLink"}},
                 "operations":[{"type":"finishAgenda","action":"discard"}]}
                """));
        });
        var cardId = await HoldSecretAgenda(game);
        var room = await game.Open("first");
        var token = game.Token;
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        var initial = await officer.Connect(room, "守卫", token);
        await hero.Join(room, "运输队", "p2", token);
        if (scenario == "open")
            await officer.Apply(new { type = "group.create", unitDefId = "p1-unit-2", owner = "p1" }, token);
        await officer.Apply(new { type = "round.end" }, token);
        var offered = await officer.Apply(new { type = "round.statusDone" }, token);
        Assert.Contains(Cards(offered, "p1-hand"), card => card.OwnedCardId == cardId && !card.FaceUp);
        if (scenario != "ready")
        {
            Assert.Null(offered.Action.Choice);
            return;
        }
        var placing = await Choose(officer, offered, "play", token);
        Assert.Contains(Cards(placing, "p1-play"), card => card.OwnedCardId == cardId && card.FaceUp);
        var deployed = await Choose(officer, placing, placing.Action.Choice!.Options!.First().Id, token);
        Assert.Contains(Cards(deployed, "p1-play"), card => card.OwnedCardId == cardId);
        var unit = Assert.Single(deployed.Figures, figure => figure.UnitDefId == "p1-unit-2");
        Assert.NotNull(unit.X);
        var linked = Assert.Single(initial.Figures, figure => figure.UnitDefId == "p1-unit-1");
        var gone = await officer.Apply(new { type = "story.trigger", eventId = "end-patrol" }, token);
        Assert.True(gone.Figures.Single(figure => figure.Id == linked.Id).Defeated);
        Assert.DoesNotContain(Cards(gone, "p1-play"), card => card.OwnedCardId == cardId);
        Assert.Null(gone.Figures.Single(figure => figure.Id == unit.Id).X);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublicDeploymentAgendaCanWaitUntilNextRoundAndDiscardAfterPlacement(bool reserved)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var guest = package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p1-unit-2")!;
            guest["figures"] = 1;
            guest["cost"] = 9;
            var script = package["scenarios"]![0]!["script"]!;
            script["statusPlacementAnywhere"] = true;
            if (reserved)
                script["setup"]!["groups"] = JsonNode.Parse("""
                    [{"ref":"guest","unitDefId":"p1-unit-2","seat":"p1","reserve":true}]
                    """);
            package["cards"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"dispatch","name":"派遣巡逻队","deck":"议程","side":"p1","preparation":{"agendaKind":"ongoing"}}
                """));
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"dispatch-start","schemaVersion":1,"source":{"kind":"card","ref":"dispatch"},
                 "mode":"triggered","timing":["round.start"],"cost":{"optional":true},"operations":[
                   {"type":"deployTemporaryUnit","unitDefId":"p1-unit-2","attackRestriction":"noneAllowed"},
                   {"type":"finishAgenda","action":"discard"}]}
                """));
        });
        var campaign = await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记已购议程", addCards = new[] { new { cardDefId = "dispatch" } }
        });
        var cardId = OwnedId(campaign, "dispatch");
        var token = game.Token;
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        var first = await officer.Connect(room, "守卫", token);
        var other = await hero.Join(room, "运输队", "p2", token);
        Assert.Contains(Cards(other, "p1-play"), c => c.OwnedCardId == cardId && c.FaceUp);
        if (reserved)
        {
            Assert.Null(first.Action.Choice);
            return;
        }
        Assert.Null(other.Action.Choice!.Options);
        var kept = await Choose(officer, first, "@skip", token);
        Assert.Contains(Cards(kept, "p1-play"), c => c.OwnedCardId == cardId);
        Assert.DoesNotContain(kept.Figures, f => f.UnitDefId == "p1-unit-2");
        await officer.Apply(new { type = "round.end" }, token);
        var offered = await officer.Apply(new { type = "round.statusDone" }, token);
        var placing = await Choose(officer, offered, "use", token);
        Assert.Contains(Cards(placing, "p1-play"), c => c.OwnedCardId == cardId);
        var done = await Choose(officer, placing, placing.Action.Choice!.Options!.First().Id, token);
        Assert.NotNull(Assert.Single(done.Figures, f => f.UnitDefId == "p1-unit-2").X);
        Assert.DoesNotContain(Cards(done, "p1-play"), c => c.OwnedCardId == cardId);
        Assert.Equal(placing.Trackers.Single(t => t.Id == "threat").Value, done.Trackers.Single(t => t.Id == "threat").Value);
        var undo = await officer.Apply(new { type = "undo" }, token);
        Assert.Contains(Cards(undo, "p1-play"), c => c.OwnedCardId == cardId);
        Assert.DoesNotContain(undo.Figures, f => f.UnitDefId == "p1-unit-2");
    }

    private static async Task<string> HoldSecretAgenda(PreparationGame game)
    {
        var campaign = await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记已购议程",
            addCards = new[] { new { cardDefId = "secret-agenda" } }
        });
        return OwnedId(campaign, "secret-agenda");
    }

    private static Task<TableView> Choose(TableSession player, TableView table, string optionId, CancellationToken token) =>
        player.Apply(new { type = "choice.resolve", choiceId = table.Action.Choice!.Id, optionId,
            table.Seq, requestId = Guid.NewGuid() }, token);

    [Theory]
    [InlineData("completed")]
    [InlineData("skipped")]
    [InlineData("missionEnded")]
    public async Task RoundStartGroupActivationResumesAgendaAfterItsOwnResolution(string status)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p1-unit-1")!;
            unit["figures"] = 2;
            var script = package["scenarios"]![0]!["script"]!;
            script["regions"]![0]!["cells"] = JsonNode.Parse("[[1,1],[2,1]]");
            script["setup"]!["groups"] = JsonNode.Parse("""
                [{"ref":"patrol","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"}]
                """);
            var effects = package["effects"]!.AsArray();
            effects.Add(JsonNode.Parse($$"""
                {"id":"round-opening-orders","schemaVersion":1,
                 "source":{"kind":"card","ref":"secret-agenda","secretAgenda":true},
                 "mode":"triggered","timing":["round.start"],
                 "operations":[
                   {"type":"insertGroupActivation","target":{"kind":"playerChoice","objectKind":"deploymentGroup"},
                    "optional":true,"storeAs":"opening"},
                   {"type":"if","condition":{"type":"compare","ref":"opening.status","operator":"eq","value":"{{status}}"},
                    "then":[{"type":"finishAgenda","action":"discard"}]}]}
                """));
            if (status == "skipped")
                effects.Add(JsonNode.Parse("""
                    {"id":"close-patrol-slot","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
                     "mode":"triggered","timing":["activation.beforeStart"],
                     "operations":[{"type":"exhaustGroup","groupRef":"activation.groupId"}]}
                    """));
            if (status == "completed")
                effects.Add(JsonNode.Parse("""
                    {"id":"confirm-patrol-report","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
                     "mode":"triggered","timing":["activation.groupEnd"],
                     "operations":[{"type":"choose","choiceId":"report","required":false,"prompt":"提交巡查报告",
                                    "source":[{"id":"confirm","label":"提交"}]}]}
                    """));
        });
        var adjusted = await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记已购议程",
            addCards = new[] { new { cardDefId = "secret-agenda" } }
        });
        var ownedId = OwnedId(adjusted, "secret-agenda");
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        var opening = await officer.Connect(room, "守卫", game.Token);
        var group = Assert.Single(opening.Groups, item => item.Owner == "p1");
        var offered = await Pick(officer, opening, "play", game.Token);
        var selected = await Pick(officer, offered, group.Id, game.Token);

        TableView resolved;
        switch (status)
        {
            case "skipped":
                Assert.Null(selected.Activation);
                Assert.True(selected.Groups.Single(item => item.Id == group.Id).Activated);
                resolved = selected;
                break;
            case "missionEnded":
                Assert.Equal(group.Id, selected.Activation?.GroupId);
                Assert.Contains(Cards(selected, "p1-play"), card => card.OwnedCardId == ownedId);
                resolved = await officer.Apply(new { type = "story.end", resultId = "done" }, game.Token);
                break;
            default:
                Assert.Null(selected.Activation?.FigureId);
                Assert.Contains(Cards(selected, "p1-play"), card => card.OwnedCardId == ownedId);
                var first = await officer.Apply(new { type = "activation.figure", figureId = group.FigureIds[1] }, game.Token);
                Assert.Equal(group.FigureIds[1], first.Activation?.FigureId);
                await officer.Apply(new { type = "activation.end" }, game.Token);
                var next = await officer.Apply(new { type = "activation.figure", figureId = group.FigureIds[0] }, game.Token);
                Assert.Equal(group.FigureIds[0], next.Activation?.FigureId);
                Assert.Contains(Cards(next, "p1-play"), card => card.OwnedCardId == ownedId);
                var waiting = await officer.Apply(new { type = "activation.end" }, game.Token);
                Assert.Contains(Cards(waiting, "p1-play"), card => card.OwnedCardId == ownedId);
                Assert.Contains(waiting.Action.Choice!.Options!, option => option.Id == "confirm");

                await using (var restarted = new TactableApp(app.DataPath))
                await using (var restored = new TableSession(restarted, game.OfficerId))
                {
                    var pending = await restored.Connect(room, "守卫", game.Token);
                    Assert.Equal(waiting.Action.Choice.Id, pending.Action.Choice!.Id);
                    var result = await restored.Do(new
                    {
                        type = "choice.resolve", choiceId = pending.Action.Choice.Id,
                        optionId = "confirm", pending.Seq, requestId = Guid.NewGuid()
                    }, game.Token);
                    Assert.True(result.Ok, result.Error);
                    resolved = await restored.View(view => view.Seq == result.Seq && view.Action.Choice is null, game.Token);
                    Assert.DoesNotContain(Cards(resolved, "p1-play"), card => card.OwnedCardId == ownedId);

                    var undone = await restored.Apply(new { type = "undo" }, game.Token);
                    Assert.Equal(group.FigureIds[0], undone.Activation?.FigureId);
                    Assert.Contains(Cards(undone, "p1-play"), card => card.OwnedCardId == ownedId);
                    var waitingAgain = await restored.Apply(new { type = "activation.end" }, game.Token);
                    resolved = await Pick(restored, waitingAgain, "confirm", game.Token);
                }
                break;
        }

        Assert.DoesNotContain(resolved.Zones.SelectMany(zone => zone.Cards), card => card.OwnedCardId == ownedId);
        Assert.DoesNotContain((await game.Read(game.OfficerHttp))["ownedCards"]!.AsArray(), card => (string?)card!["id"] == ownedId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(true, "skip")]
    [InlineData(true, "afterLoss")]
    [InlineData(true, "later")]
    public async Task SecretAgendaCanAttachDuringAnotherGroupsActivationAndIsDiscarded(bool endMission, string? when = null)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var units = package["units"]!.AsArray();
            var patrol = units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
            patrol["figures"] = 1;
            var leaders = units.Single(unit => (string?)unit!["id"] == "p1-unit-2")!;
            leaders["figures"] = 2;
            leaders["tags"] = new JsonArray("统领");
            package["scenarios"]![0]!["script"]!["regions"]![0]!["cells"] = JsonNode.Parse("[[1,1],[2,1],[3,1]]");
            package["scenarios"]![0]!["script"]!["setup"]!["groups"] = JsonNode.Parse("""
                [{"ref":"patrol","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"},
                 {"ref":"leaders","unitDefId":"p1-unit-2","seat":"p1","regionId":"depot"}]
                """);
            foreach (var effect in JsonNode.Parse("""
                [{"id":"attach-field-orders","schemaVersion":1,
                  "source":{"kind":"card","ref":"secret-agenda","groupAttachment":"available"},
                  "mode":"activated","timing":["effect.activate"],
                  "operations":[{"type":"attachToGroup","tags":["统领"]}]},
                 {"id":"read-field-orders","schemaVersion":1,"source":{"kind":"card","ref":"secret-agenda"},
                  "mode":"triggered","timing":["round.status"],
                  "operations":[{"type":"resource","target":"owner","resourceId":"threat","delta":1}]},
                 {"id":"discard-field-orders-after-defeat","schemaVersion":1,
                  "source":{"kind":"card","ref":"secret-agenda","groupAttachment":"attached"},
                  "mode":"triggered","timing":["figure.defeated"],
                  "conditions":{"type":"compare","ref":"defeat.lastInGroup","operator":"eq","value":true},
                  "operations":[{"type":"finishAgenda","action":"discard"}]},
                 {"id":"remove-leader-from-drill","schemaVersion":1,
                  "source":{"kind":"unit","ref":"p1-unit-1"},"mode":"activated","timing":["effect.activate"],
                  "operations":[{"type":"defeat","target":{"kind":"playerChoice","tags":["统领"]}}]},
                 {"id":"discard-field-orders-at-end","schemaVersion":1,"source":{"kind":"card","ref":"secret-agenda"},
                  "mode":"triggered","timing":["mission.end"],
                  "operations":[{"type":"finishAgenda","action":"discard"}]}]
                """)!.AsArray())
                package["effects"]!.AsArray().Add(effect!.DeepClone());
            if (when is not null)
            {
                leaders["reinforceCost"] = 1;
                package["scenarios"]![0]!["script"]!["statusPlacementAnywhere"] = true;
                package["effects"]!.AsArray().Single(effect => (string?)effect!["id"] == "attach-field-orders")!
                    ["operations"]![0]!["remainingFigures"] = 1;
                package["effects"]!.AsArray().Add(JsonNode.Parse("""
                    {"id":"offer-after-loss","schemaVersion":1,"source":{"kind":"card","ref":"secret-agenda",
                     "groupAttachment":"available","groupAttachmentSeat":"source"},
                     "mode":"triggered","timing":["figure.defeated"],
                     "operations":[{"type":"attachToGroup","tags":["统领"],"remainingFigures":1}]}
                    """));
                package["effects"]!.AsArray().Add(JsonNode.Parse("""
                    {"id":"limit-replacements","schemaVersion":1,
                     "source":{"kind":"card","ref":"secret-agenda","groupAttachment":"attached"},
                     "mode":"triggered","timing":["group.attached"],
                     "operations":[{"type":"setDeploymentGroupRestrictions","groupRef":"source.attachedGroup",
                       "noReinforce":true,"duration":{"type":"attachment"}}]}
                    """));
            }
        });
        var adjusted = await game.Change(game.OfficerHttp, "adjust", new
        {
            reason = "补记已购议程",
            addCards = new[] { new { cardDefId = "secret-agenda" } }
        });
        var ownedId = OwnedId(adjusted, "secret-agenda");
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        var initial = await officer.Connect(room, "守卫", game.Token);
        var joined = await hero.Join(room, "运输队", "p2", game.Token);
        Assert.DoesNotContain(initial.Action.Available, option => option.Type == "effect.activate");
        var heroGroup = joined.Groups.First(group => group.Owner == "p2");
        await hero.Apply(new { type = "activation.start", groupId = heroGroup.Id }, game.Token);
        await hero.Apply(new { type = "activation.end" }, game.Token);
        var patrolGroup = initial.Groups.Single(group => group.UnitDefId == "p1-unit-1");
        var targetGroup = initial.Groups.Single(group => group.UnitDefId == "p1-unit-2");
        var acting = await officer.Apply(new { type = "activation.start", groupId = patrolGroup.Id }, game.Token);
        TableView offered = acting;
        if (when is not null)
        {
            var remove = Assert.Single(acting.Action.Available, option => option.Type == "effect.activate");
            Assert.Contains("remove-leader", remove.Id);
            var first = await officer.Apply(new { type = "effect.activate", effectId = remove.Id }, game.Token);
            offered = await Pick(officer, first, targetGroup.FigureIds[0], game.Token);
            Assert.Equal([targetGroup.Id, "@skip"], offered.Action.Choice!.Options!.Select(option => option.Id));
            if (when == "skip")
            {
                await Pick(officer, offered, "@skip", game.Token);
                await officer.Apply(new { type = "activation.end" }, game.Token);
                var end = await hero.Apply(new { type = "round.end" }, game.Token);
                var allowed = await officer.View(view => view.Seq == end.Seq, game.Token);
                Assert.Contains(targetGroup.Id, allowed.StatusDeployment!.ReinforceableGroupIds);
                return;
            }
            if (when == "later")
                offered = await Pick(officer, offered, "@skip", game.Token);
        }
        if (when != "afterLoss")
        {
            var attach = Assert.Single(offered.Action.Available, option => option.Type == "effect.activate"
                && option.Id!.Contains("attach-field-orders", StringComparison.Ordinal));
            Assert.Equal(Assert.Single(offered.Zones.SelectMany(zone => zone.Cards), card => card.OwnedCardId == ownedId).Id, attach.CardId);
            offered = await officer.Apply(new { type = "effect.activate", effectId = attach.Id }, game.Token);
        }
        Assert.Equal([targetGroup.Id, "@skip"], offered.Action.Choice!.Options!.Select(option => option.Id));
        var hidden = await hero.View(table => table.Seq == offered.Seq, game.Token);
        Assert.Null(hidden.Action.Choice!.Options);
        Assert.DoesNotContain(Cards(hidden, "p1-play"), card => card.OwnedCardId == ownedId);
        var attached = await Pick(officer, offered, targetGroup.Id, game.Token);
        Assert.Equal(acting.Action.ActionsLeft, attached.Action.ActionsLeft);
        Assert.Equal(targetGroup.Id, Assert.Single(Cards(attached, "p1-play"), card => card.OwnedCardId == ownedId).AttachedToGroupId);
        Assert.Equal(ownedId, OwnedId(await game.Read(game.HeroHttp), "secret-agenda"));

        await officer.Apply(new { type = "activation.end" }, game.Token);
        var status = await hero.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal(Threat(attached) + 2, Threat(status));
        if (when is not null)
        {
            var deployment = await officer.View(view => view.Seq == status.Seq, game.Token);
            Assert.DoesNotContain(targetGroup.Id, deployment.StatusDeployment!.ReinforceableGroupIds);
        }

        TableView discarded;
        if (endMission)
        {
            discarded = await officer.Apply(new { type = "story.end", resultId = "done" }, game.Token);
        }
        else
        {
            await officer.Apply(new { type = "round.statusDone" }, game.Token);
            await hero.Apply(new { type = "activation.start", groupId = heroGroup.Id }, game.Token);
            await hero.Apply(new { type = "activation.end" }, game.Token);
            var next = await officer.Apply(new { type = "activation.start", groupId = patrolGroup.Id }, game.Token);
            var effect = Assert.Single(next.Action.Available, option => option.Type == "effect.activate");
            Assert.Null(effect.CardId);
            var first = await officer.Apply(new { type = "effect.activate", effectId = effect.Id }, game.Token);
            var partial = await Pick(officer, first, targetGroup.FigureIds[0], game.Token);
            Assert.Contains(Cards(partial, "p1-play"), card => card.OwnedCardId == ownedId);
            discarded = await officer.Apply(new { type = "effect.activate", effectId = effect.Id }, game.Token);
            Assert.Null(discarded.Action.Choice);
        }
        Assert.DoesNotContain(discarded.Zones.SelectMany(zone => zone.Cards), card => card.OwnedCardId == ownedId);
        Assert.DoesNotContain((await game.Read(game.HeroHttp))["ownedCards"]!.AsArray(),
            card => (string?)card!["id"] == ownedId);
        var undone = await officer.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(targetGroup.Id, Assert.Single(Cards(undone, "p1-play"), card => card.OwnedCardId == ownedId).AttachedToGroupId);
        Assert.Equal(ownedId, OwnedId(await game.Read(game.HeroHttp), "secret-agenda"));
    }

    [Fact]
    public async Task AgendaFinishesAfterInsertedMovesAndKeepsItsContinuationAcrossRestart()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!["figures"] = 1;
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"field-drill","schemaVersion":1,"source":{"kind":"card","ref":"secret-agenda","secretAgenda":true},
                 "mode":"triggered","timing":["round.end"],"conditions":{"type":"round","round":1},
                 "operations":[{"type":"forEachTarget","target":{"kind":"enemy","objectKind":"hero"},"limit":8,
                                 "operations":[{"type":"insertAction","actionKind":"move","points":1}]},
                               {"type":"waitForInsertedActions"},{"type":"finishAgenda","action":"choose"}]}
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
        await using var hero = new TableSession(app, game.HeroId);
        await officer.Connect(room, "守卫", game.Token);
        await hero.Join(room, "运输队", "p2", game.Token);
        await hero.Apply(new { type = "round.end" }, game.Token);
        var offered = await officer.Apply(new { type = "round.statusDone" }, game.Token);
        var played = await Pick(officer, offered, "play", game.Token);
        Assert.Equal("p2", played.Action.WaitingFor);
        Assert.Contains(Cards(played, "p1-play"), card => card.OwnedCardId == cardId);

        var firstMove = await hero.View(view => view.Seq == played.Seq && view.Action.Choice?.Kind == "action.inserted", game.Token);
        var destination = firstMove.Action.Choice!.Options!.First(option => option.Id.StartsWith("cell:"));
        var secondMove = await Pick(hero, firstMove, destination.Id, game.Token);
        Assert.Equal("action.inserted", secondMove.Action.Choice!.Kind);
        Assert.NotEqual(firstMove.Action.Choice.Id, secondMove.Action.Choice.Id);

        await using var restarted = new TactableApp(app.DataPath);
        await using var rejoinedHero = new TableSession(restarted, game.HeroId);
        await using var rejoinedOfficer = new TableSession(restarted, game.OfficerId);
        var restored = await rejoinedHero.Connect(room, "运输队", game.Token);
        Assert.Equal(secondMove.Action.Choice.Id, restored.Action.Choice!.Id);
        await rejoinedOfficer.Connect(room, "守卫", game.Token);

        var passed = await rejoinedHero.Do(new
        {
            type = "choice.resolve", choiceId = restored.Action.Choice.Id, optionId = "pass",
            restored.Seq, requestId = Guid.NewGuid()
        }, game.Token);
        Assert.True(passed.Ok, passed.Error);
        Assert.Equal(restored.Seq, passed.Seq);
        var finish = await rejoinedOfficer.View(view => view.Seq == passed.Seq, game.Token);
        Assert.Equal(1, finish.Round);
        Assert.Equal("p1", finish.Action.ActiveSeat);
        Assert.NotNull(finish.Action.Choice?.Options);
        Assert.Contains(finish.Action.Choice.Options, option => option.Id == "discard");
        Assert.Contains(Cards(finish, "p1-play"), card => card.OwnedCardId == cardId);
        var done = await Pick(rejoinedOfficer, finish, "discard", game.Token);
        Assert.Null(done.Action.Choice);
        Assert.Equal(2, done.Round);
        Assert.DoesNotContain(Cards(done, "p1-play"), card => card.OwnedCardId == cardId);
    }

    [Theory]
    [InlineData("@skip")]
    [InlineData("discard")]
    [InlineData("shuffle")]
    [InlineData("undo-play")]
    [InlineData("shuffle", true)]
    public async Task ResolvesSecretAgendaAndSavesCampaignChanges(string action, bool abandon = false)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package => package["effects"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"night-inspection","schemaVersion":1,"source":{"kind":"card","ref":"secret-agenda","secretAgenda":true},
             "mode":"triggered","timing":["round.end"],"cost":{"type":"influence","amount":2},
             "conditions":{"type":"round","round":1},
             "operations":[{"type":"resource","target":"owner","resourceId":"threat","delta":{"ref":"threat-level"}},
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
        await officer.Apply(new { type = "tracker.set", trackerId = "threat-level", value = 3 }, game.Token);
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
            var skipped = await Choose(officer, offered, action, game.Token);
            Assert.Equal(offered.Seq, skipped.Seq);
            Assert.Null(skipped.Action.Choice);
            Assert.Equal(initial.CampaignVersion, skipped.CampaignVersion);
            Assert.Equal(4, await Influence());
            AssertPrivate(await hero.View(table => table.Seq == skipped.Seq && table.Action.Choice is null, game.Token));
            return;
        }

        var played = await Choose(officer, offered, "play", game.Token);
        Assert.Equal(offered.Seq, played.Seq);
        Assert.Equal(Threat(offered) + 3, Threat(played));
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

        if (abandon)
        {
            var shuffled = await Choose(officer, played, action, game.Token);
            Assert.Equal(played.Seq, shuffled.Seq);
            Assert.Null(shuffled.Action.Choice);
            Assert.True(await IsInPool());
            Assert.DoesNotContain(cardId, (await game.Read(game.OfficerHttp))["ownedCards"]!.ToJsonString());

            game.Version = shuffled.CampaignVersion!.Value;
            const string reason = "补记手动收入";
            var corrected = await game.Change(game.OfficerHttp, "adjust", new
            {
                reason,
                values = new[] { new { resource = "influence", value = 3 } }
            });
            Assert.Equal(3, Balance(corrected["sides"], "p1", "influence"));
            var correctedHero = await game.Change(game.HeroHttp, "adjust", new
            {
                reason,
                values = new[] { new { resource = "credits", value = 76.5 } }
            });
            Assert.Equal(76.5, Balance(correctedHero["sides"], "p2", "credits"));

            await using var afterRestart = new TactableApp(app.DataPath);
            using var restartedOfficer = afterRestart.CreateClient();
            restartedOfficer.DefaultRequestHeaders.Add("X-Player-Id", game.OfficerId);
            using var archived = await restartedOfficer.PostAsync($"/api/rooms/{room}/archive", null, game.Token);
            Assert.Equal(HttpStatusCode.NoContent, archived.StatusCode);
            var campaign = await game.Read(restartedOfficer);
            Assert.Null(campaign["activeRoomId"]);
            Assert.Equal(5, Balance(campaign["sides"], "p1", "influence"));
            Assert.Equal(76.5, Balance(campaign["sides"], "p2", "credits"));
            Assert.Equal(cardId, OwnedId(campaign, "secret-agenda"));
            Assert.Equal("owner", (string?)campaign["ownedCards"]!.AsArray()
                .Single(card => (string?)card!["id"] == cardId)!["visibility"]);
            Assert.False(await IsInPool());
            Assert.Contains(campaign["preparation"]!["log"]!.AsArray(), entry => (string?)entry!["reason"] == reason);
            var task = Assert.Single(campaign["tasks"]!.AsArray())!;
            Assert.Equal("abandoned", (string?)task["status"]);
            Assert.Equal(4, Balance(task["before"], "p1", "influence"));
            Assert.Equal(75, Balance(task["before"], "p2", "credits"));
            Assert.True(JsonNode.DeepEquals(task["before"], task["after"]));
            game.Version = (int)campaign["version"]!;
            Assert.NotEqual(room, await game.Open("first", restartedOfficer));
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
        var finished = await Choose(rejoined, resumed, action, game.Token);
        Assert.Equal(resumed.Seq, finished.Seq);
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

        async Task<double> Influence() => Balance((await game.Read(game.OfficerHttp))["sides"], "p1", "influence");

        static double Balance(JsonNode? sides, string seat, string resource) => (double)sides![seat]!["values"]!
            .AsArray().Single(value => (string?)value!["resource"] == resource)!["value"]!;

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
        var line = Assert.Single(publicView.Log, entry => entry.Text.Contains("公开议程「保密巡查」"));
        var reveal = Assert.Single(line.Changes!);
        Assert.Equal("reveal", reveal.Kind);
        Assert.Equal("secret-agenda", reveal.CardId);
        Assert.Equal("stay", reveal.Destination);
        Assert.NotNull(reveal.RevealId);
        Assert.Equal(1, reveal.Order);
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
        Assert.Contains(discarded.Log.SelectMany(line => line.Changes ?? []),
            item => item.Kind == "cardMove" && item.ToZoneId == "removed" && item.CardId == "secret-agenda");
        Assert.DoesNotContain(Cards(discarded, "p1-play"), card => card.OwnedCardId == secretId);
        Assert.DoesNotContain(secretId, (await game.Read(game.HeroHttp))["ownedCards"]!.ToJsonString());
        await officer.Apply(new { type = "card.shuffle", zoneId = "p1-hand" }, game.Token);
        var restored = await hero.Apply(new { type = "undo", undoTargetId = discarded.UndoTarget!.Id }, game.Token);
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

    [Theory]
    [InlineData("forcedMission", "p1-unit-2")]
    [InlineData("sideMission", "p2-unit-1")]
    [InlineData("sideMission", null, "[]")]
    [InlineData("sideMission", null, "[\"p1-unit-1\",\"p1-unit-1\"]")]
    [InlineData("sideMission", null, "[\"p1-unit-1\",\"p2-unit-1\"]")]
    [InlineData("sideMission", "p1-unit-2", "[\"p1-unit-1\"]")]
    [InlineData("sideMission", null, "[\"p1-unit-1\"]", true)]
    public async Task OtherSideRewardRequiresSideAgendaAndCommanderUnit(
        string kind, string? unitId, string? units = null, bool withCard = false)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["cards"]!.AsArray().Add(new JsonObject
        {
            ["id"] = "side-award", ["name"] = "巡查", ["deck"] = "议程", ["side"] = "p1",
            ["preparation"] = new JsonObject
            {
                ["agendaKind"] = kind, ["missionId"] = "crate-run", ["otherSideMissionVillainUnitDefId"] = unitId,
                ["otherSideMissionVillainUnitDefIds"] = units is null ? null : JsonNode.Parse(units),
                ["otherSideMissionRewardCardDefId"] = withCard ? "p1-card-01" : null
            }
        });
        using var rejected = await StoryDataTests.Import(http, package);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Contains("其他支线奖励", await rejected.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("patrol", "units", true)]
    [InlineData("extra", "units", false)]
    [InlineData("patrol", "unit", true)]
    [InlineData("extra", "unit", false)]
    [InlineData("patrol", "card", true)]
    [InlineData("extra", "card", false)]
    [InlineData("patrol", null, false)]
    public async Task OtherSideRewardConsumesOnlyConfiguredUnplayedAgendas(string mission, string? kind, bool rewarded)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(agendaMissions: true, configure: package =>
        {
            var agenda = package["cards"]!.AsArray().Single(card => (string?)card!["id"] == "side-agenda")!["preparation"]!;
            if (kind == "unit")
                agenda["otherSideMissionVillainUnitDefId"] = "p1-unit-2";
            if (kind == "units")
                agenda["otherSideMissionVillainUnitDefIds"] = new JsonArray("p1-unit-1", "p1-unit-2");
            if (kind == "card")
                agenda["otherSideMissionRewardCardDefId"] = "deployment-award";
        });
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        var first = await game.Open("first");
        await officer.Connect(first, "守卫", game.Token);
        await hero.Join(first, "运输队", "p2", game.Token);
        game.Version = (await game.Settle(officer)).CampaignVersion!.Value;
        await game.Change(game.HeroHttp, "finish");
        var bought = await game.Change(game.OfficerHttp, "buy", new { cardDefId = "side-agenda" });
        var cardId = OwnedId(bought, "side-agenda");
        await game.Change(game.OfficerHttp, "finish");

        await using var main = new TableSession(app, game.OfficerId);
        await main.Connect(await game.Open("main"), "守卫", game.Token);
        game.Version = (await game.Settle(main)).CampaignVersion!.Value;
        Assert.Equal(cardId, OwnedId(await game.Read(game.OfficerHttp), "side-agenda"));

        await using var side = new TableSession(app, game.OfficerId);
        await side.Connect(await game.Open(mission, game.HeroHttp), "守卫", game.Token);
        var ended = await side.Apply(new { type = "story.end", resultId = "done" }, game.Token);
        var preview = ended.Story!.Result!.RewardPreview!;
        string[] expectedUnits = rewarded && kind == "units" ? ["p1-unit-1", "p1-unit-2"]
            : rewarded && kind == "unit" ? ["p1-unit-2"] : [];
        var grantsCard = rewarded && kind == "card";
        if (grantsCard)
            Assert.Equal("deployment-award", Assert.Single(preview.CardGrants!).CardDefId);
        else
            Assert.Null(preview.CardGrants);
        if (expectedUnits.Length > 0)
            Assert.Equal(expectedUnits, preview.EarnedVillainUnitDefIds);
        else
            Assert.Null(preview.EarnedVillainUnitDefIds);
        Assert.Equal(cardId, OwnedId(await game.Read(game.OfficerHttp), "side-agenda"));

        await side.Apply(new { type = "campaign.settle", campaignVersion = ended.CampaignVersion, sides = preview.Sides }, game.Token);
        var after = await game.Read(game.OfficerHttp);
        var retained = mission == "patrol" && kind is null;
        var awards = after["ownedCards"]!.AsArray().Where(card => (string?)card!["cardDefId"] == "deployment-award");
        Assert.Equal(grantsCard ? 1 : 0, awards.Count());
        Assert.Equal(retained, after["ownedCards"]!.AsArray().Any(card => (string?)card!["id"] == cardId));
        Assert.Equal(retained, after["story"]!["resolvedAgendaCardIds"]?.AsArray().Any(id => (string?)id == cardId) == true);
        await using var connection = new SqliteConnection($"Data Source={Path.Combine(app.DataPath, "tactable.db")}");
        await connection.OpenAsync(game.Token);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT json_extract(document, '$.story.earnedVillains') FROM campaigns";
        var earned = JsonNode.Parse((string)(await command.ExecuteScalarAsync(game.Token))!)!.AsArray();
        Assert.Equal(expectedUnits, earned.Select(unit => (string)unit!["unitDefId"]!).Order());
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
        private readonly CancellationTokenSource timeout = new(TimeSpan.FromSeconds(60));
        private string id = "";
        public CancellationToken Token => timeout.Token;
        public string OfficerId { get; } = Guid.NewGuid().ToString();
        public string HeroId { get; } = Guid.NewGuid().ToString();
        public HttpClient OfficerHttp { get; } = app.CreateClient();
        public HttpClient HeroHttp { get; } = app.CreateClient();
        public int Version { get; set; }
        public string Path => $"/api/campaigns/{id}";

        public async Task Setup(bool agendaMissions = false, Action<JsonObject>? configure = null, bool offerUpgrades = false)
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
            // 只测议程、商店或整备效果时，英雄职业组仅配初始牌，直接进入商店。
            if (!offerUpgrades)
                decks[1]!["cardIds"] = decks[1]!["startingCardIds"]!.DeepClone();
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

        public async Task JoinHero()
        {
            using var response = await HeroHttp.PostAsync($"{Path}/join", null, Token);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Token));
            var campaign = (await response.Content.ReadFromJsonAsync<JsonObject>(Token))!;
            Assert.Equal(++Version, (int)campaign["version"]!);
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

using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class CampaignEarnedDeploymentTests
{
    [Theory]
    [InlineData("missing", false)]
    [InlineData("record", true)]
    [InlineData("card", true)]
    public async Task OnlyEarnedUniqueUnitsCanJoinByHandOrPlan(string source, bool eligible)
    {
        await using var app = new TactableApp();
        using var game = new CampaignAgendaTests.PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var unit = package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p1-unit-2")!;
            unit["unique"] = true;
            unit["figures"] = 1;
            unit.AsObject().Remove("reinforceCost");
            unit["cardId"] = "driver";
            var cards = package["cards"]!.AsArray();
            cards.Add(JsonNode.Parse("""{"id":"driver","name":"驾驶员","deck":"奖励","side":"p1"}"""));
            if (source == "record")
                cards.Single(c => (string?)c!["id"] == "class-start")!["preparation"] = JsonNode.Parse("""
                    {"earnedVillainChoices":[{"unitDefIds":["p1-unit-2"],"prompt":"选择支援"}]}
                    """);
        });
        if (source == "record")
        {
            var setup = await game.Read(game.OfficerHttp);
            using var response = await game.OfficerHttp.PostAsJsonAsync($"{game.Path}/story/choice", new
            {
                version = game.Version, choiceId = (string?)setup["story"]!["choice"]!["id"], optionId = "p1-unit-2"
            }, game.Token);
            response.EnsureSuccessStatusCode();
            game.Version++;
        }
        if (source == "card")
            await game.Change(game.OfficerHttp, "adjust", new
            {
                reason = "补记部署奖励", addCards = new[] { new { cardDefId = "driver" } }
            });

        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        var initial = await officer.Connect(room, "守卫", game.Token);
        var other = await hero.Join(room, "运输队", "p2", game.Token);
        Assert.DoesNotContain("p1-unit-2", other.Story!.RosterExclusions ?? []);
        Assert.Equal(!eligible, initial.Story!.RosterExclusions?.Contains("p1-unit-2") == true);

        var planId = Guid.NewGuid();
        using var saved = await game.OfficerHttp.PutAsJsonAsync($"/api/plans/{planId}", new
        {
            name = "增援方案", packageId = "story-test",
            groups = new[] { new { unitDefId = "p1-unit-1", count = 1 }, new { unitDefId = "p1-unit-2", count = 1 } },
            cards = Array.Empty<object>()
        }, game.Token);
        saved.EnsureSuccessStatusCode();
        var plan = await officer.Do(new { type = "plan.apply", planId }, game.Token);
        Assert.Equal(eligible, plan.Ok);
        if (eligible)
            return;
        Assert.Contains("尚未取得", plan.Error);
        var single = await officer.Do(new { type = "group.create", unitDefId = "p1-unit-2", owner = "p1" }, game.Token);
        Assert.Contains("尚未取得", single.Error);
        var next = await officer.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, game.Token);
        Assert.Equal(initial.Groups.Count + 1, next.Groups.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartingPurchasedAndRewardUnitsSharePermanentDeploymentRecords(bool missionReward)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        await using var officer = new TableSession(app);
        await using var hero = new TableSession(app);
        using var officerHttp = app.CreateClient();
        using var heroHttp = app.CreateClient();
        officerHttp.DefaultRequestHeaders.Add("X-Player-Id", officer.PlayerId);
        heroHttp.DefaultRequestHeaders.Add("X-Player-Id", hero.PlayerId);
        var package = await CampaignPreparationTests.PreparationPackage(officerHttp);
        foreach (var unit in package["units"]!.AsArray())
            if ((string?)unit!["id"] is "p1-unit-2" or "p1-unit-3" or "p1-unit-4")
                unit["faction"] = (string?)unit["id"] == "p1-unit-2" ? "faction-a" : "faction-b";
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["groups"] = new JsonArray();
        script["results"]![0]!.AsObject().Remove("rewards");
        if (missionReward)
        {
            var unit = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-4")!.DeepClone();
            unit["id"] = "p1-unit-5";
            unit["name"] = "支援队";
            package["units"]!.AsArray().Add(unit);
            script["results"]![0]!["rewards"] = JsonNode.Parse("""
                [{"seat":"p1","kind":"earnedVillain","name":"支援队","unitDefId":"p1-unit-5"},
                 {"seat":"p1","kind":"earnedVillain","name":"支援队","unitDefId":"p1-unit-5","amount":1},
                 {"seat":"p1","kind":"earnedVillain","name":"已有后援","unitDefId":"p1-unit-2"},
                 {"seat":"p1","kind":"earnedVillain","name":"未获后援","unitDefId":"p1-unit-1",
                  "when":{"type":"not","condition":{"type":"result","resultId":"done"}}}]
                """);
        }
        var cards = package["cards"]!.AsArray();
        cards.Single(card => (string?)card!["id"] == "class-start")!["preparation"] = JsonNode.Parse("""
            {"earnedVillainChoices":[
              {"faction":"faction-a","unitDefIds":["p1-unit-2"],"prompt":"选择第一队"},
              {"faction":"faction-b","unitDefIds":["p1-unit-3","p1-unit-4"],"prompt":"选择第二队"}]}
            """);
        cards.Add(JsonNode.Parse("""
            {"id":"class-support","name":"后援训练","deck":"指挥职业","cost":1,"side":"p1",
             "preparation":{"earnedVillainChoices":[
               {"unitDefIds":["p1-unit-2","p1-unit-3","p1-unit-4"],"prompt":"选择新后援"}]}}
            """));
        package["storybooks"]![0]!["preparation"]!["decks"]![0]!["cardIds"]!.AsArray().Add("class-support");
        package["effects"] = JsonNode.Parse("""
            [{"id":"select-roster","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"script","visibility":"owner","timing":["mission.start"],
              "operations":[{"type":"selectOpenDeploymentGroups","unitDefIds":["p1-unit-1"],"count":1,"prompt":"选常规组"}]},
             {"id":"extra-roster","schemaVersion":1,"source":{"kind":"card","ref":"class-start"},
              "mode":"triggered","visibility":"owner","timing":["mission.openDeployment"],
              "operations":[{"type":"addEarnedVillainOpenGroup","prompt":"选额外组"}]}]
            """);
        using var imported = await StoryDataTests.Import(officerHttp, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        var side = new { values = Array.Empty<object>(), items = Array.Empty<object>() };
        using var created = await officerHttp.PostAsJsonAsync("/api/campaigns", new
        {
            name = "补给点行动", packageId = "story-test", storybookId = "depot", seat = "p1",
            sides = new { p1 = side, p2 = side }, heroes = StoryDataTests.Heroes()
        }, token);
        created.EnsureSuccessStatusCode();
        var initial = (await created.Content.ReadFromJsonAsync<JsonObject>(token))!;
        var campaignId = (string)initial["id"]!;
        var path = $"/api/campaigns/{campaignId}";
        var setup = await Change(officerHttp, "preparation/setup", new
        {
            version = (int)initial["version"]!, choiceId = (string?)initial["story"]?["choice"]?["id"],
            commanderDeckId = "commander", agendaSetIds = new[] { "agenda" }
        });
        Assert.True((bool)setup["preparation"]!["choiceRequired"]!);
        Assert.Null(setup["preparation"]!["status"]);
        Assert.Equal(new[] { "p1-unit-2" }, Options(setup));
        using var blocked = await Open("first");
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        var second = await Choose(setup, "p1-unit-2");
        Assert.Equal(new[] { "p1-unit-3", "p1-unit-4" }, Options(second));
        var ready = await Choose(second, "p1-unit-4");
        Assert.Null(ready["story"]!["choice"]);

        var firstRoom = await RoomId("first");
        var first = await officer.Connect(firstRoom, "守卫", token);
        await hero.Join(firstRoom, "运输队", "p2", token);
        var extra = await Resolve(first, "unit:p1-unit-1");
        Assert.Equal(new[] { "p1-unit-2", "p1-unit-4" },
            extra.Action.Choice!.Options!.Select(option => option.Id));
        var deployed = await Resolve(extra, "p1-unit-4");
        Assert.Contains(deployed.Groups, group => group.UnitDefId == "p1-unit-4");
        var heroes = await hero.Invoke<TableView>("JoinRoom", [firstRoom, hero.PlayerId, "运输队"], token);
        Assert.DoesNotContain(heroes.Groups, group => group.UnitDefId == "p1-unit-4");

        var ended = await officer.Apply(new { type = "story.end", resultId = "done" }, token);
        if (missionReward)
        {
            Assert.Equal(new[] { "p1-unit-5", "p1-unit-2" }, ended.Story!.Result!.RewardPreview!.EarnedVillainUnitDefIds);
            var heroPreview = (await hero.View(view => view.Seq == ended.Seq, token)).Story!.Result!.RewardPreview!;
            Assert.Null(heroPreview.EarnedVillainUnitDefIds);
            Assert.DoesNotContain(heroPreview.Calculations!, calculation => calculation.Text.Contains("永久取得单位"));
            Assert.Equal(2, (await EarnedRecords()).Count);
            await officer.Apply(new { type = "undo" }, token);
            Assert.Equal(2, (await EarnedRecords()).Count);
            ended = await officer.Apply(new { type = "story.end", resultId = "done" }, token);
        }
        var settled = await officer.Apply(new
        {
            type = "campaign.settle", sides = ended.Story!.Result!.RewardPreview!.Sides
        }, token);
        if (missionReward)
        {
            var earnedRecords = await EarnedRecords();
            Assert.Equal(3, earnedRecords.Count);
            var rewardRecord = Assert.Single(earnedRecords, record => (string?)record!["unitDefId"] == "p1-unit-5");
            Assert.Null(rewardRecord!["sourceCardId"]);
            Assert.Contains(settled.Log, entry => entry.Text.Contains("永久取得单位「支援队」"));
        }
        var upgraded = await Change(heroHttp, "preparation/finish-class", new { version = settled.CampaignVersion });
        var heroFinished = await Change(heroHttp, "preparation/finish", new { version = (int)upgraded["version"]! });
        var bought = await Buy(heroFinished);
        Assert.True((bool)bought["preparation"]!["choiceRequired"]!);
        Assert.Equal(new[] { "p1-unit-3" }, Options(bought));
        var chosen = await Choose(bought, "p1-unit-3");
        var undone = await Change(officerHttp, "preparation/undo", new { version = (int)chosen["version"]! });
        var repurchased = await Buy(undone);
        Assert.Equal(new[] { "p1-unit-3" }, Options(repurchased));
        await Choose(repurchased, "p1-unit-3");

        var restored = (await officerHttp.GetFromJsonAsync<JsonObject>(path, token))!;
        var officerUpgraded = await Change(officerHttp, "preparation/finish-class", new { version = (int)restored["version"]! });
        await Change(officerHttp, "preparation/finish", new { version = (int)officerUpgraded["version"]! });
        var secondRoom = await RoomId("next");
        var next = await officer.Invoke<TableView>("JoinRoom", [secondRoom, officer.PlayerId, "守卫"], token);
        var nextExtra = await Resolve(next, "unit:p1-unit-1");
        var expected = missionReward
            ? new[] { "p1-unit-2", "p1-unit-3", "p1-unit-4", "p1-unit-5" }
            : new[] { "p1-unit-2", "p1-unit-3", "p1-unit-4" };
        Assert.Equal(expected, nextExtra.Action.Choice!.Options!.Select(option => option.Id));

        async Task<JsonArray> EarnedRecords()
        {
            await using var connection = new SqliteConnection($"Data Source={Path.Combine(app.DataPath, "tactable.db")}");
            await connection.OpenAsync(token);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT json_extract(document, '$.story.earnedVillains') FROM campaigns WHERE id = $id";
            command.Parameters.AddWithValue("$id", campaignId);
            return JsonNode.Parse((string)(await command.ExecuteScalarAsync(token))!)!.AsArray();
        }

        static IEnumerable<string?> Options(JsonObject saved) =>
            saved["story"]!["choice"]!["options"]!.AsArray().Select(option => (string?)option!["id"]);

        Task<HttpResponseMessage> Open(string missionId) =>
            officerHttp.PostAsJsonAsync("/api/rooms", new { name = "补给点", mode = "campaign", campaignId, missionId }, token);

        async Task<string> RoomId(string missionId)
        {
            using var opened = await Open(missionId);
            Assert.True(opened.IsSuccessStatusCode, await opened.Content.ReadAsStringAsync(token));
            return (string)(await opened.Content.ReadFromJsonAsync<JsonObject>(token))!["roomId"]!;
        }

        async Task<JsonObject> Change(HttpClient client, string action, object payload)
        {
            using var response = await client.PostAsJsonAsync($"{path}/{action}", payload, token);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(token));
            return (await response.Content.ReadFromJsonAsync<JsonObject>(token))!;
        }

        Task<JsonObject> Choose(JsonObject saved, string optionId) =>
            Change(officerHttp, "story/choice", new
            {
                version = (int)saved["version"]!, choiceId = (string?)saved["story"]!["choice"]!["id"], optionId
            });

        Task<JsonObject> Buy(JsonObject saved) => Change(officerHttp, "preparation/buy",
            new { version = (int)saved["version"]!, cardDefId = "class-support" });

        async Task<TableView> Resolve(TableView view, string optionId)
        {
            var choiceId = view.Action.Choice!.Id;
            var result = await officer.Do(new
            {
                type = "choice.resolve", choiceId, optionId, seq = view.Seq, requestId = Guid.NewGuid()
            }, token);
            Assert.True(result.Ok, result.Error);
            // 开场待选共用 seq。用当前待选编号排除入座时已排队的旧投影。
            return await officer.View(updated => updated.Seq == result.Seq && updated.Action.Choice?.Id != choiceId, token);
        }
    }

    [Theory]
    [InlineData("missingUnit")]
    [InlineData("heroUnit")]
    [InlineData("otherMode")]
    [InlineData("wrongSeat")]
    [InlineData("wrongKind")]
    [InlineData("multiple")]
    [InlineData("scaled")]
    [InlineData("tracker")]
    [InlineData("heroScoped")]
    [InlineData("deferred")]
    public async Task RejectsInvalidEarnedUnitRewards(string invalid)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await CampaignPreparationTests.PreparationPackage(http);
        var reward = JsonNode.Parse("""
            {"seat":"p1","kind":"earnedVillain","name":"支援队","unitDefId":"p1-unit-2"}
            """)!;
        switch (invalid)
        {
            case "missingUnit": reward["unitDefId"] = "absent"; break;
            case "heroUnit": reward["unitDefId"] = "p2-unit-3"; break;
            case "otherMode":
                package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-2")!["mode"] = "skirmish";
                break;
            case "wrongSeat": reward["seat"] = "p2"; break;
            case "wrongKind": reward["kind"] = "value"; reward["amount"] = 1; break;
            case "multiple": reward["amount"] = 2; break;
            case "scaled": reward["unit"] = "perHero"; break;
            case "tracker": reward["trackerId"] = "threat-level"; break;
            case "heroScoped": reward["heroUnitDefId"] = "p2-unit-3"; break;
            case "deferred": reward["mayDefer"] = true; break;
        }
        package["scenarios"]![0]!["script"]!["results"]![0]!["rewards"] = new JsonArray(reward);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.Equal(HttpStatusCode.BadRequest, imported.StatusCode);
    }

}

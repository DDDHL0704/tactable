using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class CampaignEarnedDeploymentTests
{
    [Fact]
    public async Task StartingAndPurchasedCardsEarnUnitsBeforeLaterMissionsSelectExtraGroups()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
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
        var settled = await officer.Apply(new
        {
            type = "campaign.settle", sides = ended.Story!.Result!.RewardPreview!.Sides
        }, token);
        var heroFinished = await Change(heroHttp, "preparation/finish", new { version = settled.CampaignVersion });
        var bought = await Buy(heroFinished);
        Assert.True((bool)bought["preparation"]!["choiceRequired"]!);
        Assert.Equal(new[] { "p1-unit-3" }, Options(bought));
        var chosen = await Choose(bought, "p1-unit-3");
        var undone = await Change(officerHttp, "preparation/undo", new { version = (int)chosen["version"]! });
        var repurchased = await Buy(undone);
        Assert.Equal(new[] { "p1-unit-3" }, Options(repurchased));
        await Choose(repurchased, "p1-unit-3");

        var restored = (await officerHttp.GetFromJsonAsync<JsonObject>(path, token))!;
        await Change(officerHttp, "preparation/finish", new { version = (int)restored["version"]! });
        var secondRoom = await RoomId("next");
        var next = await officer.Invoke<TableView>("JoinRoom", [secondRoom, officer.PlayerId, "守卫"], token);
        var nextExtra = await Resolve(next, "unit:p1-unit-1");
        Assert.Equal(new[] { "p1-unit-2", "p1-unit-3", "p1-unit-4" },
            nextExtra.Action.Choice!.Options!.Select(option => option.Id));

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
}

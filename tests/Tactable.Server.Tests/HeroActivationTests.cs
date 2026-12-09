using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class HeroActivationTests
{
    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5)]
    public async Task StoryCampaignRejectsInvalidHeroCount(int? count)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        using var imported = await StoryDataTests.Import(http, await StoryDataTests.StoryPackage(http));
        imported.EnsureSuccessStatusCode();
        http.DefaultRequestHeaders.Add("X-Player-Id", Guid.NewGuid().ToString());

        using var response = await CreateCampaign(http, count, "depot", CancellationToken.None);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal("战役需要 2～4 名英雄", (string?)error!["error"]);

        using var ordinary = await CreateCampaign(http, count, null, CancellationToken.None);
        Assert.Equal(HttpStatusCode.Created, ordinary.StatusCode);
    }

    [Theory]
    [InlineData(2, 10)]
    [InlineData(3, 3)]
    [InlineData(4, 0)]
    [InlineData(3, 3, true)]
    public async Task HeroCardsApplyHealthAndActivationAtMissionStart(int count, int bonus, bool stackHealth = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await using var officer = new TableSession(app);
        await using var hero = new TableSession(app);
        http.DefaultRequestHeaders.Add("X-Player-Id", officer.PlayerId);
        var package = await CampaignPreparationTests.PreparationPackage(http);
        var health = (int)package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-3")!["health"]!;
        package["cards"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"veteran-bonus","name":"资深巡查","deck":"奖励","side":"p2","preparation":{"heroMods":{"health":10,"activation":"extra"}}}
            """));
        package["cards"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"team-bonus","name":"协作巡查","deck":"奖励","side":"p2","preparation":{"heroMods":{"health":3,"activation":"rotatingExtra"}}}
            """));
        package["storybooks"]![0]!["preparation"]!["startingAwards"] = JsonNode.Parse("""
            [
              {"heroCount":2,"eachHeroCardIds":["veteran-bonus"]},
              {"heroCount":3,"eachHeroCardIds":["team-bonus"]}
            ]
            """);
        if (stackHealth)
        {
            var reward = package["cards"]!.AsArray().Single(card => (string?)card!["id"] == "reward")!;
            reward["preparation"] = JsonNode.Parse("""{"heroMods":{"health":2}}""");
            package["storybooks"]![0]!["preparation"]!["startingAwards"]![1]!["eachHeroCardIds"]!.AsArray().Add("reward");
        }

        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();
        using var created = await CreateCampaign(http, count, "depot", token);
        created.EnsureSuccessStatusCode();
        var campaignId = (string)(await created.Content.ReadFromJsonAsync<JsonObject>(token))!["id"]!;
        var prepPath = $"/api/campaigns/{campaignId}/preparation";
        using var setup = await http.PostAsJsonAsync($"{prepPath}/setup",
            new { version = 0, commanderDeckId = "commander", agendaSetIds = new[] { "agenda" } }, token);
        setup.EnsureSuccessStatusCode();
        using var opened = await http.PostAsJsonAsync("/api/rooms",
            new { name = "补给点", mode = "campaign", campaignId, missionId = "first", version = 1 }, token);
        opened.EnsureSuccessStatusCode();
        var roomId = (string)(await opened.Content.ReadFromJsonAsync<JsonObject>(token))!["roomId"]!;
        var initial = await officer.Connect(roomId, "守卫", token);
        await hero.Join(roomId, "巡查队", "p2", token);

        var groups = initial.Groups.Where(group => group.Owner == "p2").ToArray();
        Assert.Equal(count, groups.Length);
        for (var index = 0; index < groups.Length; index++)
        {
            var group = groups[index];
            var figure = Assert.Single(initial.Figures, figure => figure.GroupId == group.Id);
            var totalBonus = bonus + (stackHealth ? 2 : 0);
            Assert.Equal(totalBonus == 0 ? null : health + totalBonus, figure.Health);
            Assert.Equal(0, figure.Damage);
            Assert.Equal(count == 2 || count == 3 && index == 0 ? 2 : 1, group.ActivationTokens);
            Assert.Equal(0, group.ActivationsUsed);
        }

        if (count != 3 || stackHealth)
            return;

        var groupId = groups[0].Id;
        await hero.Apply(new { type = "group.setActivated", groupId, activated = true }, token);
        await hero.Apply(new { type = "activation.start", groupId }, token);
        var second = await officer.Apply(new { type = "round.end" }, token);
        Assert.Null(second.Activation);
        Assert.All(second.Groups, group =>
        {
            Assert.False(group.Activated);
            Assert.Equal(0, group.ActivationsUsed);
            Assert.Equal(group.Id == groups[1].Id ? 2 : 1, group.ActivationTokens);
        });
        Assert.Contains(second.Log, entry => entry.Seq == second.Seq && entry.Text.Contains("额外激活标记交给"));

        var undone = await hero.Apply(new { type = "undo" }, token);
        Assert.Equal(new ActivationView(groupId, "p2", 2), undone.Activation);
        var restored = undone.Groups.Single(group => group.Id == groupId);
        Assert.Equal(2, restored.ActivationTokens);
        Assert.Equal(1, restored.ActivationsUsed);

        await officer.Apply(new { type = "round.end" }, token);
        var third = await officer.Apply(new { type = "round.end" }, token);
        Assert.Equal(groups[2].Id, Assert.Single(third.Groups, group => group.ActivationTokens == 2).Id);
        var wrap = await officer.Apply(new { type = "round.end" }, token);
        Assert.Equal(groupId, Assert.Single(wrap.Groups, group => group.ActivationTokens == 2).Id);
    }

    [Fact]
    public async Task PlayersSeeCurrentActivationAndCanSpendTwoMarkersInOneRound()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var roomId = await TableSession.Create(http, token);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(roomId, "红方", "p1", token);
        await blue.Join(roomId, "蓝方", "p2", token);
        var table = await red.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var groupId = Assert.Single(table.Groups).Id;
        Assert.False((await blue.Do(new { type = "group.setActivationTokens", groupId, tokens = 2 }, token)).Ok);
        Assert.False((await red.Do(new { type = "group.setActivationTokens", groupId, tokens = 4 }, token)).Ok);
        await red.Apply(new { type = "group.setActivationTokens", groupId, tokens = 2 }, token);

        var start = await red.Apply(new { type = "activation.start", groupId }, token);
        Assert.Equal(new ActivationView(groupId, "p1", 2), start.Activation);
        Assert.Equal(start.Activation, (await blue.View(view => view.Seq == start.Seq, token)).Activation);
        Assert.False((await red.Do(new { type = "activation.start", groupId }, token)).Ok);
        Assert.False((await blue.Do(new { type = "activation.end" }, token)).Ok);
        Assert.False((await red.Do(new { type = "activation.setActions", actionsLeft = -1 }, token)).Ok);
        var spent = await red.Apply(new { type = "activation.setActions", actionsLeft = 0 }, token);
        Assert.Equal(0, spent.Activation?.ActionsLeft);
        var restored = await red.Apply(new { type = "activation.setActions", actionsLeft = 1 }, token);
        Assert.Equal(1, restored.Activation?.ActionsLeft);
        Assert.Equal(0, (await blue.Apply(new { type = "undo" }, token)).Activation?.ActionsLeft);

        var first = await red.Apply(new { type = "activation.end" }, token);
        Assert.Null(first.Activation);
        Assert.False(Assert.Single(first.Groups).Activated);
        Assert.Equal(1, Assert.Single(first.Groups).ActivationsUsed);
        await red.Apply(new { type = "activation.start", groupId }, token);
        var second = await red.Apply(new { type = "activation.end" }, token);
        Assert.True(Assert.Single(second.Groups).Activated);
        Assert.Equal(2, Assert.Single(second.Groups).ActivationsUsed);
        Assert.Contains(second.Log, entry => entry.Seq == second.Seq && entry.Text.EndsWith("激活 2/2"));
        Assert.False((await red.Do(new { type = "activation.start", groupId }, token)).Ok);
        Assert.Equal(2, Assert.Single((await red.Apply(new { type = "group.setActivated", groupId, activated = true }, token)).Groups).ActivationsUsed);

        var reset = await red.Apply(new { type = "group.setActivated", groupId, activated = false }, token);
        Assert.Equal(1, Assert.Single(reset.Groups).ActivationsUsed);
        var round = await red.Apply(new { type = "round.end" }, token);
        Assert.Null(round.Activation);
        Assert.Equal(0, Assert.Single(round.Groups).ActivationsUsed);
        Assert.Equal(2, Assert.Single(round.Groups).ActivationTokens);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void OldGroupSnapshotsPreserveActivatedState(bool activated, int used)
    {
        var old = new { id = "guard", owner = "p1", unitDefId = "guard", label = "守卫", activated, figureIds = Array.Empty<string>() };
        var group = JsonSerializer.Deserialize<GroupView>(JsonSerializer.Serialize(old), JsonSerializerOptions.Web)!;
        Assert.Equal(1, group.ActivationTokens);
        Assert.Equal(used, group.ActivationsUsed);
        Assert.Equal(activated, group.Activated);
    }

    private static Task<HttpResponseMessage> CreateCampaign(HttpClient http, int? count, string? storybookId, CancellationToken token)
    {
        var side = new { values = Array.Empty<object>(), items = Array.Empty<object>() };
        return http.PostAsJsonAsync("/api/campaigns", new
        {
            name = "补给点行动", packageId = "story-test", storybookId, seat = "p1",
            heroes = count is { } number ? StoryDataTests.Heroes(number) : null,
            sides = new { p1 = side, p2 = side }
        }, token);
    }
}

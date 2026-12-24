using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class CampaignRewardCardChoiceTests
{
    private const string Choices = """["reward","spare-lamp","spare-rope"]""";

    // 自动判出结局和手动指定结局都要问，已经拥有的「备用工具」不再列出。
    [Theory]
    [InlineData("auto")]
    [InlineData("manual")]
    public async Task OwningSeatPicksOneCardItDoesNotOwn(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await using var officer = new TableSession(app);
        await using var hero = new TableSession(app);
        http.DefaultRequestHeaders.Add("X-Player-Id", officer.PlayerId);
        var package = await Package(http, Choices);
        var result = package["scenarios"]![0]!["script"]!["results"]![0]!;
        if (mode == "auto")
        {
            result["mode"] = "auto";
            result["when"] = JsonNode.Parse("""{"type":"timing","timing":"round.status"}""");
        }
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();
        var side = new { values = Array.Empty<object>(), items = Array.Empty<object>() };
        var campaign = await Post(http, "/api/campaigns", new
        {
            name = "补给任务", packageId = "story-test", storybookId = "depot", seat = "p1",
            heroes = StoryDataTests.Heroes(), sides = new { p1 = side, p2 = side }
        }, token);
        var id = (string)campaign["id"]!;
        await Post(http, $"/api/campaigns/{id}/preparation/setup",
            new { version = 0, commanderDeckId = "commander", agendaSetIds = new[] { "agenda" } }, token);
        var room = (string)(await Post(http, "/api/rooms", new
        {
            name = "仓库", mode = "campaign", campaignId = id, missionId = "first", version = 1
        }, token))["roomId"]!;
        await officer.Connect(room, "守卫", token);
        await hero.Join(room, "步兵", "p2", token);

        var ended = mode == "auto" ? await officer.Apply(new { type = "round.end" }, token)
            : await officer.Apply(new { type = "story.end", resultId = "done" }, token);
        Assert.Null(ended.Action.Choice!.Options);
        var view = await hero.View(item => item.Seq == ended.Seq, token);
        var choice = Assert.IsType<ChoiceView>(view.Action.Choice);
        Assert.Equal(["card:spare-lamp", "card:spare-rope"], choice.Options!.Select(option => option.Id));
        var early = await hero.Do(new
        {
            type = "campaign.settle", requestId = "early", campaignVersion = view.CampaignVersion, sides = view.Story!.Result!.RewardPreview!.Sides
        }, token);
        Assert.False(early.Ok);

        var picked = await hero.Apply(new { type = "choice.resolve", requestId = "pick", seq = view.Seq, choiceId = choice.Id, optionId = "card:spare-rope" }, token);
        Assert.Null(picked.Action.Choice);
        var preview = picked.Story!.Result!.RewardPreview!;
        var grant = Assert.Single(preview.CardGrants!);
        Assert.Equal("spare-rope", grant.CardDefId);
        Assert.Null(grant.Options);
        await hero.Apply(new { type = "campaign.settle", requestId = "settle", campaignVersion = picked.CampaignVersion, sides = preview.Sides }, token);

        http.DefaultRequestHeaders.Remove("X-Player-Id");
        http.DefaultRequestHeaders.Add("X-Player-Id", hero.PlayerId);
        var after = (await http.GetFromJsonAsync<JsonObject>($"/api/campaigns/{id}", token))!;
        var owned = after["ownedCards"]!.AsArray().Select(card => (string)card!["cardDefId"]!).ToArray();
        Assert.Contains("spare-rope", owned);
        Assert.DoesNotContain("spare-lamp", owned);
    }

    [Theory]
    [InlineData("""["reward"]""")]
    [InlineData("""["reward","reward"]""")]
    [InlineData("""["reward","missing"]""")]
    [InlineData("""["reward","secret-reward"]""")]
    public async Task RejectsInvalidChoices(string choices)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        using var response = await StoryDataTests.Import(http, await Package(http, choices));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static async Task<JsonObject> Package(HttpClient http, string choices)
    {
        var package = await CampaignPreparationTests.PreparationPackage(http);
        foreach (var (id, name) in new[] { ("spare-lamp", "备用灯"), ("spare-rope", "备用绳") })
            package["cards"]!.AsArray().Add(JsonNode.Parse($$"""{"id":"{{id}}","name":"{{name}}","deck":"奖励","cost":0,"side":"p2"}"""));
        package["scenarios"]![0]!["script"]!["results"]![0]!["rewards"] = JsonNode.Parse($$"""
            [{"seat":"p2","kind":"item","chooseCardDefIds":{{choices}},"name":"任选一件工具","amount":1}]
            """);
        return package;
    }

    private static async Task<JsonObject> Post(HttpClient http, string path, object body, CancellationToken token)
    {
        using var response = await http.PostAsJsonAsync(path, body, token);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(token));
        return (await response.Content.ReadFromJsonAsync<JsonObject>(token))!;
    }
}

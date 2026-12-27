using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Server.Campaigns;
using Tactable.Server.Storage;

namespace Tactable.Server.Tests;

// 固定回放流属于整个进程。与其他服务用例串行，结束时切回普通模式。
[CollectionDefinition(nameof(SeededSetupTests), DisableParallelization = true)]
public sealed class SeededSetupCollection { }

[Collection(nameof(SeededSetupTests))]
public sealed class SeededSetupTests : IDisposable
{
    private Database? database;

    private void StartReplay(TactableApp app, string seed)
    {
        database = app.Services.GetRequiredService<Database>();
        Assert.True(ReplayRandom.Initialize("Replay", seed, database));
    }

    public void Dispose()
    {
        if (database != null)
            ReplayRandom.Initialize("Development", null, database);
    }

    [Fact]
    public async Task SetupShufflesOnlyTheRequiredDistinctAgendaSets()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var player = Guid.NewGuid();
        http.DefaultRequestHeaders.Add("X-Player-Id", player.ToString());
        var package = await CampaignPreparationTests.PreparationPackage(http);
        var prep = package["storybooks"]![0]!["preparation"]!;
        prep["agenda"]!["setsToChoose"] = 2;
        prep["agenda"]!["cardsPerSet"] = 2;
        var decks = prep["decks"]!.AsArray();
        var first = decks.Single(d => (string?)d!["id"] == "agenda")!;
        first["cardIds"] = new JsonArray("secret-agenda", "plan-1");
        foreach (var id in new[] { 2, 4 })
        {
            var deck = first.DeepClone();
            deck["id"] = $"set-{id}";
            deck["cardIds"] = new JsonArray($"plan-{id}", $"plan-{id + 1}");
            decks.Add(deck);
        }
        var cards = package["cards"]!.AsArray();
        var original = cards.Single(c => (string?)c!["id"] == "secret-agenda")!;
        for (var i = 1; i <= 5; i++)
        {
            var card = original.DeepClone();
            card["id"] = $"plan-{i}";
            card["name"] = $"计划 {i}";
            cards.Add(card);
        }
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync());
        var side = new { values = Array.Empty<object>(), items = Array.Empty<object>() };
        using var created = await http.PostAsJsonAsync("/api/campaigns", new
        {
            name = "巡查", packageId = "story-test", storybookId = "depot", seat = "p1",
            heroes = StoryDataTests.Heroes(), sides = new { p1 = side, p2 = side }
        });
        created.EnsureSuccessStatusCode();
        var initial = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        var campaignId = (string)initial["id"]!;
        var choiceId = (string)initial["story"]!["choice"]!["id"]!;
        Task<HttpResponseMessage> Setup(params string[] agendaSetIds) =>
            http.PostAsJsonAsync($"/api/campaigns/{campaignId}/preparation/setup",
                new { version = 0, choiceId, commanderDeckId = "commander", agendaSetIds });

        using var shortSelection = await Setup("agenda");
        using var duplicate = await Setup("agenda", "agenda");
        Assert.Equal(HttpStatusCode.BadRequest, shortSelection.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);
        StartReplay(app, "agenda-1");
        using var setup = await Setup("agenda", "set-4");
        setup.EnsureSuccessStatusCode();
        var saved = app.Services.GetRequiredService<CampaignStore>().Get(campaignId, player)!.Preparation!;
        Assert.Equal(["agenda", "set-4"], saved.AgendaSetIds);
        Assert.Equal(["secret-agenda", "plan-5", "plan-4", "plan-1"], saved.AgendaPool);
    }

    [Theory]
    [InlineData("p1", "opening-3", "red-1")]
    [InlineData("p1", "opening-1", "red-2")]
    [InlineData("p2", "opening-3", "blue-1")]
    [InlineData("p2", "opening-1", "blue-2")]
    public async Task MissionDrawUsesSeedAndInitiativeDeckAndPersistsMap(string initiative, string seed, string expected)
    {
        await using var game = new SkirmishOpeningTests.Game();
        var demo = await game.Demo();
        var start = demo.Scenarios.Single(s => s.Id == "supplies") with
        {
            SkirmishMissionDecks = new() { ["p1"] = ["red-1", "red-2"], ["p2"] = ["blue-1", "blue-2"] }
        };
        var template = demo.Scenarios.Single(s => s.Id == "signals");
        var missions = start.SkirmishMissionDecks.Values.SelectMany(ids => ids).Select(id => template with
        {
            Id = id, MapId = $"map-{id}", Zones = [new("p1", "北区", [[0, 0]]), new("p2", "南区", [[11, 9]])]
        }).ToArray();
        await game.JoinStandard(demo with
        {
            Maps = [.. demo.Maps, .. missions.Select(m => demo.Maps[0] with { Id = m.MapId })],
            Scenarios = [start, .. missions],
            Units = demo.Units.Select(u => u.Id == "p2-unit-3" ? u with { Cost = 9 } : u).ToArray()
        });
        await game.Group("p1", 3);
        await game.Group("p2", 3);
        await game.Decks();
        await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        StartReplay(game.App, seed);
        var before = await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token);
        var result = await game.Choose(game.Red, before, initiative);
        var drawn = initiative == "p2" ? await game.Pending(game.Blue, result) : result;
        Assert.Equal(expected, drawn.ScenarioId);
        Assert.Equal($"map-{expected}", drawn.Map.Id);
        var restored = await game.Restart();
        Assert.Equal(expected, restored.ScenarioId);
        Assert.Equal(drawn.Map.Id, restored.Map.Id);
        Assert.Equal(drawn.Tokens.Select(t => t.Id), restored.Tokens.Select(t => t.Id));
        Assert.Single(restored.Log, entry => entry.Text.Contains("抽到任务"));
    }
}

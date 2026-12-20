using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Tactable.Server.Tests;

public sealed class StoryRosterTests
{
    [Fact]
    public async Task RestrictedUnitCanJoinThroughStoryButNotThroughPlayerRoster()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["rosterExclusions"] = JsonNode.Parse("""{"p2":["p2-unit-1"]}""");
        script["setup"]!["groups"]!.AsArray().Add(JsonNode.Parse("""
            {"ref":"escort","unitDefId":"p2-unit-1","seat":"p2","cells":[[1,1],[2,1],[3,1]]}
            """));

        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        var officerView = await officer.Join(room, "守卫", "p1", token);
        Assert.Equal("p2-unit-1", Assert.Single(initial.Story!.RosterExclusions!));
        Assert.Null(officerView.Story!.RosterExclusions);
        var escort = Assert.Single(initial.Groups, group => group.UnitDefId == "p2-unit-1");
        Assert.Contains(initial.Figures, figure => figure.GroupId == escort.Id && figure.X == 1 && figure.Y == 1);

        var direct = await hero.Do(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token);
        Assert.False(direct.Ok);
        Assert.Contains("本任务的阵容不能加入", direct.Error);
        var otherSeat = await officer.Do(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token);
        Assert.Equal(direct.Error, otherSeat.Error);

        var planId = Guid.NewGuid().ToString();
        using var saved = await http.PutAsJsonAsync($"/api/plans/{planId}", new
        {
            name = "巡逻方案",
            packageId = "story-test",
            groups = new[] { new { unitDefId = "p2-unit-2", count = 1 }, new { unitDefId = "p2-unit-1", count = 1 } },
            cards = Array.Empty<object>()
        }, token);
        saved.EnsureSuccessStatusCode();

        var plan = await hero.Do(new { type = "plan.apply", planId }, token);
        Assert.False(plan.Ok);
        Assert.Equal(direct.Error, plan.Error);

        var accepted = await hero.Apply(new { type = "group.create", unitDefId = "p2-unit-2", owner = "p2" }, token);
        Assert.Equal(officerView.Seq + 1, accepted.Seq);
        Assert.Single(accepted.Groups, group => group.UnitDefId == "p2-unit-2");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CommanderRosterAndPlanHonorOpenDeploymentRules(bool relax)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["openDeploymentExcludedTags"] = new JsonArray("support");
        script["openDeploymentExcludedFactions"] = new JsonArray("faction-a");
        var units = package["units"]!.AsArray();
        units.Single(u => (string?)u!["id"] == "p1-unit-2")!["faction"] = "faction-a";
        units.Single(u => (string?)u!["id"] == "p1-unit-3")!["tags"] = new JsonArray("support");
        if (relax)
            package["effects"] = JsonNode.Parse("""
                [{"id":"allow-support","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
                  "mode":"script","timing":["mission.start"],"operations":[
                    {"type":"setOpenDeploymentEligibility","ignoreTags":["support"],"ignoreFactions":["faction-a"]}]}]
                """);

        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        var view = await officer.Join(room, "守卫", "p1", token);
        Assert.Null(initial.Story!.RosterExclusions);
        Assert.Equal(relax ? Array.Empty<string>() : ["p1-unit-2", "p1-unit-3"],
            (view.Story!.RosterExclusions ?? []).Order().ToArray());
        var created = await officer.Do(new { type = "group.create", unitDefId = "p1-unit-3", owner = "p1" }, token);
        Assert.Equal(relax, created.Ok);

        var planId = Guid.NewGuid().ToString();
        using var officerHttp = app.CreateClient();
        officerHttp.DefaultRequestHeaders.Add("X-Player-Id", officer.PlayerId);
        using var saved = await officerHttp.PutAsJsonAsync($"/api/plans/{planId}", new
        {
            name = "支援方案", packageId = "story-test",
            groups = new[] { new { unitDefId = "p1-unit-2", count = 1 } }, cards = Array.Empty<object>()
        }, token);
        saved.EnsureSuccessStatusCode();
        var plan = await officer.Do(new { type = "plan.apply", planId }, token);
        Assert.Equal(relax, plan.Ok);
        if (!relax)
        {
            Assert.Contains("本任务的阵容不能加入", created.Error);
            Assert.Contains("本任务的阵容不能加入", plan.Error);
        }
    }

    [Theory]
    [InlineData("""{"all":["p2-unit-1"]}""")]
    [InlineData("""{"p2":["missing-unit"]}""")]
    public async Task ImportRejectsInvalidRosterExclusions(string exclusions)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["rosterExclusions"] = JsonNode.Parse(exclusions);

        using var imported = await StoryDataTests.Import(http, package);
        Assert.False(imported.IsSuccessStatusCode);
        Assert.Contains("阵容限制", await imported.Content.ReadAsStringAsync());
    }
}

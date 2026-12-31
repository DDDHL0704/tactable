using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Tactable.Server.Tests;

public sealed class StoryRosterTests
{
    [Fact]
    public async Task ImportRejectsDeploymentWithoutReservation()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["events"]![0]!["actions"] = JsonNode.Parse("""
            [{"type":"ally.deploy","reservationId":"missing","placement":{"seat":"p2","regionId":"depot"}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.False(imported.IsSuccessStatusCode);
        Assert.Contains("ally.deploy", await imported.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task SelectedAllyDeploysOnceAndOtherUnearnedUniqueUnitStaysUnavailable()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        foreach (var unit in package["units"]!.AsArray().Where(u => (string?)u!["id"] is "p1-unit-2" or "p1-unit-3"))
        {
            unit!["figures"] = 1;
            unit["unique"] = true;
            unit.AsObject().Remove("reinforceCost");
        }
        script["setup"]!["actions"] = JsonNode.Parse("""
            [{"type":"ally.reserve","reservationId":"escort","unitDefIds":["p1-unit-2","p1-unit-3"]}]
            """);
        script["events"]![0]!["actions"] = JsonNode.Parse("""
            [{"type":"ally.deploy","reservationId":"escort","placement":{"seat":"p2","regionId":"depot"}},
             {"type":"ally.deploy","reservationId":"escort","placement":{"seat":"p2","regionId":"depot"}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var opening = await hero.Connect(room, "运输队", token);
        var waiting = await officer.Join(room, "守卫", "p1", token);
        Assert.Equal(0, waiting.Action.Choice!.OptionCount);
        var choice = opening.Action.Choice!;
        Assert.Equal("story.reserveAlly", choice.Kind);
        Assert.Equal(2, choice.Options!.Length);
        await hero.Apply(new { type = "choice.resolve", choiceId = choice.Id, optionId = "p1-unit-2",
            seq = opening.Seq, requestId = Guid.NewGuid().ToString() }, token);
        var denied = await officer.Do(new { type = "group.create", unitDefId = "p1-unit-3", owner = "p1" }, token);
        Assert.Contains("尚未取得", denied.Error);
        var deployed = await officer.Apply(new { type = "story.trigger", eventId = "check" }, token);
        var ally = Assert.Single(deployed.Figures, f => f.UnitDefId == "p1-unit-2");
        Assert.Equal(("p2", 1, 1), (ally.Owner, ally.X, ally.Y));
        Assert.Equal(["p1-unit-2", "p1-unit-3"], deployed.Story!.RosterExclusions!.Order());
        Assert.Null(deployed.Action.Choice);
    }

    [Fact]
    public async Task RestrictedUnitCanJoinThroughStoryButNotThroughPlayerRoster()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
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
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["openGroupCount"] = 3;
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
        var menu = view.Action.Choice!.OpenGroups!;
        Assert.Equal(relax ? 3 : 1, menu.Count);
        view = await officer.Apply(new { type = "choice.resolve", choiceId = view.Action.Choice.Id,
            seq = view.Seq, requestId = Guid.NewGuid(), optionId = "confirm",
            unitDefIds = menu.Candidates.Select(c => c.UnitDefId).ToArray() }, token);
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

    [Fact]
    public async Task ManualAndPlannedGroupsShareOneSlotAndRespectReservedCopies()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var setup = package["scenarios"]![0]!["script"]!["setup"]!;
        package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p1-unit-3")!["deploymentCopies"] = 2;
        setup["openGroupCount"] = 2;
        setup["sharedOpenSlotLimits"] = JsonNode.Parse("""{"p1-unit-1":2,"p1-unit-2":2}""");
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var initial = await officer.Join(room, "守卫", "p1", token);
        await officer.Apply(new { type = "choice.resolve", choiceId = initial.Action.Choice!.Id,
            seq = initial.Seq, requestId = Guid.NewGuid(), optionId = "confirm", unitDefIds = new[] { "p1-unit-3", "p1-unit-3" } }, token);
        var first = new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" };
        var ordinary = new { type = "group.create", unitDefId = "p1-unit-3", owner = "p1" };
        var shared = await officer.Apply(first, token);
        Assert.Contains("份数", (await officer.Do(first, token)).Error);
        var full = await officer.Apply(ordinary, token);
        Assert.Contains("名额", (await officer.Do(ordinary, token)).Error);

        using var officerHttp = app.CreateClient();
        officerHttp.DefaultRequestHeaders.Add("X-Player-Id", officer.PlayerId);
        async Task<string> Save(int count)
        {
            var planId = Guid.NewGuid().ToString();
            using var saved = await officerHttp.PutAsJsonAsync($"/api/plans/{planId}", new
            {
                name = "联合支援", packageId = "story-test",
                groups = new[] { new { unitDefId = "p1-unit-2", count } }, cards = Array.Empty<object>()
            }, token);
            saved.EnsureSuccessStatusCode();
            return planId;
        }

        var invalid = await officer.Do(new { type = "plan.apply", planId = await Save(3) }, token);
        Assert.Contains("份数", invalid.Error);
        var plan = new { type = "plan.apply", planId = await Save(2) };
        var applied = await officer.Apply(plan, token);
        Assert.Equal(full.Groups.Count + 2, applied.Groups.Count);
        var undone = await officer.Apply(new { type = "undo" }, token);
        Assert.Equal(full.Groups.Count, undone.Groups.Count);
        var reapplied = await officer.Apply(plan, token);
        var added = reapplied.Groups.Where(g => initial.Groups.All(old => old.Id != g.Id)
            && g.UnitDefId != "p1-unit-3").ToArray();
        Assert.Equal(3, added.Length);
        foreach (var group in added)
        {
            Assert.Contains("名额", (await officer.Do(ordinary, token)).Error);
            await officer.Apply(new { type = "group.remove", groupId = group.Id }, token);
        }
        var replaced = await officer.Apply(ordinary, token);
        Assert.Equal(shared.Groups.Count + 1, replaced.Groups.Count);
    }

    [Theory]
    [InlineData(null, "p1-unit-1", 1)]
    [InlineData(2, "p2-unit-1", 1)]
    [InlineData(2, "missing", 1)]
    [InlineData(2, "p1-unit-1", 0)]
    public async Task RejectInvalidSharedOpenSlot(int? count, string unit, int copies)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var setup = package["scenarios"]![0]!["script"]!["setup"]!;
        setup["openGroupCount"] = count;
        setup["sharedOpenSlotLimits"] = new JsonObject { [unit] = copies };
        using var imported = await StoryDataTests.Import(http, package);
        Assert.False(imported.IsSuccessStatusCode);
        Assert.Contains("共享名额", await imported.Content.ReadAsStringAsync());
    }
}

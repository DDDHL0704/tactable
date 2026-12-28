using System.Text.Json.Nodes;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class OptionalDeploymentDistanceTests
{
    private static async Task<JsonObject> Package(HttpClient http)
    {
        var package = await StoryDataTests.StoryPackage(http);
        var unit = package["units"]![0]!;
        unit["figures"] = 1;
        unit["cost"] = 2;
        unit["size"] = JsonNode.Parse("""{"w":2,"h":1}""");
        var script = package["scenarios"]![0]!["script"]!;
        script["optionalDeploymentMinHeroDistance"] = 3;
        script["setup"]!["fixedHeroPlacements"] = JsonNode.Parse("""
            [{"unitDefId":"p2-unit-3","cell":[3,1]},{"unitDefId":"p2-unit-4","cell":[10,8]}]
            """);
        script["regions"] = JsonNode.Parse("""
            [{"id":"depot","name":"仓库","cells":[[0,0],[1,0],[6,0],[7,0]],"deployment":{"seat":"p1","active":true}}]
            """);
        script["events"]![0]!["actions"] = JsonNode.Parse("""
            [{"type":"deploy.openWindow","regionId":"depot","strictRegion":true,"optionalDeployment":true}]
            """);
        return package;
    }

    private static async Task<string> Prepare(HttpClient http, JsonObject package,
        TableSession hero, TableSession commander, CancellationToken token)
    {
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token, heroes: new[]
        {
            new { id = "scout", unitDefId = "p2-unit-3", name = "巡查员" },
            new { id = "guide", unitDefId = "p2-unit-4", name = "向导" }
        });
        var opening = await commander.Join(room, "指挥员", "p1", token);
        Assert.Contains(opening.Figures, f => f.Owner == "p2" && f.X == 3 && f.Y == 1);
        Assert.Contains(opening.Figures, f => f.Owner == "p2" && f.X == 10 && f.Y == 8);
        var staging = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        return Assert.Single(staging.Groups, g => g.Owner == "p1").Id;
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    public async Task WindowChecksWholeBaseBeforeSelectingCells(bool optional, bool automatic, bool wall)
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await Package(http);
        if (wall)
            package["maps"]![0]!["edges"] = JsonNode.Parse("""
                [{"id":"v:2,0","kind":"wall"},{"id":"v:2,1","kind":"wall"},{"id":"v:2,2","kind":"wall"}]
                """);
        package["scenarios"]![0]!["script"]!["events"]![0]!["actions"]![0]!["optionalDeployment"] = optional;
        await using var hero = new TableSession(app);
        await using var commander = new TableSession(app);
        var groupId = await Prepare(http, package, hero, commander, token);
        await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = 8 }, token);
        var window = await commander.Apply(new { type = "story.trigger", eventId = "check" }, token);
        Assert.Contains(groupId, window.Action.Available.Single(o => o.Type == "status.deploy").TargetIds!);
        // 左上角距英雄三格，但第二格只距两格。
        if (optional && !wall)
            Assert.False((await commander.Do(new { type = "status.deploy", groupId, cells = new[] { new { x = 0, y = 0 } } }, token)).Ok);
        var deployed = automatic
            ? await commander.Apply(new { type = "status.deploy", groupId }, token)
            : await commander.Apply(new { type = "status.deploy", groupId, cells = new[] { new { x = 6, y = 0 } } }, token);
        var placed = Assert.Single(deployed.Figures, f => f.GroupId == groupId);
        Assert.Equal(optional && !wall ? 6 : 0, placed.X);
        Assert.Equal(0, placed.Y);
        Assert.Equal(6, deployed.Trackers.Single(t => t.Id == "threat").Value);
        var undone = await commander.Apply(new { type = "undo" }, token);
        Assert.Equal(8, undone.Trackers.Single(t => t.Id == "threat").Value);
        Assert.Null(undone.Figures.Single(f => f.GroupId == groupId).X);
    }

    [Fact]
    public async Task TightWindowHidesGroupWhenEveryLandingIsTooClose()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await Package(http);
        package["scenarios"]![0]!["script"]!["regions"]![0]!["cells"] = JsonNode.Parse("[[0,0],[1,0]]");
        await using var hero = new TableSession(app);
        await using var commander = new TableSession(app);
        var groupId = await Prepare(http, package, hero, commander, token);
        await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = 8 }, token);
        var window = await commander.Apply(new { type = "story.trigger", eventId = "check" }, token);
        Assert.False(window.Action.Available.Single(o => o.Type == "status.deploy").Enabled);
        Assert.False((await commander.Do(new { type = "status.deploy", groupId }, token)).Ok);
        var closed = await commander.Apply(new { type = "status.deployDone" }, token);
        Assert.Equal(8, closed.Trackers.Single(t => t.Id == "threat").Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StatusDeploymentUsesCurrentBoardDistance(bool anywhere)
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await Package(http);
        package["scenarios"]![0]!["script"]!["statusPlacementAnywhere"] = anywhere;
        await using var hero = new TableSession(app);
        await using var commander = new TableSession(app);
        var groupId = await Prepare(http, package, hero, commander, token);
        await commander.Apply(new { type = "round.end" }, token);
        var ready = await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = 8 }, token);
        Assert.Contains(groupId, ready.StatusDeployment!.DeployableGroupIds);
        Assert.False((await commander.Do(new { type = "status.deploy", groupId, cells = new[] { new { x = 0, y = 0 } } }, token)).Ok);
        var view = await commander.Apply(new { type = "status.deploy", groupId }, token);
        if (anywhere)
        {
            var choice = Assert.IsType<ChoiceView>(view.Action.Choice);
            Assert.DoesNotContain(choice.Options!, o => o.Cell is { X: 0, Y: 0 } && o.W == 2 || o.Cell is { X: 8, Y: 8 });
            Assert.Contains(choice.Options!, o => o is { Cell: { X: 0, Y: 0 }, W: 1, H: 2 });
            Assert.Contains(choice.Options!, o => o is { Id: "6,0", W: 2, H: 1 });
            var landing = Assert.Single(choice.Options!, o => o is { Cell: { X: 6, Y: 0 }, W: 1, H: 2 });
            view = await commander.Apply(new { type = "choice.resolve", choiceId = choice.Id,
                optionId = landing.Id, seq = view.Seq, requestId = "select-cell" }, token);
        }
        var placed = view.Figures.Single(f => f.GroupId == groupId);
        Assert.Equal(anywhere ? 6 : 0, placed.X);
        Assert.Equal((1, 2), (placed.W, placed.H));
    }

    [Fact]
    public async Task ReinforcingAnExistingGroupNearAHeroRemainsAllowed()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await Package(http);
        var unit = package["units"]![0]!;
        unit["figures"] = 2;
        unit["reinforceCost"] = 1;
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[0,0],[6,0]]}]
            """);
        script["events"]![0]!["actions"]![0]!["allowReinforcement"] = true;
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await using var commander = new TableSession(app);
        var opening = await commander.Join(room, "指挥员", "p1", token);
        var group = Assert.Single(opening.Groups, g => g.Owner == "p1");
        var id = group.FigureIds[0];
        Assert.Equal(0, opening.Figures.Single(f => f.Id == id).X);
        await commander.Apply(new { type = "figure.defeat", figureId = id }, token);
        await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = 8 }, token);
        var window = await commander.Apply(new { type = "story.trigger", eventId = "check" }, token);
        Assert.Contains(group.Id, window.Action.Available.Single(o => o.Type == "status.reinforce").TargetIds!);
        var landed = await commander.Apply(new { type = "status.reinforce", groupId = group.Id }, token);
        Assert.Equal(0, landed.Figures.Single(f => f.Id == id).X);
        Assert.Equal(7, landed.Trackers.Single(t => t.Id == "threat").Value);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public async Task MinimumDistanceMustBePositive(int minimum)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await Package(http);
        package["scenarios"]![0]!["script"]!["optionalDeploymentMinHeroDistance"] = minimum;
        using var imported = await StoryDataTests.Import(http, package);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, imported.StatusCode);
        var error = JsonNode.Parse(await imported.Content.ReadAsStringAsync());
        Assert.Contains("最小英雄距离", (string?)error!["error"]);
    }
}

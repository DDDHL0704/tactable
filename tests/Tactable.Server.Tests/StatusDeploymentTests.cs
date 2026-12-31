using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Tactable.Server.Storage;
using Tactable.Server.Table;

using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class StatusDeploymentTests
{
    [Theory]
    [InlineData("impassable", true)]
    [InlineData("blocking", true)]
    [InlineData("wall", false)]
    [InlineData("door", false)]
    public async Task MassiveDeploymentChecksInternalEdgesUsingLandingRules(string edgeKind, bool lands)
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p1-unit-1")!;
        unit["figures"] = 1;
        unit["massive"] = true;
        unit["size"] = JsonNode.Parse("""{"w":2,"h":1}""");
        var edge = new JsonObject { ["id"] = "v:2,1", ["kind"] = edgeKind };
        if (edgeKind == "door")
            edge["open"] = false;
        package["maps"]![0]!["edges"] = new JsonArray(edge);
        var setup = package["scenarios"]![0]!["script"]!["setup"]!;
        setup["groups"] = JsonNode.Parse("""[{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[1,1]]}]""");
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await using var commander = new TableSession(app);
        var opening = await commander.Join(room, "指挥员", "p1", token);
        Assert.Equal(lands, opening.Figures.Any(f => f.Owner == "p1" && f.X == 1 && f.Y == 1));
        Assert.Equal(lands ? 0 : 1, opening.Story!.SetupNotes!.Length);
    }

    [Theory]
    [InlineData("status")]
    [InlineData("status-wide")]
    [InlineData("fixed")]
    [InlineData("nearest")]
    public async Task MassiveDeploymentLetsOccupantChooseAndUndoesTogether(string source)
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p1-unit-1")!;
        unit["figures"] = 1;
        unit["cost"] = 2;
        unit["unique"] = false;
        unit["massive"] = true;
        var status = source.StartsWith("status", StringComparison.Ordinal);
        var wide = source == "status-wide";
        if (wide)
        {
            unit["size"] = JsonNode.Parse("""{"w":2,"h":1}""");
            var map = package["maps"]![0]!;
            map["interiorCells"] = JsonNode.Parse("[[2,1]]");
            map["terrain"]![1] = "x...........";
            map["edges"]!.AsArray().Add(JsonNode.Parse("""{"id":"v:1,1","kind":"impassable"}"""));
        }
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"]![0]!["deployment"] = JsonNode.Parse("""{"seat":"p1","active":true}""");
        script["setup"]!["fixedHeroPlacements"] = JsonNode.Parse("""[{"unitDefId":"p2-unit-3","cell":[1,1]}]""");
        script["events"]![0]!["actions"] = JsonNode.Parse(source == "fixed"
            ? """[{"type":"deploy","groupRef":"guard","cells":[[1,1]]}]"""
            : """[{"type":"deploy","groupRef":"guard","placement":{"seat":"p1","nearest":true,"origin":{"kind":"cell","cell":[1,1]}}}]""");
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await using var commander = new TableSession(app);
        await commander.Join(room, "指挥员", "p1", token);
        var opening = await hero.Connect(room, "巡查员", token);
        var occupant = Assert.Single(opening.Figures, item => item.Owner == "p2" && item.X == 1 && item.Y == 1);

        TableView waiting;
        if (status)
        {
            var created = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
            var groupId = created.Groups.Last(item => item.Owner == "p1").Id;
            await commander.Apply(new { type = "round.end" }, token);
            await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = 20 }, token);
            waiting = await commander.Apply(new { type = "status.deploy", groupId }, token);
        }
        else
            waiting = await commander.Apply(new { type = "story.trigger", eventId = "check" }, token);

        var choosing = await hero.View(view => view.Seq == waiting.Seq, token);
        Assert.Equal("figure.massivePush", choosing.Action.Choice?.Kind);
        var option = Assert.Single(choosing.Action.Choice!.Options!, item => item.Cell is { X: 2, Y: 1 });
        var moved = await hero.Apply(new { type = "choice.resolve", choiceId = choosing.Action.Choice.Id,
            optionId = option.Id, seq = choosing.Seq, requestId = "choose-landing" }, token);
        Assert.Null(moved.Action.Choice);
        Assert.Equal(2, moved.Figures.Single(item => item.Id == occupant.Id).X);
        Assert.Contains(moved.Figures, item => item.Owner == "p1" && item.X == (wide ? 0 : 1) && item.Y == 1);
        if (status)
            Assert.Equal(18, Threat(moved));
        var undone = await commander.Apply(new { type = "undo" }, token);
        Assert.Equal(1, undone.Figures.Single(item => item.Id == occupant.Id).X);
        Assert.DoesNotContain(undone.Figures, item => item.Owner == "p1" && item.X == (wide ? 0 : 1) && item.Y == 1);
        if (status)
            Assert.Equal(20, Threat(undone));
    }

    [Fact]
    public async Task MassiveDeploymentCannotTrapOccupantOrChargeForRejectedCell()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p1-unit-1")!;
        unit["massive"] = true;
        unit["figures"] = 1;
        unit["cost"] = 2;
        unit["unique"] = false;
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["fixedHeroPlacements"] = JsonNode.Parse("""[{"unitDefId":"p2-unit-3","cell":[1,1]}]""");
        script["regions"]![0]!["deployment"] = JsonNode.Parse("""{"seat":"p1","active":true}""");
        // 部署点周围都是不可通行地形。数格能越过，普通棋子无法被推出去。
        var terrain = package["maps"]![0]!["terrain"]!;
        terrain[0] = "xxx.........";
        terrain[2] = "xxx.........";
        terrain[1] = "x.x.........";
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await using var commander = new TableSession(app);
        await commander.Join(room, "指挥员", "p1", token);
        var created = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var groupId = created.Groups.Last(item => item.Owner == "p1").Id;
        await commander.Apply(new { type = "round.end" }, token);
        await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = 20 }, token);
        Assert.False((await commander.Do(new { type = "status.deploy", groupId, cells = new[] { new { x = 1, y = 1 } } }, token)).Ok);
        var deployed = await commander.Apply(new { type = "status.deploy", groupId }, token);
        Assert.Equal(18, Threat(deployed));
        Assert.Null(deployed.Action.Choice);
        Assert.Contains(deployed.Figures, item => item.Owner == "p2" && item.X == 1 && item.Y == 1);
        Assert.DoesNotContain(deployed.Figures, item => item.GroupId == groupId && item.X == 1 && item.Y == 1);
    }

    [Fact]
    public async Task ManualDeploymentAllowsGroundAndDifficultTerrainButRejectsPitAndBlockingTerrain()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["maps"]![0]!["terrain"]![0] = "..~x#.......";
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p1-unit-1")!;
        unit["figures"] = 1;
        unit["cost"] = 2;
        unit["unique"] = false;
        package["scenarios"]![0]!["script"]!["regions"] = JsonNode.Parse("""
            [{"id":"depot","name":"仓库","cells":[[0,0],[2,0],[3,0],[4,0]],
              "deployment":{"seat":"p1","active":true}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await using var commander = new TableSession(app);
        await commander.Join(room, "指挥员", "p1", token);
        var groups = new List<string>();
        foreach (var _ in Enumerable.Range(0, 4))
        {
            var created = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
            groups.Add(Assert.Single(created.Groups, group => group.Owner == "p1" && !groups.Contains(group.Id)).Id);
        }
        await commander.Apply(new { type = "round.end" }, token);
        var funded = await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = 20 }, token);

        foreach (var (groupId, x) in new[] { (groups[2], 3), (groups[3], 4) })
        {
            var rejected = await commander.Do(new
            {
                type = "status.deploy", groupId, cells = new[] { new { x, y = 0 } }
            }, token);
            Assert.False(rejected.Ok);
        }

        var ground = await commander.Apply(new
        {
            type = "status.deploy", groupId = groups[0], cells = new[] { new { x = 0, y = 0 } }
        }, token);
        Assert.Equal(18, Threat(ground));
        Assert.Null(Assert.Single(ground.Figures, figure => figure.GroupId == groups[2]).X);
        Assert.Null(Assert.Single(ground.Figures, figure => figure.GroupId == groups[3]).X);

        var difficult = await commander.Apply(new
        {
            type = "status.deploy", groupId = groups[1], cells = new[] { new { x = 2, y = 0 } }
        }, token);
        Assert.Equal(16, Threat(difficult));
        Assert.Equal(20, Threat(funded));
        Assert.Equal(0, Assert.Single(difficult.Figures, figure => figure.GroupId == groups[0]).X);
        Assert.Equal(2, Assert.Single(difficult.Figures, figure => figure.GroupId == groups[1]).X);
    }

    [Fact]
    public async Task DeployAndReinforceChargeThreatAndUndoPlacement()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["units"]![0]!["reinforceCost"] = 2;
        package["units"]![0]!["movementCostExemptions"] = JsonNode.Parse("""["difficultTerrain"]""");
        package["maps"]![0]!["terrain"]![0] = ".~..........";
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"] = JsonNode.Parse("""
            [
              {"id":"depot","name":"仓库","cells":[[0,0]],"deployment":{"seat":"p1","active":true}},
              {"id":"gate","name":"入口","cells":[[11,0]],"deployment":{"seat":"p1","active":true}},
              {"id":"yard","name":"货场","cells":[[5,0]],"deployment":{"seat":"p1","active":false}}
            ]
            """);
        script["setup"]!["trackers"] = JsonNode.Parse("""[{"id":"threat","name":"威胁","owner":"p1","value":-4}]""");
        script["events"] = JsonNode.Parse("""
            [{"id":"reserve","name":"预备组","when":{"type":"manual"},"mode":"manual",
              "hint":{"text":"摆放预备组"},"actions":[{"type":"deploy","groupRef":"guard","regionId":"depot"}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "巡查员", token);
        await using var commander = new TableSession(app);
        var initial = await commander.Join(room, "指挥员", "p1", token);
        Assert.Equal(0, Threat(initial));
        var pending = await commander.Apply(new { type = "story.trigger", eventId = "reserve" }, token);
        var reserveId = Assert.Single(pending.Groups, group => group.Owner == "p1").Id;
        var staging = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var groupId = Assert.Single(staging.Groups, group => group.Owner == "p1" && group.Id != reserveId).Id;
        var deploy = new { type = "status.deploy", groupId };
        Assert.Null(staging.StatusDeployment);
        Assert.False((await commander.Do(deploy, token)).Ok);

        var status = await commander.Apply(new { type = "round.end" }, token);
        Assert.Empty(status.StatusDeployment!.DeployableGroupIds);
        Assert.Contains(status.Log, entry => entry.Text.Contains("按威胁等级增加") && entry.Seq == status.Seq);
        var heroStatus = await hero.View(view => view.Seq == status.Seq, token);
        Assert.Null(heroStatus.StatusDeployment);
        Assert.DoesNotContain(heroStatus.Groups, group => group.Id == reserveId);
        Assert.DoesNotContain(heroStatus.Groups, group => group.Id == groupId);
        var shortage = Assert.Single(status.StatusDeployment.Unavailable, item => item.GroupId == groupId);
        Assert.Equal("shortfall", shortage.ReasonCode);
        Assert.Equal(5L - Threat(status), shortage.Shortfall);
        Assert.Contains("还差", shortage.Reason);
        Assert.False((await hero.Do(deploy, token)).Ok);
        var unaffordable = await commander.Do(deploy, token);
        Assert.False(unaffordable.Ok);
        Assert.Contains("还差", unaffordable.Error);

        var funded = await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = 8 }, token);
        Assert.Equal(groupId, Assert.Single(funded.StatusDeployment!.DeployableGroupIds));
        var quote = Assert.Single(funded.StatusDeployment.Candidates, item => item.GroupId == groupId);
        Assert.True(quote is { Kind: "deploy", Cost: 5, BaseCost: 5, ActualCost: 5, Shortfall: 0, Resource: "threat" });
        Assert.Null(quote.Reason);
        var stagedFigure = funded.Figures.First(figure => figure.GroupId == groupId);
        var freePlacement = await commander.Do(new { type = "figure.move", figureId = stagedFigure.Id, x = 0, y = 0 }, token);
        Assert.False(freePlacement.Ok);
        Assert.Contains("整组部署", freePlacement.Error);
        Assert.False((await commander.Do(new { type = "status.deploy", groupId, regionId = "yard" }, token)).Ok);
        var overlap = new[] { new { x = 0, y = 0 }, new { x = 1, y = 0 }, new { x = 1, y = 0 } };
        Assert.False((await commander.Do(new { type = "status.deploy", groupId, cells = overlap }, token)).Ok);
        foreach (var columns in new[] { new[] { 4, 5, 6 }, new[] { 11, 10, 0 }, new[] { 11, 10, 8 } })
        {
            var cells = columns.Select(x => new { x, y = 0 }).ToArray();
            Assert.False((await commander.Do(new { type = "status.deploy", groupId, cells }, token)).Ok);
        }
        var choice = await commander.Apply(new { type = "status.deploy", groupId, chooseCells = true }, token);
        Assert.Equal(new[] { "0,0", "11,0" }, choice.Action.Choice!.Options!.Select(o => o.Id).Order());
        Assert.Equal(2, choice.Action.Choice.OptionCount);
        await using var spectator = new TableSession(app);
        var observing = await spectator.Connect(room, "旁观", token);
        var waiting = await hero.View(view => view.Seq == choice.Seq && view.Action.Choice is not null, token);
        foreach (var view in new[] { waiting, observing })
        {
            Assert.Equal("p1", view.Action.WaitingFor);
            Assert.Equal(new ChoiceView(0), view.Action.Choice);
            Assert.DoesNotContain(view.Groups, group => group.Id == groupId);
        }
        var next = await commander.Apply(new { type = "choice.resolve", choiceId = choice.Action.Choice.Id, seq = choice.Seq, requestId = Guid.NewGuid(), optionId = "11,0" }, token);
        Assert.Equal(new[] { "10,0", "10,1", "11,1" }, next.Action.Choice!.Options!.Select(o => o.Id).Order());
        var last = await commander.Apply(new { type = "choice.resolve", choiceId = next.Action.Choice.Id, seq = next.Seq, requestId = Guid.NewGuid(), optionId = "10,1" }, token);
        Assert.Equal("", Assert.Single(last.Log, entry => entry.Text.Contains("正在选部署位置")).Summary);
        Assert.Contains(last.Log, entry => entry.Text.Contains("完成规则选择") && entry.Summary == "");
        Assert.Equal(new[] { "10,0", "11,1" }, last.Action.Choice!.Options!.Select(o => o.Id).Order());
        var placed = await commander.Apply(new { type = "choice.resolve", choiceId = last.Action.Choice.Id, seq = last.Seq, requestId = Guid.NewGuid(), optionId = "11,1" }, token);
        Assert.Equal(3, Threat(placed));
        var third = await commander.Apply(new { type = "undo" }, token);
        Assert.Equal(last.Action.Choice.Id, third.Action.Choice?.Id);
        await using var rejoined = new TableSession(app);
        Assert.Equal(new ChoiceView(0), (await rejoined.Connect(room, "旁观", token)).Action.Choice);
        Assert.Equal(Threat(choice), Threat(third));
        var second = await commander.Apply(new { type = "undo" }, token);
        Assert.Equal(next.Action.Choice.Id, second.Action.Choice?.Id);
        Assert.Equal(Threat(choice), Threat(second));
        var first = await commander.Apply(new { type = "undo" }, token);
        Assert.Equal(choice.Action.Choice.Id, first.Action.Choice?.Id);
        await commander.Apply(new { type = "undo" }, token);
        var deployed = await commander.Apply(deploy, token);
        Assert.Equal(3, Threat(deployed));
        var figures = deployed.Figures.Where(figure => figure.GroupId == groupId).ToArray();
        Assert.Equal(3, figures.Length);
        Assert.Equal((0, 0), (figures[0].X!.Value, figures[0].Y!.Value));
        Assert.All(figures, figure => Assert.InRange(figure.X!.Value, 0, 1));
        Assert.Equal(3, figures.Select(figure => (figure.X, figure.Y)).Distinct().Count());
        Assert.Empty(deployed.StatusDeployment!.DeployableGroupIds);
        var full = Assert.Single(deployed.StatusDeployment.Unavailable, item => item.GroupId == groupId);
        Assert.True(full is { Kind: "reinforce", ReasonCode: "full", OnMap: 3, Total: 3, Cost: 2 });
        Assert.Contains("满编", full.Reason);
        var stagedAgain = await commander.Apply(new { type = "undo" }, token);
        Assert.Equal(8, Threat(stagedAgain));
        Assert.All(stagedAgain.Figures.Where(figure => figure.GroupId == groupId), figure => Assert.Null(figure.X));

        await commander.Apply(new { type = "status.deploy", groupId, regionId = "depot" }, token);
        var figureId = figures[1].Id;
        var afterDefeat = await commander.Apply(new { type = "figure.defeat", figureId }, token);
        Assert.Equal(groupId, Assert.Single(afterDefeat.StatusDeployment!.ReinforceableGroupIds));
        Assert.Contains(afterDefeat.StatusDeployment.Candidates, item => item.GroupId == groupId &&
            item is { Kind: "reinforce", Cost: 2, ActualCost: 2, Shortfall: 0, OnMap: 2, Total: 3 });
        Assert.False((await commander.Do(new { type = "status.reinforce", groupId, cell = new { x = 5, y = 0 } }, token)).Ok);
        // 仓库仍有人，入口空着。两个点各自最近的格都可用于补员。
        var options = await commander.Apply(new { type = "status.reinforce", groupId, chooseCells = true }, token);
        Assert.NotNull(options.Action.Choice);
        Assert.Contains(options.Action.Choice.Options!, option => option.Id == "11,0");
        Assert.Contains(options.Action.Choice.Options!, option => option.Id == "1,0");
        // 同一组落地后已公开，补员照常显示数量。
        var watching = await spectator.View(view => view.Seq == options.Seq && view.Action.Choice is not null, token);
        Assert.Equal(new ChoiceView(options.Action.Choice.Options!.Length), watching.Action.Choice);
        await commander.Apply(new { type = "undo" }, token);
        var byRegion = await commander.Apply(new { type = "status.reinforce", groupId, regionId = "depot" }, token);
        Assert.Contains(byRegion.Figures, f => f.Id == figureId && f.X == 1 && f.Y == 0);
        await commander.Apply(new { type = "undo" }, token);
        var automatic = await commander.Apply(new { type = "status.reinforce", groupId }, token);
        var nearby = Assert.Single(automatic.Figures, f => f.Id == figureId);
        Assert.Equal((1, 0), (nearby.X!.Value, nearby.Y!.Value));
        await commander.Apply(new { type = "undo" }, token);
        var reinforce = new { type = "status.reinforce", groupId, cell = new { x = 1, y = 0 } };
        var reinforced = await commander.Apply(reinforce, token);
        Assert.Equal(1, Threat(reinforced));
        Assert.Contains(reinforced.Log, entry => entry.Seq == reinforced.Seq &&
            entry.Changes?.Any(c => c.Kind == "reinforce" && c.FigureId == figureId) == true);
        Assert.Contains(reinforced.Log, entry => entry.Summary?.Contains("威胁3→1") == true);
        Assert.Contains(reinforced.Log, entry => entry.Text.Contains("基础费用 2") && entry.Text.Contains("3 → 1"));
        Assert.Empty(reinforced.StatusDeployment!.ReinforceableGroupIds);
        var returned = Assert.Single(reinforced.Figures, figure => figure.Id == figureId);
        Assert.False(returned.Defeated);
        Assert.Equal(1, returned.X);
        var reach = await commander.Invoke<ReachView>("QueryReach", [figureId, 1], token);
        Assert.Contains(reach.Cells, cell => cell is { X: 2, Y: 0, Cost: 1, CanEnd: true });
        var undone = await commander.Apply(new { type = "undo" }, token);
        Assert.Equal(3, Threat(undone));
        Assert.True(Assert.Single(undone.Figures, figure => figure.Id == figureId).Defeated);
        await commander.Apply(new { type = "round.statusDone" }, token);
        Assert.False((await commander.Do(reinforce, token)).Ok);
    }

    [Theory]
    [InlineData(3, false, 5)]
    [InlineData(3, true, 2)]
    [InlineData(16, false, 4)]
    public async Task PreviewIncludesLevelModifierAndSeparateAllyPayment(int before, bool skipRegular, int expected)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await http.GetFromJsonAsync<Tactable.Server.Content.PackageDef>("/api/packages/demo");
        var board = new BoardState(package!.Maps[0], 1, "p2")
        {
            Trackers = [new("threat", "威胁值", "p1", before), new("threat-level", "威胁等级", "p1", 2)],
            Story = new("book", "supplies", 1) { AllyThreatPayments = 1, SkipStatusThreatIncrease = skipRegular }
        };
        board.Effects.TrackerModifiers.Add(new("threat-level", 1, "round", "1"));
        var room = new RoomState("room", "code", "测试房间", "campaign", package,
            "supplies", DateTimeOffset.UtcNow, [], board);

        Assert.Equal(expected, ModePreset.ThreatPerRound(room));
        Assert.Equal(1, board.Story.AllyThreatPayments);
        var rules = new RuleBatchContext(room, board, "p1", null, new RuleHooks(), new("status"));
        ModePreset.StartStatus(room, board, rules);
        Assert.Contains(skipRegular ? "跳过" : "威胁", rules.Logs[0].Text);
        Assert.Contains("盟友威胁", rules.Logs[1].Text);
        Assert.Equal(expected, board.Trackers[0].Value - before);
        Assert.Equal(0, board.Story.AllyThreatPayments);
    }

    [Theory]
    [InlineData(17, 3, false, 20, "增加 3 点威胁，17 → 20，已到上限")]
    [InlineData(18, 3, false, 20, "增加 2 点威胁，18 → 20，已到上限")]
    [InlineData(20, 3, false, 20, "威胁已到上限，保持 20 点")]
    [InlineData(3, 2, true, 3, "剧情禁止威胁增长")]
    [InlineData(3, 0, false, 3, "威胁保持 3 点")]
    public async Task StatusReportsActualThreatChange(int before, int level, bool blocked, int after, string expected)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await http.GetFromJsonAsync<Tactable.Server.Content.PackageDef>("/api/packages/demo");
        var board = new BoardState(package!.Maps[0], 1, "p2")
        {
            Trackers = [new("threat", "威胁值", "p1", before), new("threat-level", "威胁等级", "p1", level)],
            Story = new("book", "supplies", 1)
        };
        if (blocked)
            board.Story.TrackersWithIncreaseBlocked.Add("threat");
        var room = new RoomState("room", "code", "测试房间", "campaign", package,
            "supplies", DateTimeOffset.UtcNow, [], board);

        Assert.Equal(after - before, ModePreset.ThreatPerRound(room));
        var text = ModePreset.StartStatus(room, board);

        Assert.Equal(after, board.Trackers[0].Value);
        Assert.Contains(expected, text);
        if (before == after)
            Assert.DoesNotContain("增加", text);
    }

    [Theory]
    [InlineData(20, 3, "威胁已到上限，保持 20 点")]
    [InlineData(3, 0, "威胁保持 3 点")]
    [InlineData(20, 0, "威胁保持 20 点")]
    public async Task UnchangedThreatReportDoesNotRevealPrivateGrowthBlockToHeroes(int before, int level, string expected)
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var check = package["scenarios"]![0]!["script"]!["events"]![0]!;
        check["audience"] = "p1";
        check["actions"] = JsonNode.Parse("""[{"type":"tracker.blockIncrease","id":"threat","active":true}]""");
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        async Task<string> HeroReport(bool blocked)
        {
            using var client = app.CreateClient();
            await using var hero = new TableSession(app);
            await using var commander = new TableSession(app);
            var room = await StoryEngineTests.Start(client, hero.PlayerId, token);
            await commander.Join(room, "指挥员", "p1", token);
            Assert.Null((await hero.Connect(room, "运输队", token)).ThreatPerRound);
            await commander.Apply(new { type = "tracker.set", trackerId = "threat-level", value = level }, token);
            await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = before }, token);
            if (blocked)
            {
                var hidden = await commander.Apply(new { type = "story.trigger", eventId = "check" }, token);
                Assert.Null((await hero.View(view => view.Seq == hidden.Seq, token)).ThreatPerRound);
                Assert.Contains(hidden.Log, entry => entry.Text.Contains("暂停增长"));
            }
            var status = await hero.Apply(new { type = "round.end" }, token);
            Assert.Equal(before, Threat(status));
            Assert.DoesNotContain(status.Log, entry => entry.Text.Contains("暂停增长"));
            return Assert.Single(status.Log, entry => entry.Seq == status.Seq && entry.Text.Contains("威胁")).Text;
        }

        var normal = await HeroReport(false);
        Assert.Contains(expected, normal);
        Assert.Equal(normal, await HeroReport(true));
    }

    [Fact]
    public async Task StoryCanLimitStatusThreatAndDeploymentIndependently()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["units"]![0]!["figures"] = 2;
        package["units"]![0]!["reinforceCost"] = 2;
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[4,1],[5,1]]}]
            """);
        script["setup"]!["actions"] = JsonNode.Parse("""
            [{"type":"group.setActivated","groupRef":"guard","activated":true}]
            """);
        script["regions"] = JsonNode.Parse("""
            [{"id":"depot","name":"仓库","cells":[[0,0]],"deployment":{"seat":"p1","active":true}}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"limit","name":"限制补给","when":{"type":"round","timing":"statusStart","rounds":[1]},
              "actions":[{"type":"status.setRules","increaseThreat":false,"optionalDeployment":false},
                         {"type":"tracker.adjust","id":"threat","delta":3}]},
             {"id":"window","name":"临时支援","when":{"type":"manual"},"mode":"manual",
              "hint":{"text":"打开部署窗口"},"actions":[{"type":"deploy.openWindow"}]},
             {"id":"restore","name":"恢复补给","when":{"type":"round","timing":"statusStart","rounds":[3]},
              "actions":[{"type":"status.setRules","optionalDeployment":true}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await using var commander = new TableSession(app);
        var initial = await commander.Join(room, "指挥员", "p1", token);
        var guard = Assert.Single(initial.Groups, group => group.Owner == "p1");
        Assert.True(guard.Activated);
        await commander.Apply(new { type = "figure.defeat", figureId = guard.FigureIds[0] }, token);
        var staging = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var reserve = Assert.Single(staging.Groups, group => group.Owner == "p1" && group.Id != guard.Id);
        var deploy = new { type = "status.deploy", groupId = reserve.Id };
        await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = 8 }, token);

        var status = await commander.Apply(new { type = "round.end" }, token);
        Assert.Equal(11, Threat(status));
        Assert.Contains(status.Log, entry => entry.Seq == status.Seq && entry.Text.Contains("本阶段跳过威胁增长"));
        Assert.False(Assert.Single(status.Groups, group => group.Id == guard.Id).Activated);
        Assert.Empty(status.StatusDeployment!.DeployableGroupIds);
        Assert.Equal(guard.Id, Assert.Single(status.StatusDeployment.ReinforceableGroupIds));
        var blocked = Assert.Single(status.StatusDeployment.Unavailable, item => item.GroupId == reserve.Id);
        Assert.Equal("restricted", blocked.ReasonCode);
        Assert.Contains("本次状态阶段不能部署", blocked.Reason);
        var rejected = await commander.Do(deploy, token);
        Assert.False(rejected.Ok);
        Assert.Contains("本次状态阶段不能部署", rejected.Error);
        var reinforced = await commander.Apply(new { type = "status.reinforce", groupId = guard.Id }, token);
        Assert.Equal(9, Threat(reinforced));
        Assert.Empty(reinforced.StatusDeployment!.ReinforceableGroupIds);
        var beforeReinforcement = await commander.Apply(new { type = "undo" }, token);
        Assert.Equal(11, Threat(beforeReinforcement));
        var activation = await commander.Apply(new { type = "undo" }, token);
        Assert.Equal("activation", activation.Phase);
        Assert.Equal(8, Threat(activation));
        Assert.True(Assert.Single(activation.Groups, group => group.Id == guard.Id).Activated);

        await commander.Apply(new { type = "round.end" }, token);
        var roundTwo = await commander.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal(2, roundTwo.Round);
        var done = Assert.Single(roundTwo.Log, row => row.Seq == roundTwo.Seq && row.Text.EndsWith("部署和增援完成"));
        Assert.Equal("", done.Summary);
        Assert.Null(done.Prompt);
        Assert.Contains(roundTwo.Log, row => row.Seq == roundTwo.Seq && row.Kind == "round.start" && row.Summary != "");
        var secondStatus = await commander.Apply(new { type = "round.end" }, token);
        Assert.Equal(11, Threat(secondStatus));
        Assert.Empty(secondStatus.StatusDeployment!.DeployableGroupIds);
        await commander.Apply(new { type = "story.trigger", eventId = "window" }, token);
        var placed = await commander.Apply(deploy, token);
        Assert.All(placed.Figures.Where(figure => figure.GroupId == reserve.Id), figure => Assert.NotNull(figure.X));
        await commander.Apply(new { type = "undo" }, token);
        await commander.Apply(new { type = "status.deployDone" }, token);
        Assert.False((await commander.Do(deploy, token)).Ok);
        await commander.Apply(new { type = "round.statusDone" }, token);
        var restored = await commander.Apply(new { type = "round.end" }, token);
        Assert.Equal(11, Threat(restored));
        Assert.Equal(reserve.Id, Assert.Single(restored.StatusDeployment!.DeployableGroupIds));
    }

    private static async Task<JsonObject> SupportWindowPackage(HttpClient http)
    {
        var package = await StoryDataTests.StoryPackage(http);
        package["units"]![0]!["figures"] = 2;
        package["units"]![0]!["reinforceCost"] = 2;
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[4,1],[5,1]]}]
            """);
        script["regions"] = JsonNode.Parse("""
            [{"id":"depot","name":"仓库","cells":[[0,0],[0,1],[1,0]],"deployment":{"seat":"p1","active":true}},
             {"id":"yard","name":"货场","cells":[[10,0]],"deployment":{"seat":"p1","active":true}}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"window","name":"临时支援","when":{"type":"manual"},"mode":"manual","hint":{"text":"开始支援"},
              "actions":[{"type":"deploy.openWindow","regionId":"depot","allowReinforcement":true,
                          "exhaustGroups":true,"maxGroups":2}]}]
            """);
        return package;
    }

    [Theory]
    [InlineData("""{"deploy":-1}""")]
    [InlineData("""{"reinforce":0}""")]
    [InlineData("""{"unusedThreat":1}""")]
    [InlineData("{}")]
    public async Task InvalidStoryWindowCostsFailImport(string costs)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await SupportWindowPackage(http);
        var window = package["scenarios"]![0]!["script"]!["events"]![0]!["actions"]![0]!.AsObject();
        window.Remove("maxGroups");
        window.Remove("allowReinforcement");
        window["windowCosts"] = JsonNode.Parse(costs);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, imported.StatusCode);
    }

    [Theory]
    [InlineData(0, false, 3)]
    [InlineData(20, false, 20)]
    [InlineData(0, true, 2)]
    public async Task SkippingSupportResolvesThreatResponseBeforeClosingEvent(int before, bool respond, int expected)
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await SupportWindowPackage(http);
        package["effects"] = JsonNode.Parse("""
            [{"id":"ration","schemaVersion":1,"source":{"kind":"card","ref":"p2-card-01"},
              "mode":"activated","timing":["resource.beforeIncrease"],
              "conditions":{"type":"compare","ref":"resource.source","operator":"eq","value":"mission"},
              "operations":[{"type":"reduceResourceIncrease","amount":1}]}]
            """);
        var events = package["scenarios"]![0]!["script"]!["events"]!.AsArray();
        events[0]!["actions"]![0]!["windowCosts"] = JsonNode.Parse("""{"unusedThreat":3}""");
        events.Add(JsonNode.Parse("""
            {"id":"after","name":"核对","when":{"type":"timing","timing":"deploy.windowClosed"},
             "actions":[{"type":"tracker.set","id":"threat-level","value":{"trackerId":"threat","multiplier":1}}]}
            """));
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        if (respond)
            await hero.Apply(new { type = "card.add", zoneId = "p2-play", defId = "p2-card-01" }, token);
        await using var commander = new TableSession(app);
        await commander.Join(room, "指挥员", "p1", token);
        await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = before }, token);
        await commander.Apply(new { type = "story.trigger", eventId = "window" }, token);
        var after = await commander.Apply(new { type = "status.deployDone" }, token);
        if (respond)
        {
            var pending = await hero.View(view => view.Action.Choice is not null, token);
            Assert.DoesNotContain(pending.Log.Where(line => line.Seq == pending.Seq).SelectMany(line => line.Changes ?? []),
                change => change.Resource == "threat");
            after = await hero.Apply(new { type = "choice.resolve", choiceId = pending.Action.Choice!.Id,
                optionId = "activate", seq = pending.Seq, requestId = Guid.NewGuid() }, token);
        }
        Assert.Equal(expected, Threat(after));
        Assert.Equal(expected, after.Trackers.Single(tracker => tracker.Id == "threat-level").Value);
        var gain = Assert.Single(after.Log.Where(line => line.Seq == after.Seq).SelectMany(line => line.Changes ?? []),
            change => change.Kind == "balance" && change.TrackerId == "threat");
        Assert.True(gain.Order > 0);
        Assert.Equal((double)before, gain.Before);
        Assert.Equal((double)expected, gain.After);
        Assert.Equal((double)(expected - before), gain.Delta);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PublicEventShowsOnlyOrdinaryDeploymentOffersToHeroes(bool hasCosts)
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await SupportWindowPackage(http);
        var item = package["scenarios"]![0]!["script"]!["events"]![0]!;
        item["story"] = JsonNode.Parse("""{"text":"指挥官方处理支援。"}""");
        if (hasCosts)
            item["actions"]![0]!["windowCosts"] = JsonNode.Parse("""{"deploy":3,"reinforce":0,"unusedThreat":2}""");
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        await using var commander = new TableSession(app);
        await commander.Join(room, "指挥员", "p1", token);
        var opened = await commander.Apply(new { type = "story.trigger", eventId = "window" }, token);
        var offer = Assert.Single(opened.Story!.Events.Single(e => e.Id == "window").Actions);
        var before = await hero.View(view => view.Seq == opened.Seq, token);
        var closed = await commander.Apply(new { type = "status.deployDone" }, token);
        var after = await hero.View(view => view.Seq == closed.Seq, token);
        Assert.Equal(Threat(before) + (hasCosts ? 2 : 0), Threat(after));
        foreach (var view in new[] { before, after })
        {
            var actions = view.Story!.Events.Single(e => e.Id == "window").Actions;
            if (hasCosts)
            {
                Assert.Empty(actions);
                Assert.DoesNotContain(view.Log, entry => entry.Text.Contains(offer) || entry.Text.Contains("放弃剧本部署"));
            }
            else
                Assert.Equal("指挥官方可以花费威胁部署或增援", Assert.Single(actions));
        }
    }

    [Theory]
    [InlineData("deploy", 3, 0)]
    [InlineData("reinforce", 0, 0)]
    [InlineData("skip", 2, 4)]
    public async Task StoryWindowChargesSelectedBaseCostOrPaysForSkipping(string option, int initialThreat, int expected)
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await SupportWindowPackage(http);
        package["units"]![0]!["cost"] = 5;
        var window = package["scenarios"]![0]!["script"]!["events"]![0]!["actions"]![0]!;
        window["maxGroups"] = 1;
        window["windowCosts"] = JsonNode.Parse("""{"deploy":3,"reinforce":0,"unusedThreat":2}""");
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await using var commander = new TableSession(app);
        var initial = await commander.Join(room, "指挥员", "p1", token);
        var guard = Assert.Single(initial.Groups, group => group.Owner == "p1");
        await commander.Apply(new { type = "figure.defeat", figureId = guard.FigureIds[0] }, token);
        var staging = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var reserve = Assert.Single(staging.Groups, group => group.Owner == "p1" && group.Id != guard.Id);
        await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = initialThreat }, token);
        var opened = await commander.Apply(new { type = "story.trigger", eventId = "window" }, token);
        ActionOptionView Action(TableView view, string type) => Assert.Single(view.Action.Available, item => item.Type == type);
        Assert.True(Action(opened, "status.reinforce").Enabled);
        Assert.Equal(initialThreat >= 3, Action(opened, "status.deploy").Enabled);
        Assert.Contains("得2威胁", Action(opened, "status.deployDone").Label);
        var deploy = new { type = "status.deploy", groupId = reserve.Id };
        if (initialThreat < 3)
            Assert.False((await commander.Do(deploy, token)).Ok);
        if (option != "skip")
        {
            var after = option == "deploy" ? await commander.Apply(deploy, token)
                : await commander.Apply(new { type = "status.reinforce", groupId = guard.Id }, token);
            Assert.Equal(expected, Threat(after));
            Assert.False(Action(after, "status.reinforce").Enabled);
            Assert.DoesNotContain("增加", Action(after, "status.deployDone").Label);
        }
        var done = new { type = "status.deployDone" };
        var closed = await commander.Apply(done, token);
        Assert.Equal(expected, Threat(closed));
        Assert.Null(closed.Action.DeploymentWindowSeat);
        Assert.False((await commander.Do(done, token)).Ok);
        var restored = await commander.Apply(new { type = "undo" }, token);
        Assert.Equal(option == "skip" ? initialThreat : expected, Threat(restored));
        Assert.Equal(expected, Threat(await commander.Apply(done, token)));
    }

    // 字段只写窗口另定的费用，免费要写 0，没有另定就不带。实际扣的威胁要和它一致。
    [Theory]
    [InlineData("""{"deploy":3,"reinforce":1}""", 3, 1)]
    [InlineData("""{"deploy":0,"reinforce":0}""", 0, 0)]
    [InlineData("""{"deploy":4}""", 4, null)]
    [InlineData(null, null, null)]
    public async Task WindowReportsItsOwnBaseCosts(string? costs, int? deployCost, int? reinforceCost)
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await SupportWindowPackage(http);
        package["units"]![0]!["cost"] = 5;
        package["units"]![0]!["reinforceCost"] = 2;
        if (costs is not null)
            package["scenarios"]![0]!["script"]!["events"]![0]!["actions"]![0]!["windowCosts"] = JsonNode.Parse(costs);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await using var commander = new TableSession(app);
        var initial = await commander.Join(room, "指挥员", "p1", token);
        var guard = Assert.Single(initial.Groups, group => group.Owner == "p1");
        await commander.Apply(new { type = "figure.defeat", figureId = guard.FigureIds[0] }, token);
        var staging = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var reserve = Assert.Single(staging.Groups, group => group.Owner == "p1" && group.Id != guard.Id);
        await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = 10 }, token);

        var opened = await commander.Apply(new { type = "story.trigger", eventId = "window" }, token);
        foreach (var (type, cost) in new[] { ("status.deploy", deployCost), ("status.reinforce", reinforceCost), ("status.deployDone", null) })
        {
            var option = Assert.Single(opened.Action.Available, item => item.Type == type);
            Assert.Equal(cost, option.BaseCost);
            Assert.Equal(cost is not null, JsonSerializer.SerializeToNode(option, Database.Json)!.AsObject().ContainsKey("baseCost"));
        }

        var reinforced = await commander.Apply(new { type = "status.reinforce", groupId = guard.Id }, token);
        Assert.Equal(10 - (reinforceCost ?? 2), Threat(reinforced));
        var deployed = await commander.Apply(new { type = "status.deploy", groupId = reserve.Id }, token);
        Assert.Equal(Threat(reinforced) - (deployCost ?? 5), Threat(deployed));
    }

    [Fact]
    public async Task WindowPriceFeedsCostResponseAndUsedSlotSurvivesRestart()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await SupportWindowPackage(http);
        package["units"]![0]!["cost"] = 5;
        var window = package["scenarios"]![0]!["script"]!["events"]![0]!["actions"]![0]!;
        window["optionalDeployment"] = true;
        window["windowCosts"] = JsonNode.Parse("""{"deploy":3,"unusedThreat":2}""");
        package["effects"] = JsonNode.Parse("""
            [{"id":"support-discount","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"triggered","timing":["deploy.cost"],
              "conditions":{"type":"all","all":[
                {"type":"compare","ref":"deploy.optional","operator":"eq","value":true},
                {"type":"compare","ref":"deploy.baseCost","operator":"eq","value":3}]},
              "operations":[{"type":"modifyCost","costKind":"deploy","delta":-1,"limit":1,
                "target":{"kind":"context","selector":"deploy.figure"}}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await using var commander = new TableSession(app);
        await commander.Join(room, "指挥员", "p1", token);
        var staging = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var reserve = staging.Groups.Last(group => group.Owner == "p1");
        await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = 2 }, token);
        var opened = await commander.Apply(new { type = "story.trigger", eventId = "window" }, token);
        var offer = Assert.Single(opened.Action.Available, option => option.Type == "status.deploy");
        Assert.Equal(reserve.Id, Assert.Single(offer.TargetIds!));
        Assert.Contains("基础费用 3", offer.Label);
        var quote = Assert.Single(opened.StatusDeployment!.Candidates, item => item.GroupId == reserve.Id);
        Assert.True(quote is { Kind: "deploy", Cost: 5, BaseCost: 3, ActualCost: 2, Shortfall: 0, RegionId: "depot" });
        Assert.Equal(2, Threat(opened));
        var after = await commander.Apply(new { type = "status.deploy", groupId = reserve.Id }, token);
        Assert.Equal(0, Threat(after));

        Assert.Contains(after.Log, item => item.Seq == after.Seq && item.Summary?.Contains("费用3→2") == true
            && item.Summary.Contains("威胁2→0"));

        // 两个名额只用掉一个，重启后关窗也不能再领取空窗补偿。
        await using var restarted = new TactableApp(app.DataPath);
        await using var restored = new TableSession(restarted, commander.PlayerId);
        var saved = await restored.Connect(room, "指挥员", token);
        Assert.Contains("基础费用 3", Assert.Single(saved.Action.Available, option => option.Type == "status.deploy").Label);
        Assert.DoesNotContain("增加", Assert.Single(saved.Action.Available, option => option.Type == "status.deployDone").Label);
        var closed = await restored.Apply(new { type = "status.deployDone" }, token);
        Assert.Equal(0, Threat(closed));
        Assert.Null(closed.Action.DeploymentWindowSeat);
    }

    [Theory]
    [InlineData(0, null, false, false)]
    [InlineData(2, null, false, true)]
    [InlineData(3, null, true, true)]
    [InlineData(0, "deploy", true, false)]
    [InlineData(0, "reinforce", false, true)]
    public async Task OrdinaryWindowOffersOnlyAffordableOrders(int threat, string? discount, bool canDeploy, bool canReinforce)
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await SupportWindowPackage(http);
        package["units"]![0]!["cost"] = 3;
        if (discount is not null)
            package["effects"] = JsonNode.Parse($$$"""
                [{"id":"free-order","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
                  "mode":"triggered","timing":["deploy.cost"],"limits":{"perTask":1},
                  "conditions":{"type":"compare","ref":"deploy.costKind","operator":"eq","value":"{{{discount}}}"},
                  "operations":[{"type":"modifyCost","costKind":"{{{discount}}}","delta":-3,"limit":3,
                    "target":{"kind":"context","selector":"deploy.figure"}}]}]
                """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        await using var commander = new TableSession(app);
        var initial = await commander.Join(room, "指挥员", "p1", token);
        var guard = Assert.Single(initial.Groups, group => group.Owner == "p1");
        await commander.Apply(new { type = "figure.defeat", figureId = guard.FigureIds[0] }, token);
        var staging = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var reserve = staging.Groups.Last(group => group.Owner == "p1");
        await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = threat }, token);
        var opened = await commander.Apply(new { type = "story.trigger", eventId = "window" }, token);

        static void Check(TableView view, string type, string? target)
        {
            var option = Assert.Single(view.Action.Available, action => action.Type == type);
            Assert.Equal(target is not null, option.Enabled);
            if (target is null)
                Assert.Empty(option.TargetIds!);
            else
                Assert.Equal(target, Assert.Single(option.TargetIds!));
        }

        Check(opened, "status.deploy", canDeploy ? reserve.Id : null);
        Check(opened, "status.reinforce", canReinforce ? guard.Id : null);
        var menu = opened.StatusDeployment!;
        foreach (var (id, kind, cost, allowed) in new[] { (reserve.Id, "deploy", 3, canDeploy),
            (guard.Id, "reinforce", 2, canReinforce) })
        {
            var quote = Assert.Single(allowed ? menu.Candidates : menu.Unavailable, item => item.GroupId == id);
            Assert.Equal(kind, quote.Kind);
            Assert.Equal(cost, quote.Cost);
            Assert.Equal(discount == kind ? 0L : cost, quote.ActualCost);
            Assert.Equal(allowed ? 0L : cost - threat, quote.Shortfall);
            Assert.Equal(allowed ? null : "shortfall", quote.ReasonCode);
        }
        Assert.Equal(threat, Threat(opened));
        Assert.True(Assert.Single(opened.Action.Available, item => item.Type == "status.deployDone").Enabled);
        var waiting = await hero.View(view => view.Seq == opened.Seq, token);
        Assert.Null(waiting.StatusDeployment);
        Assert.DoesNotContain(waiting.Action.Available, item => item.Type.StartsWith("status."));
        Assert.DoesNotContain(waiting.Groups, group => group.Id == reserve.Id);
        if (canDeploy || canReinforce)
        {
            var paid = await commander.Apply(new
            {
                type = canDeploy ? "status.deploy" : "status.reinforce", groupId = canDeploy ? reserve.Id : guard.Id
            }, token);
            Assert.Equal(0, Threat(paid));
            Check(paid, "status.deploy", null);
            Check(paid, "status.reinforce", null);
            var undone = await commander.Apply(new { type = "undo" }, token);
            Check(undone, "status.deploy", canDeploy ? reserve.Id : null);
            Check(undone, "status.reinforce", canReinforce ? guard.Id : null);
        }
        var closed = await commander.Apply(new { type = "status.deployDone" }, token);
        Assert.Null(closed.Action.DeploymentWindowSeat);
    }

    [Fact]
    public async Task StoryWindowCanReinforceAndExhaustAffectedGroups()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await SupportWindowPackage(http);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await using var commander = new TableSession(app);
        var initial = await commander.Join(room, "指挥员", "p1", token);
        var guard = Assert.Single(initial.Groups, group => group.Owner == "p1");
        await commander.Apply(new { type = "figure.defeat", figureId = guard.FigureIds[0] }, token);
        var staging = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var reserve = Assert.Single(staging.Groups, group => group.Owner == "p1" && group.Id != guard.Id);
        await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = 10 }, token);
        var reinforce = new { type = "status.reinforce", groupId = guard.Id };
        Assert.False((await commander.Do(reinforce, token)).Ok);
        var opened = await commander.Apply(new { type = "story.trigger", eventId = "window" }, token);
        Assert.Equal(guard.Id, Assert.Single(Assert.Single(opened.Action.Available,
            option => option.Type == "status.reinforce").TargetIds!));
        Assert.False((await commander.Do(new { type = "status.reinforce", groupId = guard.Id, regionId = "yard" }, token)).Ok);

        var reinforced = await commander.Apply(reinforce, token);
        Assert.Equal(8, Threat(reinforced));
        Assert.True(Assert.Single(reinforced.Groups, group => group.Id == guard.Id).Activated);
        var returned = Assert.Single(reinforced.Figures, figure => figure.Id == guard.FigureIds[0]);
        Assert.False(returned.Defeated);
        Assert.Equal(0, returned.X);
        var undone = await commander.Apply(new { type = "undo" }, token);
        Assert.Equal(10, Threat(undone));
        Assert.False(Assert.Single(undone.Groups, group => group.Id == guard.Id).Activated);
        Assert.True(Assert.Single(undone.Figures, figure => figure.Id == guard.FigureIds[0]).Defeated);

        await commander.Apply(reinforce, token);
        var deployed = await commander.Apply(new { type = "status.deploy", groupId = reserve.Id }, token);
        Assert.True(Assert.Single(deployed.Groups, group => group.Id == reserve.Id).Activated);
        Assert.All(deployed.Figures.Where(figure => figure.GroupId == reserve.Id), figure => Assert.NotNull(figure.X));
        Assert.False(Assert.Single(deployed.Action.Available, option => option.Type == "status.deploy").Enabled);
        var closed = await commander.Apply(new { type = "status.deployDone" }, token);
        Assert.Null(closed.Action.DeploymentWindowSeat);
        Assert.False((await commander.Do(reinforce, token)).Ok);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task WindowOffersLargeGroupOnlyWhenTheWholeBaseFits(bool indoor, bool strict = true)
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var unit = package["units"]![0]!;
        unit["figures"] = 1;
        unit["massive"] = true;
        unit["size"] = JsonNode.Parse("""{"w":2,"h":3}""");
        unit["cost"] = 9;
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"] = JsonNode.Parse("""
            [{"id":"depot","name":"仓库","cells":[[0,0],[1,0],[2,0],[0,1],[1,1],[2,1],[0,2],[1,2],[2,2]],
              "deployment":{"seat":"p1","active":true}}]
            """);
        if (indoor)
            package["maps"]![0]!["interiorCells"] = script["regions"]![0]!["cells"]!.DeepClone();
        script["setup"]!["actions"] = JsonNode.Parse("""
            [{"type":"tracker.set","id":"threat","value":9},
             {"type":"deploy.openWindow","regionId":"depot","strictRegion":true}]
            """);
        if (!strict)
        {
            script["setup"]!["actions"]![1] = JsonNode.Parse("""{"type":"deploy.openWindow"}""");
            if (indoor)
            {
                var terrain = package["maps"]![0]!["terrain"]!.AsArray();
                var inside = new JsonArray();
                for (var y = 0; y < terrain.Count; y++)
                {
                    var row = terrain[y]!.GetValue<string>();
                    for (var x = 0; x < row.Length; x++)
                        if (row[x] != '_')
                            inside.Add(new JsonArray(x, y));
                }
                package["maps"]![0]!["interiorCells"] = inside;
            }
        }
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await using var commander = new TableSession(app);
        await commander.Join(room, "指挥员", "p1", token);
        var view = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var group = Assert.Single(view.Groups, g => g.Owner == "p1");
        var deploy = Assert.Single(view.Action.Available, option => option.Type == "status.deploy");
        Assert.Equal(!indoor, deploy.TargetIds!.Contains(group.Id));
        Assert.Equal(!indoor, deploy.Enabled);
        if (indoor)
        {
            var blocked = Assert.Single(view.StatusDeployment!.Unavailable, item => item.GroupId == group.Id);
            Assert.Equal("noSpace", blocked.ReasonCode);
            Assert.Equal(strict ? "depot" : null, blocked.RegionId);
        }
        if (!indoor)
        {
            if (strict)
            {
                var choose = await commander.Apply(new { type = "status.deploy", groupId = group.Id, chooseCells = true }, token);
                var choice = Assert.IsType<ChoiceView>(choose.Action.Choice);
                Assert.Contains(choice.Options!, o => o is { Id: "0,0", W: 2, H: 3 });
                var turned = Assert.Single(choice.Options!, o => o is { Id: "0,0:turn", W: 3, H: 2 });
                var landed = await commander.Apply(new { type = "choice.resolve", choiceId = choice.Id,
                    optionId = turned.Id, seq = choose.Seq, requestId = "turn" }, token);
                Assert.Contains(landed.Figures, f => f.GroupId == group.Id && f is { X: 0, Y: 0, W: 3, H: 2 });
                Assert.Equal(0, Threat(landed));
                var pickingAgain = await commander.Apply(new { type = "undo" }, token);
                Assert.Equal(choice.Id, pickingAgain.Action.Choice?.Id);
                Assert.Equal(9, Threat(pickingAgain));
                Assert.Equal(9, Threat(await commander.Apply(new { type = "undo" }, token)));
            }
            var placed = await commander.Apply(new { type = "status.deploy", groupId = group.Id,
                cells = new[] { new { x = 1, y = 0 } } }, token);
            Assert.Equal(0, Threat(placed));
            Assert.Equal(1, Assert.Single(placed.Figures, f => f.GroupId == group.Id).X);
        }
    }

    [Fact]
    public async Task StrictWindowKeepsOnlyCostOptionsWhoseActualFigureCountFits()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"]![0]!["deployment"] = JsonNode.Parse("""{"seat":"p1","active":true}""");
        script["setup"]!["actions"] = JsonNode.Parse("""
            [{"type":"tracker.set","id":"threat","value":20},
             {"type":"deploy.openWindow","regionId":"depot","strictRegion":true}]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"advance","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"triggered","timing":["deploy.cost"],
              "operations":[
                {"type":"choose","choiceId":"size","required":false,"prompt":"选择先行人数",
                 "source":[{"id":"one","label":"一人"},{"id":"two","label":"两人"}]},
                {"type":"if","condition":{"type":"compare","ref":"choice.size","operator":"eq","value":"one"},
                 "then":[{"type":"modifyCost","costKind":"deploy","delta":-2,"limit":2,"figureCount":1,
                          "target":{"kind":"context","selector":"deploy.figure"}}]},
                {"type":"if","condition":{"type":"compare","ref":"choice.size","operator":"eq","value":"two"},
                 "then":[{"type":"modifyCost","costKind":"deploy","delta":-1,"limit":1,"figureCount":2,
                          "target":{"kind":"context","selector":"deploy.figure"}}]}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await using var commander = new TableSession(app);
        await commander.Join(room, "指挥员", "p1", token);
        var view = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var group = Assert.Single(view.Groups, g => g.Owner == "p1");
        Assert.Contains(group.Id, view.Action.Available.Single(x => x.Type == "status.deploy").TargetIds!);
        var waiting = await commander.Apply(new { type = "status.deploy", groupId = group.Id }, token);
        var choice = waiting.Action.Choice!;
        Assert.Equal("one", Assert.Single(choice.Options!).Id);
        var placed = await commander.Apply(new { type = "choice.resolve", choiceId = choice.Id,
            seq = waiting.Seq, requestId = Guid.NewGuid(), optionId = "one" }, token);
        Assert.Single(placed.Figures, f => f.GroupId == group.Id && f.X is not null);
        Assert.Equal(17, Threat(placed));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StrictStoryWindowKeepsFullBasesInsideArea(bool reinforce)
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var unit = package["units"]![0]!;
        unit["size"] = JsonNode.Parse("""{"w":2,"h":1}""");
        unit["figures"] = reinforce ? 2 : 1;
        unit["reinforceCost"] = 2;
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["groups"] = JsonNode.Parse(reinforce
            ? """[{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[0,1],[2,1]]}]"""
            : """[{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","reserve":true}]""");
        script["regions"] = JsonNode.Parse("""
            [{"id":"depot","name":"仓库","cells":[[0,0],[2,0],[3,0],[6,0],[7,0]],
              "deployment":{"seat":"p1","active":true}},
             {"id":"yard","name":"货场","cells":[[0,0],[1,0],[2,0],[3,0],[0,1],[1,1],[2,1],[3,1]],"deploymentUnitDefIds":["p1-unit-1"]}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"window","name":"临时支援","when":{"type":"manual"},"mode":"manual","hint":{"text":"开始支援"},
              "actions":[{"type":"deploy.openWindow","regionId":"depot","allowReinforcement":true,"strictRegion":true}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await using var commander = new TableSession(app);
        var initial = await commander.Join(room, "指挥员", "p1", token);
        var staging = reinforce ? initial : await commander.Apply(
            new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var group = Assert.Single(staging.Groups, item => item.Owner == "p1");
        if (reinforce)
        {
            Assert.Equal(2, initial.Figures.Count(figure => figure.GroupId == group.Id && figure.X is not null));
            await commander.Apply(new { type = "figure.defeat", figureId = group.FigureIds[0] }, token);
        }
        await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = 20 }, token);
        var opened = await commander.Apply(new { type = "story.trigger", eventId = "window" }, token);
        var type = reinforce ? "status.reinforce" : "status.deploy";

        foreach (var x in new[] { 0, 6 })
        {
            var cell = new { x, y = 0 };
            var request = reinforce ? (object)new { type, groupId = group.Id, cell }
                : new { type, groupId = group.Id, cells = new[] { cell } };
            Assert.False((await commander.Do(request, token)).Ok);
        }

        var placed = await commander.Apply(new { type, groupId = group.Id }, token);
        var figure = Assert.Single(placed.Figures, item => item.Id == group.FigureIds[0]);
        Assert.Equal((2, 0), (figure.X, figure.Y));
        Assert.False(figure.Defeated);
        Assert.Equal(Threat(opened) - (reinforce ? 2 : (int)unit["cost"]!), Threat(placed));
    }

    [Theory]
    [InlineData("door", false)]
    [InlineData("wall", false)]
    [InlineData("door", true)]
    public async Task WideDeploymentRequiresAnUnobstructedBase(string kind, bool open)
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var unit = package["units"]![0]!;
        unit["figures"] = 1;
        unit["size"] = JsonNode.Parse("""{"w":2,"h":1}""");
        var edge = new JsonObject { ["id"] = "v:2,1", ["kind"] = kind };
        if (kind == "door")
            edge["open"] = open;
        package["maps"]![0]!["edges"] = new JsonArray(edge);
        package["scenarios"]![0]!["script"]!["regions"] = JsonNode.Parse("""
            [{"id":"yard","name":"货场","cells":[[1,1]],"deployment":{"seat":"p1","active":true}},
             {"id":"dock","name":"码头","cells":[[0,0]],"deployment":{"seat":"p1","active":true}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await using var commander = new TableSession(app);
        await commander.Join(room, "指挥员", "p1", token);
        var staging = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var groupId = Assert.Single(staging.Groups, group => group.Owner == "p1").Id;
        await commander.Apply(new { type = "round.end" }, token);
        var funded = await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = 8 }, token);

        if (!open)
        {
            var cells = new[] { new { x = 1, y = 1 } };
            Assert.False((await commander.Do(new { type = "status.deploy", groupId, cells }, token)).Ok);
        }
        var choice = await commander.Apply(new { type = "status.deploy", groupId, chooseCells = true }, token);
        Assert.Equal(Threat(funded), Threat(choice));
        Assert.Equal(open, choice.Action.Choice!.Options!.Any(option => option.Id == "1,1"));
        Assert.Contains(choice.Action.Choice.Options!, option => option.Id == "0,1");
        await commander.Apply(new { type = "undo" }, token);
        var left = await commander.Apply(new { type = "status.deploy", groupId, cells = new[] { new { x = 0, y = 1 } } }, token);
        Assert.Contains(left.Figures, f => f.GroupId == groupId && f.X == 0 && f.Y == 1);
        await commander.Apply(new { type = "undo" }, token);
        var placed = await commander.Apply(new { type = "status.deploy", groupId, regionId = "yard" }, token);
        var piece = Assert.Single(placed.Figures, figure => figure.GroupId == groupId);
        Assert.Equal(open, piece.X == 1 && piece.Y == 1);
    }

    [Fact]
    public async Task BothAutomaticAndExplicitPlacementRequireAnActivePoint()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["regions"] = JsonNode.Parse("""
            [{"id":"yard","name":"货场","cells":[[0,0]],"deployment":{"seat":"p1","active":false}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await using var commander = new TableSession(app);
        await commander.Join(room, "指挥员", "p1", token);
        var staging = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var groupId = Assert.Single(staging.Groups, group => group.Owner == "p1").Id;
        await commander.Apply(new { type = "round.end" }, token);
        var funded = await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = 8 }, token);

        Assert.Empty(funded.StatusDeployment!.DeployableGroupIds);
        Assert.Contains(funded.StatusDeployment.Unavailable, item => item.GroupId == groupId
            && item is { ReasonCode: "noSpace", Reason: "没有可用部署区", Shortfall: 0 });
        var result = await commander.Do(new { type = "status.deploy", groupId }, token);
        Assert.False(result.Ok);
        Assert.Contains("没有可用部署区", result.Error);

        var cells = new[] { new { x = 0, y = 0 }, new { x = 1, y = 0 }, new { x = 2, y = 0 } };
        var manual = await commander.Do(new { type = "status.deploy", groupId, cells }, token);
        Assert.False(manual.Ok);
        Assert.Contains("没有可用部署区", manual.Error);
    }

    [Fact]
    public async Task AnywherePlacementOffersEmptyCellsAndChargesAfterSelection()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["units"]![0]!["reinforceCost"] = 2;
        var script = package["scenarios"]![0]!["script"]!;
        script["statusPlacementAnywhere"] = true;
        script["regions"] = JsonNode.Parse("""
            [{"id":"yard","name":"货场","cells":[[0,0]],"deployment":{"seat":"p1","active":false}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await using var commander = new TableSession(app);
        await commander.Join(room, "指挥员", "p1", token);
        var staging = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var group = Assert.Single(staging.Groups, group => group.Owner == "p1");
        await commander.Apply(new { type = "round.end" }, token);
        var funded = await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = 8 }, token);
        Assert.Contains(group.Id, funded.StatusDeployment!.DeployableGroupIds);
        var occupied = funded.Figures.First(figure => figure.X.HasValue);
        var occupiedId = $"{occupied.X},{occupied.Y}";

        var waiting = await commander.Apply(new { type = "status.deploy", groupId = group.Id }, token);
        Assert.DoesNotContain(waiting.Action.Choice!.Options!, option => option.Id == occupiedId);
        Assert.Equal(new ChoiceView(0), (await hero.Connect(room, "巡查员", token)).Action.Choice);
        Assert.Equal("story.placeCell", waiting.Action.Choice.Kind);
        Assert.Equal(8, Threat(waiting));
        var chosen = new[] { "0,0", "1,0", "2,0" };
        for (var index = 0; index < chosen.Length; index++)
        {
            var cell = chosen[index];
            var choice = Assert.IsType<ChoiceView>(waiting.Action.Choice);
            var placement = Assert.IsType<PlacementChoiceView>(choice.Placement);
            Assert.Equal(group.FigureIds[index], placement.FigureId);
            Assert.Equal(index + 1, placement.Index);
            Assert.Equal(chosen.Length, placement.Total);
            Assert.Contains(placement.FigureLabel, choice.Prompt);
            Assert.Equal(chosen.Take(index), placement.SelectedCells.Select(point => $"{point.X},{point.Y}"));
            Assert.Contains(choice.Options!, option => option.Id == cell);
            Assert.All(waiting.Figures.Where(figure => figure.GroupId == group.Id), figure => Assert.Null(figure.X));
            Assert.True((await commander.Do(new
            {
                type = "choice.resolve", choiceId = choice.Id, seq = waiting.Seq, optionId = cell, requestId = $"deploy-{cell}"
            }, token)).Ok);
            waiting = await commander.View(view => view.Seq == waiting.Seq + 1 && view.Action.Choice?.Id != choice.Id, token);
        }
        Assert.Null(waiting.Action.Choice);
        Assert.Equal(3, Threat(waiting));
        Assert.Equal(chosen, waiting.Figures.Where(figure => figure.GroupId == group.Id)
            .OrderBy(figure => figure.X).Select(figure => $"{figure.X},{figure.Y}"));

        await commander.Apply(new { type = "figure.defeat", figureId = group.FigureIds[0] }, token);
        waiting = await commander.Apply(new { type = "status.reinforce", groupId = group.Id }, token);
        var reinforce = Assert.IsType<ChoiceView>(waiting.Action.Choice);
        Assert.DoesNotContain(reinforce.Options!, option => option.Id == "1,0");
        Assert.True((await commander.Do(new
        {
            type = "choice.resolve", choiceId = reinforce.Id, seq = waiting.Seq, optionId = "0,0", requestId = "reinforce"
        }, token)).Ok);
        var restored = await commander.View(view => view.Seq == waiting.Seq + 1 && view.Action.Choice is null, token);
        Assert.Equal(1, Threat(restored));
        var undone = await commander.Apply(new { type = "undo" }, token);
        Assert.Equal(3, Threat(undone));
        Assert.True(undone.Figures.Single(figure => figure.Id == group.FigureIds[0]).Defeated);
    }

    [Fact]
    public async Task CostChoiceSurvivesRestartAndUndoRestoresPlacementAndThreat()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["units"]![0]!["reinforceCost"] = 2;
        package["effects"] = JsonNode.Parse("""
            [
              {"id":"deployment-discount","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
               "mode":"triggered","timing":["deploy.cost"],"logZh":"部署费用已减免",
               "conditions":{"type":"all","all":[
                 {"type":"compare","ref":"deploy.costKind","operator":"eq","value":"deploy"},
                 {"type":"compare","ref":"deploy.optional","operator":"eq","value":true}]},
               "operations":[{"type":"modifyCost","costKind":"deploy","delta":-8,"limit":3,
                   "target":{"kind":"playerChoice","selector":"deploy.figure"}}]},
              {"id":"reinforcement-discount","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
               "mode":"triggered","timing":["deploy.cost"],
               "conditions":{"type":"all","all":[
                 {"type":"compare","ref":"deploy.costKind","operator":"eq","value":"reinforce"},
                 {"type":"compare","ref":"deploy.optional","operator":"eq","value":false}]},
               "operations":[{"type":"modifyCost","costKind":"reinforce","delta":-3,"limit":3,
                   "target":{"kind":"context","selector":"deploy.figure"}}]}
            ]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await using var commander = new TableSession(app);
        await commander.Join(room, "指挥员", "p1", token);
        var staging = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var group = staging.Groups.Last(item => item.Owner == "p1");
        await commander.Apply(new { type = "round.end" }, token);
        var funded = await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = 3 }, token);
        Assert.Equal(group.Id, Assert.Single(funded.StatusDeployment!.DeployableGroupIds));
        Assert.Equal(3, Threat(funded));
        Assert.DoesNotContain(funded.Log, entry => entry.Text.Contains("生效，部署费用已减免。"));
        var waiting = await commander.Apply(new { type = "status.deploy", groupId = group.Id }, token);
        var choice = Assert.IsType<ChoiceView>(waiting.Action.Choice);
        Assert.Equal(group.FigureIds[0], Assert.Single(choice.Options!).Id);
        Assert.Equal(3, Threat(waiting));
        Assert.Empty(waiting.StatusDeployment!.DeployableGroupIds);
        Assert.All(waiting.Figures.Where(figure => figure.GroupId == group.Id), figure => Assert.Null(figure.X));

        await using var restarted = new TactableApp(app.DataPath);
        await using var restored = new TableSession(restarted, commander.PlayerId);
        var persisted = await restored.Connect(room, "指挥员", token);
        Assert.Equal(choice.Id, persisted.Action.Choice!.Id);
        Assert.Equal(1, persisted.Action.Choice.OptionCount);
        await using var observer = new TableSession(restarted);
        Assert.Equal(0, (await observer.Connect(room, "旁观", token)).Action.Choice!.OptionCount);
        var selection = new { type = "choice.resolve", choiceId = choice.Id, optionId = group.FigureIds[0], seq = waiting.Seq,
            requestId = "resume-deploy" };
        var deployed = await restored.Apply(selection, token);
        Assert.Equal(waiting.Seq, deployed.Seq);
        Assert.Equal(1, Threat(deployed));
        Assert.All(deployed.Figures.Where(figure => figure.GroupId == group.Id), figure => Assert.NotNull(figure.X));
        Assert.Equal(deployed.Seq, (await restored.Do(selection, token)).Seq);
        Assert.Single(deployed.Log, entry => entry.Text.Contains("生效，部署费用已减免。"));
        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.Equal(3, Threat(undone));
        Assert.All(undone.Figures.Where(figure => figure.GroupId == group.Id), figure => Assert.Null(figure.X));

        waiting = await restored.Apply(new { type = "status.deploy", groupId = group.Id }, token);
        await restored.Apply(new { type = "choice.resolve", choiceId = waiting.Action.Choice!.Id, optionId = group.FigureIds[0],
            seq = waiting.Seq, requestId = "redo-deploy" }, token);
        await restored.Apply(new { type = "figure.defeat", figureId = group.FigureIds[0] }, token);
        var reinforced = await restored.Apply(new { type = "status.reinforce", groupId = group.Id }, token);
        Assert.Equal(1, Threat(reinforced));
        Assert.False(reinforced.Figures.Single(figure => figure.Id == group.FigureIds[0]).Defeated);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ReducedDeploymentChargesOnlyForSelectedFiguresAndCanBeReinforced(int count)
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var unit = package["units"]![0]!;
        unit["figures"] = 3;
        unit["cost"] = 9;
        unit["reinforceCost"] = 3;
        package["effects"] = JsonNode.Parse("""
            [{"id":"split","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"triggered","timing":["deploy.cost"],
              "conditions":{"type":"compare","ref":"deploy.costKind","operator":"eq","value":"deploy"},
              "operations":[
                {"type":"choose","choiceId":"first","required":false,"prompt":"是否使用额外减费",
                 "source":[{"id":"reduce","label":"减少三点"}]},
                {"type":"if","condition":{"type":"compare","ref":"choice.first","operator":"eq","value":"reduce"},
                 "then":[{"type":"modifyCost","costKind":"deploy","delta":-3,"limit":3,
                          "target":{"kind":"context","selector":"deploy.figure"}}]},
                {"type":"choose","choiceId":"size","required":false,"prompt":"选择先行人数",
                 "source":[{"id":"one","label":"一人"},{"id":"two","label":"两人"}]},
                {"type":"if","condition":{"type":"compare","ref":"choice.size","operator":"eq","value":"one"},
                 "then":[{"type":"modifyCost","costKind":"deploy","delta":-6,"limit":6,"figureCount":1,
                          "target":{"kind":"context","selector":"deploy.figure"}}]},
                {"type":"if","condition":{"type":"compare","ref":"choice.size","operator":"eq","value":"two"},
                 "then":[{"type":"modifyCost","costKind":"deploy","delta":-3,"limit":3,"figureCount":2,
                          "target":{"kind":"context","selector":"deploy.figure"}}]}
              ]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await using var commander = new TableSession(app);
        await commander.Join(room, "指挥员", "p1", token);
        var staging = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var group = staging.Groups.Last(g => g.Owner == "p1");
        await commander.Apply(new { type = "round.end" }, token);
        var funded = await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = 3 * count }, token);
        var pendingCost = Assert.Single(funded.StatusDeployment!.Candidates, item => item.GroupId == group.Id);
        Assert.True(pendingCost is { Cost: 9, BaseCost: 9, CostPending: true, ActualCost: null, Shortfall: null });
        var fields = JsonSerializer.SerializeToNode(pendingCost, Database.Json)!.AsObject();
        Assert.False(fields.ContainsKey("actualCost"));
        Assert.False(fields.ContainsKey("shortfall"));
        Assert.Contains(group.Id, funded.StatusDeployment!.DeployableGroupIds);
        var waiting = await commander.Apply(new { type = "status.deploy", groupId = group.Id }, token);
        // 首次跳过仍有便宜的方案，第二次跳过则无法足额支付。
        Assert.Contains(waiting.Action.Choice!.Options!, option => option.Id == "reduce");
        Assert.Contains(waiting.Action.Choice.Options!, option => option.Id == "@skip");
        waiting = await commander.Apply(new { type = "choice.resolve", choiceId = waiting.Action.Choice.Id,
            optionId = "@skip", seq = waiting.Seq, requestId = Guid.NewGuid() }, token);
        Assert.Equal(count == 1 ? new[] { "one" } : new[] { "one", "two" },
            waiting.Action.Choice!.Options!.Select(option => option.Id));
        var deployed = await commander.Apply(new { type = "choice.resolve", choiceId = waiting.Action.Choice!.Id,
            optionId = count == 1 ? "one" : "two", seq = waiting.Seq, requestId = Guid.NewGuid() }, token);
        Assert.Equal(0, Threat(deployed));
        var team = deployed.Figures.Where(f => f.GroupId == group.Id).ToArray();
        Assert.Equal(count, team.Count(f => f.X != null));
        Assert.Equal(3 - count, team.Count(f => f.AwaitingReinforcement));
        Assert.DoesNotContain(team, f => f.Defeated);
        var ready = await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = 9 }, token);
        Assert.Contains(group.Id, ready.StatusDeployment!.ReinforceableGroupIds);
        var reinforced = await commander.Apply(new { type = "status.reinforce", groupId = group.Id }, token);
        Assert.Equal(6, Threat(reinforced));
        Assert.Equal(count + 1, reinforced.Figures.Count(f => f.GroupId == group.Id && f.X != null));
        var undone = await commander.Apply(new { type = "undo" }, token);
        Assert.Equal(3 - count, undone.Figures.Count(f => f.GroupId == group.Id && f.AwaitingReinforcement));
        foreach (var figure in team.Where(f => f.X != null))
            undone = await commander.Apply(new { type = "figure.defeat", figureId = figure.Id }, token);
        Assert.Contains(group.Id, undone.StatusDeployment!.DeployableGroupIds);
        var again = await commander.Apply(new { type = "status.deploy", groupId = group.Id }, token);
        again = await commander.Apply(new { type = "choice.resolve", choiceId = again.Action.Choice!.Id,
            optionId = "@skip", seq = again.Seq, requestId = Guid.NewGuid() }, token);
        var full = await commander.Apply(new { type = "choice.resolve", choiceId = again.Action.Choice!.Id,
            optionId = "@skip", seq = again.Seq, requestId = Guid.NewGuid() }, token);
        Assert.Equal(0, Threat(full));
        Assert.Equal(3, full.Figures.Count(f => f.GroupId == group.Id && f.X != null));
        Assert.DoesNotContain(full.Figures, f => f.GroupId == group.Id && f.AwaitingReinforcement);
    }

    [Fact]
    public async Task DefeatedGroupsReturnToHandExceptUniqueGroups()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["units"]![0]!["figures"] = 2;
        package["units"]![1]!["figures"] = 1;
        package["units"]![1]!["unique"] = true;
        var units = (JsonArray)package["units"]!;
        var variant = units[1]!.DeepClone();
        variant["id"] = "p1-unit-variant";
        units.Add(variant);
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();
        var room = await TableSession.Create(http, token, "campaign", "story-test");
        await using var commander = new TableSession(app);
        await commander.Join(room, "指挥员", "p1", token);
        var groups = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var regular = Assert.Single(groups.Groups);
        groups = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-2", owner = "p1" }, token);
        var unique = Assert.Single(groups.Groups, group => group.UnitDefId == "p1-unit-2");
        await commander.Apply(new { type = "round.end" }, token);
        var capped = await commander.Apply(new { type = "tracker.adjust", trackerId = "threat", delta = int.MaxValue }, token);
        Assert.Equal(20, Threat(capped));
        await commander.Apply(new { type = "status.deploy", groupId = regular.Id }, token);
        await commander.Apply(new { type = "status.deploy", groupId = unique.Id }, token);

        var figureId = regular.FigureIds[0];
        var partial = await commander.Apply(new { type = "figure.defeat", figureId }, token);
        Assert.DoesNotContain(regular.Id, partial.StatusDeployment!.ReinforceableGroupIds);
        Assert.False((await commander.Do(new { type = "status.reinforce", groupId = regular.Id }, token)).Ok);
        var returned = await commander.Apply(new { type = "figure.defeat", figureId = regular.FigureIds[1] }, token);
        Assert.Contains(regular.Id, returned.StatusDeployment!.DeployableGroupIds);

        figureId = Assert.Single(unique.FigureIds);
        await commander.Apply(new { type = "figure.adjust", figureId, damage = 4 }, token);
        var defeated = await commander.Apply(new { type = "figure.defeatConfirm", figureId }, token);
        Assert.DoesNotContain(unique.Id, defeated.StatusDeployment!.DeployableGroupIds);
        await commander.Apply(new { type = "group.remove", groupId = unique.Id }, token);
        var refreshed = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-variant", owner = "p1" }, token);
        var replacement = Assert.Single(refreshed.Groups, group => group.UnitDefId == "p1-unit-variant");
        Assert.False((await commander.Do(new { type = "status.deploy", groupId = replacement.Id }, token)).Ok);

        var redeployed = await commander.Apply(new { type = "status.deploy", groupId = regular.Id }, token);
        Assert.Equal(4, Threat(redeployed));
        Assert.All(redeployed.Figures.Where(figure => figure.GroupId == regular.Id), figure =>
        {
            Assert.NotNull(figure.X);
            Assert.False(figure.Defeated);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StoryGroupCanBeExcludedFromRedeploymentAfterDefeat(bool storyWindow)
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["units"]![0]!["figures"] = 1;
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"east-guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[4,1]],"noRedeploy":true},
             {"ref":"west-guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[6,1]]}]
            """);
        script["regions"] = JsonNode.Parse("""
            [{"id":"depot","name":"仓库","cells":[[0,0]],"deployment":{"seat":"p1","active":true}}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"deploy","name":"部署窗口","when":{"type":"manual"},"mode":"manual",
              "hint":{"text":"打开部署窗口"},"actions":[{"type":"deploy.openWindow"}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await using var commander = new TableSession(app);
        var initial = await commander.Join(room, "指挥员", "p1", token);
        var east = Assert.Single(initial.Figures, item => item.Owner == "p1" && item.X == 4);
        var west = Assert.Single(initial.Figures, item => item.Owner == "p1" && item.X == 6);
        await commander.Apply(new { type = "figure.defeat", figureId = east.Id }, token);
        await commander.Apply(new { type = "figure.defeat", figureId = west.Id }, token);
        await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = 20 }, token);
        if (storyWindow)
            await commander.Apply(new { type = "story.trigger", eventId = "deploy" }, token);
        else
            await commander.Apply(new { type = "round.end" }, token);

        await using var restarted = new TactableApp(app.DataPath);
        await using var restored = new TableSession(restarted, commander.PlayerId);
        var view = await restored.Connect(room, "指挥员", token);
        var candidates = storyWindow
            ? Assert.Single(view.Action.Available, action => action.Type == "status.deploy").TargetIds!
            : view.StatusDeployment!.DeployableGroupIds;
        Assert.Equal(west.GroupId, Assert.Single(candidates));
        Assert.Contains(view.StatusDeployment!.Unavailable, item => item.GroupId == east.GroupId
            && item.ReasonCode == "restricted" && item.Reason!.Contains("不能重新部署"));
        var rejected = await restored.Do(new { type = "status.deploy", groupId = east.GroupId }, token);
        Assert.False(rejected.Ok);
        Assert.Contains("不能部署", rejected.Error);
        var redeployed = await restored.Apply(new { type = "status.deploy", groupId = west.GroupId }, token);
        Assert.True(Assert.Single(redeployed.Figures, item => item.Id == east.Id).Defeated);
        Assert.False(Assert.Single(redeployed.Figures, item => item.Id == west.Id).Defeated);
    }

    [Fact]
    public async Task StoryGroupCanBeExcludedFromReinforcement()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["units"]![0]!["figures"] = 2;
        package["units"]![0]!["reinforceCost"] = 2;
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"east-guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[4,1],[5,1]],"noReinforce":true},
             {"ref":"west-guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[6,1],[7,1]]}]
            """);
        script["regions"] = JsonNode.Parse("""
            [{"id":"depot","name":"仓库","cells":[[0,0]],"deployment":{"seat":"p1","active":true}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await using var commander = new TableSession(app);
        var initial = await commander.Join(room, "指挥员", "p1", token);
        var east = Assert.Single(initial.Figures, item => item.Owner == "p1" && item.X == 4);
        var west = Assert.Single(initial.Figures, item => item.Owner == "p1" && item.X == 6);
        var eastSurvivor = Assert.Single(initial.Figures, item => item.GroupId == east.GroupId && item.Id != east.Id);
        await commander.Apply(new { type = "figure.defeat", figureId = east.Id }, token);
        await commander.Apply(new { type = "figure.defeat", figureId = west.Id }, token);
        await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = 20 }, token);
        var status = await commander.Apply(new { type = "round.end" }, token);

        Assert.Equal(west.GroupId, Assert.Single(status.StatusDeployment!.ReinforceableGroupIds));
        Assert.False((await commander.Do(new { type = "status.reinforce", groupId = east.GroupId }, token)).Ok);
        var defeated = await commander.Apply(new { type = "figure.defeat", figureId = eastSurvivor.Id }, token);
        Assert.Contains(east.GroupId, defeated.StatusDeployment!.DeployableGroupIds);
    }

    [Fact]
    public async Task TaskCostModifierAppliesToLaterDeploymentOfOnlyTheDefeatedGroup()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["units"]![0]!["figures"] = 1;
        package["effects"] = JsonNode.Parse("""
            [{"id":"staging-hazard","schemaVersion":1,
              "source":{"kind":"mission","ref":"crate-run"},"mode":"triggered",
              "timing":["deploy.after"],"limits":{"once":true},
              "conditions":{"type":"compare","ref":"source.seat","operator":"eq","value":"p1"},
              "operations":[{"type":"defeat","target":{"kind":"context","selector":"deploy.figure"}}]},
             {"id":"task-surcharge","schemaVersion":1,
              "source":{"kind":"mission","ref":"crate-run"},"mode":"triggered",
              "timing":["figure.defeated"],"limits":{"once":true},
              "conditions":{"type":"compare","ref":"defeat.lastInGroup","operator":"eq","value":true},
              "operations":[{"type":"modifyCost","costKind":"deploy","delta":2,"limit":2,
                "duration":{"type":"task"},"target":{"kind":"context","selector":"defeat.figure"}}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await using var commander = new TableSession(app);
        await commander.Join(room, "指挥员", "p1", token);
        var staging = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var group = Assert.Single(staging.Groups, item => item.Owner == "p1");
        var another = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var otherGroup = Assert.Single(another.Groups, item => item.Owner == "p1" && item.Id != group.Id);
        await commander.Apply(new { type = "round.end" }, token);
        await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = 10 }, token);
        var defeated = await commander.Apply(new { type = "status.deploy", groupId = group.Id }, token);
        Assert.Equal(5, Threat(defeated));
        Assert.True(defeated.Figures.Single(figure => figure.Id == group.FigureIds[0]).Defeated,
            string.Join("\n", defeated.Log.Select(entry => entry.Text)));
        Assert.Equal(otherGroup.Id, Assert.Single(defeated.StatusDeployment!.DeployableGroupIds));
        Assert.Contains(defeated.StatusDeployment.Unavailable, item => item.GroupId == group.Id
            && item is { Cost: 5, ActualCost: 7, Shortfall: 2, ReasonCode: "shortfall" });
        Assert.Contains(defeated.StatusDeployment.Candidates, item => item.GroupId == otherGroup.Id
            && item is { Cost: 5, ActualCost: 5, Shortfall: 0 });
        var unaffordable = await commander.Do(new { type = "status.deploy", groupId = group.Id }, token);
        Assert.False(unaffordable.Ok);
        Assert.Equal("还差2威胁，需要7，现有5", unaffordable.Error);

        await using var restarted = new TactableApp(app.DataPath);
        await using var restored = new TableSession(restarted, commander.PlayerId);
        await restored.Connect(room, "指挥员", token);
        var funded = await restored.Apply(new { type = "tracker.set", trackerId = "threat", value = 12 }, token);
        Assert.Contains(group.Id, funded.StatusDeployment!.DeployableGroupIds);
        var redeployed = await restored.Apply(new { type = "status.deploy", groupId = group.Id }, token);
        Assert.Equal(5, Threat(redeployed));
        var otherDeployed = await restored.Apply(new { type = "status.deploy", groupId = otherGroup.Id }, token);
        Assert.Equal(0, Threat(otherDeployed));
    }

    [Fact]
    public async Task LegacyCampaignSnapshotRepairsThreatAndDefeatedUniqueGroup()
    {
        await using var storage = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        var player = Guid.NewGuid().ToString();
        string room;
        string groupId;
        await using (var old = new TactableApp(storage.DataPath))
        {
            using var http = old.CreateClient();
            var package = await StoryDataTests.StoryPackage(http);
            package["units"]![0]!["unique"] = true;
            package["units"]![0]!["figures"] = 1;
            using var imported = await StoryDataTests.Import(http, package);
            imported.EnsureSuccessStatusCode();
            room = await TableSession.Create(http, token, "campaign", "story-test");
            await using var commander = new TableSession(old, player);
            await commander.Join(room, "指挥员", "p1", token);
            var created = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
            groupId = Assert.Single(created.Groups).Id;
            await commander.Apply(new { type = "figure.defeat", figureId = Assert.Single(created.Figures).Id }, token);
        }

        await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(storage.DataPath, "tactable.db")
        }.ToString()))
        {
            await connection.OpenAsync(token);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE rooms
                SET snapshot = json_set(json_remove(snapshot, '$.board.defeatedUniqueUnits'), '$.board.trackers[0].value', 30)
                WHERE id = $id
                """;
            command.Parameters.AddWithValue("$id", room);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(token));
        }

        await using var upgraded = new TactableApp(storage.DataPath);
        await using var rejoined = new TableSession(upgraded, player);
        var legacy = await rejoined.Connect(room, "指挥员", token);
        Assert.Equal(20, Threat(legacy));
        var status = await rejoined.Apply(new { type = "round.end" }, token);
        Assert.Equal(20, Threat(status));
        Assert.Empty(status.StatusDeployment!.DeployableGroupIds);
        await rejoined.Apply(new { type = "group.remove", groupId }, token);
        var replacement = await rejoined.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        Assert.Empty(replacement.StatusDeployment!.DeployableGroupIds);
        var drained = await rejoined.Apply(new { type = "tracker.adjust", trackerId = "threat", delta = int.MinValue }, token);
        Assert.Equal(0, Threat(drained));
    }

    private static int Threat(TableView view) => view.Trackers.Single(tracker => tracker.Id == "threat").Value;
}

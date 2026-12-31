using System.Text.Json;
using System.Text.Json.Nodes;
using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class StoryDeploymentTests
{
    [Fact]
    public async Task HiddenGroupStaysPrivateThroughCostAndUndoUntilPlaced()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["actions"] = JsonNode.Parse("""[{"type":"tracker.set","id":"threat","value":3}]""");
        script["events"] = JsonNode.Parse("""
            [{"id":"reserve-patrol","name":"补充巡逻队","when":{"type":"round","timing":"end","rounds":[1]},
              "actions":[{"type":"deploy.openWindow","maxGroups":1}]},
             {"id":"dispatch-check","name":"确认巡逻","when":{"type":"timing","timing":"deploy.windowClosed"},
              "choice":{"seat":"p1","options":["dispatch-ready"]}},
             {"id":"dispatch-ready","name":"确认","mode":"manual","when":{"type":"manual"},
              "hint":{"text":"确认部署完成"}}]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"dispatch","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"triggered","timing":["deploy.cost"],
              "operations":[{"type":"modifyCost","costKind":"deploy","delta":-3,"limit":3,
                "target":{"kind":"playerChoice","selector":"deploy.figure"}}]}]
            """);
        script["setup"]!["openGroupCount"] = 1;
        script["setup"]!["groups"] = new JsonArray();
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        await using var spectator = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "英雄方", token);
        await spectator.Connect(room, "旁观", token);
        var initial = await officer.Join(room, "指挥官方", "p1", token);
        var staging = await officer.Apply(new { type = "choice.resolve", choiceId = initial.Action.Choice!.Id,
            seq = initial.Seq, requestId = Guid.NewGuid(), optionId = "confirm", unitDefIds = new[] { "p1-unit-1" } }, token);
        var group = Assert.Single(staging.Groups, g => g.Owner == "p1");
        var hurt = await officer.Apply(new { type = "figure.strain", figureId = group.FigureIds[0],
            mode = "suffer", amount = 1 }, token);
        Assert.Contains(hurt.Log, l => l.Seq == hurt.Seq && l.Text.Contains("没有耐力，1 点疲劳按伤害算"));
        foreach (var other in new[] { hero, spectator })
        {
            var view = await other.View(v => v.Seq == hurt.Seq, token);
            Assert.DoesNotContain(view.Log, l => l.Seq == hurt.Seq && l.Text.Contains("疲劳"));
        }

        await officer.Apply(new { type = "round.end" }, token);
        await officer.Apply(new { type = "round.statusDone" }, token);
        var waiting = await officer.Apply(new { type = "status.deploy", groupId = group.Id }, token);
        const string summary = "正在选择部署费用";
        foreach (var view in new[] { waiting, await hero.View(v => v.Seq == waiting.Seq, token),
                     await spectator.View(v => v.Seq == waiting.Seq, token) })
            Assert.Contains(view.Log, l => l.Text.Contains(summary));

        Assert.Equal("requested", (await officer.Do(new { type = "undo" }, token)).UndoStatus);
        var request = (await officer.View(v => v.UndoRequest != null, token)).UndoRequest!;
        Assert.Contains(summary, request.Summary);
        Assert.Equal(request, (await hero.View(v => v.UndoRequest != null, token)).UndoRequest);
        await using var observer = new TableSession(app);
        Assert.Null((await observer.Connect(room, "看客", token)).UndoRequest);
        Assert.True((await officer.Do(new { type = "undo.cancel", undoRequestId = request.RequestId }, token)).Ok);
        Assert.True((await officer.Do(new { type = "choice.resolve", choiceId = waiting.Action.Choice!.Id,
            optionId = group.FigureIds[0], seq = waiting.Seq, requestId = Guid.NewGuid() }, token)).Ok);
        foreach (var session in new[] { officer, hero, spectator })
        {
            var placed = await session.View(v => v.Figures.Any(f => f.GroupId == group.Id && f.X != null), token);
            Assert.Contains(placed.Groups, g => g.Id == group.Id);
            Assert.Contains(placed.Log, l => l.Text.Contains(group.Label));
        }
    }

    [Fact]
    public async Task DirectPlacementChecksSingleCellAndAllowsReasonedCorrection()
    {
        await using var game = new SkirmishOpeningTests.Game();
        await game.Join(await game.Demo());
        var group = await game.Group("p1", 1);
        var first = await game.Red.Apply(new { type = "figure.move", figureId = group.FigureIds[0], x = 0, y = 4 }, game.Token);
        var figureId = group.FigureIds[1];
        foreach (var (x, y) in new[] { (0, 4), (9, 2), (2, 3) })
            Assert.False((await game.Red.Do(new { type = "figure.move", figureId, x, y }, game.Token)).Ok);

        var placed = await game.Red.Apply(new { type = "figure.move", figureId, x = 1, y = 4 }, game.Token);
        Assert.Equal(first.Seq + 1, placed.Seq);
        var corrected = await game.Red.Apply(new { type = "figure.move", figureId = group.FigureIds[2],
            x = 9, y = 2, reason = "补记落点" }, game.Token);
        Assert.Equal(9, corrected.Figures.Single(f => f.Id == group.FigureIds[2]).X);
    }

    [Fact]
    public void MobileExemptionUsesCurrentFigureAndKeepsOtherDeploymentRestrictions()
    {
        var map = new MapDef("hall", "走廊", 3, 1, ["..."], [], null);
        var board = new BoardState(map, 1, "p1");
        var walker = new FigureView("runner", "team", "p1", "unit", "步兵", null, null, 1, 1, 0, 0, [], [], false);
        var area = new StoryRegion("safe", "安全区", null, [], null)
            { DeploymentUnitDefIds = ["unit"], DeploymentExemptMobile = true };
        var stage = new StoryMapStage("open", map, [area], null);
        Assert.Empty(StoryDeploymentCells.AllowedCells(stage, board, walker)!);
        board.Effects.Stats.Add(new(walker.Id, "mobile", 1, "round", "1"));
        Assert.Null(StoryDeploymentCells.AllowedCells(stage, board, walker));
        Assert.Empty(StoryDeploymentCells.AllowedCells(stage, board, walker with { Id = "other" })!);
        var limit = area with { Id = "limit", Cells = [[1, 0]], DeploymentExemptMobile = false };
        Assert.Single(StoryDeploymentCells.AllowedCells(stage with { Regions = [area, limit] }, board, walker)!);
        board.Effects.Stats.Clear();
        Assert.Empty(StoryDeploymentCells.AllowedCells(stage, board, walker)!);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissionAfterDeploymentFindsSharedCompanionOrOffersOnlyActivePoints(bool inPlay)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"] = JsonNode.Parse("""
            [{"id":"west","name":"西","cells":[[0,0],[1,0]],"deployment":{"seat":"p1","active":true}},
             {"id":"east","name":"东","cells":[[10,0]],"deployment":{"seat":"p1","active":true}},
             {"id":"closed","name":"南","cells":[[5,8]],"deployment":{"seat":"p1","active":false}}]
            """);
        script["setup"] = JsonNode.Parse("""
            {"groups":[{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[0,0]]}],
             "actions":[{"type":"deploy.openWindow","regionId":"west","optionalDeployment":true}]}
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"assist","name":"协助","when":{"type":"timing","timing":"deploy.windowClosed"},
              "story":{"text":"检查同伴"}}]
            """);
        foreach (var unit in package["units"]!.AsArray().Where(item => (string?)item!["id"] is "p1-unit-1" or "p1-unit-2"))
            unit!["figures"] = 1;
        package["conditions"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"guarded","name":"警戒","category":"helpful","color":"green"}
            """));
        package["effects"] = JsonNode.Parse("""
            [{"id":"assist-unit","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"script","timing":["mission.event"],
              "conditions":{"type":"compare","ref":"mission.eventId","operator":"eq","value":"assist"},
              "operations":[{"type":"if",
                "condition":{"type":"hasTargets","target":{"kind":"context","selector":"source.companion.p1-unit-2","objectKind":"figure"}},
                "then":[{"type":"applyCondition","conditionId":"guarded","target":{"kind":"context","selector":"source.companion.p1-unit-2"}}],
                "else":[{"type":"placeSharedCompanion","unitDefId":"p1-unit-2","sharedActivationWith":["p1-unit-1"]}]}]}]
            """);
        if (inPlay)
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"shared","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
                 "mode":"script","timing":["mission.start"],
                 "operations":[{"type":"deployCompanion","unitDefId":"p1-unit-2",
                   "owner":{"kind":"context","selector":"mission.group.guard"},"sharedActivationWith":["p1-unit-1"]}]}
                """));
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var opened = await officer.Join(room, "指挥员", "p1", token);
        var before = opened.Figures.SingleOrDefault(f => f.UnitDefId == "p1-unit-2");
        Assert.Equal(inPlay, before is not null);
        var closed = await officer.Apply(new { type = "status.deployDone" }, token);
        if (!inPlay)
        {
            var choice = closed.Action.Choice!;
            Assert.Equal(new[] { "cell:0:0", "cell:10:0" }, choice.Options!.Select(item => item.Id));
            Assert.All(choice.Options!, item => Assert.NotNull(item.Cell));
            closed = await officer.Apply(new { type = "choice.resolve", choiceId = choice.Id, optionId = "cell:10:0",
                seq = closed.Seq, requestId = Guid.NewGuid().ToString() }, token);
            var undo = await officer.Apply(new { type = "undo" }, token);
            Assert.Equal(choice.Id, undo.Action.Choice?.Id);
            Assert.DoesNotContain(undo.Groups, g => g.SeatCompanion);
            closed = await officer.Apply(new { type = "choice.resolve", choiceId = choice.Id, optionId = "cell:10:0",
                seq = undo.Seq, requestId = Guid.NewGuid().ToString() }, token);
        }
        Assert.Null(closed.Action.Choice);
        var placed = Assert.Single(closed.Figures, f => f.UnitDefId == "p1-unit-2");
        if (inPlay)
            Assert.Equal(before!.Id, placed.Id);
        Assert.Equal(inPlay, placed.Conditions.Contains("guarded"));
        Assert.Equal(inPlay ? 0 : 10, placed.X);
        var group = Assert.Single(closed.Groups, g => g.Id == placed.GroupId);
        Assert.Equal(0, group.ActivationTokens);
        Assert.Equal(new[] { "p1-unit-1" }, group.SharedActivationWith);

        var heroGroup = closed.Groups.First(g => g.Owner == "p2");
        await hero.Apply(new { type = "activation.start", groupId = heroGroup.Id }, token);
        await hero.Apply(new { type = "activation.end" }, token);
        var guard = Assert.Single(closed.Groups, g => g.UnitDefId == "p1-unit-1");
        var selecting = await officer.Apply(new { type = "activation.start", groupId = guard.Id }, token);
        Assert.Equal(placed.Id, Assert.Single(selecting.Activation!.CompanionFigureIds!));
        Assert.Contains(placed.Id, Assert.Single(selecting.Action.Available, a => a.Type == "activation.figure").TargetIds!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissionTestCanRetryAndCountsOnlyOtherHeroesWhoSeeTheMarker(bool blockingEndpoint)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["tokens"]![0]!["faceUp"] = true;
        var map = package["maps"]![0]!;
        map["terrain"] = new JsonArray(Enumerable.Repeat("............", 10)
            .Select(row => (JsonNode?)JsonValue.Create(row)).ToArray());
        if (blockingEndpoint)
        {
            map["terrain"]![2] = ".....#......";
            package["scenarios"]![0]!["script"]!["objectSightEndpointRefs"] = new JsonArray("crate");
        }
        map["edges"] = new JsonArray(Enumerable.Range(0, 10)
            .Select(y => (JsonNode?)new JsonObject { ["id"] = $"v:6,{y}", ["kind"] = "wall" }).ToArray());
        var heroUnit = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-3")!;
        heroUnit["attributes"] = JsonNode.Parse("""{"insight":["blank","blank","blank"]}""");
        package["dice"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"blank","name":"练习骰","color":"#555555","pool":"attack","faces":[{},{},{},{},{},{}]}
            """));
        package["effects"] = JsonNode.Parse("""
            [{"id":"inspect-marker","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies","activationActor":true},
              "mode":"activated","timing":["effect.activate"],"cost":{"type":"action","amount":1},
              "conditions":{"type":"hasTargets","target":{"kind":"self","objectKind":"hero","lineOfSightTo":"mission.token.crate"}},
              "operations":[{"type":"test","target":{"kind":"self"},"attribute":"insight","difficulty":1}]},
             {"id":"help-inspect","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"triggered","timing":["test.roll"],
              "conditions":{"type":"compare","ref":"test.source","operator":"eq","value":"inspect-marker"},
              "operations":[{"type":"rerollDie","pool":"test","choose":"optional",
                "countTargets":{"kind":"ally","objectKind":"hero","excludeRef":"test.figure","lineOfSightTo":"mission.token.crate"}}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var heroes = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, heroes.PlayerId, token, heroCount: 3);
        var initial = await heroes.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        var figures = initial.Figures.Where(figure => figure.Owner == "p2").ToArray();
        Assert.Equal(3, figures.Length);
        var tester = figures[0];
        await Position(tester.Id, 8, 2);
        await Position(figures[1].Id, 5, 0);
        await Position(figures[2].Id, 8, 4);
        var blocked = await heroes.Apply(new { type = "activation.start", groupId = tester.GroupId }, token);
        Assert.DoesNotContain(blocked.Action.Available, IsInspect);

        var visible = await Position(tester.Id, 2, 2);
        var effect = Assert.Single(visible.Action.Available, IsInspect);
        var inspect = new { type = "effect.activate", effectId = effect.Id };
        var first = await heroes.Apply(inspect, token);
        var reroll = Assert.IsType<ChoiceView>(first.Action.Choice);
        Assert.Equal(Assert.Single(first.Rolls).Id, reroll.RollId);
        Assert.Equal(3, reroll.Options!.Count(option => option.Id != "@skip"));
        var failed = await heroes.Apply(new
        {
            type = "choice.resolve", choiceId = reroll.Id, optionId = "1", seq = first.Seq, requestId = Guid.NewGuid().ToString()
        }, token);
        Assert.Null(failed.Action.Choice);
        Assert.Equal(blocked.Action.ActivationId, failed.Action.ActivationId);
        Assert.Equal(1, failed.Activation!.ActionsLeft);
        var firstRoll = Assert.Single(failed.Rolls);
        Assert.Equal(firstRoll.Dice[1], Assert.Single(firstRoll.Dice, die => die.Rerolled));
        Assert.False(firstRoll.Test!.Passed);
        Assert.Contains(failed.Action.Available, IsInspect);

        var second = await heroes.Apply(inspect, token);
        var skipped = await heroes.Apply(new
        {
            type = "choice.resolve", choiceId = second.Action.Choice!.Id, optionId = "@skip", seq = second.Seq,
            requestId = Guid.NewGuid().ToString()
        }, token);
        Assert.Equal(0, skipped.Activation?.ActionsLeft ?? 0);
        Assert.DoesNotContain(skipped.Action.Available, IsInspect);
        Assert.All(skipped.Rolls, roll => Assert.False(roll.Test!.Passed));
        Assert.DoesNotContain(Assert.Single(skipped.Rolls, roll => roll.Id != firstRoll.Id).Dice, die => die.Rerolled);

        Task<TableView> Position(string figureId, int x, int y) =>
            heroes.Apply(new { type = "figure.move", figureId, x, y, reason = "演练就位" }, token);
    }

    private static bool IsInspect(ActionOptionView option) =>
        option.Type == "effect.activate" && option.Id.Contains("\"inspect-marker\"", StringComparison.Ordinal);

    [Fact]
    public async Task OpeningDeploymentEligibilityEffectCanIgnoreRosterAndTagLimits()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["rosterExclusions"] = JsonNode.Parse("""{"p1":["p1-unit-4"]}""");
        script["openDeploymentExcludedTags"] = new JsonArray("support");
        script["openDeploymentExcludedFactions"] = new JsonArray("faction-a", "faction-b");
        package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-2")!["faction"] = "faction-a";
        package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-4")!["faction"] = "faction-b";
        package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-3")!["tags"] =
            new JsonArray("support");
        package["effects"] = JsonNode.Parse("""
            [{"id":"opening-roster","schemaVersion":1,
              "source":{"kind":"mission","ref":"crate-run"},"mode":"script","visibility":"owner",
              "timing":["mission.start"],"operations":[
                {"type":"setOpenDeploymentEligibility","ignoreFactions":["faction-a"],"ignoreTags":["support"]},
                {"type":"selectOpenDeploymentGroups","prompt":"选自选组",
                 "unitDefIds":["p1-unit-1","p1-unit-2","p1-unit-3","p1-unit-4"],"count":1}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var heroView = await hero.Connect(room, "运输队", token);
        await using var spectator = new TableSession(app);
        Assert.Equal(0, (await spectator.Connect(room, "旁观", token)).Action.Choice!.OptionCount);
        Assert.Equal(0, heroView.Action.Choice!.OptionCount);
        var waiting = await officer.Join(room, "守卫", "p1", token);

        Assert.Equal(new[] { "unit:p1-unit-2", "unit:p1-unit-3" },
            waiting.Action.Choice!.Options!.Select(option => option.Id));
    }

    [Theory]
    [InlineData(false, 0, true)]
    [InlineData(true, 0, true)]
    [InlineData(true, 2, true)]
    [InlineData(true, -1, false)]
    public async Task OpenDeploymentGroupAcceptsNonnegativeFirstDeploymentDiscount(
        bool includeDiscount, int discount, bool valid)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var operation = new JsonObject
        {
            ["type"] = "addOpenDeploymentGroup",
            ["prompt"] = "选择支援组",
            ["unitDefIds"] = new JsonArray("p1-unit-2")
        };
        if (includeDiscount)
            operation["firstDeployDiscount"] = discount;
        package["effects"] = new JsonArray(new JsonObject
        {
            ["id"] = "opening-support",
            ["schemaVersion"] = 1,
            ["source"] = new JsonObject { ["kind"] = "mission", ["ref"] = "crate-run" },
            ["mode"] = "script",
            ["visibility"] = "owner",
            ["timing"] = new JsonArray("round.start"),
            ["operations"] = new JsonArray(operation)
        });

        using var imported = await StoryDataTests.Import(http, package);
        Assert.Equal(valid, imported.IsSuccessStatusCode);
    }

    [Fact]
    public async Task StoryAddsAFixedGroupToNormalDeploymentWhenItsEventRuns()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["statusPlacementAnywhere"] = true;
        script["rosterExclusions"] = JsonNode.Parse("""{"p1":["p1-unit-1"]}""");
        script["events"] = JsonNode.Parse("""
            [{"id":"support","name":"后援归队","when":{"type":"round","timing":"statusStart","rounds":[1]},
              "actions":[{"type":"tracker.set","id":"threat","value":10},
                {"type":"deploy.addOpen","groupRef":"guard"},{"type":"deploy.addOpen","groupRef":"guard"}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var initial = await officer.Join(room, "守卫", "p1", token);
        Assert.DoesNotContain(initial.Groups, group => group.UnitDefId == "p1-unit-1");
        var create = new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" };
        Assert.False((await officer.Do(create, token)).Ok);

        var status = await officer.Apply(new { type = "round.end" }, token);
        var available = Assert.Single(status.Groups, group => group.UnitDefId == "p1-unit-1");
        Assert.Contains(available.Id, status.StatusDeployment!.DeployableGroupIds);
        Assert.All(status.Figures.Where(figure => figure.GroupId == available.Id), figure => Assert.Null(figure.X));
        var visible = await hero.View(view => view.Seq == status.Seq, token);
        Assert.Contains(visible.Groups, group => group.Id == available.Id);
        Assert.False((await officer.Do(create, token)).Ok);

        var undone = await officer.Apply(new { type = "undo" }, token);
        Assert.DoesNotContain(undone.Groups, group => group.UnitDefId == "p1-unit-1");
        var retried = await officer.Apply(new { type = "round.end" }, token);
        var groupId = Assert.Single(retried.Groups, group => group.UnitDefId == "p1-unit-1").Id;
        var cells = new[] { new { x = 0, y = 0 }, new { x = 1, y = 0 }, new { x = 2, y = 0 } };
        var deployed = await officer.Apply(new { type = "status.deploy", groupId, cells }, token);
        Assert.Equal(Threat(retried) - 5, Threat(deployed));
        Assert.Equal(cells.Select(cell => ((int?)cell.x, (int?)cell.y)),
            deployed.Figures.Where(figure => figure.GroupId == groupId).Select(figure => (figure.X, figure.Y)));
    }

    [Fact]
    public async Task EffectsCanCreateAndOpenARestrictedDeploymentWindow()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"] = JsonNode.Parse("""
            [{"id":"depot","name":"仓库","cells":[[0,0],[1,0],[2,0],[3,0]],
              "deployment":{"seat":"p1","active":true}}]
            """);
        script["setup"]!["actions"] = JsonNode.Parse(
            """[{"type":"tracker.set","id":"threat","value":10}]""");
        package["effects"] = JsonNode.Parse("""
            [{"id":"opening-deployment","schemaVersion":1,
              "source":{"kind":"mission","ref":"crate-run"},"mode":"script",
              "timing":["mission.start"],"operations":[
                {"type":"createDeploymentGroup","unitDefId":"p1-unit-2","owner":"p1","label":"临时支援"},
                {"type":"openDeploymentWindow","regionId":"depot","unitDefIds":["p1-unit-2"],"maxGroups":1}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var waiting = await officer.Join(room, "守卫", "p1", token);

        var group = Assert.Single(waiting.Groups, item => item.Owner == "p1" && item.UnitDefId == "p1-unit-2");
        var deploy = Assert.Single(waiting.Action.Available, option => option.Type == "status.deploy");
        Assert.Equal(new[] { group.Id }, deploy.TargetIds);
        Assert.DoesNotContain(waiting.Action.Available, option => option.Type == "status.deploy" &&
            option.TargetIds!.Any(id => waiting.Groups.Any(item => item.Id == id && item.UnitDefId == "p1-unit-1")));

        var cells = new[] { new { x = 0, y = 0 }, new { x = 1, y = 0 } };
        var deployed = await officer.Apply(new { type = "status.deploy", groupId = group.Id, cells }, token);
        Assert.Equal(cells.Select(cell => ((int?)cell.x, (int?)cell.y)),
            deployed.Figures.Where(figure => figure.GroupId == group.Id).Select(figure => (figure.X, figure.Y)));
        Assert.Contains(deployed.Action.Available, option => option.Type == "status.deployDone");
    }

    [Fact]
    public async Task PublicOpenDeploymentGroupCanBeChosenByTheOtherSeat()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["actions"] = JsonNode.Parse(
            """[{"type":"tracker.set","id":"threat","value":10}]""");
        package["effects"] = JsonNode.Parse("""
            [{"id":"opening-deployment","schemaVersion":1,
              "source":{"kind":"mission","ref":"crate-run"},"mode":"triggered",
              "timing":["mission.start"],"operations":[
                {"type":"createDeploymentGroup","unitDefId":"p1-unit-2","owner":"p1","label":"临时支援"}]},
             {"id":"choose-public-deployment","schemaVersion":1,
              "source":{"kind":"unit","ref":"p2-unit-3"},"mode":"triggered",
              "timing":["activation.start"],"conditions":{"type":"hasTargets","target":{"kind":"playerChoice",
                "objectKind":"deploymentGroup","deploymentState":"open"}},"operations":[
                {"type":"choose","choiceId":"group","source":{"kind":"playerChoice","objectKind":"deploymentGroup",
                  "deploymentState":"open"},"required":true,"prompt":"选择备战组"}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var waiting = await officer.Join(room, "守卫", "p1", token);
        var openGroup = Assert.Single(waiting.Groups, group => group.Owner == "p1" && group.UnitDefId == "p1-unit-2");
        var publicView = await hero.View(view => view.Seq == waiting.Seq, token);
        Assert.Contains(publicView.Groups, group => group.Id == openGroup.Id);

        var heroGroup = publicView.Groups.First(group => group.Owner == "p2");
        Assert.Equal("p2-unit-3", heroGroup.UnitDefId);
        var activation = await hero.Apply(new { type = "activation.start", groupId = heroGroup.Id }, token);
        Assert.Equal(openGroup.Id, Assert.Single(activation.Action.Choice!.Options!).Id);
    }

    [Fact]
    public async Task MidActivationDeploymentWindowIsPublicAndSuspendsActivatedEffects()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        var guardUnit = ((JsonArray)package["units"]!).Single(unit => unit!["id"]!.GetValue<string>() == "p1-unit-1")!;
        guardUnit["figures"] = 1;
        var guardSetup = script["setup"]!["groups"]![0]!;
        guardSetup["reserve"] = false;
        guardSetup["regionId"] = "depot";
        package["effects"] = JsonNode.Parse("""
            [{"id":"call-reserves","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"activated","timing":["effect.activate"],
              "cost":{"type":"action","amount":1},"limits":{"perActivation":1},
              "operations":[{"type":"resource","resourceId":"threat","target":"p1","delta":2},
                {"type":"openDeploymentWindow","regionId":"landing","allowInactiveRegion":true,"strictRegion":true}]},
             {"id":"call-reserves-without-permission","schemaVersion":1,
              "source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"activated","timing":["effect.activate"],
              "operations":[{"type":"openDeploymentWindow","regionId":"landing"}]}]
            """);
        script["regions"] = JsonNode.Parse("""
            [{"id":"depot","name":"仓库","cells":[[1,1]],"deployment":{"seat":"p1","active":true}},
             {"id":"landing","name":"卸货点","cells":[[3,0]],"deployment":{"seat":"p1","active":false}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        var heroGroup = initial.Groups.First(group => group.Owner == "p2");
        await hero.Apply(new { type = "activation.start", groupId = heroGroup.Id }, token);
        await hero.Apply(new { type = "activation.end" }, token);
        var guard = Assert.Single(initial.Groups, group => group.Owner == "p1");
        var staging = await officer.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var reserve = Assert.Single(staging.Groups, group => group.Owner == "p1" && group.Id != guard.Id);
        await officer.Apply(new { type = "tracker.set", trackerId = "threat", value = 10 }, token);
        var active = await officer.Apply(new { type = "activation.start", groupId = guard.Id }, token);
        Assert.NotNull(active.Action.ActivationId);
        Assert.Null(active.Action.DeploymentWindowSeat);
        var effects = active.Action.Available.Where(option => option.Type == "effect.activate").ToArray();
        var effect = Assert.Single(effects, option => option.Id.Contains("\"call-reserves\""));
        var blockedEffect = Assert.Single(effects, option => option.Id.Contains("\"call-reserves-without-permission\""));
        Assert.Equal("当前地图没有启用该部署区", (await officer.Do(
            new { type = "effect.activate", effectId = blockedEffect.Id }, token)).Error);
        var useEffect = new { type = "effect.activate", effectId = effect.Id };

        var opened = await officer.Apply(useEffect, token);
        Assert.Equal("activation", opened.Action.Phase);
        Assert.Equal(active.Action.ActivationId, opened.Action.ActivationId);
        Assert.Equal(active.Activation!.ActionsLeft - 1, opened.Activation!.ActionsLeft);
        Assert.Equal(Threat(active) + 2, Threat(opened));
        Assert.Equal("p1", opened.Action.DeploymentWindowSeat);
        Assert.DoesNotContain("landing", opened.Story!.ActiveRegions!);
        Assert.Equal("landing", Assert.Single(opened.Story.DeployRegions!, region => region.Deployment!.Seat == "p1").Id);
        Assert.Equal(new[] { "status.deploy", "status.deployDone" }, opened.Action.Available.Select(option => option.Type));
        var waiting = await hero.View(view => view.Seq == opened.Seq, token);
        Assert.Equal("p1", waiting.Action.DeploymentWindowSeat);
        Assert.DoesNotContain(waiting.Story!.DeployRegions!, region => region.Id == "landing");
        Assert.Empty(waiting.Action.Available);
        Assert.Equal("请等待指挥官方完成剧本部署", (await officer.Do(useEffect, token)).Error);

        Assert.Equal("指定的部署格不可用", (await officer.Do(new { type = "status.deploy", groupId = reserve.Id,
            cells = new[] { new { x = 4, y = 0 } } }, token)).Error);

        var closed = await officer.Apply(new { type = "status.deployDone" }, token);
        Assert.Null(closed.Action.DeploymentWindowSeat);
        Assert.Equal("depot", Assert.Single(closed.Story!.DeployRegions!, region => region.Deployment!.Seat == "p1").Id);
        Assert.Equal(active.Action.ActivationId, closed.Action.ActivationId);
        Assert.DoesNotContain(closed.Action.Available, option => option.Id == effect.Id && option.Enabled);
        Assert.Null((await hero.View(view => view.Seq == closed.Seq, token)).Action.DeploymentWindowSeat);
        var reopened = await officer.Apply(new { type = "undo" }, token);
        Assert.Contains(reopened.Story!.DeployRegions!, region => region.Id == "landing");
        Assert.DoesNotContain("landing", reopened.Story.ActiveRegions!);
    }

    [Theory]
    [InlineData(false, false, 2, 1)]
    [InlineData(false, true, 1, 2)]
    [InlineData(true, false, 2, 1)]
    [InlineData(true, true, 1, 2)]
    public async Task InitialRotationOnlyAffectsTheConfiguredGroup(bool reserve, bool rotate, int width, int height)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var unit = package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p1-unit-1")!;
        unit["size"] = JsonNode.Parse("""{"w":2,"h":1}""");
        unit["figures"] = 1;
        var group = package["scenarios"]![0]!["script"]!["setup"]!["groups"]![0]!;
        group["reserve"] = reserve;
        group["cells"] = JsonNode.Parse("[[1,1]]");
        group["rotateOnSetup"] = rotate;
        if (reserve)
            package["scenarios"]![0]!["script"]!["events"]![0]!["actions"] =
                JsonNode.Parse("""[{"type":"deploy","groupRef":"guard"}]""");

        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var view = await officer.Join(room, "守卫", "p1", token);
        if (reserve)
        {
            Assert.DoesNotContain(view.Figures, f => f.UnitDefId == "p1-unit-1" && f.X is not null);
            view = await officer.Apply(new { type = "story.trigger", eventId = "check" }, token);
            var choice = view.Action.Choice!;
            var original = Assert.Single(choice.Options!, option => option.Id == "1,1");
            Assert.Equal((width, height), (original.W, original.H));
            Assert.Contains(choice.Options!, option => option.W == height && option.H == width);
            view = await officer.Apply(new { type = "choice.resolve", choiceId = choice.Id, optionId = original.Id,
                seq = view.Seq, requestId = Guid.NewGuid().ToString() }, token);
            var seen = await hero.View(v => v.Seq == view.Seq && v.Action.Choice is null, token);
            var figure = Assert.Single(seen.Figures, f => f.UnitDefId == "p1-unit-1");
            Assert.Equal((width, height), (figure.W, figure.H));
        }
        var placed = Assert.Single(view.Figures, f => f.UnitDefId == "p1-unit-1");
        Assert.Equal(1, placed.X);
        Assert.Equal(1, placed.Y);
        Assert.Equal((width, height), (placed.W, placed.H));
        var added = await officer.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var other = Assert.Single(added.Figures, f => f.UnitDefId == placed.UnitDefId && f.Id != placed.Id);
        Assert.Equal((2, 1), (other.W, other.H));
    }

    [Fact]
    public async Task DeploymentWindowDiscountMatchesEitherTagOnceAndEndsWithWindow()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["statusPlacementAnywhere"] = true;
        script["setup"]!["groups"]![0]!["reserve"] = false;
        script["setup"]!["groups"]![0]!["regionId"] = "depot";
        script["regions"]![0]!["deployment"] = JsonNode.Parse("""{"seat":"p1","active":true}""");
        var units = package["units"]!.AsArray();
        var guardUnit = units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
        guardUnit["figures"] = 1;
        AddReserve("scout", "侦察员", ["侦察"]);
        AddReserve("sentry", "哨兵", ["守卫"]);
        AddReserve("patrol", "巡逻员", ["侦察", "守卫"]);
        AddReserve("porter", "搬运员", ["运输"]);
        package["effects"] = JsonNode.Parse("""
            [{"id":"call-reserves","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"activated","timing":["effect.activate"],"cost":{"type":"action","amount":1},
              "operations":[{"type":"openDeploymentWindow","optionalDeployment":true,
                "deploymentDiscount":{"amount":1,"tagsAny":["侦察","守卫"]}}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        var groupIds = new List<string>();
        foreach (var id in new[] { "scout", "sentry", "porter", "patrol", "sentry" })
        {
            var created = await officer.Apply(new { type = "group.create", unitDefId = id, owner = "p1" }, token);
            groupIds.Add(Assert.Single(created.Groups, group => group.UnitDefId == id && !groupIds.Contains(group.Id)).Id);
        }

        await officer.Apply(new { type = "tracker.set", trackerId = "threat", value = 9 }, token);
        await hero.Apply(new { type = "activation.start", groupId = initial.Groups.First(group => group.Owner == "p2").Id }, token);
        await hero.Apply(new { type = "activation.end" }, token);
        var active = await officer.Apply(new { type = "activation.start",
            groupId = Assert.Single(initial.Groups, group => group.Owner == "p1").Id }, token);
        var effect = Assert.Single(active.Action.Available, option => option.Type == "effect.activate");
        var opened = await officer.Apply(new { type = "effect.activate", effectId = effect.Id }, token);
        Assert.Equal(active.Activation!.ActionsLeft - 1, opened.Activation!.ActionsLeft);

        var offers = opened.StatusDeployment!.Candidates;
        Assert.Contains(offers, item => item.GroupId == groupIds[3] && item is { Cost: 3, ActualCost: 2 });
        Assert.Contains(offers, item => item.GroupId == groupIds[2] && item is { Cost: 3, ActualCost: 3 });
        Assert.Equal(7, Threat(await Deploy(0, 0)));
        Assert.Equal(5, Threat(await Deploy(1, 1)));
        var afterPorter = await Deploy(2, 2);
        Assert.Equal(2, Threat(afterPorter));
        Assert.Contains(groupIds[3], Assert.Single(afterPorter.Action.Available, option => option.Type == "status.deploy").TargetIds!);
        Assert.Equal(0, Threat(await Deploy(3, 3)));

        var closed = await officer.Apply(new { type = "status.deployDone" }, token);
        Assert.Null(closed.Action.DeploymentWindowSeat);
        Assert.Equal(active.Action.ActivationId, closed.Action.ActivationId);
        var ended = await officer.Apply(new { type = "activation.end" }, token);
        if (ended.Phase != "status")
            await officer.Apply(new { type = "round.end" }, token);
        await officer.Apply(new { type = "tracker.set", trackerId = "threat", value = 3 }, token);
        Assert.Equal(0, Threat(await Deploy(4, 4)));

        Task<TableView> Deploy(int group, int x) => officer.Apply(new
        {
            type = "status.deploy", groupId = groupIds[group], cells = new[] { new { x, y = 0 } }
        }, token);

        void AddReserve(string id, string name, string[] tags)
        {
            var reserve = guardUnit.DeepClone();
            reserve["id"] = id;
            reserve["name"] = name;
            reserve["cost"] = 3;
            reserve["tags"] = JsonSerializer.SerializeToNode(tags);
            units.Add(reserve);
        }
    }

    [Fact]
    public async Task EffectCanReserveAChosenDeploymentGroupAndDeployItLater()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"] = JsonNode.Parse("""
            [{"id":"depot","name":"仓库","cells":[[0,0],[1,0],[2,0],[3,0]],
              "deployment":{"seat":"p1","active":true}}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"deploy-guard","name":"守卫抵达","mode":"manual","when":{"type":"manual"},
              "hint":{"text":"部署预留守卫"},"story":{"text":"预留守卫抵达"}}]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"shuttle-guard","schemaVersion":1,
              "source":{"kind":"mission","ref":"crate-run"},"mode":"triggered",
              "timing":["mission.start","mission.event"],"operations":[
                {"type":"if","condition":{"type":"compare","ref":"mission.eventId",
                  "operator":"eq","value":"deploy-guard"},
                  "then":[{"type":"deploy","groupRef":"choice.shuttle","regionId":"depot"}],
                  "else":[
                    {"type":"createDeploymentGroup","unitDefId":"p1-unit-1","owner":"p1","label":"临时守卫"},
                    {"type":"createDeploymentGroup","unitDefId":"p1-unit-2","owner":"p1","label":"临时支援"},
                    {"type":"openDeploymentWindow","regionId":"depot"},
                    {"type":"choose","choiceId":"shuttle","remember":"task","required":true,
                      "prompt":"选择预留守卫","source":{"kind":"playerChoice","objectKind":"deploymentGroup",
                        "deploymentState":"open","seat":"p1"}},
                    {"type":"reserveDeploymentGroup","groupRef":"choice.shuttle"}
                  ]}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var initial = await officer.Join(room, "守卫", "p1", token);
        var choice = Assert.IsType<ChoiceView>(initial.Action.Choice);
        Assert.Equal(2, choice.Options!.Length);
        var selectedId = choice.Options[0].Id;
        var selected = initial.Groups.Single(group => group.Id == selectedId);
        var reserved = await officer.Apply(new { type = "choice.resolve", choiceId = choice.Id,
            optionId = selectedId, seq = initial.Seq, requestId = "reserve-group" }, token);
        Assert.DoesNotContain(reserved.Action.Available, option => option.Type == "status.deploy"
            && option.TargetIds?.Contains(selectedId) == true);
        var hidden = await hero.View(view => view.Seq == reserved.Seq && view.Groups.All(group => group.Id != selectedId), token);
        Assert.DoesNotContain(hidden.Groups, group => group.Id == selectedId);

        await officer.Apply(new { type = "status.deployDone" }, token);
        var deployed = await officer.Apply(new { type = "story.trigger", eventId = "deploy-guard" }, token);
        Assert.All(deployed.Figures.Where(figure => figure.GroupId == selectedId), figure =>
            Assert.NotNull(figure.X));
        var visible = await hero.View(view => view.Seq == deployed.Seq, token);
        Assert.Contains(visible.Groups, group => group.Id == selectedId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpeningBatchesShareCardCopiesWithSetup(bool alreadyReserved)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        foreach (var unit in package["units"]!.AsArray().Where(unit => (string?)unit!["side"] == "p1"))
            unit!["cost"] = 5;
        package["effects"] = JsonNode.Parse("""
            [{"id":"opening-batches","schemaVersion":1,
              "source":{"kind":"mission","ref":"crate-run"},"mode":"script","visibility":"owner",
              "timing":["mission.start"],"operations":[
                {"type":"reserveDeploymentBatches","reservationIds":["patrol","backup"],
                  "prompt":"选择预留部署组","unitDefIds":["p1-unit-2"],"maxCopiesByUnitDefId":{"p1-unit-2":2},
                  "minBatchCost":5,"maxBatchCost":5,"maxTotalCost":10}]}]
            """);
        if (alreadyReserved)
        {
            package["scenarios"]![0]!["script"]!["setup"]!["groups"] = JsonNode.Parse("""
                [{"ref":"guard","unitDefId":"p1-unit-2","seat":"p1","reserve":true}]
                """);
            package["effects"]![0]!["operations"]![0]!["unitDefIds"]!.AsArray().Add("p1-unit-3");
        }
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var initial = await officer.Join(room, "守卫", "p1", token);
        Assert.Single(initial.Action.Choice!.Options!, option => option.Id == "unit:p1-unit-2");
        var next = await Choose(initial, "unit:p1-unit-2");
        var last = Assert.Single(next.Action.Choice!.Options!);
        Assert.Equal(alreadyReserved ? "unit:p1-unit-3" : "unit:p1-unit-2", last.Id);
        var reserved = await Choose(next, last.Id);
        // 布置中预留的组已占用份数，到实际部署时才建立组。这里只能看到两批选出的牌。
        Assert.Equal(alreadyReserved ? 1 : 2, reserved.Groups.Count(group => group.UnitDefId == "p1-unit-2"));
        Assert.Equal(alreadyReserved ? 1 : 0, reserved.Groups.Count(group => group.UnitDefId == "p1-unit-3"));

        Task<TableView> Choose(TableView view, string id) =>
            officer.Apply(new { type = "choice.resolve", choiceId = view.Action.Choice!.Id,
                optionId = id, seq = view.Seq, requestId = Guid.NewGuid().ToString("N") }, token);
    }

    [Theory]
    [InlineData("p1-unit-2", 0, false)]
    [InlineData("p1-unit-2", 257, false)]
    [InlineData("p1-unit-3", 2, false)]
    [InlineData("p1-unit-2", 2, true)]
    [InlineData("p1-unit-2", 0, false, true)]
    [InlineData("p1-unit-2", 257, false, true)]
    [InlineData("p1-unit-3", 2, false, true)]
    [InlineData("p1-unit-2", 2, true, true)]
    public async Task OpeningBatchesRejectInvalidCopyLimits(string unitId, int copies, bool unique, bool single = false)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == unitId)!["unique"] = unique;
        package["effects"] = JsonNode.Parse("""
            [{"id":"opening-batches","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"script","visibility":"owner","timing":["mission.start"],"operations":[
                {"type":"reserveDeploymentBatches","reservationIds":["patrol","backup"],
                  "prompt":"选择预留部署组","unitDefIds":["p1-unit-2"],
                  "minBatchCost":1,"maxBatchCost":5,"maxTotalCost":10}]}]
            """);
        var operation = package["effects"]![0]!["operations"]![0]!.AsObject();
        if (single)
        {
            operation["type"] = "reserveDeploymentGroups";
            operation["reservationId"] = "patrol";
            operation.Remove("reservationIds");
            operation.Remove("minBatchCost");
            operation.Remove("maxBatchCost");
        }
        operation["maxCopiesByUnitDefId"] = new JsonObject { [unitId] = copies };
        using var imported = await StoryDataTests.Import(http, package);
        Assert.False(imported.IsSuccessStatusCode);
        Assert.Contains("maxCopiesByUnitDefId", await imported.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task OpeningReservationBatchesKeepEnoughBudgetAndCardsForEveryBatch()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var units = package["units"]!.AsArray();
        units.Single(unit => (string?)unit!["id"] == "p1-unit-2")!["cost"] = 2;
        units.Single(unit => (string?)unit!["id"] == "p1-unit-3")!["cost"] = 3;
        var guard = units.Single(unit => (string?)unit!["id"] == "p1-unit-4")!;
        guard["cost"] = 5;
        var heavy = guard.DeepClone();
        heavy["id"] = "p1-unit-5";
        heavy["name"] = "重装守卫";
        heavy["cost"] = 6;
        units.Add(heavy);
        foreach (var unit in units.Where(unit => (string?)unit!["side"] == "p1"))
            unit!["figures"] = 1;

        var script = package["scenarios"]![0]!["script"]!;
        script["regions"] = JsonNode.Parse("""
            [{"id":"depot","name":"仓库","cells":[[0,0],[1,0],[2,0],[3,0]]}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"second-arrives","name":"支援抵达","mode":"manual","when":{"type":"manual"},
              "hint":{"text":"部署支援"},
              "actions":[{"type":"deploy.reserved","reservationId":"backup","regionId":"depot"}]}]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"opening-batches","schemaVersion":1,
              "source":{"kind":"mission","ref":"crate-run"},"mode":"script","visibility":"owner",
              "timing":["mission.start"],"operations":[
                {"type":"reserveDeploymentBatches","reservationIds":["patrol","backup"],
                  "prompt":"选择预留部署组","unitDefIds":["p1-unit-2","p1-unit-3","p1-unit-4","p1-unit-5"],
                  "minBatchCost":5,"maxBatchCost":6,"maxTotalCost":10}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var heroView = await hero.Connect(room, "运输队", token);
        await using var spectator = new TableSession(app);
        Assert.Equal(0, (await spectator.Connect(room, "旁观", token)).Action.Choice!.OptionCount);
        Assert.Equal(0, heroView.Action.Choice!.OptionCount);
        Assert.Null(heroView.Action.Choice?.Options);
        var initial = await officer.Join(room, "守卫", "p1", token);
        Assert.Equal(new[] { "unit:p1-unit-2", "unit:p1-unit-3", "unit:p1-unit-4" },
            initial.Action.Choice!.Options!.Select(option => option.Id));

        var partial = await Choose(initial, "unit:p1-unit-2");
        Assert.Equal("unit:p1-unit-3", Assert.Single(partial.Action.Choice!.Options!).Id);
        var second = await Choose(partial, "unit:p1-unit-3");
        Assert.Equal("unit:p1-unit-4", Assert.Single(second.Action.Choice!.Options!).Id);
        var reserved = await Choose(second, "unit:p1-unit-4");
        var reserves = reserved.Groups.Where(group => group.Owner == "p1").ToArray();
        Assert.Equal(3, reserves.Length);
        Assert.All(reserved.Figures.Where(figure => figure.Owner == "p1"), figure => Assert.Null(figure.X));
        var hidden = await hero.View(view => view.Seq == reserved.Seq, token);
        Assert.DoesNotContain(hidden.Groups, group => group.Owner == "p1");

        var placing = await officer.Apply(new { type = "story.trigger", eventId = "second-arrives" }, token);
        var options = placing.Action.Choice!.Options!;
        Assert.Contains(options, option => option.W == 1 && option.H == 2);
        var waiting = await hero.View(view => view.Seq == placing.Seq && view.Action.Choice is not null, token);
        Assert.DoesNotContain(waiting.Groups, group => group.Owner == "p1");
        var deployed = await Choose(placing, options.First(option => option.W == 2 && option.H == 1).Id);
        Assert.Null(deployed.Action.Choice);
        var visible = await hero.View(view => view.Seq == deployed.Seq && view.Action.Choice is null, token);
        Assert.Equal("p1-unit-4", Assert.Single(visible.Groups, group => group.Owner == "p1").UnitDefId);
        Assert.NotNull(Assert.Single(visible.Figures, figure => figure.Owner == "p1").X);

        Task<TableView> Choose(TableView view, string optionId) =>
            officer.Apply(new { type = "choice.resolve", choiceId = view.Action.Choice!.Id,
                optionId, seq = view.Seq, requestId = $"reserve-{optionId}" }, token);
    }

    [Fact]
    public async Task OpeningReservationSharesBudgetAndDeploysBeforeTheNextEvent()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var units = package["units"]!.AsArray();
        units.Single(unit => (string?)unit!["id"] == "p1-unit-2")!["cost"] = 2;
        units.Single(unit => (string?)unit!["id"] == "p1-unit-3")!["cost"] = 3;
        units.Single(unit => (string?)unit!["id"] == "p1-unit-4")!["cost"] = 5;
        foreach (var unit in units.Where(unit => (string?)unit!["side"] == "p1"))
            unit!["figures"] = 1;
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"] = JsonNode.Parse("""
            [{"id":"depot","name":"仓库","cells":[[0,0],[1,0],[2,0],[3,0]]}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"deploy-guard","name":"守卫抵达",
              "when":{"type":"figure","selector":{"heroes":true},"state":"inside","regionId":"depot"},
              "actions":[{"type":"deploy.reserved","reservationId":"patrol","regionId":"depot"}]},
             {"id":"empty-depot","name":"仓库无人防守","when":{"type":"all","conditions":[
              {"type":"figure","selector":{"heroes":true},"state":"inside","regionId":"depot"},
              {"type":"not","condition":{"type":"figure","selector":{"seat":"p1"},"state":"inside","regionId":"depot"}}]}}]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"opening-reservation","schemaVersion":1,
              "source":{"kind":"mission","ref":"crate-run"},"mode":"script","visibility":"owner",
              "timing":["mission.start"],"operations":[
                {"type":"reserveDeploymentGroups","reservationId":"patrol","prompt":"选择巡逻队",
                  "unitDefIds":["p1-unit-1","p1-unit-2","p1-unit-3","p1-unit-4"],"maxTotalCost":5}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var heroView = await hero.Connect(room, "运输队", token);
        await using var spectator = new TableSession(app);
        Assert.Equal(0, (await spectator.Connect(room, "旁观", token)).Action.Choice!.OptionCount);
        Assert.Equal(0, heroView.Action.Choice!.OptionCount);
        Assert.Null(heroView.Action.Choice?.Options);
        var initial = await officer.Join(room, "守卫", "p1", token);
        var first = Assert.IsType<ChoiceView>(initial.Action.Choice);
        Assert.Equal(new[] { "unit:p1-unit-2", "unit:p1-unit-3", "unit:p1-unit-4" },
            first.Options!.Select(option => option.Id));
        var choosing = await officer.Apply(new { type = "choice.resolve", choiceId = first.Id,
            optionId = "unit:p1-unit-2", seq = initial.Seq, requestId = "reserve-first" }, token);
        var second = Assert.IsType<ChoiceView>(choosing.Action.Choice);
        Assert.Equal("unit:p1-unit-3", Assert.Single(second.Options!, option => option.Id.StartsWith("unit:")).Id);
        var reserved = await officer.Apply(new { type = "choice.resolve", choiceId = second.Id,
            optionId = "unit:p1-unit-3", seq = choosing.Seq, requestId = "reserve-second" }, token);
        var groups = reserved.Groups.Where(group => group.Owner == "p1").ToArray();
        Assert.Equal(2, groups.Length);
        Assert.All(reserved.Figures.Where(figure => figure.Owner == "p1"), figure => Assert.Null(figure.X));
        var hidden = await hero.View(view => view.Seq == reserved.Seq, token);
        Assert.DoesNotContain(hidden.Groups, group => group.Owner == "p1");

        var heroId = hidden.Figures.First(figure => figure.Owner == "p2").Id;
        var deployed = await hero.Apply(new { type = "figure.move", figureId = heroId, x = 0, y = 0,
            reason = "演练登船" }, token);
        Assert.Contains(deployed.Story!.Events, item => item.Id == "deploy-guard");
        Assert.DoesNotContain(deployed.Story.Events, item => item.Id == "empty-depot");
        var report = Assert.Single(deployed.Log, line => line.Text.Contains("从仓库进场"));
        Assert.Equal($"部署 {groups[0].Label} ×1，从仓库进场。部署 {groups[1].Label} ×1，从仓库进场", report.Summary);
        Assert.Contains("落在第 1 行第 2 列", report.Text);
        Assert.Contains("落在第 1 行第 3 列", report.Text);
        Assert.Equal(new[] { 1, 2 }, deployed.Figures.Where(figure => figure.Owner == "p1")
            .Select(figure => figure.X!.Value));
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    public async Task ReservedReportsKeepPlacementOrderAndPublicGroupNumbersOnBothSeats(
        bool perGroup, bool turn, bool privateName)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var units = package["units"]!.AsArray();
        var scout = units.Single(unit => (string?)unit!["id"] == "p1-unit-2")!;
        scout["cost"] = 2;
        scout["figures"] = 1;
        var guard = units.Single(unit => (string?)unit!["id"] == "p1-unit-3")!;
        guard["cost"] = 3;
        if (turn)
            guard["size"] = JsonNode.Parse("""{"w":2,"h":1}""");
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"] = JsonNode.Parse("""
            [{"id":"yard","name":"货场","cells":[[8,0],[2,0],[9,0]]},
             {"id":"east","name":"东门","cells":[[8,0]],"deployment":{"seat":"p1","active":false}},
             {"id":"west","name":"西门","cells":[[2,0]],"deployment":{"seat":"p1","active":false}}]
            """);
        script["regions"]![0]!["privateName"] = privateName;
        script["events"] = JsonNode.Parse("""
            [{"id":"arrival","name":"队伍抵达","mode":"manual","when":{"type":"manual"},
              "hint":{"text":"部署队伍"},"actions":[{"type":"deploy.reserved","reservationId":"patrol","regionId":"yard"}]}]
            """);
        if (perGroup)
            script["events"]![0]!["actions"]![0] = JsonNode.Parse("""
                {"type":"deploy.reserved","reservationId":"patrol","placement":{"seat":"p1","regionId":"yard",
                 "origin":{"kind":"deploymentRegions","regionIds":["east","west"],"perGroup":true},"nearest":true}}
                """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"teams","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"script","visibility":"owner","timing":["mission.start"],"operations":[
               {"type":"reserveDeploymentGroups","reservationId":"backup","prompt":"选择支援队",
                "unitDefIds":["p1-unit-2"],"maxTotalCost":2},
               {"type":"reserveDeploymentGroups","reservationId":"patrol","prompt":"选择巡逻队",
                "unitDefIds":["p1-unit-2","p1-unit-3"],"maxCopiesByUnitDefId":{"p1-unit-2":3},"maxTotalCost":7}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var view = await officer.Join(room, "指挥员", "p1", token);
        // 最先预留的同名组不出场，不占公开组号。
        foreach (var unit in new[] { 2, 2, 2, 3 })
            await Choose($"unit:p1-unit-{unit}");
        var groups = view.Groups.Where(g => g.Owner == "p1").ToArray();
        Assert.Equal(4, groups.Length);
        var ids = groups.Skip(1).Select(g => Assert.Single(g.FigureIds)).ToArray();
        view = await officer.Apply(new { type = "story.trigger", eventId = "arrival" }, token);
        if (perGroup || turn)
        {
            await Choose("8,0");
            await Choose("2,0");
            await Choose(perGroup ? "8,0" : "9,0:turn");
        }
        Assert.Null(view.Action.Choice);
        var visible = await hero.View(v => v.Seq == view.Seq && v.Action.Choice is null, token);
        Assert.DoesNotContain(visible.Groups, g => g.Id == groups[0].Id);
        Assert.Equal(new[] { 8, 2, 9 }, ids.Select(id => visible.Figures.Single(f => f.Id == id).X!.Value));
        if (turn)
            Assert.Equal(2, visible.Figures.Single(f => f.Id == ids[2]).H);
        Check(view, true);
        Check(visible, !perGroup && !privateName);

        async Task Choose(string option) => view = await officer.Apply(new
        {
            type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId = option,
            seq = view.Seq, requestId = Guid.NewGuid().ToString("N")
        }, token);

        void Check(TableView seat, bool showPoint)
        {
            var entry = Assert.Single(seat.Log, e => e.Text.Contains("落在第 1 行第 9 列"));
            string From(string point) => showPoint ? $"，从{(perGroup ? point : "货场")}进场" : "";
            Assert.Equal($"部署 {groups[1].Label}（第 1 组） ×1{From("东门")}。" +
                $"部署 {groups[2].Label}（第 2 组） ×1{From("西门")}。部署 {groups[3].Label} ×1{From("东门")}", entry.Summary);
            var changes = entry.Changes!;
            Assert.Equal(ids, changes.Select(change => change.FigureId));
            Assert.True(changes[0].Order < changes[1].Order && changes[1].Order < changes[2].Order);
            var lines = entry.Text.Split('。');
            if (turn)
                Assert.EndsWith($"{From("东门")}，落在第 1 行第 9 列、第 1 行第 3 列、第 1 行第 10 列", Assert.Single(lines));
            else
            {
                Assert.Equal(3, lines.Length);
                Assert.EndsWith($"{From("东门")}，落在第 1 行第 9 列", lines[0]);
                Assert.EndsWith($"{From("西门")}，落在第 1 行第 3 列", lines[1]);
                Assert.EndsWith($"{From("东门")}，落在第 1 行第 10 列", lines[2]);
            }
            if (!showPoint)
                Assert.DoesNotContain("进场", entry.Text);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReservedBatchChoosesPointOnceOrPerGroupAndRetainsRestrictions(bool perGroup)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var units = package["units"]!.AsArray();
        var scouts = units.Single(unit => (string?)unit!["id"] == "p1-unit-2")!;
        scouts["cost"] = 2;
        scouts["figures"] = 2;
        scouts["reinforceCost"] = 1;
        var technician = units.Single(unit => (string?)unit!["id"] == "p1-unit-3")!;
        technician["cost"] = 3;
        technician["figures"] = 1;
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"] = JsonNode.Parse("""[{"defId":"crate","ref":"crate","x":8,"y":1}]""");
        var script = scenario["script"]!;
        script["regions"] = JsonNode.Parse("""
            [{"id":"west","name":"西门","cells":[[2,0],[3,0]],"deployment":{"seat":"p1","active":false}},
             {"id":"east","name":"东门","cells":[[8,0],[9,0]],"deployment":{"seat":"p1","active":false}},
             {"id":"yard","name":"货场","cells":[[2,0],[3,0],[4,0],[8,0],[9,0],[10,0]]}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"arrival","name":"队伍抵达","mode":"manual","audience":"p1","when":{"type":"manual"},
              "hint":{"text":"选择抵达地点"},"actions":[{"type":"deploy.reserved","reservationId":"scout-team","placement":{"seat":"p1",
               "regionId":"yard","origin":{"kind":"deploymentRegions","regionIds":["west","east"]},"nearest":true}},
               {"type":"region.setActive","regionId":"east","active":true}]}]
            """);
        if (perGroup)
            script["events"]![0]!["actions"]![0]!["placement"]!["origin"]!["perGroup"] = true;
        script["interactions"] = JsonNode.Parse("""
            [{"id":"take-crate","target":{"kind":"token","ref":"crate"},"actor":{"seat":"p2"},
              "noNearby":{"distance":4,"figure":{"reservationIds":["scout-team","backup-team"]}}}]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"choose-teams","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"script","visibility":"owner","timing":["mission.start"],"operations":[
               {"type":"reserveDeploymentGroups","reservationId":"scout-team","prompt":"选择侦察队",
                "unitDefIds":["p1-unit-2","p1-unit-3"],"maxTotalCost":5,"noReinforce":true,"noRedeploy":true},
               {"type":"reserveDeploymentGroups","reservationId":"backup-team","prompt":"选择支援队",
                "unitDefIds":["p1-unit-2","p1-unit-4"],"maxTotalCost":20}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var waiting = await officer.Join(room, "指挥员", "p1", token);
        waiting = await officer.Apply(Resolve(waiting, "unit:p1-unit-2"), token);
        waiting = await officer.Apply(Resolve(waiting, "unit:p1-unit-3"), token);
        Assert.Equal("unit:p1-unit-4", Assert.Single(waiting.Action.Choice!.Options!).Id);
        var reserved = await officer.Apply(Resolve(waiting, "unit:p1-unit-4"), token);
        var scoutGroup = Assert.Single(reserved.Groups, group => group.UnitDefId == "p1-unit-2");
        var techGroup = Assert.Single(reserved.Groups, group => group.UnitDefId == "p1-unit-3");
        var backup = Assert.Single(reserved.Groups, group => group.UnitDefId == "p1-unit-4");

        var point = await officer.Apply(new { type = "story.trigger", eventId = "arrival" }, token);
        Assert.Equal("story.placeCell", point.Action.Choice!.Kind);
        Assert.Equal(new[] { "2,0", "8,0" }, point.Action.Choice.Options!.Select(option => option.Id));
        var hidden = await hero.View(view => view.Seq == point.Seq, token);
        Assert.DoesNotContain(hidden.Groups, group => group.Owner == "p1");
        Assert.Null(hidden.Action.Choice?.Options);
        Assert.False((await hero.Do(Resolve(point, "8,0"), token)).Ok);
        var placed = await officer.Apply(Resolve(point, "8,0"), token);
        if (perGroup)
        {
            Assert.Equal("story.placeCell", placed.Action.Choice?.Kind);
            Assert.Equal(new[] { "2,0", "8,0" }, placed.Action.Choice!.Options!.Select(option => option.Id));
            Assert.DoesNotContain("east", placed.Story!.ActiveRegions!);
            var pending = await hero.View(view => view.Seq == placed.Seq, token);
            Assert.DoesNotContain(pending.Groups, group => group.Owner == "p1");
            placed = await officer.Apply(Resolve(placed, "2,0"), token);
        }
        Assert.Null(placed.Action.Choice);
        Assert.Contains("east", placed.Story!.ActiveRegions!);
        Assert.Equal(new[] { 8, 9, perGroup ? 2 : 10 }, placed.Figures.Where(figure =>
            figure.GroupId == scoutGroup.Id || figure.GroupId == techGroup.Id).Select(figure => figure.X!.Value));
        var report = Assert.Single(placed.Log, e => e.Text.Contains("从东门进场"));
        Assert.Contains("从东门进场，落在第 1 行第 9 列、第 1 行第 10 列", report.Text);
        Assert.Equal(perGroup, report.Text.Contains("从西门进场，落在第 1 行第 3 列"));
        var secondPoint = perGroup ? "西门" : "东门";
        Assert.Equal($"部署 {scoutGroup.Label} ×2，从东门进场。部署 {techGroup.Label} ×1，从{secondPoint}进场", report.Summary);
        Assert.All(placed.Figures.Where(figure => figure.GroupId == backup.Id), figure => Assert.Null(figure.X));

        var visible = await hero.View(view => view.Seq == placed.Seq && view.Groups.Any(group => group.Id == scoutGroup.Id), token);
        // 整个事件只给指挥官，组公开后也不补发这条战报。
        Assert.DoesNotContain(visible.Log, e => e.Text.Contains("落在第 1 行第 9 列")
            || e.Summary?.Contains($"部署 {scoutGroup.Label} ×2") == true);
        Assert.DoesNotContain(visible.Groups, group => group.Id == backup.Id);
        var actor = visible.Figures.First(figure => figure.Owner == "p2");
        await hero.Apply(new { type = "figure.move", figureId = actor.Id, x = 7, y = 1, reason = "检查货物" }, token);
        await hero.Apply(new { type = "activation.start", groupId = actor.GroupId, figureId = actor.Id }, token);
        var interact = new { type = "token.interact", tokenId = Assert.Single(visible.Tokens).Id, figureId = actor.Id };
        Assert.False((await hero.Do(interact, token)).Ok);

        await officer.Apply(new { type = "round.end" }, token);
        await officer.Apply(new { type = "tracker.adjust", trackerId = "threat", delta = 10 }, token);
        var partial = await officer.Apply(new { type = "figure.defeat", figureId = scoutGroup.FigureIds[0] }, token);
        Assert.DoesNotContain(scoutGroup.Id, partial.StatusDeployment!.ReinforceableGroupIds);
        Assert.False((await officer.Do(new { type = "status.reinforce", groupId = scoutGroup.Id }, token)).Ok);
        var defeated = await officer.Apply(new { type = "figure.defeat", figureId = scoutGroup.FigureIds[1] }, token);
        Assert.DoesNotContain(scoutGroup.Id, defeated.StatusDeployment!.DeployableGroupIds);
        Assert.False((await officer.Do(new { type = "status.deploy", groupId = scoutGroup.Id }, token)).Ok);
        await officer.Apply(new { type = "figure.defeat", figureId = techGroup.FigureIds[0] }, token);
        await officer.Apply(new { type = "round.statusDone" }, token);
        await hero.Apply(new { type = "activation.start", groupId = actor.GroupId, figureId = actor.Id }, token);
        Assert.True((await hero.Do(interact, token)).Ok);

        static object Resolve(TableView view, string option) => new
        {
            type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId = option,
            seq = view.Seq, requestId = $"reserve-{view.Action.Choice.Id}-{option}"
        };
    }

    [Fact]
    public async Task EffectsCanAddASecretUnitDefinitionToOpenDeploymentGroups()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["statusPlacementAnywhere"] = true;
        package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-2")!["cost"] = 0;
        package["effects"] = JsonNode.Parse("""
            [{"id":"opening-reinforcement","schemaVersion":1,
              "source":{"kind":"mission","ref":"crate-run"},"mode":"script",
              "visibility":"owner","timing":["round.start"],"operations":[
                {"type":"addOpenDeploymentGroup","prompt":"选择支援组",
                 "unitDefIds":["p1-unit-2","p1-unit-3"],"optional":true}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var waiting = await officer.Join(room, "守卫", "p1", token);
        var choice = waiting.Action.Choice!;
        Assert.Contains(choice.Options!, option => option.Id == "p1-unit-2");
        var added = await officer.Apply(new
        {
            type = "choice.resolve", choiceId = choice.Id, optionId = "p1-unit-2",
            seq = waiting.Seq, requestId = "add-open-unit"
        }, token);
        var group = Assert.Single(added.Groups, item => item.Owner == "p1" && item.UnitDefId == "p1-unit-2");
        Assert.DoesNotContain((await hero.View(view => view.Seq == added.Seq, token)).Groups,
            item => item.Id == group.Id);

        var status = await officer.Apply(new { type = "round.end" }, token);
        Assert.Contains(group.Id, status.StatusDeployment!.DeployableGroupIds);
        var deployed = await officer.Apply(new { type = "status.deploy", groupId = group.Id }, token);
        for (var index = 0; deployed.Action.Choice is { } placement; index++)
            deployed = await officer.Apply(new
            {
                type = "choice.resolve", choiceId = placement.Id, optionId = placement.Options![0].Id,
                seq = deployed.Seq, requestId = $"deploy-open-group-{index}"
            }, token);
        var deployedFigures = deployed.Figures.Where(figure => figure.GroupId == group.Id).ToArray();
        Assert.NotEmpty(deployedFigures);
        Assert.All(deployedFigures, figure => Assert.NotNull(figure.X));
    }

    [Fact]
    public async Task RoundEndCanAddAndFreeDeployAnOpenGroup()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["statusPlacementAnywhere"] = true;
        package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-2")!["cost"] = 0;
        package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-2")!["figures"] = 1;
        package["effects"] = JsonNode.Parse("""
            [{"id":"round-end-reinforcement","schemaVersion":1,
              "source":{"kind":"mission","ref":"crate-run"},"mode":"script","visibility":"owner","timing":["round.end"],"operations":[
                {"type":"addOpenDeploymentGroup","prompt":"选择轮末支援组","unitDefIds":["p1-unit-2","p1-unit-3"]},
                {"type":"deployOpenGroupFree","prompt":"选择免费部署组","unitDefIds":["p1-unit-2"]}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        await officer.Apply(new { type = "round.end" }, token);
        var waiting = await officer.Apply(new { type = "round.statusDone" }, token);
        var groupChoice = waiting.Action.Choice!;
        Assert.Equal("选择轮末支援组", groupChoice.Prompt);
        var added = await officer.Apply(new
        {
            type = "choice.resolve", choiceId = groupChoice.Id, optionId = "p1-unit-2",
            seq = waiting.Seq, requestId = "round-end-add-open"
        }, token);
        var group = Assert.Single(added.Groups, item => item.Owner == "p1" && item.UnitDefId == "p1-unit-2");
        Assert.Equal("部署在哪格？（巡线员 1，第 1/1 枚）", added.Action.Choice!.Prompt);
        var deploying = await officer.Apply(new
        {
            type = "choice.resolve", choiceId = added.Action.Choice.Id, optionId = added.Action.Choice.Options![0].Id,
            seq = added.Seq, requestId = "round-end-free-open"
        }, token);
        while (deploying.Action.Choice is { } placement)
            deploying = await officer.Apply(new
            {
                type = "choice.resolve", choiceId = placement.Id, optionId = placement.Options![0].Id,
                seq = deploying.Seq, requestId = $"round-end-place-{placement.Id}"
            }, token);

        Assert.NotNull(deploying.Figures.Single(figure => figure.GroupId == group.Id).X);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StatusEffectsDeployAnExistingSecretGroupForFree(bool anywhere)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["statusPlacementAnywhere"] = anywhere;
        script["regions"] = JsonNode.Parse("""
            [{"id":"bay","name":"出发区","cells":[[2,0],[3,0]],"deployment":{"seat":"p1","active":true}}]
            """);
        var unit = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-2")!;
        unit["cost"] = 50;
        unit["figures"] = 2;
        package["effects"] = JsonNode.Parse("""
            [{"id":"opening-patrol","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"script","visibility":"owner","timing":["mission.start"],"operations":[
                {"type":"addOpenDeploymentGroup","prompt":"加入巡逻组","unitDefIds":["p1-unit-2"]},
                {"type":"addOpenDeploymentGroup","prompt":"加入支援组","unitDefIds":["p1-unit-3"]}]},
             {"id":"status-patrol","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"script","visibility":"owner","timing":["round.status"],"operations":[
                {"type":"deployOpenGroupFree","prompt":"选择免费部署组","unitDefIds":["p1-unit-2","p1-unit-4"]}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var initial = await officer.Join(room, "守卫", "p1", token);
        var patrol = Assert.Single(initial.Groups, group => group.UnitDefId == "p1-unit-2");

        var placing = await officer.Apply(new { type = "round.end" }, token);
        var choice = Assert.IsType<ChoiceView>(placing.Action.Choice);
        Assert.StartsWith(anywhere ? "部署在哪格？" : "用哪个部署点？", choice.Prompt);
        if (!anywhere)
            Assert.Equal(["cell:2:0", "cell:3:0"], choice.Options!.Select(option => option.Id));
        var hidden = await hero.View(view => view.Seq == placing.Seq, token);
        Assert.Equal(choice.Options!.Length, choice.OptionCount);
        Assert.Equal(0, hidden.Action.Choice!.OptionCount);
        Assert.Null(hidden.Action.Choice.Options);
        Assert.DoesNotContain(hidden.Groups, group => group.Id == patrol.Id);
        await using var observer = new TableSession(app);
        Assert.Equal(0, (await observer.Connect(room, "旁观", token)).Action.Choice!.OptionCount);

        for (var index = 0; placing.Action.Choice is { } placement; index++)
            placing = await officer.Apply(new
            {
                type = "choice.resolve", choiceId = placement.Id, optionId = placement.Options![0].Id,
                seq = placing.Seq, requestId = $"free-deploy-{index}"
            }, token);

        Assert.Equal(initial.Groups.Select(group => group.Id), placing.Groups.Select(group => group.Id));
        var deployed = placing.Figures.Where(figure => figure.GroupId == patrol.Id).ToArray();
        Assert.Equal(2, deployed.Length);
        Assert.All(deployed, figure => Assert.NotNull(figure.X));
        if (!anywhere)
            Assert.Equal((2, 0), (deployed[0].X, deployed[0].Y));
        Assert.Equal(Threat(initial) + placing.Trackers.Single(item => item.Id == "threat-level").Value, Threat(placing));
        // 同一个规则批次的待选与最终桌面共用序号。
        var revealed = await hero.View(view => view.Seq == placing.Seq && view.Groups.Any(group => group.Id == patrol.Id), token);
        Assert.All(revealed.Figures.Where(figure => figure.GroupId == patrol.Id), figure => Assert.NotNull(figure.X));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task PublicOpenGroupsExcludePrivateReservationsRegardlessOfSelectionOrder(int revealIndex)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["effects"] = JsonNode.Parse("""
            [{"id":"open-roster","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"script","visibility":"owner","timing":["mission.start"],"operations":[
               {"type":"selectOpenDeploymentGroups","prompt":"选开放组","unitDefIds":["p1-unit-2"],"count":1},
               {"type":"reserveDeploymentGroups","reservationId":"north","prompt":"选预留组",
                "unitDefIds":["p1-unit-3"],"maxTotalCost":20},
               {"type":"addOpenDeploymentGroup","prompt":"选支援组","unitDefIds":["p1-unit-4"]}]}]
            """);
        package["effects"]![0]!["operations"]!.AsArray().Insert(revealIndex,
            new JsonObject { ["type"] = "revealOpenDeploymentGroups" });
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        Assert.Null((await hero.Connect(room, "运输队", token)).Action.Choice?.Options);
        var view = await officer.Join(room, "指挥员", "p1", token);
        foreach (var id in new[] { "unit:p1-unit-2", "unit:p1-unit-3" })
        {
            view = await officer.Apply(new
            {
                type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId = id,
                seq = view.Seq, requestId = $"select-{id}"
            }, token);
            Assert.Null((await hero.View(v => v.Seq == view.Seq, token)).Action.Choice?.Options);
        }

        var visible = await hero.Invoke<TableView>("JoinRoom", [room, hero.PlayerId, "运输队"], token);
        var reserved = Assert.Single(view.Groups, g => g.UnitDefId == "p1-unit-3");
        Assert.DoesNotContain(visible.Groups, g => g.Id == reserved.Id);
        Assert.DoesNotContain(visible.Figures, f => f.GroupId == reserved.Id);
        Assert.False((await officer.Do(new { type = "figure.move", figureId = reserved.FigureIds[0], x = 0, y = 4 }, token)).Ok);
        foreach (var unit in new[] { "p1-unit-2", "p1-unit-4" })
        {
            var group = Assert.Single(visible.Groups, g => g.UnitDefId == unit);
            Assert.Equal(group.FigureIds.Length, visible.Figures.Count(f => f.GroupId == group.Id && f.X is null));
            Assert.False((await officer.Do(new { type = "figure.move", figureId = group.FigureIds[0], x = 0, y = 4 }, token)).Ok);
        }
        var corrected = await officer.Apply(new { type = "figure.move", figureId = reserved.FigureIds[0],
            x = 0, y = 4, reason = "补记剧本部署" }, token);
        Assert.Equal(view.Seq + 1, corrected.Seq);
        Assert.Equal(0, corrected.Figures.Single(f => f.GroupId == reserved.Id).X);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SequentialReservationsDeductOpenAndEarlierCopies(bool openUsesCopy)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        foreach (var unit in package["units"]!.AsArray().Where(unit => (string?)unit!["side"] == "p1"))
            unit!["cost"] = 5;
        package["effects"] = JsonNode.Parse("""
            [{"id":"opening-roster","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"script","visibility":"owner","timing":["mission.start"],"operations":[
               {"type":"selectOpenDeploymentGroups","prompt":"选自选组","unitDefIds":["p1-unit-2","p1-unit-4"],"count":1},
               {"type":"reserveDeploymentGroups","reservationId":"north","prompt":"选北队",
                "unitDefIds":["p1-unit-2","p1-unit-3"],"maxTotalCost":5,"maxCopiesByUnitDefId":{"p1-unit-2":2}},
               {"type":"reserveDeploymentGroups","reservationId":"south","prompt":"选南队",
                "unitDefIds":["p1-unit-2","p1-unit-3"],"maxTotalCost":5,"maxCopiesByUnitDefId":{"p1-unit-2":2}}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var initial = await officer.Join(room, "指挥员", "p1", token);
        var north = await Choose(initial, openUsesCopy ? "unit:p1-unit-2" : "unit:p1-unit-4");
        Assert.Contains(north.Action.Choice!.Options!, option => option.Id == "unit:p1-unit-2");
        var south = await Choose(north, "unit:p1-unit-2");
        Assert.Equal(!openUsesCopy, south.Action.Choice!.Options!.Any(option => option.Id == "unit:p1-unit-2"));
        var reserved = await Choose(south, openUsesCopy ? "unit:p1-unit-3" : "unit:p1-unit-2");
        Assert.Equal(2, reserved.Groups.Count(group => group.UnitDefId == "p1-unit-2"));

        Task<TableView> Choose(TableView view, string id) =>
            officer.Apply(new { type = "choice.resolve", choiceId = view.Action.Choice!.Id,
                optionId = id, seq = view.Seq, requestId = Guid.NewGuid().ToString("N") }, token);
    }

    [Fact]
    public async Task OpenDeploymentGroupsStaySecretUntilDeployedAndAreExcludedFromReservations()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["beforeHeroPlacementCount"] = 2;
        script["setup"]!["actions"] = JsonNode.Parse("""
            [{"type":"tracker.set","id":"threat","value":20},{"type":"deploy.openWindow"}]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"opening-roster","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"script","visibility":"owner","timing":["mission.start"],"operations":[
               {"type":"selectOpenDeploymentGroups","prompt":"选自选组",
                "unitDefIds":["p1-unit-1","p1-unit-2","p1-unit-3","p1-unit-4","p1-elite-patrol"],"count":2,
                "sharedSlotUnitDefIds":["p1-unit-2","p1-elite-patrol"],"maxCopies":2},
               {"type":"reserveDeploymentGroups","reservationId":"north","prompt":"选北队",
                "unitDefIds":["p1-unit-2","p1-unit-3"],"maxTotalCost":20},
               {"type":"reserveDeploymentGroups","reservationId":"south","prompt":"选南队",
                "unitDefIds":["p1-unit-2","p1-unit-3","p1-unit-4"],"maxTotalCost":20}]}]
            """);
        var units = package["units"]!.AsArray();
        var elite = units.Single(unit => unit!["id"]!.GetValue<string>() == "p1-unit-2")!.DeepClone();
        elite["id"] = "p1-elite-patrol";
        elite["name"] = "精英巡逻队";
        units.Add(elite);
        var template = units.Single(unit => unit!["id"]!.GetValue<string>() == "p1-unit-4")!;
        var operations = package["effects"]![0]!["operations"]!;
        foreach (var number in Enumerable.Range(1, 33))
        {
            var unit = template.DeepClone();
            var id = $"p1-support-{number:D2}";
            unit["id"] = id;
            unit["name"] = $"支援队 {number}";
            units.Add(unit);
            operations[0]!["unitDefIds"]!.AsArray().Add(id);
            operations[2]!["unitDefIds"]!.AsArray().Add(id);
        }
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var heroView = await hero.Connect(room, "运输队", token);
        Assert.Null(heroView.Action.Choice?.Options);
        var waiting = await officer.Join(room, "指挥员", "p1", token);
        var options = waiting.Action.Choice!.Options!;
        Assert.Null(waiting.Action.DeploymentWindowSeat);
        Assert.Equal(37, options.Length);
        Assert.Contains(options, option => option.Id == "unit:p1-support-33");

        waiting = await officer.Apply(Resolve(waiting, "unit:p1-support-33"), token);
        Assert.DoesNotContain(waiting.Action.Choice!.Options!, option => option.Id == "unit:p1-support-33" || option.Label == "跳过");
        waiting = await officer.Apply(Resolve(waiting, "unit:p1-unit-2"), token);
        Assert.Equal(new[] { "unit:p1-elite-patrol", "unit:p1-unit-2" }, waiting.Action.Choice!.Options!
            .Where(option => option.Label != "跳过").Select(option => option.Id).Order().ToArray());
        waiting = await officer.Apply(Resolve(waiting, "unit:p1-elite-patrol"), token);
        waiting = await officer.Apply(Resolve(waiting, "unit:p1-unit-2"), token);
        Assert.DoesNotContain(waiting.Action.Choice!.Options!, option => option.Id == "unit:p1-unit-2");
        var finish = Assert.Single(waiting.Action.Choice!.Options!, option => option.Label == "跳过");
        waiting = await officer.Apply(Resolve(waiting, finish.Id), token);
        Assert.Equal("unit:p1-unit-3", Assert.Single(waiting.Action.Choice!.Options!).Id);
        waiting = await officer.Apply(Resolve(waiting, "unit:p1-unit-3"), token);
        var southOptions = waiting.Action.Choice!.Options!;
        Assert.Contains(southOptions, option => option.Id == "unit:p1-unit-4");
        waiting = await officer.Apply(Resolve(waiting, "unit:p1-unit-4"), token);
        finish = Assert.Single(waiting.Action.Choice!.Options!, option => option.Label == "跳过");
        var staged = await officer.Apply(Resolve(waiting, finish.Id), token);
        Assert.Equal(2, staged.Groups.Count(group => group.UnitDefId == "p1-unit-2"));
        Assert.Single(staged.Groups, group => group.UnitDefId == "p1-support-33");
        var openGroup = Assert.Single(staged.Groups, group => group.UnitDefId == "p1-elite-patrol");
        Assert.Contains(openGroup.Id, staged.Action.Available.Single(option => option.Type == "status.deploy").TargetIds!);
        var hidden = await hero.View(view => view.Seq == staged.Seq, token);
        Assert.DoesNotContain(hidden.Groups, group => group.Owner == "p1");
        Assert.DoesNotContain(hidden.Figures, figure => figure.Owner == "p1");
        Assert.False((await officer.Do(new { type = "group.create", unitDefId = "p1-unit-3", owner = "p1" }, token)).Ok);

        var deployed = await officer.Apply(new { type = "status.deploy", groupId = openGroup.Id }, token);
        var visible = await hero.View(view => view.Seq == deployed.Seq, token);
        Assert.Equal(openGroup.Id, Assert.Single(visible.Groups, group => group.Owner == "p1").Id);
        Assert.All(visible.Figures.Where(figure => figure.GroupId == openGroup.Id), figure => Assert.NotNull(figure.X));

        var undone = await officer.Apply(new { type = "undo" }, token);
        hidden = await hero.View(view => view.Seq == undone.Seq, token);
        Assert.DoesNotContain(hidden.Groups, group => group.Owner == "p1");
        Assert.Contains(openGroup.Id, undone.Action.Available.Single(option => option.Type == "status.deploy").TargetIds!);
        var closed = await officer.Apply(new { type = "status.deployDone" }, token);
        Assert.Null(closed.Action.Choice);
        Assert.Null(closed.Action.DeploymentWindowSeat);

        static object Resolve(TableView view, string optionId) => new
        {
            type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId,
            seq = view.Seq, requestId = $"opening-{view.Action.Choice.Id}-{optionId}"
        };
    }

    [Fact]
    public async Task SharedOpeningDeploymentSlotDeductsAssignedCopiesByUnitDefinition()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var units = package["units"]!.AsArray();
        units.Single(unit => unit!["id"]!.GetValue<string>() == "p1-unit-1")!["figures"] = 1;
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[2,0]]},
             {"ref":"north-patrol","unitDefId":"p1-unit-2","seat":"p1","reserve":true},
             {"ref":"south-patrol","unitDefId":"p1-unit-2","seat":"p1","reserve":true},
             {"ref":"support","unitDefId":"p1-unit-4","seat":"p1","reserve":true}]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"opening-roster","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"script","visibility":"owner","timing":["mission.start"],"operations":[
               {"type":"selectOpenDeploymentGroups","prompt":"选自选组",
                "unitDefIds":["p1-unit-1","p1-unit-2","p1-unit-3","p1-unit-4"],"count":2,
                "sharedSlotUnitDefIds":["p1-unit-1","p1-unit-2","p1-unit-4"],"maxCopies":1,
                "maxCopiesByUnitDefId":{"p1-unit-1":2,"p1-unit-2":4,"p1-unit-4":1}}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var waiting = await officer.Join(room, "指挥员", "p1", token);
        Assert.Equal(new[] { "unit:p1-unit-1", "unit:p1-unit-2", "unit:p1-unit-3" },
            waiting.Action.Choice!.Options!.Select(option => option.Id));

        waiting = await officer.Apply(Resolve(waiting, "unit:p1-unit-3"), token);
        waiting = await officer.Apply(Resolve(waiting, "unit:p1-unit-1"), token);
        Assert.DoesNotContain(waiting.Action.Choice!.Options!, option => option.Id == "unit:p1-unit-1");
        waiting = await officer.Apply(Resolve(waiting, "unit:p1-unit-2"), token);
        Assert.Contains(waiting.Action.Choice!.Options!, option => option.Id == "unit:p1-unit-2");
        var staged = await officer.Apply(Resolve(waiting, "unit:p1-unit-2"), token);
        Assert.Null(staged.Action.Choice);
        Assert.Equal(2, staged.Groups.Count(group => group.UnitDefId == "p1-unit-1"));
        Assert.Equal(2, staged.Groups.Count(group => group.UnitDefId == "p1-unit-2"));
        Assert.Single(staged.Groups, group => group.UnitDefId == "p1-unit-3");
        Assert.DoesNotContain(staged.Groups, group => group.UnitDefId == "p1-unit-4");

        static object Resolve(TableView view, string optionId) => new
        {
            type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId,
            seq = view.Seq, requestId = $"opening-{view.Action.Choice.Id}-{optionId}"
        };
    }

    [Theory]
    [InlineData("p1-unit-2", 0)]
    [InlineData("p1-unit-3", 1)]
    public async Task OpeningDeploymentRejectsInvalidCopyLimits(string unitId, int copies)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["effects"] = JsonNode.Parse("""
            [{"id":"opening-roster","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"script","visibility":"owner","timing":["mission.start"],"operations":[
               {"type":"selectOpenDeploymentGroups","prompt":"选自选组","count":1,
                "unitDefIds":["p1-unit-2","p1-unit-3"],"sharedSlotUnitDefIds":["p1-unit-2"]}]}]
            """);
        package["effects"]![0]!["operations"]![0]!["maxCopiesByUnitDefId"] = new JsonObject { [unitId] = copies };

        using var imported = await StoryDataTests.Import(http, package);
        Assert.False(imported.IsSuccessStatusCode);
        Assert.Contains("maxCopiesByUnitDefId", await imported.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task OpeningWindowDeploysAtSpecifiedCellsAndCanBeSkippedAfterUndo()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"]![0]!["cells"] = JsonNode.Parse("[[0,0]]");
        script["regions"]![0]!["deployment"] = JsonNode.Parse("""{"seat":"p1","active":true}""");
        script["setup"]!["actions"] = JsonNode.Parse("""
            [{"type":"tracker.set","id":"threat","value":7},{"type":"deploy.openWindow"}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"patrol","name":"巡逻开始","when":{"type":"round","timing":"start","rounds":[1]}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var waiting = await hero.Connect(room, "运输队", token);
        Assert.Equal("p1", waiting.Action.WaitingFor);
        Assert.Empty(waiting.Action.Available);
        Assert.DoesNotContain(waiting.Story!.Events, item => item.Id == "patrol");
        var heroGroup = waiting.Groups.First(group => group.Owner == "p2");
        Assert.False((await hero.Do(new { type = "activation.start", groupId = heroGroup.Id }, token)).Ok);

        var initial = await officer.Join(room, "守卫", "p1", token);
        Assert.Contains(initial.Action.Available, option => option.Type == "status.deployDone" && option.Enabled);
        var staging = await officer.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var groupId = Assert.Single(staging.Groups, group => group.Owner == "p1").Id;
        Assert.Equal(groupId, Assert.Single(staging.Action.Available.Single(option => option.Type == "status.deploy").TargetIds!));
        var invalid = new[] { new { x = 0, y = 0 }, new { x = 1, y = 0 }, new { x = 1, y = 0 } };
        Assert.Contains("指定的部署格不可用",
            (await officer.Do(new { type = "status.deploy", groupId, cells = invalid }, token)).Error);
        var cells = new[] { new { x = 0, y = 0 }, new { x = 1, y = 0 }, new { x = 0, y = 1 } };
        var deploy = new { type = "status.deploy", groupId, cells };
        Assert.False((await hero.Do(deploy, token)).Ok);
        var deployed = await officer.Apply(deploy, token);
        Assert.Equal(2, Threat(deployed));
        Assert.Equal(cells.Select(cell => ((int?)cell.x, (int?)cell.y)),
            deployed.Figures.Where(figure => figure.GroupId == groupId).Select(figure => (figure.X, figure.Y)));
        Assert.DoesNotContain(deployed.Story!.Events, item => item.Id == "patrol");
        Assert.False((await officer.Do(new { type = "round.end" }, token)).Ok);

        var undone = await officer.Apply(new { type = "undo" }, token);
        Assert.Equal(7, Threat(undone));
        Assert.All(undone.Figures.Where(figure => figure.GroupId == groupId), figure => Assert.Null(figure.X));
        var closed = await officer.Apply(new { type = "status.deployDone" }, token);
        Assert.Contains(closed.Story!.Events, item => item.Id == "patrol" && item.Seq == closed.Seq);
        Assert.DoesNotContain(closed.Action.Available, option => option.Type == "status.deployDone");
        Assert.False((await officer.Do(deploy, token)).Ok);
        var reopened = await officer.Apply(new { type = "undo" }, token);
        Assert.Contains(reopened.Action.Available, option => option.Type == "status.deployDone" && option.Enabled);
        Assert.DoesNotContain(reopened.Story!.Events, item => item.Id == "patrol");
    }

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    public async Task WindowUsesLastClaimAndOnlyOffersNearestActivePoints(int lastX)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        var script = scenario["script"]!;
        scenario["tokens"]![0]!["x"] = lastX;
        scenario["tokens"]![0]!["y"] = 0;
        scenario["tokens"]![1]!["ref"] = "first";
        scenario["tokens"]![1]!["x"] = 9;
        scenario["tokens"]![1]!["y"] = 0;
        script["statusPlacementAnywhere"] = true;
        script["regions"] = JsonNode.Parse("""
            [{"id":"west","name":"西站","cells":[[2,0],[3,0],[2,1]],"deployment":{"seat":"p1","active":true}},
             {"id":"east","name":"东站","cells":[[8,0]],"deployment":{"seat":"p1","active":true}},
             {"id":"closed","name":"停用站","cells":[[5,0]],"deployment":{"seat":"p1","active":false}},
             {"id":"other","name":"临时站","cells":[[4,0]],"deployment":{"seat":"p1","active":true}}]
            """);
        script["events"]![0]!["actions"] = JsonNode.Parse("""
            [{"type":"token.remove","ref":"first","reason":"claimed"},
             {"type":"token.remove","ref":"crate","reason":"claimed"},
             {"type":"deploy.openWindow","nearestToClaimedTokenRefs":["crate","first"],
              "regionIds":["closed","west","east"]},
             {"type":"tracker.set","id":"threat","value":20}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await officer.Join(room, "守卫", "p1", token);
        await officer.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var view = await officer.Apply(new { type = "story.trigger", eventId = "check" }, token);
        if (lastX == 5)
        {
            var choice = view.Action.Choice!;
            Assert.Equal("story.placeCell", choice.Kind);
            Assert.Equal(new[] { "2,0", "8,0" }, choice.Options!.Select(item => item.Id).Order());
            view = await officer.Apply(new { type = "choice.resolve", choiceId = choice.Id, optionId = "2,0",
                seq = view.Seq, requestId = Guid.NewGuid().ToString() }, token);
        }
        var region = Assert.Single(view.Story!.DeployRegions!);
        Assert.Equal("west", region.Id);
        Assert.Equal(new[] { 2, 0 }, Assert.Single(region.Cells));
        Assert.Equal(20, Threat(view));
        var groupId = Assert.Single(view.Groups, group => group.UnitDefId == "p1-unit-1").Id;
        Assert.False((await officer.Do(new { type = "status.deploy", groupId, regionId = "east" }, token)).Ok);
        var deployed = await officer.Apply(new { type = "status.deploy", groupId }, token);
        Assert.Contains(deployed.Figures, figure => figure.GroupId == groupId && figure is { X: 2, Y: 0 });
        var closed = await officer.Apply(new { type = "status.deployDone" }, token);
        Assert.Equal(3, closed.Story!.DeployRegions!.Length);
        Assert.Equal(3, closed.Story.DeployRegions.Single(item => item.Id == "west").Cells.Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RestrictedWindowFiltersGroupsAndChecksNearestCells(bool active)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["statusPlacementAnywhere"] = true;
        script["regions"] = JsonNode.Parse("""
            [{"id":"landing","name":"卸货点","cells":[[0,0],[1,0],[2,0]],
              "deployment":{"seat":"p1","active":true}},
             {"id":"gate","name":"大门","cells":[[0,4]],
              "deployment":{"seat":"p1","active":true}}]
            """);
        script["regions"]![0]!["deployment"]!["active"] = active;
        script["setup"]!["actions"] = JsonNode.Parse("""
            [{"type":"tracker.set","id":"threat","value":20},
             {"type":"deploy.openWindow","regionId":"landing","unitDefIds":["p1-unit-1","p1-unit-2"],
              "excludeUnitDefIds":["p1-unit-2"]},
             {"type":"deploy.openWindow"}]
            """);
        script["setup"]!["actions"]![1]!["allowInactiveRegion"] = !active;
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await officer.Join(room, "守卫", "p1", token);
        Assert.Equal("landing", Assert.Single(initial.Story!.DeployRegions!).Id);
        await officer.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        await officer.Apply(new { type = "group.create", unitDefId = "p1-unit-2", owner = "p1" }, token);
        var staging = await officer.Apply(new { type = "group.create", unitDefId = "p1-unit-3", owner = "p1" }, token);
        var groupId = staging.Groups.Single(group => group.UnitDefId == "p1-unit-1").Id;
        Assert.Equal(groupId, Assert.Single(staging.Action.Available.Single(option => option.Type == "status.deploy").TargetIds!));
        foreach (var group in staging.Groups.Where(group => group.Owner == "p1" && group.Id != groupId))
            Assert.False((await officer.Do(new { type = "status.deploy", groupId = group.Id }, token)).Ok);
        Assert.False((await officer.Do(new { type = "status.deploy", groupId, regionId = "gate" }, token)).Ok);
        var tooFar = new[] { new { x = 0, y = 0 }, new { x = 1, y = 0 }, new { x = 0, y = 4 } };
        Assert.Contains("指定的部署格必须在剧本部署区最近的可用格内",
            (await officer.Do(new { type = "status.deploy", groupId, cells = tooFar }, token)).Error);

        var cells = new[] { new { x = 2, y = 0 }, new { x = 1, y = 0 }, new { x = 0, y = 0 } };
        var deployed = await officer.Apply(new { type = "status.deploy", groupId, cells }, token);
        Assert.Equal(15, Threat(deployed));
        Assert.Equal(cells.Select(cell => ((int?)cell.x, (int?)cell.y)),
            deployed.Figures.Where(figure => figure.GroupId == groupId).Select(figure => (figure.X, figure.Y)));
        await officer.Apply(new { type = "undo" }, token);
        var automaticallyDeployed = await officer.Apply(new { type = "status.deploy", groupId, regionId = "landing" }, token);
        Assert.Equal(15, Threat(automaticallyDeployed));
        Assert.All(automaticallyDeployed.Figures.Where(figure => figure.GroupId == groupId),
            figure => Assert.Contains(cells, cell => figure.X == cell.x && figure.Y == cell.y));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QueuedDeploymentWindowsOpenOneAfterAnother(bool queue)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"] = JsonNode.Parse("""
            [{"id":"landing","name":"卸货点","cells":[[0,0],[1,0],[2,0]],
              "deployment":{"seat":"p1","active":false}},
             {"id":"gate","name":"大门","cells":[[0,4],[1,4],[2,4]],
              "deployment":{"seat":"p1","active":false}}]
            """);
        script["setup"]!["actions"] = JsonNode.Parse("""
            [{"type":"tracker.set","id":"threat","value":20},
             {"type":"deploy.openWindow","regionId":"landing","allowInactiveRegion":true},
             {"type":"deploy.openWindow","regionId":"gate","allowInactiveRegion":true}]
            """);
        if (queue)
            script["setup"]!["actions"]![2]!["queue"] = true;
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await officer.Join(room, "守卫", "p1", token);
        await officer.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var staging = await officer.Apply(new { type = "group.create", unitDefId = "p1-unit-2", owner = "p1" }, token);
        string Group(string unit) => staging.Groups.Single(group => group.Owner == "p1" && group.UnitDefId == unit
            && staging.Figures.Where(figure => figure.GroupId == group.Id).All(figure => figure.X is null)).Id;

        Assert.Equal("landing", Assert.Single(staging.Story!.DeployRegions!).Id);
        await officer.Apply(new { type = "status.deploy", groupId = Group("p1-unit-1"), regionId = "landing" }, token);
        var second = await officer.Apply(new { type = "status.deployDone" }, token);
        if (!queue)
        {
            // 不写 queue 时沿用原来的规则，窗口开着就不再开第二个。
            Assert.Null(second.Action.DeploymentWindowSeat);
            return;
        }

        Assert.Equal("p1", second.Action.DeploymentWindowSeat);
        Assert.Equal("gate", Assert.Single(second.Story!.DeployRegions!).Id);
        var undone = await officer.Apply(new { type = "undo" }, token);
        Assert.Equal("landing", Assert.Single(undone.Story!.DeployRegions!).Id);
        await officer.Apply(new { type = "status.deployDone" }, token);
        await officer.Apply(new { type = "status.deploy", groupId = Group("p1-unit-2"), regionId = "gate" }, token);
        Assert.Null((await officer.Apply(new { type = "status.deployDone" }, token)).Action.DeploymentWindowSeat);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DeploymentAreasRestrictFullBasesByUnitWithinTheSameSeat(bool anywhere, bool closed)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var units = package["units"]!.AsArray();
        var unit = units.Single(item => (string?)item!["id"] == "p1-unit-1")!;
        unit["size"] = JsonNode.Parse("""{"w":2,"h":1}""");
        unit["figures"] = 1;
        units.Single(item => (string?)item!["id"] == "p1-unit-2")!["figures"] = 1;
        var script = package["scenarios"]![0]!["script"]!;
        script["statusPlacementAnywhere"] = anywhere;
        script["regions"] = JsonNode.Parse("""
            [{"id":"gate","name":"大门","cells":[[0,0]],"deployment":{"seat":"p1","active":true}},
             {"id":"yard","name":"货场","cells":[[0,0],[2,0],[3,0]],"deploymentUnitDefIds":["p1-unit-1"]},
             {"id":"store","name":"仓库","cells":[[6,0],[7,0]],"deploymentUnitDefIds":["p1-unit-2"]}]
            """);
        if (closed)
        {
            script["regions"]![2]!["cells"] = new JsonArray();
            script["regions"]![2]!["deploymentExemptMobile"] = true;
        }
        script["setup"]!["actions"] = JsonNode.Parse("""[{"type":"tracker.set","id":"threat","value":20}]""");
        script["events"] = JsonNode.Parse("""
            [{"id":"arrival","name":"预备队抵达","when":{"type":"round","timing":"end","rounds":[1]},
              "actions":[{"type":"deploy","groupRef":"guard","placement":{"seat":"p1",
                "origin":{"kind":"cell","cell":[0,0]},"nearest":true}}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await officer.Join(room, "守卫", "p1", token);
        await hero.Connect(room, "运输队", token);
        await officer.Apply(new { type = "round.end" }, token);
        var afterArrival = await officer.Apply(new { type = "round.statusDone" }, token);
        var reserve = Assert.Single(afterArrival.Figures, figure => figure.UnitDefId == "p1-unit-1");
        Assert.Equal((2, 0), (reserve.X, reserve.Y));

        var staged = await officer.Apply(new { type = "group.create", unitDefId = "p1-unit-2", owner = "p1" }, token);
        var group = Assert.Single(staged.Groups, item => item.UnitDefId == "p1-unit-2");
        var wrong = new[] { new { x = 0, y = 0 } };
        await officer.Apply(new { type = "round.end" }, token);
        Assert.False((await officer.Do(new { type = "status.deploy", groupId = group.Id, cells = wrong }, token)).Ok);
        var right = new[] { new { x = 6, y = 0 } };
        if (closed)
        {
            Assert.False((await officer.Do(new { type = "status.deploy", groupId = group.Id, cells = right }, token)).Ok);
            return;
        }
        var deployed = await officer.Apply(new { type = "status.deploy", groupId = group.Id, cells = right }, token);
        var second = Assert.Single(deployed.Figures, item => item.GroupId == group.Id);
        Assert.Equal((6, 0), (second.X, second.Y));
    }

    [Fact]
    public async Task RegionOriginFillsBothCellsThenOffersOnlyNearestSpaceOutside()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["units"]![0]!["figures"] = 3;
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"] = JsonNode.Parse("""
            [{"id":"yard","name":"货场","cells":[[0,0],[1,0]]}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"arrival","name":"预备队抵达","when":{"type":"round","timing":"end","rounds":[1]},
              "actions":[{"type":"deploy","groupRef":"guard",
                "placement":{"seat":"p1","origin":{"kind":"region","ref":"yard"},"nearest":true}}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await officer.Join(room, "守卫", "p1", token);
        await hero.Connect(room, "运输队", token);
        await officer.Apply(new { type = "round.end" }, token);
        var placed = await officer.Apply(new { type = "round.statusDone" }, token);
        var first = placed.Action.Choice!;
        Assert.Equal("story.placeCell", first.Kind);
        Assert.Equal(new[] { "0,0", "1,0" }, first.Options!.Select(item => item.Id).Order());
        var outside = await officer.Apply(new { type = "choice.resolve", choiceId = first.Id, optionId = "1,0",
            seq = placed.Seq, requestId = Guid.NewGuid().ToString() }, token);
        var last = outside.Action.Choice!;
        Assert.Contains(last.Options!, option => option.Id == "2,0");
        Assert.DoesNotContain(last.Options!, option => option.Id == "3,0");
        var done = await officer.Apply(new { type = "choice.resolve", choiceId = last.Id, optionId = "2,0",
            seq = outside.Seq, requestId = Guid.NewGuid().ToString() }, token);
        Assert.Equal(new[] { (0,0), (1,0), (2,0) }, done.Figures.Where(f => f.UnitDefId == "p1-unit-1")
            .Select(f => (f.X!.Value, f.Y!.Value)).Order());
    }

    [Fact]
    public async Task StrictStoryPlacementOnlyOffersAnchorsThatFitTheFullBase()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["units"]![0]!["size"] = JsonNode.Parse("""{"w":2,"h":1}""");
        package["units"]![0]!["figures"] = 1;
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"] = JsonNode.Parse("""
            [{"id":"yard","name":"货场","cells":[[0,0],[2,0],[3,0]]}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"arrival","name":"预备队抵达","when":{"type":"round","timing":"end","rounds":[1]},
              "actions":[{"type":"deploy","groupRef":"guard",
                "placement":{"seat":"p1","regionId":"yard","strictRegion":true}}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await officer.Join(room, "守卫", "p1", token);
        await hero.Connect(room, "运输队", token);
        await officer.Apply(new { type = "round.end" }, token);
        var placed = await officer.Apply(new { type = "round.statusDone" }, token);
        var figure = Assert.Single(placed.Figures, item => item.UnitDefId == "p1-unit-1");
        Assert.Equal((2, 0), (figure.X, figure.Y));
    }

    [Fact]
    public async Task RoundEndWindowSurvivesRestartDuringCostChoice()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var officerId = Guid.NewGuid().ToString();
        string room;
        string groupId;
        string nextGroupId;
        string targetId;
        string choiceId;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var package = await StoryDataTests.StoryPackage(http);
            var script = package["scenarios"]![0]!["script"]!;
            script["setup"]!["actions"] = JsonNode.Parse("""[{"type":"tracker.set","id":"threat","value":3}]""");
            script["events"] = JsonNode.Parse("""
                [{"id":"reserve-patrol","name":"补充巡逻队","when":{"type":"round","timing":"end","rounds":[1]},
                  "actions":[{"type":"deploy.openWindow","maxGroups":1}]},
                 {"id":"dispatch-check","name":"确认巡逻","when":{"type":"timing","timing":"deploy.windowClosed"},
                  "choice":{"seat":"p1","options":["dispatch-ready"]}},
                 {"id":"dispatch-ready","name":"确认","mode":"manual","when":{"type":"manual"},
                  "hint":{"text":"确认部署完成"}}]
                """);
            package["effects"] = JsonNode.Parse("""
                [{"id":"dispatch","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
                  "mode":"triggered","timing":["deploy.cost"],
                  "operations":[{"type":"modifyCost","costKind":"deploy","delta":-3,"limit":3,
                    "target":{"kind":"playerChoice","selector":"deploy.figure"}}]}]
                """);
            using var imported = await StoryDataTests.Import(http, package);
            Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
            await using var hero = new TableSession(app);
            await using var officer = new TableSession(app, officerId);
            room = await StoryEngineTests.Start(http, hero.PlayerId, token);
            await officer.Join(room, "守卫", "p1", token);
            var staging = await officer.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
            var group = Assert.Single(staging.Groups, item => item.Owner == "p1");
            groupId = group.Id;
            targetId = group.FigureIds[0];
            var second = await officer.Apply(new { type = "group.create", unitDefId = "p1-unit-2", owner = "p1" }, token);
            nextGroupId = second.Groups.Single(item => item.UnitDefId == "p1-unit-2").Id;
            await officer.Apply(new { type = "round.end" }, token);
            var end = await officer.Apply(new { type = "round.statusDone" }, token);
            Assert.Equal(1, end.Round);
            Assert.Contains(end.Action.Available, option => option.Type == "status.deployDone");
            Assert.False((await officer.Do(new { type = "round.statusDone" }, token)).Ok);
            var waiting = await officer.Apply(new { type = "status.deploy", groupId }, token);
            Assert.Equal("p1", waiting.Action.DeploymentWindowSeat);
            choiceId = waiting.Action.Choice!.Id!;
            Assert.Equal(targetId, Assert.Single(waiting.Action.Choice.Options!).Id);
            Assert.Equal(4, Threat(waiting));
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var restored = new TableSession(restarted, officerId);
        var pending = await restored.Connect(room, "守卫", token);
        Assert.Equal(choiceId, pending.Action.Choice!.Id);
        var deployed = await restored.Apply(new { type = "choice.resolve", choiceId, optionId = targetId,
            seq = pending.Seq, requestId = "deploy-cost" }, token);
        Assert.Equal(2, Threat(deployed));
        Assert.All(deployed.Figures.Where(figure => figure.GroupId == groupId), figure => Assert.NotNull(figure.X));
        Assert.Equal(pending.Seq, deployed.Seq);
        Assert.Equal(1, deployed.Round);
        Assert.False((await restored.Do(new { type = "status.deploy", groupId = nextGroupId }, token)).Ok);
        Assert.Empty(deployed.Action.Available.Single(option => option.Type == "status.deploy").TargetIds!);
        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.Equal(4, Threat(undone));
        Assert.Contains(nextGroupId, undone.Action.Available.Single(option => option.Type == "status.deploy").TargetIds!);
        Assert.Contains(deployed.Action.Available, option => option.Type == "status.deployDone");
        var closed = await restored.Apply(new { type = "status.deployDone" }, token);
        Assert.Equal(1, closed.Round);
        Assert.Equal("story.event", closed.Action.Choice!.Kind);
        var next = await restored.Apply(new { type = "choice.resolve", choiceId = closed.Action.Choice.Id,
            optionId = "dispatch-ready", seq = closed.Seq, requestId = "confirm-dispatch" }, token);
        Assert.Equal(2, next.Round);
        Assert.Equal(closed.Seq, next.Seq);
        Assert.DoesNotContain(next.Action.Available, option => option.Type == "status.deployDone");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EndRemainingWaitsForDeploymentWindowAndUndoRestoresTheFirstFigure(bool deploy)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["statusPlacementAnywhere"] = true;
        script["setup"]!["actions"] = JsonNode.Parse("""[{"type":"tracker.set","id":"threat","value":10}]""");
        var units = package["units"]!.AsArray();
        units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!["figures"] = 2;
        var reserve = units.Single(unit => (string?)unit!["id"] == "p1-unit-2")!;
        reserve["figures"] = 1;
        reserve["cost"] = 2;
        package["effects"] = JsonNode.Parse("""
            [{"id":"dispatch-window","schemaVersion":1,"source":{"kind":"card","ref":"p1-card-01"},
              "mode":"triggered","timing":["activation.end"],"limits":{"perRound":1},
              "operations":[{"type":"openDeploymentWindow","optionalDeployment":true}]},
             {"id":"patrol","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
              "mode":"triggered","timing":["activation.start","activation.end"],
              "conditions":{"type":"compare","ref":"activation.figure","operator":"eq","value":{"ref":"source.figure"}},
              "operations":[{"type":"changeMarker","markerId":"patrol","delta":1,"target":{"kind":"self"}}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        await officer.Apply(new { type = "card.add", zoneId = "p1-play", defId = "p1-card-01" }, token);
        var staging = await officer.Apply(new { type = "group.create", unitDefId = "p1-unit-2", owner = "p1" }, token);
        var dispatch = staging.Groups.Single(group => group.UnitDefId == "p1-unit-2");
        var created = await hero.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token);
        var group = created.Groups[^1];
        var first = group.FigureIds[0];
        var second = group.FigureIds[1];
        await hero.Apply(new { type = "figure.move", figureId = first, x = 1, y = 0, reason = "布置棋子" }, token);
        await hero.Apply(new { type = "figure.move", figureId = second, x = 2, y = 0, reason = "布置棋子" }, token);
        var before = await hero.Apply(new { type = "activation.start", groupId = group.Id, figureId = first }, token);
        var opened = await hero.Apply(new { type = "activation.end", endRemaining = true }, token);
        AssertWaiting(opened);
        if (deploy)
        {
            var placed = await officer.Apply(new { type = "status.deploy", groupId = dispatch.Id,
                cells = new[] { new { x = 0, y = 0 } } }, token);
            Assert.Equal(Threat(before) - 2, Threat(placed));
            AssertWaiting(placed);
        }

        var closed = await officer.Apply(new { type = "status.deployDone" }, token);
        Assert.Null(closed.Action.DeploymentWindowSeat);
        Assert.Null(closed.Activation);
        Assert.Equal(2, Patrol(closed, second));
        Assert.Equal(1, closed.Groups.Single(g => g.Id == group.Id).ActivationsUsed);
        var point = Assert.Single(closed.UndoPoints, p => p.Seq == opened.Seq);
        var back = await officer.Apply(new { type = "undo", undoTargetId = point.Id }, token);
        Assert.Null(back.Action.DeploymentWindowSeat);
        Assert.Equal(first, back.Activation!.FigureId);
        Assert.Empty(back.Activation.DoneFigureIds);
        Assert.Equal(0, back.Groups.Single(g => g.Id == group.Id).ActivationsUsed);
        Assert.Equal((1, 0), (Patrol(back, first), Patrol(back, second)));
        Assert.Equal(Threat(before), Threat(back));
        Assert.Null(back.Figures.Single(f => f.GroupId == dispatch.Id).X);

        void AssertWaiting(TableView view)
        {
            Assert.Equal("p1", view.Action.DeploymentWindowSeat);
            Assert.Null(view.Activation!.FigureId);
            Assert.Equal([first], view.Activation.DoneFigureIds);
            Assert.Equal(0, view.Groups.Single(g => g.Id == group.Id).ActivationsUsed);
            Assert.Equal(0, Patrol(view, second));
        }

        static int Patrol(TableView view, string id) =>
            view.Figures.Single(f => f.Id == id).Markers?.SingleOrDefault(m => m.Id == "patrol")?.Count ?? 0;
    }

    [Fact]
    public async Task ActivationEndDeploymentWindowCountsAdjustedCostsAndUndoRestoresBudget()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["statusPlacementAnywhere"] = true;
        script["setup"]!["actions"] = JsonNode.Parse("""
            [{"type":"tracker.set","id":"threat","value":10},{"type":"tracker.set","id":"threat-level","value":1}]
            """);
        var units = package["units"]!.AsArray();
        units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!["figures"] = 1;
        var second = units.Single(unit => (string?)unit!["id"] == "p1-unit-2")!;
        second["figures"] = 1;
        second["cost"] = 2;
        package["effects"] = JsonNode.Parse("""
            [{"id":"dispatch-level","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"script","timing":["mission.start"],"operations":[
                {"type":"modifyThreatLevel","delta":1,"duration":{"type":"task"}}]},
             {"id":"dispatch-window","schemaVersion":1,"source":{"kind":"card","ref":"p1-card-01"},
              "mode":"triggered","timing":["activation.groupEnd"],"operations":[
                {"type":"openDeploymentWindow","maxTotalCost":{"sum":[{"ref":"threat-level"},2]},"optionalDeployment":true}]},
             {"id":"dispatch-discount","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"triggered","timing":["deploy.cost"],
              "conditions":{"type":"compare","ref":"deploy.unitDefId","operator":"eq","value":"p1-unit-1"},
              "operations":[{"type":"modifyCost","costKind":"deploy","delta":-2,"limit":2,
                "target":{"kind":"playerChoice","selector":"deploy.figure"}}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        await officer.Apply(new { type = "card.add", zoneId = "p1-play", defId = "p1-card-01" }, token);
        await officer.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var staging = await officer.Apply(new { type = "group.create", unitDefId = "p1-unit-2", owner = "p1" }, token);
        var firstGroup = staging.Groups.Single(group => group.UnitDefId == "p1-unit-1"
            && DeployableFigure(staging, group.Id));
        var secondGroup = staging.Groups.Single(group => group.UnitDefId == "p1-unit-2");
        var heroGroup = initial.Groups.First(group => group.Owner == "p2");
        await hero.Apply(new { type = "activation.start", groupId = heroGroup.Id }, token);
        var opened = await hero.Apply(new { type = "activation.end" }, token);
        Assert.Equal("p1", opened.Action.DeploymentWindowSeat);
        Assert.Equal("activation", opened.Action.Phase);
        var officerView = await officer.View(view => view.Seq == opened.Seq, token);
        Assert.Contains(firstGroup.Id, DeploymentCandidates(officerView));
        Assert.Contains(secondGroup.Id, DeploymentCandidates(officerView));

        var cell = new[] { new { x = 0, y = 0 } };
        var choosing = await officer.Apply(new { type = "status.deploy", groupId = firstGroup.Id, cells = cell }, token);
        var choice = Assert.IsType<ChoiceView>(choosing.Action.Choice);
        var placed = await officer.Apply(new { type = "choice.resolve", choiceId = choice.Id,
            optionId = Assert.Single(choice.Options!).Id, seq = choosing.Seq, requestId = "dispatch-discount" }, token);
        Assert.Equal(Threat(opened) - 3, Threat(placed));
        Assert.DoesNotContain(secondGroup.Id, DeploymentCandidates(placed));
        var secondOrder = new { type = "status.deploy", groupId = secondGroup.Id, cells = new[] { new { x = 1, y = 0 } } };
        Assert.Contains("剩余费用上限 1", (await officer.Do(secondOrder, token)).Error);

        var undone = await officer.Apply(new { type = "undo" }, token);
        Assert.Equal(Threat(opened), Threat(undone));
        Assert.Contains(secondGroup.Id, DeploymentCandidates(undone));
        var deployed = await officer.Apply(secondOrder, token);
        Assert.Equal(Threat(opened) - 2, Threat(deployed));
        var closed = await officer.Apply(new { type = "status.deployDone" }, token);
        Assert.Null(closed.Action.DeploymentWindowSeat);
        Assert.Equal("p1", closed.Action.ActiveSeat);

        static bool DeployableFigure(TableView view, string groupId) =>
            view.Figures.Any(figure => figure.GroupId == groupId && figure.X is null);
        static string[] DeploymentCandidates(TableView view) =>
            Assert.Single(view.Action.Available, option => option.Type == "status.deploy").TargetIds!;
    }

    [Fact]
    public async Task FreeDeploymentFromBeforeGroupActivationResumesForTheOriginalSeat()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["statusPlacementAnywhere"] = true;
        package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-2")!["figures"] = 1;
        package["effects"] = JsonNode.Parse("""
            [{"id":"reserve-support","schemaVersion":1,"source":{"kind":"card","ref":"p1-card-01"},
              "mode":"triggered","timing":["activation.beforeStart"],
              "cost":{"type":"action","amount":0,"optional":true},
              "conditions":{"type":"all","all":[
                {"type":"cardState","ref":"self","state":"ready"},
                {"type":"compare","ref":"activation.seat","operator":"eq","value":"p2"}]},
              "operations":[
                {"type":"deployOpenGroupFree","prompt":"选择免费部署组","unitDefIds":["p1-unit-2"]},
                {"type":"exhaust","card":"self"}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        var ready = await officer.Apply(new { type = "card.add", zoneId = "p1-play", defId = "p1-card-01" }, token);
        var heroGroup = initial.Groups.First(group => group.Owner == "p2");
        var start = new { type = "activation.start", groupId = heroGroup.Id };
        var withoutReserve = await hero.Apply(start, token);
        Assert.Equal(heroGroup.Id, withoutReserve.Activation?.GroupId);
        Assert.Null(withoutReserve.Action.Choice);
        var restored = await hero.Apply(new { type = "undo" }, token);
        var readyAgain = await officer.View(view => view.Seq == restored.Seq, token);
        Assert.False(Card(readyAgain).Exhausted);

        var staging = await officer.Apply(new { type = "group.create", unitDefId = "p1-unit-2", owner = "p1" }, token);
        var reserve = Assert.Single(staging.Groups, group => group.UnitDefId == "p1-unit-2");
        var waiting = await hero.Apply(start, token);
        Assert.Null(waiting.Activation);
        var placing = await officer.View(view => view.Seq == waiting.Seq && view.Action.Choice is not null, token);
        Assert.Contains(placing.Action.Choice!.Options!, option => option.Id == "pay");
        Assert.False(Card(placing).Exhausted);
        Assert.Null(Assert.Single(placing.Figures, figure => figure.GroupId == reserve.Id).X);
        var beforePlacement = placing;
        while (placing.Action.Choice is { } choice)
        {
            beforePlacement = placing;
            placing = await officer.Apply(new { type = "choice.resolve", choiceId = choice.Id,
                optionId = choice.Options![0].Id, seq = placing.Seq, requestId = $"deploy-{choice.Id}" }, token);
        }

        Assert.True(Card(placing).Exhausted);
        Assert.Equal(Threat(ready), Threat(placing));
        Assert.NotNull(Assert.Single(placing.Figures, figure => figure.GroupId == reserve.Id).X);
        Assert.Equal(heroGroup.Id, placing.Activation?.GroupId);
        Assert.Equal("p2", placing.Activation?.Seat);
        Assert.Equal(waiting.Seq + 1, placing.Seq);

        var again = await officer.Apply(new { type = "undo" }, token);
        Assert.Equal(beforePlacement.Action.Choice!.Id, again.Action.Choice!.Id);
        Assert.Null(again.Activation);
        Assert.Null(Assert.Single(again.Figures, figure => figure.GroupId == reserve.Id).X);
        Assert.Equal(Threat(ready), Threat(again));
        var resumed = await officer.Apply(new { type = "choice.resolve", choiceId = again.Action.Choice.Id,
            optionId = again.Action.Choice.Options![0].Id, seq = again.Seq, requestId = "deploy-again" }, token);
        Assert.Equal(heroGroup.Id, resumed.Activation?.GroupId);
        Assert.Equal("p2", resumed.Activation?.Seat);
        Assert.Equal(Threat(ready), Threat(resumed));

        static CardView Card(TableView view) =>
            Assert.Single(view.Zones.Single(zone => zone.Id == "p1-play").Cards, card => card.DefId == "p1-card-01");
    }

    [Theory]
    [InlineData("required")]
    [InlineData("optional")]
    [InlineData("restricted")]
    [InlineData("too-close")]
    [InlineData("status")]
    public async Task SeatCompanionReDeploysOnlyInOptionalDeployment(string deployment)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"] = JsonNode.Parse("""
            [{"id":"west","name":"西门","cells":[[0,0]],"deployment":{"seat":"p1","active":true}},
             {"id":"east","name":"东门","cells":[[10,0]],"deployment":{"seat":"p1","active":true}}]
            """);
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p1-unit-2")!.DeepClone();
        unit["id"] = "practice-rover";
        unit["name"] = "练习无人车";
        unit["figures"] = 1;
        package["units"]!.AsArray().Add(unit);
        package["effects"] = JsonNode.Parse("""
            [{"id":"first-rover","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"script","timing":["mission.start"],
              "operations":[{"type":"deploySeatCompanion","unitDefId":"practice-rover"}]},
             {"id":"open-support-window","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"script","timing":["activation.groupEnd"],"operations":[{"type":"openDeploymentWindow"}]},
             {"id":"replace-rover","schemaVersion":1,"source":{"kind":"card","ref":"p1-card-01"},
              "mode":"activated","timing":["effect.activate"],"cost":{"type":"action","amount":0,"exhaust":true},
              "operations":[{"type":"deploySeatCompanion","unitDefId":"practice-rover"}]}]
            """);
        var effects = package["effects"]!.AsArray();
        var windowOperation = effects[1]!["operations"]![0]!;
        windowOperation["optionalDeployment"] = deployment != "required";
        if (deployment == "too-close")
        {
            script["optionalDeploymentMinHeroDistance"] = 3;
            script["setup"]!["fixedHeroPlacements"] = JsonNode.Parse("""[{"unitDefId":"p2-unit-3","cell":[1,1]}]""");
            windowOperation["regionId"] = "west";
            windowOperation["strictRegion"] = true;
        }
        if (deployment == "restricted")
        {
            windowOperation["regionId"] = "east";
            windowOperation["strictRegion"] = true;
        }
        if (deployment == "status")
        {
            effects.RemoveAt(1);
            script["regions"]!.AsArray().Add(JsonNode.Parse(
                """{"id":"post","name":"岗亭","cells":[[3,1]]}"""));
            var guard = script["setup"]!["groups"]![0]!;
            guard["reserve"] = false;
            guard["regionId"] = "post";
            package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p1-unit-1")!["figures"] = 1;
            effects.Add(JsonNode.Parse("""
                {"id":"start-rover","schemaVersion":1,"source":{"kind":"card","ref":"p1-card-01"},
                 "mode":"triggered","timing":["activation.start"],
                 "operations":[{"type":"insertCompanionActivation","hostScope":"friendly","unitDefId":"practice-rover"}]}
                """));
            effects.Add(JsonNode.Parse("""
                {"id":"ready-rover","schemaVersion":1,"source":{"kind":"card","ref":"p1-card-01"},
                 "mode":"activated","timing":["effect.activate"],
                 "operations":[{"type":"readyGroup","groupRef":"source.companionGroup.practice-rover"}]}
                """));
        }
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var opening = await officer.Join(room, "指挥员", "p1", token);
        Assert.Equal(new[] { "cell:0:0", "cell:10:0" }, opening.Action.Choice!.Options!.Select(item => item.Id));
        var placed = await Resolve(opening, "cell:0:0");
        var first = Assert.Single(placed.Groups, group => group.SeatCompanion);
        Assert.Equal(0, Assert.Single(placed.Figures, figure => figure.GroupId == first.Id).X);
        Assert.Null(first.CompanionOfFigureId);

        var ready = await officer.Apply(new { type = "card.add", zoneId = "p1-play", defId = "p1-card-01" }, token);
        Assert.DoesNotContain(ready.Action.Available, item => item.Type == "effect.activate");
        var heroGroup = placed.Groups.First(group => group.Owner == "p2");
        await hero.Apply(new { type = "activation.start", groupId = heroGroup.Id }, token);
        var afterHero = await hero.Apply(new { type = "activation.end" }, token);
        var deploymentView = await officer.View(view => view.Seq == afterHero.Seq, token);
        if (deployment == "status")
        {
            var guard = Assert.Single(placed.Groups, group => group.UnitDefId == "p1-unit-1");
            Assert.DoesNotContain(deploymentView.Action.Available, option => option.Type == "activation.start" && option.Id == first.Id);
            var roverTurn = await officer.Apply(new { type = "activation.start", groupId = guard.Id }, token);
            Assert.Equal(first.Id, roverTurn.Activation!.GroupId);
            var resumed = await officer.Apply(new { type = "activation.end" }, token);
            Assert.Equal(guard.Id, resumed.Activation!.GroupId);
            Assert.True(resumed.Groups.Single(group => group.Id == first.Id).Activated);
            var readyEffect = Assert.Single(resumed.Action.Available, option => option.Type == "effect.activate");
            var reset = await officer.Apply(new { type = "effect.activate", effectId = readyEffect.Id }, token);
            Assert.False(reset.Groups.Single(group => group.Id == first.Id).Activated);
            deploymentView = await officer.Apply(new { type = "activation.end" }, token);
            if (deploymentView.Action.Phase != "status")
                deploymentView = await officer.Apply(new { type = "round.end" }, token);
            Assert.Equal("status", deploymentView.Action.Phase);
        }
        else
            Assert.Equal("p1", deploymentView.Action.DeploymentWindowSeat);
        Assert.DoesNotContain(afterHero.Action.Available, item => item.Type == "effect.activate");

        var act = deploymentView.Action.Available.SingleOrDefault(item => item.Type == "effect.activate");
        if (deployment is "required" or "too-close")
        {
            Assert.Null(act);
            Assert.False((await officer.Do(new { type = "effect.activate", effectId = "replace-rover" }, token)).Ok);
            return;
        }

        var move = await officer.Apply(new { type = "effect.activate", effectId = Assert.IsType<ActionOptionView>(act).Id }, token);
        var deployed = deployment == "restricted" ? move : await Resolve(move, "cell:10:0");
        Assert.Null(deployed.Action.Choice);
        var replacement = Assert.Single(deployed.Groups, group => group.SeatCompanion);
        Assert.NotEqual(first.Id, replacement.Id);
        Assert.DoesNotContain(deployed.Figures, figure => figure.GroupId == first.Id);
        Assert.Equal(10, Assert.Single(deployed.Figures, figure => figure.GroupId == replacement.Id).X);
        Assert.True(Assert.Single(deployed.Zones.Single(zone => zone.Id == "p1-play").Cards).Exhausted);
        Assert.DoesNotContain(deployed.Action.Available, item => item.Type == "effect.activate");

        Task<TableView> Resolve(TableView view, string optionId) => officer.Apply(
            new { type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId, seq = view.Seq,
                requestId = Guid.NewGuid().ToString() }, token);
    }

    [Theory]
    [InlineData(false, false, "side")]
    [InlineData(true, false, "side")]
    [InlineData(true, true, "side")]
    [InlineData(true, true, "story")]
    public async Task OptionalDeploymentResponseSelectsEnemyAfterMovement(bool optional, bool storyWindow, string missionKind)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var book = package["storybooks"]![0]!;
        book["missions"]![0]!["kind"] = missionKind;
        if (missionKind == "story")
            book["flow"] = JsonNode.Parse("""{"start":"patrol","steps":[{"id":"patrol","kind":"mission","missionId":"crate-run"}]}""");
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["actions"] = JsonNode.Parse("""[{"type":"tracker.set","id":"threat","value":10}]""");
        script["statusPlacementAnywhere"] = true;
        var support = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-2")!;
        support["figures"] = 1;
        support["cost"] = 4;
        package["effects"] = JsonNode.Parse("""
            [{"id":"call-support","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"script","timing":["activation.groupEnd"],
              "operations":[{"type":"openDeploymentWindow"}]},
             {"id":"support-discount","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"triggered","timing":["deploy.cost"],
              "conditions":{"type":"compare","ref":"deploy.optional","operator":"eq","value":true},
              "operations":[{"type":"modifyCost","costKind":"deploy","delta":-1,"limit":1,
                "target":{"kind":"context","selector":"deploy.figure"}}]},
             {"id":"advance-support","schemaVersion":1,"source":{"kind":"card","ref":"p1-card-01"},
              "mode":"triggered","timing":["deploy.after"],
              "cost":{"type":"action","amount":0,"optional":true},
              "conditions":{"type":"all","all":[
                {"type":"compare","ref":"deploy.optional","operator":"eq","value":true},
                {"type":"compare","ref":"mission.kind","operator":"eq","value":"side"}]},
              "operations":[
                {"type":"move","points":2,"allowStay":true,"resolveMovementHooks":true,
                  "target":{"kind":"context","selector":"deploy.figure"},
                  "destination":{"kind":"playerChoice","objectKind":"space"}},
                {"type":"damage","amount":1,"target":{"kind":"playerChoice","objectKind":"figure",
                  "anchor":"deploy.figure","range":1,"relation":"enemy"}},
                {"type":"exhaust","card":"self"}]}]
            """);
        package["effects"]![0]!["operations"]![0]!["optionalDeployment"] = optional;
        if (storyWindow)
        {
            package["effects"]!.AsArray().RemoveAt(0);
            script["events"]![0]!["actions"] = JsonNode.Parse("""
                [{"type":"deploy.openWindow","optionalDeployment":true}]
                """);
        }
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        var heroFigure = initial.Figures.First(figure => figure.Owner == "p2");
        await hero.Apply(new { type = "figure.move", figureId = heroFigure.Id, x = 3, y = 0, reason = "演练就位" }, token);
        await officer.Apply(new { type = "card.add", zoneId = "p1-play", defId = "p1-card-01" }, token);
        var staging = await officer.Apply(new { type = "group.create", unitDefId = "p1-unit-2", owner = "p1" }, token);
        var reserve = Assert.Single(staging.Groups, group => group.UnitDefId == "p1-unit-2");
        if (storyWindow)
            await officer.Apply(new { type = "story.trigger", eventId = "check" }, token);
        else
        {
            await hero.Apply(new { type = "activation.start", groupId = heroFigure.GroupId }, token);
            await hero.Apply(new { type = "activation.end" }, token);
        }
        var deployed = await officer.Apply(new { type = "status.deploy", groupId = reserve.Id,
            cells = new[] { new { x = 0, y = 0 } } }, token);
        var responds = optional && missionKind == "side";
        if (responds)
        {
            var confirm = Assert.IsType<ChoiceView>(deployed.Action.Choice);
            deployed = await officer.Apply(new { type = "choice.resolve", choiceId = confirm.Id,
                optionId = "pay", seq = deployed.Seq, requestId = "confirm-advance" }, token);
            var move = Assert.IsType<ChoiceView>(deployed.Action.Choice);
            var destination = Assert.Single(move.Options!, option => option.Id == "cell:2:0");
            deployed = await officer.Apply(new { type = "choice.resolve", choiceId = move.Id,
                optionId = destination.Id, seq = deployed.Seq, requestId = "advance" }, token);
        }

        Assert.Null(deployed.Action.Choice);
        Assert.Equal(optional ? 7 : 6, Threat(deployed));
        Assert.Equal(responds ? 2 : 0, Assert.Single(deployed.Figures, figure => figure.GroupId == reserve.Id).X);
        Assert.Equal(responds ? 1 : 0, deployed.Figures.Single(figure => figure.Id == heroFigure.Id).Damage);
        Assert.Equal(responds, Assert.Single(deployed.Zones.Single(zone => zone.Id == "p1-play").Cards).Exhausted);
    }

    private static int Threat(TableView view) => view.Trackers.Single(item => item.Id == "threat").Value;
}

using Microsoft.Extensions.DependencyInjection;
using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Tactable.Server.Table;
using PreparationGame = Tactable.Server.Tests.CampaignAgendaTests.PreparationGame;

namespace Tactable.Server.Tests;

public sealed class OpeningHeroPlacementTests
{
    [Fact]
    public async Task SetupDistributesMarkersBeforeChoosingHeroPositions()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var script = package["scenarios"]!.AsArray().Single(item => (string?)item!["id"] == "supplies")!["script"]!;
            script["chooseOpeningHeroPlacement"] = true;
            script["setup"]!["beforeHeroPlacementCount"] = 1;
            script["setup"]!["actions"] = JsonNode.Parse("""[{"type":"event.run","eventId":"deal"}]""");
            script["events"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"deal","name":"分配工具","audience":"p2","when":{"type":"manual"},"actions":[]}
                """));
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"tools","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
                 "mode":"script","timing":["mission.event"],
                 "conditions":{"type":"compare","ref":"mission.eventId","operator":"eq","value":"deal"},
                 "operations":[
                    {"type":"choose","choiceId":"tool","required":true,"prompt":"谁拿工具",
                     "source":{"kind":"playerChoice","seat":"p2","objectKind":"hero"}},
                    {"type":"changeMarker","markerId":"tools","label":"工具","delta":1,
                     "target":{"kind":"context","selector":"choice.tool","objectKind":"figure"}}]}
                """));
        });
        await game.JoinHero();
        var room = await game.Open("first");
        await using var hero = new TableSession(app, game.HeroId);
        var table = await hero.Connect(room, "运输队", game.Token);
        Assert.Equal("谁拿工具", table.Action.Choice?.Prompt);
        Assert.All(table.Figures.Where(f => f.Owner == "p2"), f => Assert.Null(f.X));
        var choice = table.Action.Choice!.Options![0];
        var next = await Pick(hero, table, choice.Id, game.Token);
        Assert.Equal("story.chooseOpeningHero", next.Action.Choice?.Kind);
        var holder = Assert.Single(next.Figures, f => f.Markers?.Any(m => m.Id == "tools" && m.Count == 1) == true);
        Assert.Equal(choice.Id, holder.Id);
    }

    [Fact]
    public async Task SavedOrderAndPartlyPlacedOpeningUseOnlyTheHeroesRequiredByTheMission()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["chooseOpeningHeroPlacement"] = true;
        script["regions"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"entrance","name":"入口","cells":[[5,4]],"deployment":{"seat":"p2","active":true}}
            """));
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        var first = initial.Groups.Single(g => g.Label == "巡线员");
        var other = initial.Groups.Single(g => g.Owner == "p2" && g.Id != first.Id);
        var waiting = await Pick(hero, initial, first.Id, token);
        Assert.Equal("story.placeCell", waiting.Action.Choice!.Kind);
        Assert.DoesNotContain(waiting.Action.Choice.Options!, option => option.Id == "5,4");

        // 用两人正常摆位生成旧格式的排位和选格快照，再按要求首人不部署的任务恢复。
        var saved = Assert.Single(app.Services.GetRequiredService<RoomStore>().LoadActive(), r => r.RoomId == room);
        var effect = new EffectDef("stow", 1, new("mission", "crate-run"), "script", ["mission.start"],
            [new("returnGroup") { Arguments = new() { ["groupRef"] = System.Text.Json.JsonSerializer.SerializeToElement("scout") } }]);
        saved = saved with { Package = saved.Package with { Effects = [effect] } };
        var undo = saved.UndoSnapshots.Last();
        Assert.Equal(OpeningHeroPlacement.ChooseHero, undo.PendingBatch!.Choice!.HandlerId);
        foreach (var (board, batch) in new[] { (saved.Board, saved.PendingBatch!), (undo.Board, undo.PendingBatch!) })
        {
            var id = batch.Choice!.Id;
            OpeningHeroPlacement.RestorePlacement(saved, board, batch);
            Assert.Equal(id, batch.Choice!.Id);
            Assert.Equal(OpeningHeroPlacement.PlaceHero, batch.Choice.HandlerId);
            Assert.Equal(Assert.Single(other.FigureIds), batch.Choice.Placement!.FigureId);
            Assert.Equal("5,4", Assert.Single(batch.Choice.Options).Id);
            Assert.Null(board.Figures.Single(f => f.GroupId == first.Id).X);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpeningActionsRunOnceAcrossRestartAndHeroPlacement(bool oldRoom)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        SplitOpening(script);
        script["regions"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"camp","name":"山谷营地","cells":[[5,4]],"deployment":{"seat":"p1","active":true}}
            """));
        // 旧快照没有分段字段，保存时已在摆英雄。恢复后要补跑一次完整设置。
        if (!oldRoom)
            script["setup"]!["beforeHeroPlacementCount"] = 4;
        script["setup"]!["actions"] = JsonNode.Parse("""
            [{"type":"region.setActive","regionId":"camp","active":false},
             {"type":"region.setActive","regionId":"camp","active":true},
             {"type":"tracker.adjust","id":"threat","delta":3},{"type":"deploy.openWindow"},
             {"type":"tracker.adjust","id":"threat","delta":1}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token, 2);
        var first = await hero.Connect(room, "运输队", token);
        Assert.All(first.Figures.Where(f => f.Owner == "p2"), f => Assert.Null(f.X));
        Assert.Equal(2, first.Story!.DeployRegions!.Length);
        Assert.DoesNotContain(first.Log, entry => entry.Text.Contains("山谷营地"));
        Assert.All(first.Story.DeployRegions, r => Assert.Equal("p2", r.Deployment!.Seat));
        Assert.Equal(oldRoom ? null : "p1", first.Action.WaitingFor);
        var before = first.Trackers.Single(t => t.Id == "threat").Value;

        await using var restarted = new TactableApp(app.DataPath);
        await using var officer = new TableSession(restarted);
        var view = await officer.Join(room, "守卫", "p1", token);
        Assert.Contains(view.Story!.DeployRegions!, r => r.Id == "camp");
        if (!oldRoom)
            await officer.Apply(new { type = "status.deployDone" }, token);
        await using var restored = new TableSession(restarted, hero.PlayerId);
        var placing = await restored.Connect(room, "运输队", token);
        Assert.Equal("story.chooseOpeningHero", placing.Action.Choice?.Kind);
        var next = await Pick(restored, placing, placing.Action.Choice!.Options![0].Id, token);
        Assert.Equal(placing.Seq + 1, next.Seq);
        var done = await PlaceRemaining(restored, next, token);
        Assert.Equal(before + (oldRoom ? 4 : 1), done.Trackers.Single(t => t.Id == "threat").Value);
        Assert.Equal(oldRoom ? "p1" : null, done.Action.DeploymentWindowSeat);
        Assert.All(done.Figures.Where(f => f.Owner == "p2"), f => Assert.NotNull(f.X));
        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.Equal("story.chooseOpeningHero", undone.Action.Choice?.Kind);
        Assert.Equal(before, undone.Trackers.Single(t => t.Id == "threat").Value);
    }

    [Fact]
    public async Task PrivateMarkerChoicePrecedesHeroCellsAndOrdinarySetup()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            package["tokens"]!.AsArray().Add(JsonNode.Parse("""{"id":"opening-beacon","name":"信标"}"""));
            var script = package["scenarios"]!.AsArray().Single(item => (string?)item!["id"] == "supplies")!["script"]!;
            script["chooseOpeningHeroPlacement"] = true;
            script["setup"]!["beforeHeroPlacementEventId"] = "deal";
            script["setup"]!["beforeHeroPlacementCount"] = 1;
            script["setup"]!["actions"] = JsonNode.Parse("""
                [{"type":"token.place","ref":"hidden","defId":"opening-beacon","x":4,"y":1,"audience":"p1"},
                 {"type":"token.place","ref":"public","defId":"opening-beacon","x":3,"y":1}]
                """);
            var events = script["events"]!.AsArray();
            events.Add(JsonNode.Parse("""
                {"id":"deal","name":"选择信标","audience":"p1","when":{"type":"manual"},
                 "choice":{"seat":"p1","options":["east","west"]}}
                """));
            events.Add(JsonNode.Parse("""
                {"id":"east","name":"东","audience":"p1","mode":"manual","when":{"type":"manual"},
                 "hint":{"text":"东"},"actions":[{"type":"token.place","ref":"east-mark","defId":"opening-beacon","x":2,"y":1,"audience":"p1"}]}
                """));
            events.Add(JsonNode.Parse("""
                {"id":"west","name":"西","audience":"p1","mode":"manual","when":{"type":"manual"},
                 "hint":{"text":"西"},"actions":[{"type":"token.place","ref":"west-mark","defId":"opening-beacon","x":1,"y":1,"audience":"p1"}]}
                """));
        });
        await game.JoinHero();
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        var first = await officer.Connect(room, "守卫", game.Token);
        Assert.Equal("story.event", first.Action.Choice?.Kind);
        Assert.All(first.Figures.Where(f => f.Owner == "p2"), f => Assert.Null(f.X));
        var selected = await Pick(officer, first, "east", game.Token);
        Assert.DoesNotContain(first.Tokens, t => t.DefId == "opening-beacon");
        Assert.Equal(new[] { 2, 4 }, selected.Tokens.Where(t => t.DefId == "opening-beacon").Select(t => t.X).Order());
        await using var hero = new TableSession(app, game.HeroId);
        var view = await hero.Connect(room, "运输队", game.Token);
        Assert.DoesNotContain(view.Tokens, t => t.DefId == "opening-beacon");
        Assert.Equal("story.chooseOpeningHero", view.Action.Choice?.Kind);
        Assert.Equal("先把哪名英雄放进部署区？", view.Action.Choice?.Prompt);
        Assert.Null(view.Action.Choice?.WaitText);
        Assert.Equal("摆放英雄", selected.Action.Choice?.WaitText);
        view = await Pick(hero, view, view.Action.Choice!.Options![0].Id, game.Token);
        view = await PlaceRemaining(hero, view, game.Token);
        Assert.Null(view.Action.Choice);
        Assert.Equal(3, Assert.Single(view.Tokens, t => t.DefId == "opening-beacon").X);
    }

    [Fact]
    public async Task MissingOpeningMarkerEventIsRejected()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["setup"]!["beforeHeroPlacementEventId"] = "missing";
        using var response = await StoryDataTests.Import(http, package);
        Assert.False(response.IsSuccessStatusCode);
        Assert.Contains("beforeHeroPlacementEventId", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    public async Task HeroesChooseTheirOrderAndNearestOpeningCells(bool? choosePlacement)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            package["tokens"]!.AsArray().Add(JsonNode.Parse("""{"id":"entrance","name":"入口"}""")!);
            var scenario = package["scenarios"]!.AsArray().Single(item => (string?)item!["id"] == "supplies")!;
            if (choosePlacement.HasValue)
                scenario["script"]!["chooseOpeningHeroPlacement"] = choosePlacement.Value;
            scenario["tokens"]!.AsArray().Add(JsonNode.Parse("""{"defId":"entrance","x":5,"y":4}""")!);
        });
        await game.JoinHero();

        var package = await game.OfficerHttp.GetFromJsonAsync<JsonObject>("/api/packages/story-test", game.Token);
        var heroZone = package!["scenarios"]!.AsArray().Single(scenario =>
            (string?)scenario!["id"] == "supplies")!["zones"]!.AsArray().Single(zone =>
            (string?)zone!["seat"] == "p2")!["cells"]!.AsArray()
            .Select(cell => $"{(int)cell![0]!},{(int)cell[1]}").ToHashSet();

        var room = await game.Open("first");
        await using var hero = new TableSession(app, game.HeroId);
        var opening = await hero.Connect(room, "运输队", game.Token);
        var chooseOrder = Assert.IsType<ChoiceView>(opening.Action.Choice);
        Assert.Equal("story.chooseOpeningHero", chooseOrder.Kind);
        var heroGroups = opening.Groups.Where(group => group.Owner == "p2").ToArray();
        Assert.Equal(2, heroGroups.Length);
        Assert.Equal(heroGroups.Select(group => group.Id).Order(), chooseOrder.Options!.Select(option => option.Id).Order());

        var selectedFirst = await Pick(hero, opening, heroGroups[1].Id, game.Token);
        var placeFirst = Assert.IsType<ChoiceView>(selectedFirst.Action.Choice);
        Assert.Equal("story.placeCell", placeFirst.Kind);
        Assert.All(selectedFirst.Figures.Where(figure => figure.Owner == "p2"), figure => Assert.Null(figure.X));
        Assert.All(placeFirst.Options!, option =>
        {
            Assert.DoesNotContain(option.Id, heroZone);
            Assert.True(option.Cell is { } cell && option.Id == $"{cell.X},{cell.Y}");
            var coordinates = option.Id.Split(',').Select(int.Parse).ToArray();
            Assert.InRange(Math.Abs(coordinates[0] - 5), 0, 1);
            Assert.InRange(Math.Abs(coordinates[1] - 4), 0, 1);
        });
        var firstCell = placeFirst.Options![0].Id;
        var chooseNext = selectedFirst;
        while (chooseNext.Action.Choice is { Placement: { } placing } choice
            && heroGroups[1].FigureIds.Contains(placing.FigureId))
            chooseNext = await Pick(hero, chooseNext, choice.Options![0].Id, game.Token);
        Assert.Contains("5,4", FigureCells(chooseNext, heroGroups[1].Id));
        Assert.Contains(firstCell, FigureCells(chooseNext, heroGroups[1].Id));
        Assert.All(FigureGroup(chooseNext, heroGroups[0].Id), figure => Assert.Null(figure.X));

        var placeNext = Assert.IsType<ChoiceView>(chooseNext.Action.Choice);
        Assert.Equal("story.placeCell", placeNext.Kind);
        Assert.Contains(placeNext.Placement!.FigureId, heroGroups[0].FigureIds);
        Assert.DoesNotContain(placeNext.Options!, option => option.Id == firstCell);
        Assert.All(placeNext.Options!, option =>
        {
            var coordinates = option.Id.Split(',').Select(int.Parse).ToArray();
            Assert.InRange(Math.Abs(coordinates[0] - 5), 0, 1);
            Assert.InRange(Math.Abs(coordinates[1] - 4), 0, 1);
        });
        var ready = await PlaceRemaining(hero, chooseNext, game.Token);

        Assert.Null(ready.Action.Choice);
        var placedFigures = heroGroups.SelectMany(group => FigureGroup(ready, group.Id)).ToArray();
        Assert.All(placedFigures, figure => Assert.NotNull(figure.X));
        Assert.Equal(placedFigures.Length, placedFigures.Select(figure => $"{figure.X},{figure.Y}").Distinct().Count());
    }

    [Fact]
    public async Task OpeningAllyFillsNearestFreeCellsAroundTheEntranceInsteadOfTheHeroZone()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            package["tokens"]!.AsArray().Add(JsonNode.Parse("""{"id":"entrance","name":"入口"}""")!);
            var scenario = package["scenarios"]!.AsArray().Single(item => (string?)item!["id"] == "supplies")!;
            scenario["tokens"]!.AsArray().Add(JsonNode.Parse("""{"defId":"entrance","x":5,"y":4}""")!);
            package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p2-unit-2")!["figures"] = 3;
            package["cards"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"survey-pass","name":"测绘通行证","deck":"奖励","side":"p2",
                 "preparation":{"deploymentOnly":true,"allyUnitDefId":"p2-unit-2"}}
                """));
        });
        await game.JoinHero();
        await game.Change(game.HeroHttp, "adjust", new
        {
            reason = "补记已获盟友", addCards = new[] { new { cardDefId = "survey-pass" } }
        });
        var room = await game.Open("first");
        await using var hero = new TableSession(app, game.HeroId);
        var view = await hero.Connect(room, "运输队", game.Token);
        while (view.Action.Choice is { Kind: "story.chooseOpeningHero" or "story.placeCell" } opening)
            view = await Pick(hero, view, opening.Options![0].Id, game.Token);
        view = await Pick(hero, view, "unit:p2-unit-2", game.Token);
        var cells = view.Action.Choice!.Options!;
        Assert.True(cells.Length > 1);
        Assert.All(cells, option =>
        {
            Assert.True(option.Cell is { } cell && Math.Max(Math.Abs(cell.X - 5), Math.Abs(cell.Y - 4)) == 1);
        });
        var next = await Pick(hero, view, cells[0].Id, game.Token);
        var saved = Assert.Single(app.Services.GetRequiredService<RoomStore>().LoadActive(), r => r.RoomId == room);
        var batch = saved.PendingBatch!;
        var choice = batch.Choice!;
        Assert.Equal(cells[0].Cell, choice.Placement!.SelectedCells[0]);
        var second = choice.Placement.SelectedCells[1];
        // 模拟旧房已选近格后又选了一个远格。只撤回远格，保留第一个选择。
        var data = JsonNode.Parse(choice.Data!.Value.GetRawText())!;
        data["cells"]![1] = new JsonObject { ["x"] = 0, ["y"] = 0 };
        batch.Choice = choice with { Data = System.Text.Json.JsonSerializer.SerializeToElement(data), Options = [] };
        OpeningAllies.RestorePlacement(saved, saved.Board, batch);
        Assert.Equal(choice.Id, batch.Choice!.Id);
        Assert.Equal(cells[0].Cell, Assert.Single(batch.Choice.Placement!.SelectedCells));
        Assert.Equal(second, Assert.Single(batch.Choice.Options).Cell);
        while (next.Action.Choice is { } placement)
        {
            Assert.DoesNotContain(placement.Options!, option => option.Cell == cells[0].Cell);
            next = await Pick(hero, next, placement.Options![0].Id, game.Token);
        }
        var allies = next.Figures.Where(f => f.UnitDefId == "p2-unit-2").ToArray();
        Assert.Equal(3, allies.Length);
        Assert.All(allies, f => Assert.NotNull(f.X));
        Assert.NotEqual((allies[0].X, allies[0].Y), (allies[1].X, allies[1].Y));
    }

    [Fact]
    public async Task IncludingAnOpeningAllyRequiresOffMapPlacement()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["events"]![0]!["actions"] = JsonNode.Parse("""
            [{"type":"hero.place","includeOpeningAlly":true,"placement":{"seat":"p2"}}]
            """);
        using var response = await StoryDataTests.Import(http, package);
        Assert.False(response.IsSuccessStatusCode);
        Assert.Contains("hero.place", await response.Content.ReadAsStringAsync());
    }

    private static void ConfigureAlly(JsonObject package)
    {
        var units = package["units"]!.AsArray();
        units.Single(item => (string?)item!["id"] == "p2-unit-1")!["figures"] = 2;
        units.Single(item => (string?)item!["id"] == "p2-unit-2")!["figures"] = 1;
        package["cards"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"survey-crew-clearance","name":"测绘队通行证","deck":"奖励","side":"p2",
             "preparation":{"deploymentOnly":true,"allyUnitDefId":"p2-unit-2"}}
            """));
    }

    private static async Task AwardAlly(PreparationGame game)
    {
        await game.JoinHero();
        await game.Change(game.HeroHttp, "adjust", new
        {
            reason = "补记已获盟友", addCards = new[] { new { cardDefId = "survey-crew-clearance" } }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AssignedRolesShareActivationSlotsAndTestBeforeReturningToMap(bool extra)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            foreach (var unit in package["units"]!.AsArray().Where(item => (string?)item!["id"] is "p2-unit-1" or "p2-unit-3"))
            {
                unit!["figures"] = 1;
                unit["fixedAttributeSuccesses"] = 1;
            }
            if (extra)
            {
                package["cards"]!.AsArray().Add(JsonNode.Parse("""
                    {"id":"training","name":"实训","deck":"奖励","side":"p2","preparation":{"heroMods":{"activation":"extra"}}}
                    """));
                package["storybooks"]![0]!["preparation"]!["startingAwards"] = JsonNode.Parse("""
                    [{"heroCount":2,"eachHeroCardIds":["training"]}]
                    """);
            }
            var script = package["scenarios"]![0]!["script"]!;
            script["mapStages"] = JsonNode.Parse("""
                [{"id":"yard","map":{"id":"yard","name":"货场","width":6,"height":4,
                  "terrain":["......","......","......","......"],"edges":[]}}]
                """);
            script["events"] = JsonNode.Parse("""
                [{"id":"return","name":"转场","audience":"p2","when":{"type":"round","timing":"statusStart"},
                  "actions":[{"type":"map.switch","stageId":"yard","reset":true},
                    {"type":"hero.assignRole","id":"sort","roleLabel":"分拣"},
                    {"type":"hero.assignRole","id":"sort","roleLabel":"分拣"},
                    {"type":"hero.assignRole","id":"check","roleLabel":"验货"},
                    {"type":"hero.assignRole","id":"pack","roleLabel":"打包"},
                    {"type":"hero.assignRole","id":"load","roleLabel":"搬运"}]}]
                """);
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"sort-check","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
                  "mode":"passive","timing":["mission.event"],
                  "conditions":{"type":"compare","ref":"mission.eventId","operator":"eq","value":"return"},
                  "operations":[{"type":"test","heroRole":"sort","attribute":"focus","difficulty":1},
                                {"type":"test","heroRole":"check","attribute":"focus","difficulty":1}]}
                """));
        });
        await game.JoinHero();
        var room = await game.Open("first");
        await using var hero = new TableSession(app, game.HeroId);
        var table = await hero.Connect(room, "运输队", game.Token);
        table = await hero.Apply(new { type = "round.end" }, game.Token);
        var first = table.Action.Choice!.Options![0].Id;
        var second = table.Action.Choice.Options[1].Id;
        foreach (var id in extra ? new[] { first, first, second, second } : new[] { first, second })
        {
            Assert.Equal("story.assignRole", table.Action.Choice?.Kind);
            if (id == second)
                Assert.Equal(second, Assert.Single(table.Action.Choice!.Options!).Id);
            table = await Pick(hero, table, id, game.Token);
        }
        Assert.All(table.Figures.Where(f => f.Owner == "p2"), f => Assert.Null(f.X));
        Assert.Equal(new[] { first, extra ? first : second }, table.Rolls.Where(r => r.Test is not null).Select(r => r.AttackerFigureId));
    }

    [Fact]
    public async Task OfficerCanAssignRoleAndOnlyThatHeroMatchesTheSelector()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var script = package["scenarios"]![0]!["script"]!;
            script["events"] = JsonNode.Parse("""
                [{"id":"lead","name":"选择领队","when":{"type":"round","timing":"statusStart"},
                  "actions":[{"type":"hero.assignRole","id":"guide","roleLabel":"领队","chooseSeat":"p1",
                    "blockDeclarationWhenGuarded":true},
                    {"type":"figure.adjust","selector":{"heroRole":"guide"},"damage":1}]}]
                """);
        });
        await game.JoinHero();
        var room = await game.Open("first");
        await using var hero = new TableSession(app, game.HeroId);
        await hero.Connect(room, "运输队", game.Token);
        await hero.Apply(new { type = "round.end" }, game.Token);
        await using var officer = new TableSession(app, game.OfficerId);
        var table = await officer.Connect(room, "守卫", game.Token);
        Assert.Equal("story.assignRole", table.Action.Choice?.Kind);
        var options = table.Action.Choice!.Options!;
        Assert.True(options.Length >= 2);
        var chosen = options[1].Id;
        var after = await Pick(officer, table, chosen, game.Token);
        Assert.Equal(chosen, Assert.Single(after.Figures, f => f.Damage == 1).Id);
    }

    [Fact]
    public async Task RoleSupportRequiresAnAssignedRoleTest()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["effects"] = JsonNode.Parse("""
            [{"id":"inspect","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"passive","timing":["mission.event"],
              "operations":[{"type":"test","target":{"kind":"ally","objectKind":"figure"},
                             "attribute":"focus","difficulty":1,"adjacentAllies":true}]}]
            """);
        using var response = await StoryDataTests.Import(http, package);
        Assert.False(response.IsSuccessStatusCode);
        Assert.Contains("adjacentAllies", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RoleSupportIncludesAssignedHeroesAndStowedAllyOnlyDuringThatTest(bool onMap)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            ConfigureAlly(package);
            var tester = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p2-unit-1")!;
            tester["figures"] = 1;
            tester["fixedAttributeSuccesses"] = 1;
            package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p2-unit-3")!["strain"] = 4;
            var script = package["scenarios"]![0]!["script"]!;
            script["setup"]!["groups"]!.AsArray().Add(JsonNode.Parse("""
                {"ref":"clerk","unitDefId":"p2-unit-4","seat":"p2","cells":[[2,2]]}
                """));
            script["mapStages"] = JsonNode.Parse("""
                [{"id":"yard","map":{"id":"yard","name":"货场","width":6,"height":4,
                  "terrain":["..#...","..#...","..#...","..#..."],"edges":[]}}]
                """);
            script["events"] = JsonNode.Parse("""
                [{"id":"return","name":"转场","audience":"p2","when":{"type":"round","timing":"statusStart"},
                  "actions":[{"type":"map.switch","stageId":"yard","reset":true},
                    {"type":"hero.assignRole","id":"sort","roleLabel":"分拣"},
                    {"type":"hero.assignRole","id":"check","roleLabel":"验货"}]}]
                """);
            if (onMap)
            {
                var actions = script["events"]![0]!["actions"]!.AsArray();
                actions.Add(JsonNode.Parse("""
                    {"type":"hero.place","unitDefId":"p2-unit-1","placement":{"seat":"p2","nearest":true,
                      "origin":{"kind":"cell","cell":[0,0]}}}
                    """));
                actions.Add(JsonNode.Parse("""
                    {"type":"hero.place","unitDefId":"p2-unit-3","placement":{"seat":"p2","nearest":true,
                      "origin":{"kind":"cell","cell":[5,0]}}}
                    """));
            }
            var effects = package["effects"]!.AsArray();
            effects.Add(JsonNode.Parse("""
                {"id":"sort-check","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
                  "mode":"passive","timing":["mission.event"],
                  "conditions":{"type":"compare","ref":"mission.eventId","operator":"eq","value":"return"},
                  "operations":[{"type":"test","heroRole":"sort","attribute":"focus","difficulty":1,"adjacentAllies":true},
                                {"type":"test","heroRole":"sort","attribute":"focus","difficulty":1}]}
                """));
            foreach (var (kind, id, bonus) in new[] { ("card", "hero-start", 1), ("unit", "p2-unit-2", 2), ("unit", "p2-unit-4", 4) })
                effects.Add(JsonNode.Parse($$$"""
                    {"id":"support-{{{id}}}","schemaVersion":1,"mode":"passive","timing":["test.resolve"],
                     "source":{"kind":"{{{kind}}}","ref":"{{{id}}}",
                       "testScope":{"kind":"adjacent","relation":"ally","objectKind":"figure","lineOfSight":true}},
                     "conditions":{"type":"all","all":[{"type":"distance","ref":"test.figure","distance":1},
                                                       {"type":"lineOfSight","ref":"test.figure","lineOfSight":true}]},
                     "operations":[{"type":"modifyRoll","roll":"current","field":"successes","delta":{{{bonus}}}}]}
                    """));
            effects.Single(item => (string?)item!["id"] == "support-hero-start")!["cost"] =
                JsonNode.Parse("""{"amount":0,"strain":1}""");
        });
        await AwardAlly(game);
        var room = await game.Open("first");
        await using var hero = new TableSession(app, game.HeroId);
        var table = await hero.Connect(room, "运输队", game.Token);
        table = await Pick(hero, table, "unit:p2-unit-2", game.Token);
        table = await PlaceRemaining(hero, table, game.Token);
        await using var officer = new TableSession(app, game.OfficerId);
        await officer.Connect(room, "守卫", game.Token);
        await officer.Apply(new { type = "status.deployDone" }, game.Token);
        table = await hero.Apply(new { type = "round.end" }, game.Token);
        foreach (var id in new[] { "p2-unit-1", "p2-unit-3" })
            table = await Pick(hero, table, table.Figures.Single(f => f.UnitDefId == id).Id, game.Token);
        table = await PlaceRemaining(hero, table, game.Token);
        Assert.Equal(new[] { 4, 1 }, table.Rolls.Where(r => r.Test is not null).Select(r => r.Test!.Total));
        Assert.Equal(1, Assert.Single(table.Figures, f => f.UnitDefId == "p2-unit-3").Strain);
        Assert.Equal(onMap ? 2 : 0, table.Figures.Count(f => f.Owner == "p2" && f.X.HasValue));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MapSwitchReturnsTheOpeningAllyOnlyWhenRequested(bool include)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            ConfigureAlly(package);
            var script = package["scenarios"]![0]!["script"]!;
            script["setup"]!["groups"]!.AsArray().Add(JsonNode.Parse("""
                {"ref":"clerk","unitDefId":"p2-unit-4","seat":"p2","cells":[[2,2]]}
                """));
            script["mapStages"] = JsonNode.Parse("""
                [{"id":"yard","map":{"id":"yard","name":"货场","width":6,"height":4,
                  "terrain":["......","......","......","......"],"edges":[]}}]
                """);
            script["events"] = JsonNode.Parse("""
                [{"id":"return","name":"转场","when":{"type":"round","timing":"statusStart"},
                  "actions":[{"type":"map.switch","stageId":"yard","reset":true},
                    {"type":"hero.place","offMapOnly":true,"placement":{"seat":"p2","nearest":true,
                      "origin":{"kind":"cell","cell":[2,2]}}}]}]
                """);
            script["events"]![0]!["actions"]![1]!["includeOpeningAlly"] = include;
        });
        await AwardAlly(game);
        var room = await game.Open("first");
        await using var hero = new TableSession(app, game.HeroId);
        var table = await hero.Connect(room, "运输队", game.Token);
        Assert.Equal("story.openingAlly", table.Action.Choice?.Kind);
        table = await Pick(hero, table, "unit:p2-unit-2", game.Token);
        table = await PlaceRemaining(hero, table, game.Token);
        await using var officer = new TableSession(app, game.OfficerId);
        await officer.Connect(room, "守卫", game.Token);
        await officer.Apply(new { type = "status.deployDone" }, game.Token);
        var ally = Assert.Single(table.Figures, f => f.UnitDefId == "p2-unit-2");
        Assert.NotNull(ally.X);
        await hero.Apply(new { type = "figure.adjust", figureId = ally.Id, damage = 1 }, game.Token);
        table = await hero.Apply(new { type = "round.end" }, game.Token);
        table = await PlaceRemaining(hero, table, game.Token);
        Assert.Equal("yard", table.Map.Id);
        var returned = Assert.Single(table.Figures, f => f.Id == ally.Id);
        Assert.Null(Assert.Single(table.Figures, f => f.UnitDefId == "p2-unit-4").X);
        Assert.Equal(1, returned.Damage);
        Assert.Equal(include, returned.X.HasValue);
        Assert.Equal(include ? 4 : 3, table.Figures.Count(f => f.Owner == "p2" && f.X.HasValue));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(null, false)]
    [InlineData(true, false, true)]
    [InlineData(true, false, true, true)]
    public async Task FixedHeroDeploysBeforeTheOthers(bool? choosePlacement, bool hasEntrance, bool twoCells = false,
        bool window = false)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var guide = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            guide["figures"] = 1;
            var scenario = package["scenarios"]!.AsArray().Single(item => (string?)item!["id"] == "supplies")!;
            scenario["zones"]!.AsArray().Single(zone => (string?)zone!["seat"] == "p2")!["cells"] =
                JsonNode.Parse(twoCells ? "[[5,4],[6,4]]" : "[[5,4]]");
            if (hasEntrance)
            {
                package["tokens"]!.AsArray().Add(JsonNode.Parse("""{"id":"entrance","name":"入口"}""")!);
                scenario["tokens"]!.AsArray().Add(JsonNode.Parse("""{"defId":"entrance","x":4,"y":4}""")!);
            }
            if (choosePlacement.HasValue)
                scenario["script"]!["chooseOpeningHeroPlacement"] = choosePlacement.Value;
            scenario["script"]!["setup"]!["fixedHeroPlacements"] =
                JsonNode.Parse("""[{"unitDefId":"p2-unit-3","cell":[1,1]}]""");
            if (window)
            {
                var setup = scenario["script"]!["setup"]!;
                setup["beforeHeroPlacementCount"] = 1;
                setup["actions"] = JsonNode.Parse("""[{"type":"deploy.openWindow"}]""");
            }
        });
        await game.JoinHero();

        var room = await game.Open("first");
        await using var hero = new TableSession(app, game.HeroId);
        var table = await hero.Connect(room, "运输队", game.Token);
        if (window)
        {
            var saved = Assert.Single(app.Services.GetRequiredService<RoomStore>().LoadActive(), r => r.RoomId == room);
            var figure = saved.Board.Figures.First(f => f.Owner == "p2");
            var cells = BoardActions.FreeDeploymentCells(saved, saved.Board, figure, 0, null);
            Assert.NotEmpty(cells);
            Assert.DoesNotContain(cells, c => c.Cell.X == 1 && c.Cell.Y == 1);
            await using var officer = new TableSession(app, game.OfficerId);
            await officer.Connect(room, "守卫", game.Token);
            var done = await officer.Apply(new { type = "status.deployDone" }, game.Token);
            table = await hero.View(v => v.Seq == done.Seq, game.Token);
        }
        var scout = Assert.Single(table.Figures, figure => figure.UnitDefId == "p2-unit-3");
        var guideFigure = Assert.Single(table.Figures, figure => figure.UnitDefId == "p2-unit-1");
        Assert.Equal((1, 1), (scout.X, scout.Y));

        if (twoCells)
        {
            Assert.Equal("story.placeCell", table.Action.Choice?.Kind);
            table = await Pick(hero, table, "5,4", game.Token);
        }
        Assert.Null(table.Action.Choice);
        Assert.Equal("1,1", Assert.Single(FigureCells(table, scout.GroupId)));
        Assert.Equal("5,4", Assert.Single(FigureCells(table, guideFigure.GroupId)));
        foreach (var figure in new[] { scout, guideFigure })
            Assert.Single(table.Log.SelectMany(e => e.Changes ?? []), c => c.Kind == "deploy" && c.FigureId == figure.Id);
        if (twoCells)
        {
            var undone = await hero.Apply(new { type = "undo" }, game.Token);
            Assert.Equal("story.placeCell", undone.Action.Choice?.Kind);
            Assert.Null(undone.Figures.Single(f => f.Id == guideFigure.Id).X);
            Assert.Equal("1,1", Assert.Single(FigureCells(undone, scout.GroupId)));
        }
    }

    private static void SplitOpening(JsonNode script, bool includeAllies = false)
    {
        script["regions"] = JsonNode.Parse("""
            [{"id":"west","name":"西站","cells":[[1,1]],"deployment":{"seat":"p2","active":true}},
             {"id":"east","name":"东站","cells":[[9,1]],"deployment":{"seat":"p2","active":true}}]
            """);
        script["setup"]!["openingSplit"] = new JsonObject
        {
            ["regionIds"] = new JsonArray("west", "east"), ["includeAllies"] = includeAllies
        };
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task SplitOpeningKeepsFinalCountsBalancedAfterRestart(int count)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        SplitOpening(package["scenarios"]![0]!["script"]!);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token, count);
        var table = await hero.Connect(room, "运输队", token);
        Assert.Equal("story.chooseOpeningHero", table.Action.Choice?.Kind);
        table = await Pick(hero, table, table.Action.Choice!.Options![^1].Id, token);
        Assert.Equal(new[] { "1,1", "9,1" }, table.Action.Choice!.Options!.Select(option => option.Id).Order());
        table = await Pick(hero, table, "1,1", token);

        await using var restarted = new TactableApp(app.DataPath);
        await using var restored = new TableSession(restarted, hero.PlayerId);
        var view = await restored.Connect(room, "运输队", token);
        Assert.Equal(table.Action.Choice?.Id, view.Action.Choice?.Id);
        for (var placed = 1; placed < count - 1; placed++)
        {
            Assert.Equal("story.chooseOpeningHero", view.Action.Choice?.Kind);
            view = await Pick(restored, view, view.Action.Choice!.Options![0].Id, token);
            if (placed == 1 && count >= 3)
            {
                // 仍可先把两人分在西站，第二人选西站最近的空格。
                Assert.Contains(view.Action.Choice!.Options!, option => option.Id == "9,1");
                view = await Pick(restored, view, "1,0", token);
            }
            if (view.Action.Choice is { Kind: "story.placeCell" } cell)
            {
                Assert.All(cell.Options!, option => Assert.InRange(int.Parse(option.Id.Split(',')[0]), 8, 10));
                view = await Pick(restored, view, cell.Options![0].Id, token);
            }
        }
        Assert.Null(view.Action.Choice);
        var figures = view.Figures.Where(item => item.Owner == "p2").ToArray();
        Assert.Equal((count + 1) / 2, figures.Count(item => item.X is >= 0 and <= 2));
        Assert.Equal(count / 2, figures.Count(item => item.X is >= 8 and <= 10));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task SplitOpeningCountsAllyFiguresOnlyWhenRequested(bool includeAllies, bool disableEast)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var scenario = package["scenarios"]!.AsArray().Single(item => (string?)item!["id"] == "supplies")!;
            var script = scenario["script"]!;
            SplitOpening(script, includeAllies);
            if (disableEast)
                script["setup"]!["actions"] = JsonNode.Parse("""
                    [{"type":"region.setActive","regionId":"east","active":false}]
                    """);
            ConfigureAlly(package);
        });
        await AwardAlly(game);
        var room = await game.Open("first");
        await using var hero = new TableSession(app, game.HeroId);
        var table = await hero.Connect(room, "运输队", game.Token);
        var first = table.Groups.Single(group => group.UnitDefId == "p2-unit-1");
        table = await Pick(hero, table, first.Id, game.Token);
        table = await Pick(hero, table, "1,1", game.Token);
        table = await Pick(hero, table, "1,0", game.Token);
        Assert.Equal("story.openingAlly", table.Action.Choice?.Kind);
        table = await Pick(hero, table, "unit:p2-unit-2", game.Token);
        Assert.Equal("story.placeCell", table.Action.Choice?.Kind);
        var options = table.Action.Choice!.Options!;
        Assert.Equal(!includeAllies || disableEast, options.Any(option => option.Id == "0,1"));
        Assert.Equal(!disableEast, options.Any(option => option.Id == "9,0"));
        Assert.All(options, option => Assert.True(option.Cell is { } cell && option.Id == $"{cell.X},{cell.Y}"));
        if (includeAllies && !disableEast)
        {
            // 落位后批次会结束，在同一份待选的读档副本上核对本批最终人数差。
            var saved = Assert.Single(app.Services.GetRequiredService<RoomStore>().LoadActive(), r => r.RoomId == room);
            var rules = new RuleBatchContext(saved, saved.Board, "p2", new StoryEngine(saved, saved.Board, saved.Seq),
                app.Services.GetRequiredService<RuleHooks>(), saved.PendingBatch!);
            Assert.Equal(1, rules.OpeningDeploymentBalance); // 两人在西，一人在东。
            rules.Resolve("9,0");
            rules.Drain();
            Assert.Equal(0, rules.OpeningDeploymentBalance);
        }
        table = await Pick(hero, table, disableEast ? "0,1" : "9,0", game.Token);
        Assert.Null(table.Action.Choice);
        foreach (var ally in table.Figures.Where(f => f.UnitDefId == "p2-unit-2"))
            Assert.Single(table.Log.SelectMany(e => e.Changes ?? []), c => c.Kind == "deploy" && c.FigureId == ally.Id);
        Assert.Equal(disableEast ? 1 : 2, table.Figures.Count(figure => figure.Owner == "p2" && figure.X >= 8));
    }

    [Fact]
    public async Task SplitOpeningRequiresTwoDistinctPoints()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        SplitOpening(script);
        script["regions"]![1]!["cells"]![0]![0] = 1;
        using var imported = await StoryDataTests.Import(http, package);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, imported.StatusCode);
        Assert.Contains("开局均分", await imported.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FreeSetupPlacementOnlySuppressesMissingZoneNoticeForCoveredHeroes(bool limited)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        scenario["zones"] = new JsonArray();
        var actions = JsonNode.Parse("""[{"type":"hero.place","placement":{"seat":"p2"}}]""")!;
        if (limited)
            actions[0]!["heroId"] = "scout";
        scenario["script"]!["setup"]!["actions"] = actions;
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var view = await hero.Connect(room, "运输队", token);
        Assert.Equal("story.placeCell", view.Action.Choice?.Kind);
        var ready = await PlaceRemaining(hero, view, token);
        Assert.Equal(limited ? 1 : 2, ready.Figures.Count(item => item.Owner == "p2" && item.X is not null));
        var privateView = await officer.Join(room, "守卫", "p1", token);
        Assert.Equal(limited ? 1 : 0, privateView.Story!.SetupNotes!.Count(note => note.Contains("请手动摆放")));
    }

    private static async Task<TableView> PlaceRemaining(TableSession player, TableView table, CancellationToken token)
    {
        while (table.Action.Choice is { Kind: "story.placeCell" } choice)
            table = await Pick(player, table, choice.Options![0].Id, token);
        return table;
    }

    private static Task<TableView> Pick(TableSession player, TableView table, string optionId, CancellationToken token) =>
        player.Apply(new { type = "choice.resolve", choiceId = table.Action.Choice!.Id, optionId,
            table.Seq, requestId = Guid.NewGuid() }, token);

    private static FigureView[] FigureGroup(TableView table, string groupId) =>
        table.Figures.Where(figure => figure.GroupId == groupId).ToArray();

    private static string[] FigureCells(TableView table, string groupId) =>
        FigureGroup(table, groupId).Where(figure => figure.X is not null && figure.Y is not null)
            .Select(figure => $"{figure.X},{figure.Y}").ToArray();
}

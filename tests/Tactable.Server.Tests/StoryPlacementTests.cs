using System.Text.Json.Nodes;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class StoryPlacementTests
{
    [Fact]
    public async Task InteractionTeleportsOnlyTheActorAndPreservesActivationAcrossRestart()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var playerId = Guid.NewGuid().ToString();
        string room;
        string actorId;
        TableView before;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            await Import(http, """
                {"id":"passage","name":"通道","when":{"type":"token","refs":["crate"],"state":"interacted"},
                 "actions":[{"type":"figure.place","placement":{"seat":"p2","regionId":"depot"}}]}
                """);
            await using var hero = new TableSession(app, playerId);
            room = await StoryEngineTests.Start(http, playerId, token);
            var initial = await hero.Connect(room, "运输队", token);
            var actor = initial.Figures.First(item => item.Owner == "p2");
            actorId = actor.Id;
            var marker = initial.Tokens.First();
            await hero.Apply(new { type = "figure.move", figureId = actorId, x = marker.X, y = marker.Y, reason = "抵达通道" }, token);
            before = await hero.Apply(new { type = "activation.start", groupId = actor.GroupId, figureId = actorId }, token);
            var paused = await hero.Apply(new { type = "interact", figureId = actorId, target = new { kind = "token", id = marker.Id } }, token);
            Assert.Equal("story.placeCell", paused.Action.Choice!.Kind);
            Assert.Equal(before.Action.ActionsLeft - 1, paused.Action.ActionsLeft);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var rejoined = new TableSession(restarted, playerId);
        var restored = await rejoined.Connect(room, "运输队", token);
        var finished = await rejoined.Apply(Resolve(restored, "5,4"), token);
        var placed = finished.Figures.Single(item => item.Id == actorId);
        Assert.Equal((5, 4), (placed.X, placed.Y));
        Assert.Equal(before.Activation!.Id, finished.Activation!.Id);
        Assert.Equal(actorId, finished.Activation.FigureId);
        Assert.Equal(before.Activation.GroupId, finished.Activation.GroupId);
        Assert.Equal(before.Action.ActionsLeft - 1, finished.Action.ActionsLeft);
        Assert.Equal(before.Action.MovementPoints, finished.Action.MovementPoints);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(before.Figures.Where(item => item.Id != actorId)),
            System.Text.Json.JsonSerializer.Serialize(finished.Figures.Where(item => item.Id != actorId)));
        var undone = await rejoined.Apply(new { type = "undo" }, token);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(before.Figures),
            System.Text.Json.JsonSerializer.Serialize(undone.Figures));
        Assert.Equal(before.Action.ActionsLeft, undone.Action.ActionsLeft);
    }

    [Fact]
    public void DeploymentTokensFollowTheOuterBoundaryAndPublicFace()
    {
        var map = new MapDef("warehouse", "仓库", 5, 5,
            ["_....", ".....", ".._..", ".....", "....."], [], null);
        var definition = new TokenDef("beacon", "信标", null, null) { EdgeDeploymentSeat = "p1", Terrain = "~" };
        var package = new PackageDef("workshop", "工坊", 1, null, [], [], [], [], [definition], [map], []);
        var story = new StoryState("book", "mission", 1) { Tokens = { ["hidden"] = new(null, "p1") } };
        var board = new BoardState(map, 1, "p1")
        {
            Story = story,
            Tokens =
            [
                new("edge", "beacon", "信标", null, 1, 0, true, null),
                new("corner", "beacon", "信标", null, 0, 1, true, null),
                new("internal", "beacon", "信标", null, 2, 1, true, null),
                new("facedown", "beacon", "信标", null, 4, 1, false, null),
                new("hidden", "beacon", "信标", null, 4, 2, true, null),
                new TokenView("carried", "beacon", "信标", null, 4, 3, true, null) { CarrierFigureId = "figure" }
            ]
        };

        var stage = new StoryMapStage("initial", map,
            [new("landing", "落点", null, [], new("p1", true)) { TokenDefId = "beacon" }], null);
        var landing = Assert.Single(StoryDeploymentCells.ResolveRegions(stage, board));
        Assert.Contains(landing.Cells, cell => cell.SequenceEqual(new[] { 2, 1 }));
        Assert.DoesNotContain(landing.Cells, cell => cell[0] == 4);
        Assert.Equal('~', TableGeometry.Terrain(board, package, null, moving: true)[0][1]);

        var cells = StoryDeploymentCells.FromTokens(board, package, "p1");
        Assert.Equal(new[] { new Cell(1, 0), new Cell(0, 1) }, cells.OrderBy(cell => cell.Y));
        Assert.Empty(StoryDeploymentCells.FromTokens(board, package, "p2"));
    }

    [Fact]
    public async Task RepeatablePlacementCanCreateAnotherMarkerWithoutAReference()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await Import(http, """
            {"id":"signal","name":"放信标","when":{"type":"round","timing":"start"},"repeat":"perRound",
             "actions":[{"type":"token.place","defId":"beacon","placement":{"seat":"p1","regionId":"depot",
              "origin":{"kind":"cell","cell":[9,4]},"minDistance":1,"within":1,"allowOccupied":true}}]}
            """, dynamicDeployment: true);
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await using var guard = new TableSession(app);
        var initial = await guard.Join(room, "守卫", "p1", token);
        var marker = Assert.Single(initial.Tokens, item => item.DefId == "beacon");
        Assert.Equal((8, 4), (marker.X, marker.Y));
        Assert.Equal(new[] { 8, 4 }, Assert.Single(Assert.Single(initial.Story!.DeployRegions!).Cells));
        var heroView = await hero.Connect(room, "运输队", token);
        Assert.Empty(heroView.Story!.DeployRegions!);
        Assert.Contains(heroView.Tokens, t => t.Id == marker.Id);
        await guard.Apply(new { type = "round.end" }, token);
        var next = await guard.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal(2, next.Round);
        var markers = next.Tokens.Where(item => item.DefId == "beacon").ToArray();
        Assert.Equal(2, markers.Length);
        Assert.All(markers, item => Assert.Equal((8, 4), (item.X, item.Y)));
        Assert.Equal(new[] { 8, 4 }, Assert.Single(Assert.Single(next.Story!.DeployRegions!).Cells));
        var undone = await guard.Apply(new { type = "undo" }, token);
        Assert.Single(undone.Tokens, item => item.DefId == "beacon");
    }

    [Fact]
    public async Task MissionTokensUseTheirOwnNamesWithoutExposingHiddenFaces()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await Import(http, """
            {"id":"call","name":"放信标","when":{"type":"door","doorId":"north","state":"opened"},
             "actions":[{"type":"token.flip","ref":"secret"},
               {"type":"token.place","ref":"call","defId":"beacon","name":"Relay","nameZh":"中继器",
                "placement":{"seat":"p1","regionId":"depot"}}]}
            """, configure: package => package["scenarios"]![0]!["tokens"] = JsonNode.Parse("""
                [{"defId":"beacon","ref":"camera","x":1,"y":4,"name":"Camera","nameZh":"监视器"},
                 {"defId":"beacon","ref":"secret","x":2,"y":4,"faceUp":false,"name":"Trap","nameZh":"陷阱"},
                 {"defId":"beacon","ref":"plain","x":3,"y":4}]
                """));
        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var heroView = await hero.Connect(room, "运输队", token);
        var guardView = await guard.Join(room, "守卫", "p1", token);
        string Label(TableView view, int x) => view.Tokens.Single(item => item.X == x && item.Y == 4).Label;
        foreach (var view in new[] { heroView, guardView })
        {
            Assert.Equal("监视器", Label(view, 1));
            Assert.DoesNotContain(view.Log, entry => entry.Text.Contains("陷阱"));
        }
        Assert.Equal("暗面标记", Label(heroView, 2));
        var plain = Label(heroView, 3);
        Assert.NotEqual("监视器", plain);

        var opened = await hero.Apply(new { type = "door.toggle", doorId = "north" }, token);
        Assert.Equal("陷阱", Label(opened, 2));
        var asked = await guard.View(item => item.Seq == opened.Seq, token);
        Assert.StartsWith("把中继器放到", asked.Action.Choice!.Prompt);
        var placed = await guard.Apply(Resolve(asked, "8,4"), token);
        Assert.Equal("中继器", Label(placed, 8));
        Assert.Contains(placed.Log, entry => entry.Text.Contains("放置中继器到"));
    }

    [Fact]
    public async Task PlacementResumesAfterRestartAndUndoesWithTriggeringDoor()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var heroId = Guid.NewGuid().ToString();
        var guardId = Guid.NewGuid().ToString();
        string room;
        TableView paused;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            await Import(http, """
                {"id":"opened","name":"布置标记","audience":"p1",
                 "when":{"type":"door","doorId":"north","state":"opened"},
                 "actions":[
                   {"type":"token.place","ref":"signal","defId":"beacon","audience":"p1",
                    "placement":{"seat":"p1","regionId":"depot","origin":{"kind":"openedDoor","ref":"north"},"within":1}},
                   {"type":"door.set","doorId":"north","state":"closed"}]}
                """);
            room = await StoryEngineTests.Start(http, heroId, token);
            await using var hero = new TableSession(app, heroId);
            await using var guard = new TableSession(app, guardId);
            await hero.Connect(room, "运输队", token);
            await guard.Join(room, "守卫", "p1", token);
            var waiting = await hero.Apply(new { type = "door.toggle", doorId = "north" }, token);
            Assert.Equal("p1", waiting.Action.WaitingFor);
            Assert.Equal(new ChoiceView(0), waiting.Action.Choice! with { Source = null });
            paused = await guard.View(item => item.Seq == waiting.Seq, token);
            Assert.Equal("story.placeCell", paused.Action.Choice!.Kind);
            Assert.Matches("^把.+放到.+的哪格？$", paused.Action.Choice.Prompt);
            Assert.Equal(new[] { "5,4", "6,4" }, paused.Action.Choice.Options!.Select(option => option.Id));
            Assert.Equal("choiceSeat", (await hero.Do(Resolve(paused, "6,4"), token)).Code);
            Assert.Equal("choiceOption", (await guard.Do(Resolve(paused, "0,0"), token)).Code);
            Assert.True(paused.Map.Edges.Single(edge => edge.Id == "v:6,4").Open);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var rejoined = new TableSession(restarted, guardId);
        await using var heroRejoined = new TableSession(restarted, heroId);
        var restored = await rejoined.Connect(room, "守卫", token);
        Assert.Equal(0, (await heroRejoined.Connect(room, "运输队", token)).Action.Choice!.OptionCount);
        Assert.Equal(2, restored.Action.Choice!.OptionCount);
        Assert.Equal(paused.Action.Choice!.Id, restored.Action.Choice!.Id);
        Assert.Equal(paused.Action.Choice.Options, restored.Action.Choice.Options);
        Assert.True((await rejoined.Do(Resolve(restored, "6,4"), token)).Ok);
        var finished = await rejoined.View(view => view.Seq == restored.Seq && view.Action.Choice is null, token);
        Assert.Null(finished.Action.Choice);
        var marker = Assert.Single(finished.Tokens, item => item.DefId == "beacon");
        Assert.Equal((6, 4), (marker.X, marker.Y));
        Assert.False(finished.Map.Edges.Single(edge => edge.Id == "v:6,4").Open);
        var heroView = await heroRejoined.View(view => view.Seq == finished.Seq && view.Action.Choice is null, token);
        Assert.DoesNotContain(heroView.Tokens, item => item.Id == marker.Id);
        var undone = await rejoined.Apply(new { type = "undo" }, token);
        Assert.DoesNotContain(undone.Tokens, item => item.Id == marker.Id);
        Assert.DoesNotContain(undone.Story!.Events, item => item.Id == "opened");
    }

    // 标记上站着棋子时，翻出来的单位放最近的空格，由控制它的一方选。
    [Theory]
    [InlineData("p2")]
    [InlineData("p1")]
    public async Task ReplacingAnOccupiedTokenPlacesTheUnitInTheNearestEmptySpace(string owner)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await Import(http, $$"""
            {"id":"found","name":"找到信使","when":{"type":"door","doorId":"north","state":"opened"},
             "actions":[{"type":"figure.replace","groupRef":"courier","sourceTokenRef":"crate","owner":"{{owner}}"},
               {"type":"door.set","doorId":"north","state":"closed"}]}
            """, configure: package =>
        {
            var crate = package["scenarios"]![0]!["tokens"]![0]!;
            crate["x"] = 3;
            crate["y"] = 3;
            package["scenarios"]![0]!["script"]!["setup"]!["groups"]!.AsArray().Add(JsonNode.Parse(
                """{"ref":"courier","unitDefId":"p2-unit-3","seat":"p2","reserve":true}"""));
        });
        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        await guard.Join(room, "守卫", "p1", token);
        var standing = initial.Figures.First(figure => figure.Owner == "p2" && figure.X is not null);
        await hero.Apply(new { type = "figure.move", figureId = standing.Id, x = 3, y = 3, reason = "站到标记上" }, token);

        var opened = await hero.Apply(new { type = "door.toggle", doorId = "north" }, token);
        Assert.Equal(owner == "p1" ? "p1" : null, opened.Action.WaitingFor);
        var chooser = owner == "p1" ? guard : hero;
        var paused = owner == "p1" ? await guard.View(view => view.Seq == opened.Seq, token) : opened;
        var choice = paused.Action.Choice!;
        Assert.Equal("story.placeCell", choice.Kind);
        Assert.NotNull(choice.Placement);
        Assert.True(choice.Options!.Length > 1);
        Assert.All(choice.Options, option => Assert.Equal(1, Math.Max(Math.Abs(option.Cell!.Value.X - 3), Math.Abs(option.Cell.Value.Y - 3))));
        Assert.Contains(paused.Tokens, item => (item.X, item.Y) == (3, 3));

        var picked = choice.Options[^1];
        Assert.True((await chooser.Do(Resolve(paused, picked.Id), token)).Ok);
        var placed = await chooser.View(view => view.Action.Choice is null && view.Seq >= paused.Seq, token);
        var courier = Assert.Single(placed.Figures, figure => figure.UnitDefId == "p2-unit-3" && initial.Figures.All(item => item.Id != figure.Id));
        Assert.Equal((picked.Cell!.Value.X, picked.Cell.Value.Y, owner), (courier.X!.Value, courier.Y!.Value, courier.Owner));
        Assert.DoesNotContain(placed.Tokens, item => (item.X, item.Y) == (3, 3));
        Assert.False(placed.Map.Edges.Single(edge => edge.Id == "v:6,4").Open);
        var undone = await hero.Apply(new { type = "undo" }, token);
        Assert.Contains(undone.Tokens, item => (item.X, item.Y) == (3, 3));
    }

    [Fact]
    public async Task DeploymentChoiceOnlyOffersPointsNearestTheOpenedDoorIncludingInactivePoints()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await Import(http, """
            {"id":"alert","name":"仓库警报","when":{"type":"door","doorId":"north","state":"opened"},
             "choice":{"seat":"p1","options":["dispatch","single-point"],"optional":true}},
            {"id":"single-point","name":"西侧派遣","mode":"manual","when":{"type":"manual"},"hint":{"text":"西侧派遣"},
             "actions":[{"type":"deploy","groupRef":"guard","placement":{"seat":"p1","nearest":true,
               "origin":{"kind":"deploymentRegions","regionIds":["west"]}}}]},
            {"id":"dispatch","name":"派遣守卫","mode":"manual","when":{"type":"manual"},"hint":{"text":"派遣守卫"},
             "actions":[{"type":"deploy","groupRef":"guard","placement":{"seat":"p1","nearest":true,
               "origin":{"kind":"deploymentRegions","regionIds":["west","east","far"],"nearestToOpenedDoor":true}}}]}
            """, configure: package =>
        {
            var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p1-unit-1")!;
            unit["figures"] = 1;
            package["scenarios"]![0]!["script"]!["regions"] = JsonNode.Parse("""
                [{"id":"west","name":"西哨","cells":[[4,4]],"deployment":{"seat":"p1","active":false}},
                 {"id":"east","name":"东哨","cells":[[7,4]],"deployment":{"seat":"p1","active":false}},
                 {"id":"far","name":"外哨","cells":[[1,4]],"deployment":{"seat":"p1","active":true}}]
                """);
        });
        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        await guard.Join(room, "守卫", "p1", token);

        var opened = await hero.Apply(new { type = "door.toggle", doorId = "north" }, token);
        var response = await guard.View(view => view.Seq == opened.Seq, token);
        Assert.Equal("story.event", response.Action.Choice!.Kind);
        Assert.Null(response.Action.Choice.Options!.Single(o => o.Id == "dispatch").Cell);
        Assert.Equal(new Cell(4, 4), response.Action.Choice.Options!.Single(o => o.Id == "single-point").Cell);
        var point = await guard.Apply(Resolve(response, "dispatch"), token);
        Assert.Equal("story.placeCell", point.Action.Choice!.Kind);
        Assert.Contains(point.Log, entry => entry.Text.Contains("守卫选择了「派遣守卫」。"));
        var waiting = await hero.View(view => view.Seq == point.Seq, token);
        Assert.DoesNotContain(waiting.Log, entry => entry.Text.Contains("派遣守卫"));
        Assert.Equal(0, waiting.Action.Choice!.OptionCount);
        Assert.Null(point.Action.Choice.Placement);
        Assert.Equal(new[] { "4,4", "7,4" }, point.Action.Choice.Options!.Select(option => option.Id));
        Assert.Equal("choiceOption", (await guard.Do(Resolve(point, "1,4"), token)).Code);

        var placed = await guard.Apply(Resolve(point, "7,4"), token);
        Assert.Null(placed.Action.Choice);
        var visible = await hero.View(view => view.Seq == placed.Seq, token);
        Assert.Single(visible.Log, entry => entry.Text.Contains("守卫选择了「派遣守卫」。"));
        var figure = Assert.Single(placed.Figures, figure => figure.Owner == "p1" && figure.X is not null);
        Assert.Equal((7, 4), (figure.X, figure.Y));
        Assert.DoesNotContain(waiting.Log.SelectMany(entry => entry.Changes ?? []), change => change.FigureId == figure.Id);
        Assert.Contains(visible.Log.SelectMany(entry => entry.Changes ?? []),
            change => change.Kind == "deploy" && change.FigureId == figure.Id);
        Assert.DoesNotContain("east", placed.Story!.ActiveRegions!);
    }

    [Fact]
    public async Task OpeningPlacementCompletesBeforeFirstRound()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await Import(http, null, """
            {"type":"hero.place","placement":{"seat":"p2","regionId":"depot",
              "origin":{"kind":"cell","cell":[6,4]},"within":2}}
            """);
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var paused = await hero.Connect(room, "运输队", token);
        Assert.Equal("story.placeCell", paused.Action.Choice!.Kind);
        Assert.Equal(0, paused.Seq);
        var placement = Assert.IsType<PlacementChoiceView>(paused.Action.Choice.Placement);
        Assert.Equal(2, placement.Total);
        Assert.Equal(1, placement.Index);
        Assert.Empty(placement.SelectedCells);
        Assert.Contains(placement.FigureLabel, paused.Action.Choice.Prompt);
        Assert.True((await hero.Do(Resolve(paused, "6,4"), token)).Ok);
        var placed = await hero.View(view => view.Seq == paused.Seq && view.Action.Choice is null, token);
        Assert.Null(placed.Action.Choice);
        Assert.Equal(1, placed.Round);
        Assert.Equal(new (int?, int?)[] { (6, 4), (8, 4) },
            placed.Figures.Where(item => item.Owner == "p2").OrderBy(item => item.X)
                .Select(item => (item.X, item.Y)));
        Assert.Contains(placed.Action.Available, item => item.Type == "activation.start" && item.Enabled);
    }

    [Fact]
    public async Task ReservedGroupPlacesEachFigureInTheClosestLegalCellWithoutPayingThreat()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"] = JsonNode.Parse("""
            [{"id":"yard","name":"货场","cells":[[0,0],[1,0],[0,1],[1,1],[3,0]]},
             {"id":"red","name":"red","cells":[[0,0]],"deployment":{"seat":"p1","active":false}}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"arrival","name":"增援抵达","when":{"type":"round","timing":"end","rounds":[1]},
              "actions":[{"type":"deploy","groupRef":"guard","placement":{"seat":"p1","regionId":"yard",
                "origin":{"kind":"cell","cell":[0,0]},"nearest":true}}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync());

        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await using var guard = new TableSession(app);
        await guard.Join(room, "守卫", "p1", token);
        await hero.Connect(room, "运输队", token);
        var status = await guard.Apply(new { type = "round.end" }, token);
        var second = await guard.Apply(new { type = "round.statusDone" }, token);
        var choice = Assert.IsType<PlacementChoiceView>(second.Action.Choice!.Placement);
        Assert.Equal(2, choice.Index);
        Assert.Equal(new Cell(0, 0), Assert.Single(choice.SelectedCells));
        Assert.Equal(3, second.Action.Choice.OptionCount);
        var hidden = await hero.View(view => view.Seq == second.Seq && view.Action.Choice is not null, token);
        Assert.Equal(0, hidden.Action.Choice!.OptionCount);
        await using var observer = new TableSession(app);
        Assert.Equal(0, (await observer.Connect(room, "旁观", token)).Action.Choice!.OptionCount);
        Assert.Equal(new[] { "1,0", "0,1", "1,1" }, second.Action.Choice.Options!.Select(option => option.Id));
        Assert.False((await guard.Do(Resolve(second, "3,0"), token)).Ok);

        var third = await guard.Apply(Resolve(second, "1,0"), token);
        Assert.Equal(new[] { "0,1", "1,1" }, third.Action.Choice!.Options!.Select(option => option.Id));
        var placed = await guard.Apply(Resolve(third, "0,1"), token);
        Assert.Null(placed.Action.Choice);
        const string cells = "落在第 1 行第 1 列、第 1 行第 2 列、第 2 行第 1 列";
        var report = Assert.Single(placed.Log, line => line.Text.Contains(cells));
        var label = Assert.Single(placed.Groups, g => g.Owner == "p1").Label;
        Assert.Contains("从红色部署点进场，" + cells, report.Text);
        Assert.Equal($"部署 {label} ×3，从红色部署点进场", report.Summary);
        Assert.Null(report.CommanderSummary);
        foreach (var session in new[] { hero, observer })
        {
            var view = await session.View(v => v.Seq == placed.Seq && v.Action.Choice is null, token);
            var visible = Assert.Single(view.Log, line => line.Text.Contains(cells));
            Assert.Equal($"部署 {label} ×3", visible.Summary);
            Assert.DoesNotContain("红色部署点", visible.Text);
            Assert.Null(visible.CommanderSummary);
            Assert.Null(visible.CommanderText);
        }
        Assert.Equal(new (int?, int?)[] { (0, 0), (1, 0), (0, 1) },
            placed.Figures.Where(figure => figure.Owner == "p1").Select(figure => (figure.X, figure.Y)));
        Assert.Equal(status.Trackers.Single(item => item.Id == "threat").Value,
            placed.Trackers.Single(item => item.Id == "threat").Value);
    }

    [Fact]
    public async Task ReservedGroupDeploysBesideEveryEdgeOfTheSpecifiedClosedDoor()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await Import(http, """
            {"id":"arrival","name":"增援抵达","when":{"type":"round","timing":"end","rounds":[1]},
             "actions":[{"type":"deploy","groupRef":"guard","placement":{"seat":"p1","regionId":"depot",
                "origin":{"kind":"door","ref":"north"},"nearest":true}}]}
            """, configure: package =>
        {
            var script = package["scenarios"]![0]!["script"]!;
            script["doors"]![0]!["name"] = "北门";
            script["doors"]![0]!["edgeIds"]!.AsArray().Add("v:6,5");
            script["regions"]![0]!["cells"] = JsonNode.Parse("[[5,4],[6,4],[5,5],[6,5],[8,4]]");
            var doorEdge = package["maps"]![0]!["edges"]!.AsArray()
                .Single(edge => edge!["id"]!.GetValue<string>() == "v:6,5")!;
            doorEdge["kind"] = "door";
            doorEdge["open"] = false;
        });

        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await using var guard = new TableSession(app);
        await guard.Join(room, "守卫", "p1", token);
        await hero.Connect(room, "运输队", token);
        await guard.Apply(new { type = "round.end" }, token);
        var first = await guard.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal(new[] { "5,4", "6,4", "5,5", "6,5" }, first.Action.Choice!.Options!.Select(option => option.Id));
        var second = await guard.Apply(Resolve(first, "5,5"), token);
        var third = await guard.Apply(Resolve(second, "6,5"), token);
        var placed = await guard.Apply(Resolve(third, "5,4"), token);
        var report = Assert.Single(placed.Log, line => line.Text.Contains("从北门进场"));
        Assert.EndsWith("×3，从北门进场", report.Summary);
        Assert.DoesNotContain("仓库", report.Text);
        Assert.Null(placed.Action.Choice);
        Assert.Equal(new (int?, int?)[] { (5, 5), (6, 5), (5, 4) },
            placed.Figures.Where(figure => figure.Owner == "p1").Select(figure => (figure.X, figure.Y)));
        Assert.All(placed.Map.Edges.Where(edge => edge.Id is "v:6,4" or "v:6,5"), edge => Assert.False(edge.Open));
    }

    [Theory]
    [InlineData("openedDoor", "北门")]
    [InlineData("token", "红色部署点")]
    [InlineData(null, null)]
    public async Task DeploymentReportsTheOriginInsteadOfTheLimitingRegion(string? kind, string? origin)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await Import(http, """
            {"id":"opened","name":"增援抵达","when":{"type":"door","doorId":"north","state":"opened"},
             "actions":[{"type":"deploy","groupRef":"guard","placement":{"seat":"p1","regionId":"depot"}}]}
            """, configure: package =>
        {
            package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p1-unit-1")!["figures"] = 1;
            var scenario = package["scenarios"]![0]!;
            var script = scenario["script"]!;
            script["doors"]![0]!["name"] = "北门";
            script["regions"]![0]!["cells"] = JsonNode.Parse("[[5,4]]");
            if (kind is null)
                return;
            var placement = script["events"]![0]!["actions"]![0]!["placement"]!;
            placement["nearest"] = true;
            placement["origin"] = new JsonObject { ["kind"] = kind };
            if (kind == "token")
            {
                scenario["tokens"] = JsonNode.Parse("""
                    [{"defId":"beacon","ref":"signal","x":6,"y":4,"faceUp":true,"audience":"p1","name":"红色部署点"}]
                    """);
                placement["origin"]!["ref"] = "signal";
            }
        });
        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        await guard.Join(room, "守卫", "p1", token);
        var view = await hero.Apply(new { type = "door.toggle", doorId = "north" }, token);
        var commander = await guard.View(v => v.Seq == view.Seq, token);
        var summary = $"部署 {commander.Groups.Single(g => g.Owner == "p1").Label} ×1";
        foreach (var table in new[] { commander, view })
        {
            var line = Assert.Single(table.Log, e => e.Text.Contains("落在第 5 行第 6 列"));
            var point = kind == "token" && table == view ? null : origin;
            Assert.Equal(point is null ? summary : $"{summary}，从{point}进场", line.Summary);
            Assert.DoesNotContain("仓库", line.Text);
            if (point is null)
                Assert.DoesNotContain("进场", line.Text);
            else
                Assert.Contains($"从{point}进场", line.Text);
        }
    }

    [Fact]
    public async Task MarkerChoiceOffersCellsNearAnyActivePointAndResumesAfterRestart()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var heroId = Guid.NewGuid().ToString();
        var guardId = Guid.NewGuid().ToString();
        string room;
        string choiceId;
        var expected = new[] { "0,0", "1,0", "10,0", "11,0" };
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var package = await StoryDataTests.StoryPackage(http);
            package["tokens"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"edge-signal","name":"边界信标","edgeDeploymentSeat":"p1"}
                """));
            var scenario = package["scenarios"]![0]!;
            scenario["tokens"]!.AsArray().Add(JsonNode.Parse("""
                {"defId":"edge-signal","x":11,"y":0,"faceUp":true}
                """));
            var script = scenario["script"]!;
            script["regions"] = JsonNode.Parse("""
                [{"id":"west","name":"西门","cells":[[0,0]],"deployment":{"seat":"p1","active":true}},
                 {"id":"closed","name":"侧门","cells":[[5,0]],"deployment":{"seat":"p1","active":false}},
                 {"id":"arrival","name":"入口","cells":[[7,0]],"deployment":{"seat":"p2","active":true}},
                 {"id":"road","name":"道路","cells":[[0,0],[1,0],[2,0],[5,0],[7,0],[9,0],[10,0],[11,0]]}]
                """);
            script["events"] = JsonNode.Parse("""
                [{"id":"signal","name":"放置信号","when":{"type":"round","timing":"end","rounds":[1]},
                  "actions":[{"type":"token.place","ref":"signal","defId":"crate",
                    "placement":{"seat":"p1","regionId":"road","origin":{"kind":"activeDeployment"},"within":1}},
                    {"type":"objective.set","objective":{"id":"ready","seat":"p1","text":"信号已就位"}}]}]
                """);
            using var imported = await StoryDataTests.Import(http, package);
            Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
            room = await StoryEngineTests.Start(http, heroId, token);
            await using var hero = new TableSession(app, heroId);
            await using var guard = new TableSession(app, guardId);
            await guard.Join(room, "守卫", "p1", token);
            await hero.Connect(room, "运输队", token);
            await guard.Apply(new { type = "round.end" }, token);
            var paused = await guard.Apply(new { type = "round.statusDone" }, token);
            var choice = paused.Action.Choice!;
            Assert.Equal("story.placeCell", choice.Kind);
            Assert.Null(choice.Placement);
            Assert.Equal(expected, choice.Options!.Select(option => option.Id));
            Assert.Equal("choiceOption", (await guard.Do(Resolve(paused, "5,0"), token)).Code);
            Assert.DoesNotContain(paused.Story!.Objectives!, item => item.Id == "ready");
            choiceId = choice.Id!;
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var rejoined = new TableSession(restarted, guardId);
        var restored = await rejoined.Connect(room, "守卫", token);
        Assert.Equal(choiceId, restored.Action.Choice!.Id);
        Assert.Equal(expected, restored.Action.Choice.Options!.Select(option => option.Id));
        var placed = await rejoined.Apply(Resolve(restored, "10,0"), token);
        Assert.Null(placed.Action.Choice);
        Assert.Contains(placed.Tokens, item => item.DefId == "crate" && item.X == 10 && item.Y == 0);
        Assert.Contains(placed.Story!.Objectives!, item => item.Id == "ready");
        var undone = await rejoined.Apply(new { type = "undo" }, token);
        Assert.DoesNotContain(undone.Tokens, item => item.DefId == "crate" && item.X == 10 && item.Y == 0);
    }

    [Fact]
    public async Task ReservedGroupChoosesOneActivePointAndMeasuresFromItsFullBase()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var heroId = Guid.NewGuid().ToString();
        var guardId = Guid.NewGuid().ToString();
        string room;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var package = await StoryDataTests.StoryPackage(http);
            var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p1-unit-1")!;
            unit["size"] = JsonNode.Parse("""{"w":2,"h":1}""");
            unit["figures"] = 2;
            var script = package["scenarios"]![0]!["script"]!;
            script["regions"] = JsonNode.Parse("""
                [{"id":"west","name":"西门","cells":[[0,0]],"deployment":{"seat":"p1","active":true}},
                 {"id":"east","name":"东门","cells":[[11,0]],"deployment":{"seat":"p1","active":true}},
                 {"id":"closed","name":"侧门","cells":[[5,0]],"deployment":{"seat":"p1","active":false}},
                 {"id":"yard","name":"货场","cells":[[0,0],[9,0],[10,0],[9,1],[10,1]]}]
                """);
            script["events"] = JsonNode.Parse("""
                [{"id":"arrival","name":"增援抵达","when":{"type":"round","timing":"end","rounds":[1]},
                  "actions":[{"type":"deploy","groupRef":"guard","placement":{"seat":"p1","regionId":"yard",
                    "origin":{"kind":"activeDeployment"},"nearest":true}},
                    {"type":"objective.set","objective":{"id":"ready","seat":"p1","text":"增援已就位"}}]}]
                """);
            using var imported = await StoryDataTests.Import(http, package);
            Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
            room = await StoryEngineTests.Start(http, heroId, token);
            await using var hero = new TableSession(app, heroId);
            await using var guard = new TableSession(app, guardId);
            await guard.Join(room, "守卫", "p1", token);
            await hero.Connect(room, "运输队", token);
            await guard.Apply(new { type = "round.end" }, token);
            var point = await guard.Apply(new { type = "round.statusDone" }, token);
            Assert.Equal("story.placeCell", point.Action.Choice!.Kind);
            Assert.Null(point.Action.Choice.Placement);
            Assert.Equal(new[] { "0,0", "11,0" }, point.Action.Choice.Options!.Select(option => option.Id));
            Assert.False((await guard.Do(Resolve(point, "5,0"), token)).Ok);
            var next = await guard.Apply(Resolve(point, "11,0"), token);
            var placement = Assert.IsType<PlacementChoiceView>(next.Action.Choice!.Placement);
            Assert.Equal(2, placement.Index);
            Assert.Equal(new Cell(10, 0), Assert.Single(placement.SelectedCells));
            Assert.DoesNotContain(next.Figures, figure => figure.Owner == "p1" && figure.X is not null);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var rejoined = new TableSession(restarted, guardId);
        var restored = await rejoined.Connect(room, "守卫", token);
        Assert.Equal(new[] { "9,1", "10,1", "10,1:turn" }, restored.Action.Choice!.Options!.Select(option => option.Id));
        var placed = await rejoined.Apply(Resolve(restored, "10,1:turn"), token);
        var report = Assert.Single(placed.Log, line => line.Text.Contains("从东门进场"));
        Assert.Equal($"部署 {placed.Groups.Single(g => g.Owner == "p1").Label} ×2，从东门进场", report.Summary);
        Assert.Contains("第 1 行第 11 列、第 2 行第 11 列", report.Text);
        Assert.DoesNotContain("货场", report.Text);
        await using var viewer = new TableSession(restarted, heroId);
        var publicView = await viewer.Connect(room, "运输队", token);
        Assert.DoesNotContain(publicView.Log, line => line.Text.Contains("东门"));
        Assert.Contains(publicView.Log, line => line.Text.Contains("第 1 行第 11 列、第 2 行第 11 列"));
        Assert.Contains(placed.Figures, f => f is { Owner: "p1", X: 10, Y: 1, W: 1, H: 2 });
        Assert.Null(placed.Action.Choice);
        Assert.Equal(new (int?, int?)[] { (10, 0), (10, 1) },
            placed.Figures.Where(figure => figure.Owner == "p1").Select(figure => (figure.X, figure.Y)));
        var undone = await rejoined.Apply(new { type = "undo" }, token);
        Assert.DoesNotContain(undone.Figures, figure => figure.Owner == "p1" && figure.X is not null);
    }

    [Theory]
    [InlineData(true, "nearest")]
    [InlineData(false, "nearest")]
    [InlineData(false, "region")]
    [InlineData(false, "cells")]
    public async Task NearestDeploymentComparesBothOrientationsBeforeAsking(bool wall, string source)
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var unit = package["units"]![0]!;
        unit["figures"] = 1;
        unit["size"] = JsonNode.Parse("""{"w":2,"h":1}""");
        if (wall)
            package["maps"]![0]!["edges"] = JsonNode.Parse("""[{"id":"v:1,0","kind":"wall"}]""");
        package["scenarios"]![0]!["script"]!["events"]![0]!["actions"] = JsonNode.Parse("""
            [{"type":"deploy","groupRef":"guard","placement":{"seat":"p1","nearest":true,
              "origin":{"kind":"cell","cell":[0,0]}}}]
            """);
        if (source == "region")
        {
            var script = package["scenarios"]![0]!["script"]!;
            script["regions"]![0]!["cells"] = JsonNode.Parse("[[0,0]]");
            script["events"]![0]!["actions"] = JsonNode.Parse("""[{"type":"deploy","groupRef":"guard","regionId":"depot"}]""");
        }
        if (source == "cells")
            package["scenarios"]![0]!["script"]!["events"]![0]!["actions"] = JsonNode.Parse(
                """[{"type":"deploy","groupRef":"guard","cells":[[0,0]]}]""");
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await using var commander = new TableSession(app);
        await commander.Join(room, "守卫", "p1", token);
        var view = await commander.Apply(new { type = "story.trigger", eventId = "check" }, token);
        if (!wall)
        {
            Assert.Collection(view.Action.Choice!.Options!,
                o => Assert.True(o is { Id: "0,0", W: 2, H: 1 }),
                o => Assert.True(o is { Id: "0,0:turn", W: 1, H: 2 }));
            view = await commander.Apply(Resolve(view, "0,0:turn"), token);
        }
        Assert.Null(view.Action.Choice);
        Assert.Contains(view.Figures, f => f is { Owner: "p1", X: 0, Y: 0, W: 1, H: 2 });
    }

    [Fact]
    public async Task DeploymentUsesEachFiguresOriginAndResumesAtBlockedPoint()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var heroId = Guid.NewGuid().ToString();
        var guardId = Guid.NewGuid().ToString();
        string room;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            await Import(http, """
                {"id":"arrival","name":"增援抵达","when":{"type":"round","timing":"end","rounds":[1]},
                 "actions":[{"type":"deploy","groupRef":"guard","placement":{"seat":"p1","nearest":true,
                    "origin":{"kind":"figureCells","cells":[[0,0],[11,0],[11,0]]}}}]}
                """);
            room = await StoryEngineTests.Start(http, heroId, token);
            await using var hero = new TableSession(app, heroId);
            await using var guard = new TableSession(app, guardId);
            await guard.Join(room, "守卫", "p1", token);
            await hero.Connect(room, "运输队", token);
            await guard.Apply(new { type = "round.end" }, token);
            var pending = await guard.Apply(new { type = "round.statusDone" }, token);
            var placement = Assert.IsType<PlacementChoiceView>(pending.Action.Choice!.Placement);
            Assert.Equal(3, placement.Index);
            Assert.Equal(new[] { new Cell(0, 0), new Cell(11, 0) }, placement.SelectedCells);
            Assert.DoesNotContain(pending.Figures, f => f.Owner == "p1" && f.X is not null);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var guardAgain = new TableSession(restarted, guardId);
        var restored = await guardAgain.Connect(room, "守卫", token);
        Assert.Equal(new[] { "10,0", "10,1", "11,1" }, restored.Action.Choice!.Options!.Select(option => option.Id));
        var placed = await guardAgain.Apply(Resolve(restored, "10,0"), token);
        Assert.Null(placed.Action.Choice);
        Assert.Equal(new (int?, int?)[] { (0, 0), (11, 0), (10, 0) },
            placed.Figures.Where(f => f.Owner == "p1").Select(f => (f.X, f.Y)));
        var undone = await guardAgain.Apply(new { type = "undo" }, token);
        Assert.DoesNotContain(undone.Figures, f => f.Owner == "p1" && f.X is not null);
    }

    [Fact]
    public async Task GroupRelocationUsesOneActivePointAndCommitsAllPositionsTogether()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!["figures"] = 2;
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[3,1],[4,1]]}]
            """);
        script["regions"] = JsonNode.Parse("""
            [{"id":"west","name":"西门","cells":[[0,0]],"deployment":{"seat":"p1","active":true}},
             {"id":"east","name":"东门","cells":[[11,0]],"deployment":{"seat":"p1","active":true}},
             {"id":"closed","name":"侧门","cells":[[5,0]],"deployment":{"seat":"p1","active":false}}]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"relocate-team","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"triggered","timing":["activation.start"],
              "conditions":{"type":"all","all":[
                {"type":"compare","ref":"activation.firstFigure","operator":"eq","value":true},
                {"type":"compare","ref":"source.figure","operator":"eq","value":{"ref":"activation.figure"}}]},
              "operations":[{"type":"placeGroupNearDeployment","groupRef":"activation.groupId"}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        var heroGroup = initial.Groups.First(group => group.Owner == "p2");
        var guard = Assert.Single(initial.Groups, group => group.Owner == "p1");
        await hero.Apply(new { type = "activation.start", groupId = heroGroup.Id }, token);
        await hero.Apply(new { type = "activation.end" }, token);

        var point = await officer.Apply(new { type = "activation.start", groupId = guard.Id, figureId = guard.FigureIds[0] }, token);
        Assert.Equal(new[] { new Cell(0, 0), new Cell(11, 0) },
            point.Action.Choice!.Options!.Select(option => option.Cell!.Value));
        var next = await officer.Apply(Resolve(point, "cell:11:0"), token);
        Assert.Equal(new (int?, int?)[] { (3, 1), (4, 1) }, Positions(next));
        var landing = next.Action.Choice!.Options![0];
        Assert.NotEqual(new Cell(11, 0), landing.Cell);
        var placement = Assert.IsType<PlacementChoiceView>(next.Action.Choice.Placement);
        Assert.Equal(2, placement.Index);
        Assert.Equal(2, placement.Total);
        Assert.Equal([new Cell(11, 0)], placement.SelectedCells);
        var placed = await officer.Apply(Resolve(next, landing.Id), token);
        Assert.Null(placed.Action.Choice);
        Assert.Equal(new (int?, int?)[] { (11, 0), (landing.Cell!.Value.X, landing.Cell.Value.Y) }, Positions(placed));

        await officer.Apply(new { type = "activation.end" }, token);
        var second = await officer.Apply(new { type = "activation.figure", figureId = guard.FigureIds[1] }, token);
        Assert.Null(second.Action.Choice);
        Assert.Equal(Positions(placed), Positions(second));

        (int? X, int? Y)[] Positions(TableView view) =>
            view.Figures.Where(figure => figure.GroupId == guard.Id).Select(figure => (figure.X, figure.Y)).ToArray();
    }

    [Fact]
    public async Task MovingMarkerIgnoresTerrainAndKeepsItsDeploymentRegionAndIdentity()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await Import(http, """
            {"id":"relocate","name":"移动信标","when":{"type":"door","doorId":"north","state":"opened"},
             "actions":[
               {"type":"door.set","doorId":"north","state":"closed"},
               {"type":"token.move","ref":"signal","placement":{"seat":"p1","origin":{"kind":"token","ref":"signal"},
                "within":1,"allowOccupied":true,"ignoreTerrain":true}}]}
            """, """{"type":"token.place","ref":"signal","defId":"beacon","x":5,"y":4}""",
            dynamicDeployment: true, configure: package =>
            {
                var map = package["maps"]![0]!;
                map["terrain"]![3] = ".....#......";
                map["terrain"]![5] = "....._......";
                map["edges"]!.AsArray().Add(JsonNode.Parse("""{"id":"v:5,4","kind":"blocking"}"""));
            });
        var heroId = Guid.NewGuid().ToString();
        var room = await StoryEngineTests.Start(http, heroId, token);
        await using var hero = new TableSession(app, heroId);
        await using var guard = new TableSession(app, Guid.NewGuid().ToString());
        await hero.Connect(room, "运输队", token);
        var initial = await guard.Join(room, "守卫", "p1", token);
        var marker = Assert.Single(initial.Tokens, item => item.DefId == "beacon");
        var waiting = await hero.Apply(new { type = "door.toggle", doorId = "north" }, token);
        var paused = await guard.View(item => item.Seq == waiting.Seq, token);
        var options = paused.Action.Choice!.Options!.Select(option => option.Id).ToArray();
        Assert.Contains("5,4", options); // 当前格代表留在原地。
        Assert.Contains("4,4", options); // 阻挡地形边。
        Assert.Contains("5,3", options); // 阻挡地形格。
        Assert.DoesNotContain("5,5", options); // 地图空白。
        Assert.DoesNotContain("6,4", options); // 关闭的门。
        Assert.DoesNotContain("6,3", options); // 墙。
        Assert.DoesNotContain("3,4", options); // 超出距离。

        var moved = await guard.Apply(Resolve(paused, "5,3"), token);
        Assert.Null(moved.Action.Choice);
        Assert.Equal(marker with { X = 5, Y = 3 }, Assert.Single(moved.Tokens, item => item.DefId == "beacon"));
        Assert.Equal(new[] { 5, 3 }, Assert.Single(Assert.Single(moved.Story!.DeployRegions!).Cells));

        var undone = await guard.Apply(new { type = "undo" }, token);
        Assert.Equal(marker, Assert.Single(undone.Tokens, item => item.DefId == "beacon"));
        Assert.Equal(new[] { 5, 4 }, Assert.Single(Assert.Single(undone.Story!.DeployRegions!).Cells));
    }

    [Fact]
    public async Task NeutralPushMayPassThroughFiguresButMustStopOnFreeSpace()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await Import(http, """
            {"id":"push","name":"护送旅客","when":{"type":"door","doorId":"north","state":"opened"},
             "actions":[
               {"type":"token.move","ref":"guest","placement":{"seat":"p2","pushSpaces":1}},
               {"type":"token.move","ref":"guest","placement":{"seat":"p2","pushSpaces":1}}]}
            """, """
            {"type":"token.place","ref":"guest","defId":"beacon","x":3,"y":4},
            {"type":"token.place","ref":"other","defId":"beacon","x":4,"y":3}
            """, configure: package =>
                package["tokens"]!.AsArray().Single(t => (string?)t!["id"] == "beacon")!["neutralFigure"] = true);
        var heroId = Guid.NewGuid().ToString();
        var room = await StoryEngineTests.Start(http, heroId, token);
        await using var hero = new TableSession(app, heroId);
        var initial = await hero.Connect(room, "运输队", token);
        var actor = initial.Figures.First(item => item.Owner == "p2");
        await hero.Apply(new { type = "figure.move", figureId = actor.Id, x = 4, y = 4, reason = "站在过道" }, token);
        var first = await hero.Apply(new { type = "door.toggle", doorId = "north" }, token);
        Assert.Contains(first.Action.Choice!.Options!, item => item.Id == "4,4");
        Assert.Contains(first.Action.Choice.Options!, item => item.Id == "3,4");
        var last = await hero.Apply(Resolve(first, "4,4"), token);
        Assert.DoesNotContain(last.Action.Choice!.Options!, item => item.Id is "4,4" or "4,3");
        var end = await hero.Apply(Resolve(last, "5,4"), token);
        Assert.Contains(end.Tokens, item => item.DefId == "beacon" && item.X == 5 && item.Y == 4);
    }

    [Fact]
    public async Task PushingMarkerUsesMovementEdgesAndCountsDifficultTerrainAsOneSpace()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await Import(http, """
            {"id":"push","name":"推动信标","when":{"type":"door","doorId":"north","state":"opened"},
             "actions":[
               {"type":"door.set","doorId":"north","state":"closed"},
               {"type":"token.move","ref":"signal","placement":{"seat":"p1","pushSpaces":1,"allowOccupied":true}}]}
            """, """{"type":"token.place","ref":"signal","defId":"beacon","x":5,"y":4}""",
            configure: package =>
            {
                var map = package["maps"]![0]!;
                map["terrain"]![3] = ".....~......";
                map["terrain"]![5] = "....._......";
                map["edges"]!.AsArray().Add(JsonNode.Parse("""{"id":"v:5,4","kind":"impassable"}"""));
            });
        var heroId = Guid.NewGuid().ToString();
        var room = await StoryEngineTests.Start(http, heroId, token);
        await using var hero = new TableSession(app, heroId);
        await using var guard = new TableSession(app, Guid.NewGuid().ToString());
        await hero.Connect(room, "运输队", token);
        var initial = await guard.Join(room, "守卫", "p1", token);
        var marker = Assert.Single(initial.Tokens, item => item.DefId == "beacon");
        var waiting = await hero.Apply(new { type = "door.toggle", doorId = "north" }, token);
        var paused = await guard.View(item => item.Seq == waiting.Seq, token);
        var options = paused.Action.Choice!.Options!.Select(option => option.Id).ToArray();
        Assert.Contains("5,4", options);
        Assert.Contains("5,3", options);
        Assert.DoesNotContain("4,4", options);
        Assert.DoesNotContain("6,4", options);
        Assert.DoesNotContain("5,5", options);
        Assert.DoesNotContain("5,2", options);

        var moved = await guard.Apply(Resolve(paused, "5,3"), token);
        Assert.Null(moved.Action.Choice);
        Assert.Equal(marker with { X = 5, Y = 3 }, Assert.Single(moved.Tokens, item => item.DefId == "beacon"));

        await guard.Apply(new { type = "undo" }, token);
        var again = await hero.Apply(new { type = "door.toggle", doorId = "north" }, token);
        var stayed = await guard.Apply(Resolve(await guard.View(item => item.Seq == again.Seq, token), "5,4"), token);
        Assert.Null(stayed.Action.Choice);
        Assert.Equal(marker, Assert.Single(stayed.Tokens, item => item.DefId == "beacon"));
    }

    [Fact]
    public async Task DoorDeploymentCanUndoTwoFiguresWithoutClosingTheDoor()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await Import(http, """
            {"id":"arrive","name":"岗亭换班","when":{"type":"door","doorId":"north","state":"opened"},
             "actions":[
               {"type":"deploy","groupRef":"guard","placement":{"seat":"p1","regionId":"yard"}},
               {"type":"deploy","groupRef":"second","placement":{"seat":"p1","regionId":"yard"}},
               {"type":"deploy","groupRef":"third","placement":{"seat":"p1","regionId":"yard"}}]}
            """, configure: package =>
            {
                var script = package["scenarios"]![0]!["script"]!;
                script["regions"]!.AsArray().Add(JsonNode.Parse("""
                    {"id":"yard","name":"换班处","cells":[[0,0],[1,0],[2,0],[3,0],[4,0],[5,0]]}
                    """));
                var groups = script["setup"]!["groups"]!.AsArray();
                foreach (var id in new[] { "second", "third" })
                {
                    var copy = groups[0]!.DeepClone();
                    copy["ref"] = id;
                    groups.Add(copy);
                }
                package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p1-unit-1")!["figures"] = 1;
            });
        var heroId = Guid.NewGuid().ToString();
        var room = await StoryEngineTests.Start(http, heroId, token);
        await using var hero = new TableSession(app, heroId);
        await using var guard = new TableSession(app, Guid.NewGuid().ToString());
        await hero.Connect(room, "运输队", token);
        await guard.Join(room, "守卫", "p1", token);
        var opened = await hero.Apply(new { type = "door.toggle", doorId = "north" }, token);
        var first = await guard.View(v => v.Seq == opened.Seq, token);
        var second = await guard.Apply(Resolve(first, first.Action.Choice!.Options![0].Id), token);
        var third = await guard.Apply(Resolve(second, second.Action.Choice!.Options![0].Id), token);
        var done = await guard.Apply(Resolve(third, third.Action.Choice!.Options![0].Id), token);
        Assert.Null(done.Action.Choice);
        var oneBack = await guard.Apply(new { type = "undo" }, token);
        Assert.Equal(third.Action.Choice.Id, oneBack.Action.Choice?.Id);
        var twoBack = await guard.Apply(new { type = "undo" }, token);
        Assert.Equal(second.Action.Choice.Id, twoBack.Action.Choice?.Id);
        Assert.True(twoBack.Map.Edges.Single(edge => edge.Id == "v:6,4").Open);
        Assert.Equal(second.Trackers.Single(t => t.Id == "threat").Value, twoBack.Trackers.Single(t => t.Id == "threat").Value);
        Assert.Equal(second.Figures.Select(f => (f.Id, f.X, f.Y)), twoBack.Figures.Select(f => (f.Id, f.X, f.Y)));
        Assert.Single(twoBack.Figures, f => f.Owner == "p1" && f.X is not null);

        Assert.Equal("requested", (await hero.Do(new { type = "undo" }, token)).UndoStatus);
        var request = (await guard.View(v => v.UndoRequest != null && v.Seq == twoBack.Seq, token)).UndoRequest!;
        Assert.Equal($"回到第 {request.Seq} 步之前，已选择部署位置，撤销后重选这枚棋子的落点", request.Summary);
        var next = await guard.Apply(new { type = "choice.resolve", choiceId = twoBack.Action.Choice!.Id,
            optionId = twoBack.Action.Choice.Options![0].Id, seq = twoBack.Seq, requestId = "place-again" }, token);
        Assert.Null(next.UndoRequest);
        var expired = await hero.View(v => v.UndoResult?.RequestId == request.RequestId, token);
        Assert.Equal("expired", expired.UndoResult!.Status);
        Assert.False((await guard.Do(new { type = "undo.answer", undoRequestId = request.RequestId, accept = true }, token)).Ok);
    }

    private static object Resolve(TableView view, string option) => new
    {
        type = "choice.resolve", choiceId = view.Action.Choice!.Id,
        seq = view.Seq, optionId = option, requestId = $"place-{option}"
    };

    private static async Task Import(HttpClient http, string? storyEvent, string? setupAction = null,
        bool dynamicDeployment = false, Action<JsonObject>? configure = null)
    {
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"] = JsonNode.Parse("""[{"id":"depot","name":"仓库","cells":[[5,4],[6,4],[8,4]]}]""");
        script["doors"] = JsonNode.Parse("""[{"id":"north","edgeIds":["v:6,4"]}]""");
        if (dynamicDeployment)
            script["regions"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"landing","name":"落点","cells":[],"tokenDefId":"beacon","deployment":{"seat":"p1","active":true}}
                """));
        if (storyEvent is not null)
            script["events"] = JsonNode.Parse($"[{storyEvent}]");
        if (setupAction is not null)
            script["setup"]!["actions"] = JsonNode.Parse($"[{setupAction}]");
        configure?.Invoke(package);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync());
    }
}

using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class StoryFigureActionsTests
{
    [Fact]
    public async Task ReplacingStoryTokenCreatesControlledFigureAtItsPositionAndUndoRestoresBoth()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-3")!["health"] = 3;
        scenario["tokens"]![0]!["x"] = 3;
        scenario["tokens"]![0]!["y"] = 3;
        var script = scenario["script"]!;
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"courier","unitDefId":"p2-unit-3","seat":"p2","reserve":true,
              "stats":{"healthBonus":{"trackerId":"threat-level","multiplier":1}}}]
            """);
        script["setup"]!["actions"] = JsonNode.Parse("""
            [{"type":"tracker.set","id":"threat-level","value":4},
             {"type":"figure.replace","groupRef":"courier","sourceTokenRef":"crate","owner":"p2"}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"deactivate","name":"恢复标记","when":{"type":"figure",
              "selector":{"groupRef":"courier"},"state":"defeated"},
              "actions":[{"type":"figure.replace","sourceGroupRef":"courier",
                "ref":"crate","defId":"crate"}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        http.DefaultRequestHeaders.Add("X-Player-Id", hero.PlayerId);
        var side = new { values = Array.Empty<object>(), items = Array.Empty<object>() };
        using var campaign = await http.PostAsJsonAsync("/api/campaigns", new
        {
            name = "补给点行动", packageId = "story-test", storybookId = "depot", seat = "p2",
            heroes = StoryDataTests.Heroes(), sides = new { p1 = side, p2 = side }
        }, token);
        campaign.EnsureSuccessStatusCode();
        var campaignId = (string)(await campaign.Content.ReadFromJsonAsync<JsonNode>(token))!["id"]!;
        using var created = await http.PostAsJsonAsync("/api/rooms", new
        {
            name = "补给任务", mode = "campaign", campaignId, missionId = "crate-run"
        }, token);
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync(token));
        var room = (string)(await created.Content.ReadFromJsonAsync<JsonNode>(token))!["roomId"]!;
        var initial = await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        var figure = Assert.Single(initial.Figures, item => item.UnitDefId == "p2-unit-3" && item.X == 3);
        Assert.Equal("p2", figure.Owner);
        Assert.Equal(7, figure.Health);
        Assert.Equal((3, 3), (figure.X, figure.Y));
        Assert.DoesNotContain(initial.Tokens, item => item.DefId == "crate" && item.X == 3 && item.Y == 3);

        var deactivated = await hero.Apply(new { type = "figure.defeat", figureId = figure.Id }, token);
        Assert.DoesNotContain(deactivated.Figures, item => item.Id == figure.Id);
        Assert.Contains(deactivated.Tokens, item => item.DefId == "crate" && item.X == 3 && item.Y == 3);

        var undone = await officer.Apply(new { type = "undo" }, token);
        var restored = Assert.Single(undone.Figures, item => item.UnitDefId == "p2-unit-3" && item.X == 3);
        Assert.Equal("p2", restored.Owner);
        Assert.DoesNotContain(undone.Tokens, item => item.DefId == "crate" && item.X == 3 && item.Y == 3);
    }

    [Fact]
    public async Task MissionLimitsApplyToRegionPushAndStoryPointsUntilOwnActivation()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p1-unit-1")!["figures"] = 1;
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"bonus","name":"额外移动","when":{"type":"manual"},"mode":"manual","repeat":"eachMatch",
              "hint":{"text":"增加移动点"},"actions":[
                {"type":"figure.adjust","groupRef":"guard","movementPoints":1},
                {"type":"figure.grantMovement","selector":{"seat":"p1"},"regionId":"depot","movementPoints":2}]}]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"stand-ground","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"script","timing":["mission.start"],"operations":[
                {"type":"setActivationLimits","target":{"kind":"context","selector":"mission.group.guard"},
                 "preventPush":true,"movementPointsOnlyDuringActivation":true},
                {"type":"pushOutsideRegion","regionId":"depot","target":{"kind":"region","selector":"depot","objectKind":"figure"}}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        var opened = await officer.Join(room, "守卫", "p1", token);
        Assert.Null(opened.Action.Choice);
        var guard = opened.Figures.Single(item => item.UnitDefId == "p1-unit-1");
        Assert.Equal((1, 1), (guard.X, guard.Y));
        var group = initial.Groups.First(item => item.Owner == "p2");
        await hero.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var offered = await officer.Apply(new { type = "story.trigger", eventId = "bonus" }, token);
        Assert.Null(offered.Action.Choice);
        await hero.Apply(new { type = "activation.end" }, token);
        var active = await officer.Apply(new { type = "activation.start", groupId = guard.GroupId }, token);
        Assert.Equal(0, active.Action.MovementPoints);
        var adjusted = await officer.Apply(new { type = "story.trigger", eventId = "bonus" }, token);
        Assert.Equal(3, adjusted.Action.MovementPoints);
    }

    [Fact]
    public async Task StoryMovementGrantsOfferImmediateMovementAndPreserveStoredPoints()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p1-unit-1")!["figures"] = 1;
        script["regions"]![0]!["cells"] = JsonNode.Parse("[[1,1],[2,1],[3,1]]");
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","reserve":false,"regionId":"depot"}]
            """);
        script["setup"]!["actions"] = JsonNode.Parse("""
            [{"type":"tracker.set","id":"threat-level","value":2},
             {"type":"figure.adjust","groupRef":"guard","movementPoints":1},
             {"type":"figure.grantMovement","selector":{"seat":"p1"},"regionId":"depot",
              "movementPoints":{"trackerId":"threat-level","multiplier":2}}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"bonus","name":"额外移动","when":{"type":"manual"},"mode":"manual",
              "hint":{"text":"增加移动点"},"actions":[{"type":"figure.adjust","groupRef":"guard",
                "index":1,"movementPoints":3}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var waiting = await hero.Connect(room, "运输队", token);
        Assert.Null(waiting.Action.Choice?.Options);
        var officerView = await officer.Join(room, "守卫", "p1", token);
        var move = Assert.IsType<ChoiceView>(officerView.Action.Choice);
        Assert.Contains(move.Options!, option => option.Id == "pass");
        var destination = move.Options!.First(option => option.Id.StartsWith("cell:")).Id;
        var moved = await officer.Apply(new { type = "choice.resolve", choiceId = move.Id, optionId = destination,
            seq = officerView.Seq, requestId = "move-guard" }, token);
        var figure = moved.Figures.Single(item => item.UnitDefId == "p1-unit-1");
        Assert.Equal(destination, $"cell:{figure.X}:{figure.Y}");
        var initial = await hero.View(view => view.Seq == moved.Seq && view.Action.Choice is null, token);
        Assert.Contains(initial.Action.Available, option => option.Type == "activation.start");

        var heroGroup = initial.Groups.First(item => item.Owner == "p2");
        await hero.Apply(new { type = "activation.start", groupId = heroGroup.Id }, token);
        var ready = await hero.Apply(new { type = "activation.end" }, token);
        var p1Ready = await officer.View(view => view.Seq == ready.Seq, token);
        Assert.Contains(p1Ready.Action.Available, option => option.Type == "activation.start");
        var active = await officer.Apply(new { type = "activation.start", groupId = figure.GroupId }, token);
        Assert.Equal(1, active.Action.MovementPoints);
        var adjusted = await officer.Apply(new { type = "story.trigger", eventId = "bonus" }, token);
        Assert.Equal(4, adjusted.Action.MovementPoints);

        var undone = await officer.Apply(new { type = "undo" }, token);
        Assert.Equal(1, undone.Action.MovementPoints);
    }

    [Theory]
    [InlineData("p1")]
    [InlineData("p2")]
    public async Task EitherSeatCanInteractWithNeutralFigureAndTakeControl(string seat)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var neutralUnit = package["units"]!.AsArray().First(unit => (string?)unit!["id"] == "p1-unit-3")!.DeepClone();
        neutralUnit["id"] = "courier";
        neutralUnit["name"] = "信使";
        neutralUnit["side"] = null;
        package["units"]!.AsArray().Add(neutralUnit);
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"courier","unitDefId":"courier","seat":"neutral","cells":[[5,4]]},
             {"ref":"sentry","unitDefId":"p1-unit-3","seat":"p1","cells":[[4,4]]}]
            """);
        script["interactions"] = JsonNode.Parse("""
            [{"id":"recruit","target":{"kind":"figure","ref":"courier"}}]
            """);
        script["events"] = JsonNode.Parse($$"""
            [{"id":"recruit","name":"邀请信使","when":{"type":"figure","selector":{"groupRef":"courier"},
               "state":"interacted"},"actions":[{"type":"group.setOwner","groupRef":"courier","owner":"{{seat}}"}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        var neutral = Assert.Single(initial.Figures, figure => figure.Owner == "neutral");
        Assert.Equal(5, neutral.X);
        Assert.Equal(4, neutral.Y);
        var heroFigure = initial.Figures.First(figure => figure.Owner == "p2");
        await hero.Apply(new { type = "figure.move", figureId = heroFigure.Id, x = 5, y = 3, reason = "布置信使旁" }, token);
        var player = seat == "p1" ? officer : hero;
        var actor = seat == "p1" ? Assert.Single(initial.Figures, figure => figure.Owner == "p1") : heroFigure;
        var ready = await player.Apply(new { type = "activation.passTurn", seat, reason = "验证信使互动" }, token);
        Assert.DoesNotContain(neutral.GroupId, Assert.Single(ready.Action.Available, option => option.Type == "activation.start").TargetIds!);
        var active = await player.Apply(new { type = "activation.start", groupId = actor.GroupId }, token);
        Assert.Contains(neutral.Id, Assert.Single(active.Action.Available, option => option.Type == "interact").TargetIds!);

        var recruited = await player.Apply(new { type = "interact", figureId = actor.Id, target = new { kind = "figure", id = neutral.Id } }, token);
        Assert.Equal(seat, Assert.Single(recruited.Figures, figure => figure.Id == neutral.Id).Owner);
        Assert.Equal(seat, Assert.Single(recruited.Groups, group => group.Id == neutral.GroupId).Owner);
        var undone = await player.Apply(new { type = "undo" }, token);
        Assert.Equal("neutral", Assert.Single(undone.Figures, figure => figure.Id == neutral.Id).Owner);
        Assert.Equal("neutral", Assert.Single(undone.Groups, group => group.Id == neutral.GroupId).Owner);
    }

    [Fact]
    public async Task ChangingGroupUnitKeepsSurvivorsInPlaceAndUndoRestoresTheOldCard()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var units = package["units"]!.AsArray();
        var regular = units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
        regular["figures"] = 2;
        regular["health"] = 4;
        var elite = regular.DeepClone();
        elite["id"] = "guard-elite";
        elite["name"] = "精英守卫";
        elite["nameZh"] = null;
        elite["health"] = 7;
        units.Add(elite);
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"]![0]!["cells"] = JsonNode.Parse("[[1,1],[2,1],[3,1]]");
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot","stats":{"healthBonus":1}}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"promote","name":"换部署牌","when":{"type":"figure","selector":{"groupRef":"guard"},"state":"defeated"},
              "actions":[{"type":"group.changeUnit","groupRef":"guard","unitDefId":"guard-elite"}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var initial = await officer.Join(room, "守卫", "p1", token);
        var guards = initial.Figures.Where(figure => figure.UnitDefId == "p1-unit-1").ToArray();
        Assert.Equal([5, 5], guards.Select(figure => figure.Health));
        await officer.Apply(new { type = "group.setActivated", groupId = guards[0].GroupId, activated = true }, token);
        await officer.Apply(new { type = "figure.adjust", figureId = guards[1].Id, damage = 3, reason = "布置伤害" }, token);

        var changed = await officer.Apply(new { type = "figure.defeat", figureId = guards[0].Id }, token);
        var survivor = Assert.Single(changed.Figures, figure => figure.Id == guards[1].Id);
        Assert.Equal(("guard-elite", guards[1].X, guards[1].Y, 3, 8, "精英守卫 2"),
            (survivor.UnitDefId, survivor.X, survivor.Y, survivor.Damage, survivor.Health, survivor.Label));
        var group = Assert.Single(changed.Groups, group => group.Id == guards[0].GroupId);
        Assert.Equal(("guard-elite", true), (group.UnitDefId, group.Activated));

        var undone = await officer.Apply(new { type = "undo" }, token);
        Assert.Equal("p1-unit-1", Assert.Single(undone.Figures, figure => figure.Id == guards[1].Id).UnitDefId);
        Assert.Equal("p1-unit-1", Assert.Single(undone.Groups, group => group.Id == guards[0].GroupId).UnitDefId);
    }

    [Theory]
    [InlineData("figures")]
    [InlineData("size")]
    public async Task ChangingGroupUnitRequiresTheSameFigureCountAndBase(string field)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var units = package["units"]!.AsArray();
        var other = units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!.DeepClone();
        other["id"] = "guard-elite";
        if (field == "figures")
            other["figures"] = (int)other["figures"]! + 1;
        else
            other["size"] = JsonNode.Parse("""{"w":2,"h":2}""");
        units.Add(other);
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","reserve":true}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"promote","name":"换部署牌","when":{"type":"figure","selector":{"groupRef":"guard"},"state":"defeated"},
              "actions":[{"type":"group.changeUnit","groupRef":"guard","unitDefId":"guard-elite"}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.False(imported.IsSuccessStatusCode);
    }

    [Fact]
    public async Task ReplacingInteractingFigureHandsOverRemainingActionAndKeepsTargetPosition()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"driver","unitDefId":"p1-unit-3","seat":"p1","cells":[[4,4]]},
             {"ref":"vehicle","unitDefId":"p1-unit-4","seat":"p1","cells":[[5,4]]}]
            """);
        script["interactions"] = JsonNode.Parse("""
            [{"id":"board","target":{"kind":"figure","ref":"vehicle"},"actor":{"groupRef":"driver"}}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"board","name":"登车","when":{"type":"figure","selector":{"groupRef":"vehicle"},
               "state":"interacted"},"actions":[{"type":"figure.replace","groupRef":"vehicle"}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        var driver = Assert.Single(initial.Figures, figure => figure.UnitDefId == "p1-unit-3");
        var vehicle = Assert.Single(initial.Figures, figure => figure.UnitDefId == "p1-unit-4");
        await officer.Apply(new { type = "activation.passTurn", seat = "p1", reason = "验证登车" }, token);
        var active = await officer.Apply(new { type = "activation.start", groupId = driver.GroupId }, token);
        var boarded = await officer.Apply(new { type = "interact", figureId = driver.Id, target = new { kind = "figure", id = vehicle.Id } }, token);
        Assert.DoesNotContain(boarded.Groups, group => group.Id == driver.GroupId);
        Assert.DoesNotContain(boarded.Figures, figure => figure.Id == driver.Id);
        Assert.Equal(5, Assert.Single(boarded.Figures, figure => figure.Id == vehicle.Id).X);
        Assert.Equal(active.Activation!.Id, boarded.Activation!.Id);
        Assert.Equal(vehicle.GroupId, boarded.Activation.GroupId);
        Assert.Equal(vehicle.Id, boarded.Activation.FigureId);
        Assert.Equal(1, boarded.Activation.ActionsLeft);

        var undone = await officer.Apply(new { type = "undo" }, token);
        Assert.Contains(undone.Figures, figure => figure.Id == driver.Id);
        Assert.Equal(active.Activation.Id, undone.Activation!.Id);
        Assert.Equal(driver.Id, undone.Activation.FigureId);
        Assert.Equal(2, undone.Activation.ActionsLeft);
    }
}

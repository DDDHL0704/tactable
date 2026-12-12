using System.Text.Json.Nodes;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class StoryFigureActionsTests
{
    [Fact]
    public async Task StoryMovementGrantsOfferImmediateMovementAndPreserveStoredPoints()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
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
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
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
    public async Task ReplacingInteractingFigureHandsOverRemainingActionAndKeepsTargetPosition()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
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

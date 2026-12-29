using System.Net;
using System.Text.Json.Nodes;
using Tactable.Geometry;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class StoryFigureCheckTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task DoorChoiceRollsDamageAndAddsConditionToTheOpeningFigure(int damage)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["doors"] = JsonNode.Parse("""[{"id":"north","edgeIds":["v:6,4"]}]""");
        script["events"] = JsonNode.Parse("""
            [{"id":"alarm","name":"仓库警报","when":{"type":"door","doorId":"north","state":"opened"},
              "choice":{"seat":"p1","options":["trap"],"optional":true}},
             {"id":"trap","name":"机关","mode":"manual","when":{"type":"manual"},"maxUses":1,
              "hint":{"text":"触发机关"},"actions":[{"type":"figure.adjust","byActor":true,
              "damageDice":["trap-die"],"conditionsAdd":["stalled"]}]}]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"tag-opener","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"script","timing":["mission.event"],
              "conditions":{"type":"compare","ref":"mission.eventId","operator":"eq","value":"trap"},
              "operations":[{"type":"changeMarker","markerId":"watch","label":"警戒","delta":1,
                "target":{"kind":"context","selector":"mission.interactingFigure","objectKind":"figure"}}]}]
            """);
        package["dice"]!.AsArray().Add(new JsonObject
        {
            ["id"] = "trap-die", ["name"] = "机关骰", ["color"] = "#a11515", ["pool"] = "attack",
            ["faces"] = new JsonArray(Enumerable.Range(0, 6)
                .Select(_ => new JsonObject { ["damage"] = damage, ["surge"] = 1 }).ToArray())
        });
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        await guard.Join(room, "守卫", "p1", token);
        var actor = initial.Figures.First(figure => figure.Owner == "p2");
        await hero.Apply(new { type = "figure.move", figureId = actor.Id, x = 5, y = 4, reason = "布置运输队" }, token);
        await hero.Apply(new { type = "activation.passTurn", seat = "p2", reason = "运输队开始任务" }, token);
        await hero.Apply(new { type = "activation.start", groupId = actor.GroupId }, token);
        var opened = await hero.Apply(new { type = "interact", figureId = actor.Id,
            target = new { kind = "door", id = "north" } }, token);
        var waiting = await guard.View(view => view.Seq == opened.Seq, token);
        Assert.Empty(waiting.Rolls);
        var result = await guard.Apply(new { type = "choice.resolve", waiting.Seq,
            choiceId = waiting.Action.Choice!.Id, optionId = "trap", requestId = "open-trap" }, token);

        var roll = Assert.Single(result.Rolls);
        Assert.Equal("dice", roll.Kind);
        Assert.Equal(actor.Id, roll.TargetFigureId);
        Assert.Equal("trap-die", Assert.Single(roll.Dice).DieId);
        var affected = Assert.Single(result.Figures, figure => figure.Conditions.Contains("stalled"));
        Assert.Equal(actor.Id, affected.Id);
        Assert.Equal(actor.Id, Assert.Single(result.Figures,
            figure => InstanceMarkers.Count(figure.Markers, "watch") == 1).Id);
        Assert.Equal(damage, affected.Damage);
        Assert.All(result.Figures.Where(figure => figure.Id != actor.Id), figure => Assert.Equal(0, figure.Damage));

        var restored = await hero.Apply(new { type = "undo" }, token);
        Assert.Empty(restored.Rolls);
        Assert.All(restored.Figures, figure => Assert.Equal(0, InstanceMarkers.Count(figure.Markers, "watch")));
        Assert.False(Assert.Single(restored.Map.Edges, edge => edge.Id == "v:6,4").Open);
        Assert.DoesNotContain(restored.Figures, figure => figure.Conditions.Contains("stalled"));
    }

    [Theory]
    [InlineData(1, true, null)]
    [InlineData(2, false, null)]
    [InlineData(1, true, 1)]
    [InlineData(1, false, 0)]
    public async Task StatusCheckRunsOneBranchInTheSameBatch(int required, bool passed, int? fixedSuccesses)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        Configure(package, required, fixedSuccesses);
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var before = await hero.Connect(room, "巡查员", token);
        await officer.Join(room, "守卫", "p1", token);
        var status = await officer.Apply(new { type = "round.end" }, token);

        var roll = Assert.Single(status.Rolls);
        Assert.Contains(status.Log, entry => entry.Kind == "round.status");
        Assert.Contains(status.Log, entry => entry.Kind == "check.result" && entry.RollId == roll.Id);
        Assert.Equal(status.Seq, roll.Seq);
        Assert.Equal("test", roll.Kind);
        Assert.Equal(fixedSuccesses ?? 1, roll.Test!.Total);
        Assert.Equal(fixedSuccesses, roll.Test.AutomaticSuccesses);
        Assert.Equal(passed, roll.Test.Passed);
        Assert.Equal(0, roll.Test.Retained);
        Assert.Equal(fixedSuccesses is null ? 1 : 0, roll.Dice.Length);
        Assert.Equal(passed ? 6 : 3, status.Trackers.Single(item => item.Id == "threat").Value);
        Assert.Contains(status.Story!.Events, entry => entry.Id == (passed ? "pass" : "fail") && entry.Seq == status.Seq);
        Assert.DoesNotContain(status.Story.Events, entry => entry.Id == (passed ? "fail" : "pass"));
        var other = await hero.View(view => view.Seq == status.Seq, token);
        Assert.Empty(other.Rolls);
        Assert.DoesNotContain(other.Log, entry => entry.Kind == "check.result" || entry.RollId != null);
        Assert.DoesNotContain(other.Log, entry => entry.Text.Contains("警觉"));

        var restored = await officer.Apply(new { type = "undo" }, token);
        Assert.Empty(restored.Rolls);
        Assert.Equal(before.Trackers, restored.Trackers);
        Assert.DoesNotContain(restored.Story!.Events, entry => entry.Id == "status");
    }

    [Fact]
    public async Task EntryCheckTargetsTheFigureThatMovedIntoTheRegion()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p1-unit-1")!;
        unit["fixedAttributeSuccesses"] = 1;
        unit["figures"] = 1;
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"] = JsonNode.Parse("""
            [{"id":"outside","name":"外侧","cells":[[1,1]]},
             {"id":"depot","name":"仓库","cells":[[2,1],[2,2]]}]
            """);
        script["setup"]!["groups"]![0]!["reserve"] = false;
        script["setup"]!["groups"]![0]!["regionId"] = "outside";
        script["setup"]!["groups"]!.AsArray().Add(JsonNode.Parse("""
            {"ref":"sentry","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"}
            """));
        script["events"] = JsonNode.Parse("""
            [
              {"id":"arrive","name":"到达","repeat":"eachMatch",
               "when":{"type":"figure","selector":{"seat":"p1"},"state":"entered","regionId":"depot"},
               "actions":[{"type":"figure.test","selector":{"seat":"p1","match":"entered"},"regionId":"depot",
                           "test":{"attribute":"alertness","requiredSuccesses":1,"onSuccessEventId":"pass"}}]},
              {"id":"pass","name":"通过","when":{"type":"manual"},
               "actions":[{"type":"tracker.set","id":"threat","value":4}]}
            ]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        await using var player = new TableSession(app);
        await using var commander = new TableSession(app);
        var room = await StoryEngineTests.Start(http, player.PlayerId, token);
        var initial = await player.Connect(room, "巡查员", token);
        await commander.Join(room, "守卫", "p1", token);
        var figure = Assert.Single(initial.Figures, item => item.Owner == "p1" && item.X == 1 && item.Y == 1);
        Assert.Contains(initial.Figures, item => item.Owner == "p1" && item.X == 2 && item.Y == 1);

        var entered = await commander.Apply(new { type = "figure.move", figureId = figure.Id, x = 2, y = 2, reason = "移动棋子" }, token);

        Assert.Contains(entered.Story!.Events, item => item.Id == "arrive");
        var roll = Assert.Single(entered.Rolls);
        Assert.Equal(figure.Id, roll.AttackerFigureId);
        Assert.True(roll.Test!.Passed);
        Assert.Contains(entered.Story!.Events, item => item.Id == "pass");
        Assert.Equal(4, entered.Trackers.Single(item => item.Id == "threat").Value);

        var restored = await commander.Apply(new { type = "undo" }, token);
        Assert.Empty(restored.Rolls);
        Assert.DoesNotContain(restored.Story!.Events, item => item.Id is "arrive" or "pass");
        Assert.Equal(initial.Trackers, restored.Trackers);
    }

    [Theory]
    [InlineData(1, "cell:2:2")]
    [InlineData(2, "cell:2:1")]
    public async Task TargetChecksUseEachFiguresReachAndUpdateOnlyItsSelection(int required, string remainingTarget)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        Configure(package, required);
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"] = JsonNode.Parse("""
            [{"defId":"crate","x":2,"y":1,"ref":"north-one"},
             {"defId":"crate","x":2,"y":1,"ref":"north-two"},
             {"defId":"crate","x":2,"y":2,"ref":"south-one"},
             {"defId":"crate","x":2,"y":2,"ref":"south-two"},
             {"defId":"crate","x":2,"y":2,"ref":"hidden","audience":"p1"},
             {"defId":"crate","x":2,"y":3,"ref":"single"},
             {"defId":"crate","x":8,"y":8,"ref":"far-one"},
             {"defId":"crate","x":8,"y":8,"ref":"far-two"}]
            """);
        var script = scenario["script"]!;
        script["setup"]!["groups"]!.AsArray().Clear();
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p2-unit-3")!;
        unit["attributes"] = JsonNode.Parse("""{"alertness":["strike"]}""");
        script["events"] = JsonNode.Parse($$$"""
            [{"id":"check","name":"检查补给","when":{"type":"manual"},"mode":"manual",
              "hint":{"text":"开始检查"},
              "actions":[{"type":"figure.testTargets","selector":{"seat":"p2","unitDefId":"p2-unit-3"},
                          "targetDefIds":["crate"],"targetWithin":1,"minimumTargetCount":2,
                          "test":{"attribute":"alertness","requiredSuccesses":{{{required}}}}},
                         {"type":"tracker.set","id":"threat","value":4}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var player = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, player.PlayerId, token);
        var initial = await player.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        var figures = initial.Figures.Where(figure => figure.UnitDefId == "p2-unit-3").ToArray();
        Assert.Equal(2, figures.Length);
        await player.Apply(new { type = "figure.move", figureId = figures[0].Id, x = 1, y = 1, reason = "布置棋子" }, token);
        await player.Apply(new { type = "figure.move", figureId = figures[1].Id, x = 1, y = 2, reason = "布置棋子" }, token);

        var opened = await officer.Apply(new { type = "story.trigger", eventId = "check" }, token);
        var first = await player.View(view => view.Seq == opened.Seq && view.Action.Choice?.Options is not null, token);
        Assert.Equal("story.figureTestTarget", first.Action.Choice!.Kind);
        var options = first.Action.Choice.Options!;
        Assert.Equal(["cell:2:1", "cell:2:2", "$skip"], options.Select(option => option.Id));
        Assert.Equal(new Cell(2, 1), options[0].Cell);
        Assert.Equal(new Cell(2, 2), options[1].Cell);
        Assert.Null(options[2].Cell);
        Assert.All(options, option => Assert.Null(option.TokenId));
        var second = await Resolve(first, "cell:2:1", "first-check");
        var result = Assert.Single(second.Rolls);
        Assert.Equal(figures[0].Id, result.AttackerFigureId);
        Assert.Equal(required == 1, result.Test!.Passed);
        var expectedRemaining = required == 1
            ? new[] { "cell:2:2", "$skip" }
            : new[] { "cell:2:1", "cell:2:2", "$skip" };
        Assert.Equal(expectedRemaining, second.Action.Choice!.Options!.Select(option => option.Id));
        Assert.Equal(required == 1 ? 1 : 2, second.Tokens.Count(item => item.X == 2 && item.Y == 1));
        Assert.Equal(2, second.Tokens.Count(item => item.X == 2 && item.Y == 2));
        Assert.Contains(second.Action.Choice.Options!, option => option.Id == remainingTarget);
        var done = await Resolve(second, "$skip", "second-check");
        Assert.Null(done.Action.Choice);
        Assert.Single(done.Rolls);
        Assert.Equal(4, done.Trackers.Single(item => item.Id == "threat").Value);
        var restored = await officer.Apply(new { type = "undo" }, token);
        Assert.Empty(restored.Rolls);
        Assert.Equal(2, restored.Tokens.Count(item => item.X == 2 && item.Y == 1));

        Task<TableView> Resolve(TableView view, string optionId, string requestId) => player.Apply(new
        {
            type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId, view.Seq, requestId
        }, token);
    }

    [Fact]
    public async Task TargetTrackerChecksKeepMarkerAndUpdateCounterForLaterFilteringAndUndo()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        Configure(package, 1, fixedSuccesses: 1);
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"] = JsonNode.Parse("""
            [{"defId":"crate","x":2,"y":1,"ref":"north"},
             {"defId":"beacon","x":2,"y":1,"ref":"south"}]
            """);
        var script = scenario["script"]!;
        script["setup"]!["groups"]!.AsArray().Clear();
        script["setup"]!["trackers"] = JsonNode.Parse("""
            [{"id":"north-count","name":"北侧堆叠","value":2},
             {"id":"south-count","name":"南侧堆叠","value":2}]
            """);
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p2-unit-3")!;
        unit["fixedAttributeSuccesses"] = 1;
        script["events"] = JsonNode.Parse("""
            [{"id":"check","name":"检查堆叠","when":{"type":"manual"},"mode":"manual",
              "hint":{"text":"开始检查"},
              "actions":[{"type":"figure.testTargets","selector":{"seat":"p2","unitDefId":"p2-unit-3"},
                          "targetWithin":1,
                          "targetTrackers":[
                            {"tokenRef":"north","trackerId":"north-count","minimumValue":2,"successDelta":-1},
                            {"tokenRef":"south","trackerId":"south-count","minimumValue":2,"successDelta":-1}],
                          "test":{"attribute":"alertness","requiredSuccesses":1}}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var player = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, player.PlayerId, token);
        var initial = await player.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        var figures = initial.Figures.Where(item => item.UnitDefId == "p2-unit-3").ToArray();
        Assert.Equal(2, figures.Length);
        for (var index = 0; index < figures.Length; index++)
            await player.Apply(new { type = "figure.move", figureId = figures[index].Id, x = 1, y = index + 1, reason = "布置棋子" }, token);

        var opened = await officer.Apply(new { type = "story.trigger", eventId = "check" }, token);
        var choice = await player.View(view => view.Seq == opened.Seq && view.Action.Choice is not null, token);
        var options = choice.Action.Choice!.Options!;
        Assert.Equal(3, options.Length);
        var north = Assert.Single(options, option => option.Id == "token:north");
        var south = Assert.Single(options, option => option.Id == "token:south");
        var skip = Assert.Single(options, option => option.Id == "$skip");
        Assert.Equal(new Cell(2, 1), north.Cell);
        Assert.Equal(north.Cell, south.Cell);
        Assert.Equal(Assert.Single(choice.Tokens, item => item.DefId == "crate").Id, north.TokenId);
        Assert.Equal(Assert.Single(choice.Tokens, item => item.DefId == "beacon").Id, south.TokenId);
        Assert.NotEqual(north.TokenId, south.TokenId);
        Assert.Equal("第 2 行第 3 列 补给箱（2）", north.Label);
        Assert.Equal("第 2 行第 3 列 信号灯（2）", south.Label);
        Assert.Null(skip.Cell);
        Assert.Null(skip.TokenId);

        var next = await Resolve(choice, north.Id, "check-north");
        Assert.Equal(["token:south", "$skip"], next.Action.Choice!.Options!.Select(option => option.Id));
        var complete = await Resolve(next, skip.Id, "skip-south");
        Assert.Null(complete.Action.Choice);
        Assert.Single(complete.Rolls);
        Assert.Equal(1, complete.Trackers.Single(item => item.Id == "north-count").Value);
        Assert.Equal(2, complete.Trackers.Single(item => item.Id == "south-count").Value);
        Assert.Contains(complete.Tokens, item => item.Id == north.TokenId);
        Assert.Contains(complete.Tokens, item => item.Id == south.TokenId);

        var restored = await officer.Apply(new { type = "undo" }, token);
        Assert.Equal(2, restored.Trackers.Single(item => item.Id == "north-count").Value);
        Assert.Empty(restored.Rolls);

        Task<TableView> Resolve(TableView view, string optionId, string requestId) => player.Apply(new
        {
            type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId, view.Seq, requestId
        }, token);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("status")]
    public async Task RejectsMissingOrCyclicBranch(string followUp)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        Configure(package, 1);
        package["scenarios"]![0]!["script"]!["events"]![0]!["actions"]![0]!["test"]!["onSuccessEventId"] = followUp;
        using var imported = await StoryDataTests.Import(http, package);
        Assert.Equal(HttpStatusCode.BadRequest, imported.StatusCode);
    }

    private static void Configure(JsonObject package, int required, int? fixedSuccesses = null)
    {
        var die = package["dice"]!.AsArray().Single(item => (string?)item!["id"] == "strike")!;
        die["faces"] = new JsonArray(die["faces"]!.AsArray().Select(_ => (JsonNode)new JsonObject { ["surge"] = 1 }).ToArray());
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p1-unit-1")!;
        if (fixedSuccesses is { } successes)
            unit["fixedAttributeSuccesses"] = successes;
        else
            unit["attributes"] = JsonNode.Parse("""{"alertness":["strike"]}""");
        unit["figures"] = 1;
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["groups"]![0]!["reserve"] = false;
        script["setup"]!["groups"]![0]!["regionId"] = "depot";
        script["events"] = JsonNode.Parse("""
            [
              {"id":"status","name":"检查仓门","when":{"type":"timing","timing":"round.status"},"repeat":"perRound",
               "actions":[{"type":"figure.test","selector":{"groupRef":"guard","index":1},
                           "test":{"attribute":"alertness","requiredSuccesses":1,"onSuccessEventId":"pass","onFailureEventId":"fail"}},
                          {"type":"tracker.adjust","id":"threat","delta":1}]},
              {"id":"pass","name":"发现脚印","when":{"type":"manual"},"repeat":"perRound","audience":"p1",
               "actions":[{"type":"tracker.set","id":"threat","value":4}]},
              {"id":"fail","name":"继续巡逻","when":{"type":"manual"},"repeat":"perRound","audience":"p1",
               "actions":[{"type":"tracker.set","id":"threat","value":1}]}
            ]
            """);
        script["events"]![0]!["actions"]![0]!["test"]!["requiredSuccesses"] = required;
    }
}

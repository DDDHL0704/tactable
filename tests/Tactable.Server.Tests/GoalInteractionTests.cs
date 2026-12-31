using System.Text.Json.Nodes;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class GoalInteractionTests
{
    private static async Task<JsonObject> Package(HttpClient http)
    {
        var package = await StoryDataTests.StoryPackage(http);
        var scene = package["scenarios"]![0]!;
        scene["zones"]!.AsArray().Single(item => (string?)item!["seat"] == "p2")!["cells"] =
            JsonNode.Parse("[[2,1],[2,2]]");
        scene["tokens"] = JsonNode.Parse("""
            [{"ref":"switch","defId":"beacon","x":3,"y":1},
             {"ref":"radio","defId":"beacon","x":3,"y":2}]
            """);
        var script = scene["script"]!;
        script["objectives"] = JsonNode.Parse("""
            [{"id":"send","text":"送出信号即获胜","seat":"p2","audience":"all","interactionIds":["signal"]},
             {"id":"watch","text":"守卫密令","seat":"p1","interactionIds":["inspect"]}]
            """);
        script["interactions"] = JsonNode.Parse("""
            [{"id":"signal","target":{"kind":"token","ref":"radio"},"label":"发送信号"},
             {"id":"inspect","target":{"kind":"token","ref":"switch"},"label":"查看开关"}]
            """);
        script["results"] = JsonNode.Parse("""
            [{"id":"done","winner":"p2","when":{"type":"token","refs":["radio"],"state":"interacted","seat":"p2"},
              "story":{"text":"信号已发出"}}]
            """);
        return package;
    }

    private static async Task<TableView> Start(TactableApp app, TableSession hero, JsonObject package, CancellationToken token)
    {
        using var http = app.CreateClient();
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        var actor = initial.Figures.First(f => f.Owner == "p2");
        return await hero.Apply(new { type = "activation.start", groupId = actor.GroupId }, token);
    }

    [Fact]
    public async Task OnlyTheWinningTargetIsMarkedAndTheActionEndsTheMission()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await using var hero = new TableSession(app);
        var active = await Start(app, hero, await Package(http), token);
        var radio = active.Tokens.Single(t => t.Y == 2);
        var button = Assert.Single(active.Action.Available, a => a.Type == "interact");
        Assert.True(button.Objective && button.Wins);
        Assert.Equal(2, button.TargetIds!.Length);
        Assert.Equal(radio.Id, Assert.Single(button.ObjectiveTargetIds!));
        Assert.Equal(radio.Id, Assert.Single(button.WinningTargetIds!));
        var hint = Assert.Single(active.Action.ObjectiveInteractions!);
        Assert.True(hint.Enabled && hint.Wins);
        Assert.Empty(hint.Shortfalls);
        Assert.DoesNotContain("InteractionIds", System.Text.Json.JsonSerializer.Serialize(
            Assert.Single(active.Story!.Objectives)));
        var done = await hero.Apply(new { type = "interact", figureId = active.Action.FigureId, target = hint.Target }, token);
        Assert.Equal("p2", done.Story!.Result!.Winner);
        Assert.Null(done.Action.ObjectiveInteractions);
    }

    [Fact]
    public async Task DistanceAndActionDeficitSurviveAnOrdinaryInteractionNextToTheActor()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await using var hero = new TableSession(app);
        var package = await Package(http);
        package["scenarios"]![0]!["tokens"]![1]!["x"] = 7;
        var active = await Start(app, hero, package, token);
        var button = Assert.Single(active.Action.Available, a => a.Type == "interact");
        Assert.True(button.Enabled);
        Assert.False(button.Objective || button.Wins);
        var hint = Assert.Single(active.Action.ObjectiveInteractions!);
        Assert.False(hint.Enabled || hint.Wins);
        Assert.Equal(5, hint.Distance);
        Assert.Equal(4, Assert.Single(hint.Shortfalls, s => s.Kind == "distance").Missing);
        await hero.Apply(new { type = "action.move" }, token);
        var spent = await hero.Apply(new { type = "action.move" }, token);
        Assert.Contains(Assert.Single(spent.Action.ObjectiveInteractions!).Shortfalls, s => s.Kind == "action");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NeitherACoveredFaceNorAFutureObjectiveDisclosesTheEnding(bool covered)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await using var hero = new TableSession(app);
        var package = await Package(http);
        var scene = package["scenarios"]![0]!;
        if (covered)
            scene["tokens"]![1]!["faceUp"] = false;
        else
        {
            var script = scene["script"]!;
            var current = script["objectives"]![0]!;
            script["events"]![0]!["actions"] = new JsonArray(new JsonObject
                { ["type"] = "objective.set", ["objective"] = current.DeepClone() });
            current.AsObject().Remove("interactionIds");
            current["id"] = "signal";
            script["events"]![0]!["actions"]![0]!["objective"]!["id"] = "signal";
            current["text"] = "等待指令";
        }
        var active = await Start(app, hero, package, timeout.Token);
        Assert.Null(active.Action.ObjectiveInteractions);
        Assert.DoesNotContain(active.Action.Available, a => a.Objective || a.Wins);
    }

    [Fact]
    public async Task ReusedGoalIdRequiresItsPublicStageAndTheWholeFootprintCounts()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await using var hero = new TableSession(app);
        var package = await Package(http);
        var scene = package["scenarios"]![0]!;
        scene["tokens"]![1]!["x"] = 4;
        var script = scene["script"]!;
        script["objectives"] = JsonNode.Parse("""
            [{"id":"done","seat":"p2","audience":"all","text":"先检查开关"}]
            """);
        script["regions"] = JsonNode.Parse("""
            [{"id":"rim","name":"平台外围","cells":[[2,0],[3,0],[4,0],[5,0],[2,1],[5,1],[2,2],[5,2],[2,3],[3,3],[4,3],[5,3]]}]
            """);
        script["interactions"]![0]!["actorRegionId"] = "rim";
        script["interactions"]![0]!["when"] = JsonNode.Parse("""
            {"type":"figure","state":"inside","selector":{"seat":"p1"},"regionId":"rim","op":"lte","value":0}
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"ready","name":"通电","when":{"type":"token","refs":["switch"],"state":"interacted"},
              "story":{"text":"可以发送信号了"},
              "actions":[{"type":"objective.set","objective":{"id":"done","seat":"p2","audience":"all","text":"发送信号即获胜"}}]}]
            """);
        script["results"]![0]!["when"] = JsonNode.Parse("""
            {"type":"all","conditions":[{"type":"event","eventId":"ready"},
              {"type":"token","refs":["radio"],"state":"interacted","seat":"p2"}]}
            """);
        var active = await Start(app, hero, package, token);
        Assert.Null(active.Action.ObjectiveInteractions);
        Assert.Null(Assert.Single(active.Story!.Objectives).Counts);
        var first = active.Tokens.Single(t => t.X == 3);
        var ready = await hero.Apply(new { type = "interact", figureId = active.Action.FigureId,
            target = new { kind = "token", id = first.Id } }, token);
        Assert.Equal(1, ready.Action.ActionsLeft);
        var count = Assert.Single(Assert.Single(ready.Story!.Objectives).Counts!);
        Assert.Equal((0, 0, 0L), (count.Current, count.Target, count.Missing));
        Assert.Empty(count.FigureIds!);
        Assert.Equal(12, count.Cells!.Length);
        var hint = Assert.Single(ready.Action.ObjectiveInteractions!);
        Assert.True(hint.Wins);
        Assert.Equal(1, hint.Distance);
        Assert.Equal(1, ready.Action.TargetDistances![hint.Target.Id]);
        await using var other = new TableSession(app);
        var watching = await other.Join(active.RoomId, "守卫", "p1", token);
        Assert.True(Assert.Single(watching.Action.ObjectiveInteractions!).Wins);
        Assert.DoesNotContain(watching.Action.Available, a => a.Enabled && a.Type == "interact");
        var spent = await hero.Apply(new { type = "action.move" }, token);
        var unavailable = Assert.Single(spent.Action.ObjectiveInteractions!);
        Assert.False(unavailable.Wins || unavailable.Enabled);
        Assert.Contains(unavailable.Shortfalls, s => s.Kind == "action");
    }

    [Fact]
    public async Task OnlyTheLastPublicRemovalWins()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await using var hero = new TableSession(app);
        var package = await Package(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["objectives"] = JsonNode.Parse("""
            [{"id":"secure","seat":"p2","text":"收回两个装置","interactionIds":["inspect","signal"]}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"take-a","name":"收回开关","when":{"type":"token","state":"interacted","refs":["switch"]},
              "actions":[{"type":"token.remove","ref":"switch","reason":"claimed"}]},
             {"id":"take-b","name":"收回电台","when":{"type":"token","state":"interacted","refs":["radio"]},
              "actions":[{"type":"token.remove","ref":"radio","reason":"claimed"}]}]
            """);
        script["results"]![0]!["when"] = JsonNode.Parse("""
            {"type":"token","refs":["switch","radio"],"state":"removed","reason":"claimed","minCount":2}
            """);
        var active = await Start(app, hero, package, token);
        Assert.DoesNotContain(active.Action.Available, a => a.Wins);
        var first = active.Action.ObjectiveInteractions!.First();
        var ready = await hero.Apply(new { type = "interact", figureId = first.FigureId, target = first.Target }, token);
        Assert.True(Assert.Single(ready.Action.ObjectiveInteractions!).Wins);
    }

    private static async Task<JsonObject> CountedPackage(HttpClient http)
    {
        var package = await Package(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["trackers"] = JsonNode.Parse("""[{"id":"sent","name":"已发送","value":0}]""");
        script["objectives"]![0]!["finishes"] = JsonNode.Parse("""
            [{"interactionId":"signal","when":{"type":"tracker","id":"sent","op":"eq","value":1}}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"emit","name":"发送","when":{"type":"token","state":"interacted","refs":["radio"],"seat":"p2"},
              "repeat":"eachMatch","actions":[{"type":"tracker.adjust","id":"sent","delta":1}]}]
            """);
        script["results"]![0]!["when"] = JsonNode.Parse("""{"type":"tracker","id":"sent","op":"gte","value":2}""");
        return package;
    }

    [Theory]
    [InlineData("eachMatch", true)]
    [InlineData("once", false)]
    public async Task OnlyTheInteractionThatReachesTheRealThresholdWins(string repeat, bool canWin)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await using var hero = new TableSession(app);
        var package = await CountedPackage(http);
        package["scenarios"]![0]!["script"]!["events"]![0]!["repeat"] = repeat;
        var active = await Start(app, hero, package, token);
        var first = Assert.Single(active.Action.ObjectiveInteractions!);
        Assert.True(first.Enabled);
        Assert.False(first.Wins);
        var send = new { type = "interact", figureId = first.FigureId, target = first.Target };
        var second = await hero.Apply(send, token);
        Assert.Null(second.Story!.Result);
        Assert.Equal(1, second.Trackers.Single(t => t.Id == "sent").Value);
        var next = Assert.Single(second.Action.ObjectiveInteractions!);
        Assert.True(next.Enabled);
        Assert.Equal(canWin, next.Wins);
        Assert.Equal(canWin, second.Action.Available.Any(a => a.Wins));
        var result = (await hero.Apply(send, token)).Story!.Result;
        Assert.Equal(canWin ? "p2" : null, result?.Winner);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("wrongValue")]
    [InlineData("otherTarget")]
    [InlineData("otherInteraction")]
    [InlineData("otherResult")]
    [InlineData("secret")]
    [InlineData("manual")]
    [InlineData("unprovenDamage")]
    public async Task RejectFinishWithoutACausalPath(string problem)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await CountedPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        var entry = script["events"]![0]!;
        var finish = script["objectives"]![0]!["finishes"]![0]!;
        switch (problem)
        {
            case "missing": finish.AsObject().Remove("when"); break;
            case "wrongValue": finish["when"]!["value"] = 0; break;
            case "otherTarget": entry["when"]!["refs"]![0] = "switch"; break;
            case "otherInteraction": entry["when"]!["interactionId"] = "inspect"; break;
            case "otherResult": script["results"]![0]!["when"]!["value"] = 3; break;
            case "secret": entry["audience"] = "p1"; break;
            case "manual":
                entry["mode"] = "manual";
                entry["hint"] = JsonNode.Parse("""{"text":"等候发送"}""");
                break;
            case "unprovenDamage":
                finish.AsObject().Remove("when");
                finish["damage"] = 5;
                break;
        }
        using var imported = await StoryDataTests.Import(http, package);
        Assert.False(imported.IsSuccessStatusCode);
        Assert.Contains("signal", await imported.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task UnknownLinksAreRejectedEvenInsideEvents()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await Package(http);
        package["scenarios"]![0]!["script"]!["events"]![0]!["actions"] = JsonNode.Parse("""
            [{"type":"objective.set","objective":{"seat":"p2","id":"send","text":"检查","interactionIds":["unknown"]}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.False(imported.IsSuccessStatusCode);
    }
}

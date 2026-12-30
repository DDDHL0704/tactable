using System.Text.Json.Nodes;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class StoryNeutralMovementTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClosingDoorResumesOriginalSeatForNeutralAfterOtherOwnerChooses(bool scripted)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p2-unit-4")!.DeepClone();
        unit["id"] = "cart";
        unit["name"] = "货车";
        unit["side"] = null;
        package["units"]!.AsArray().Add(unit);
        var map = package["maps"]![0]!;
        map["terrain"] = new JsonArray(Enumerable.Range(0, 10).Select(_ => (JsonNode?)JsonValue.Create("............")).ToArray());
        map["edges"] = JsonNode.Parse("""
            [{"id":"v:6,4","kind":"door","open":true},{"id":"v:6,5","kind":"door","open":true}]
            """);
        var script = package["scenarios"]![0]!["script"]!;
        script["doors"] = JsonNode.Parse("""[{"id":"gate","edgeIds":["v:6,4","v:6,5"]}]""");
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"first","unitDefId":"cart","seat":"p2","cells":[[5,4]]},
             {"ref":"second","unitDefId":"cart","seat":"neutral","cells":[[5,5]]}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"close","name":"关门","mode":"manual","when":{"type":"manual"},"hint":{"text":"关门"},
              "actions":[{"type":"door.set","doorId":"gate","state":"closed"}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "甲", token);
        await officer.Join(room, "乙", "p1", token);
        var pending = scripted
            ? await officer.Apply(new { type = "story.trigger", eventId = "close" }, token)
            : await officer.Apply(new { type = "door.toggle", edgeId = "v:6,4" }, token);
        var first = await hero.View(v => v.Seq == pending.Seq, token);
        Assert.Equal(scripted ? "story.doorPush" : "door.push", first.Action.Choice!.Kind);
        var next = await hero.Apply(new { type = "choice.resolve", choiceId = first.Action.Choice.Id,
            optionId = "cell:4:4", seq = first.Seq, requestId = "first" }, token);
        Assert.Equal("p1", next.Action.ActiveSeat);
        var second = await officer.View(v => v.Seq == next.Seq, token);
        var closed = await officer.Apply(new { type = "choice.resolve", choiceId = second.Action.Choice!.Id,
            optionId = "cell:4:5", seq = second.Seq, requestId = "second" }, token);
        Assert.Null(closed.Action.Choice);
        Assert.All(closed.Map.Edges, edge => Assert.False(edge.Open));
        Assert.Equal(4, closed.Figures.Single(f => f.Owner == "neutral").X);
    }

    [Theory]
    [InlineData("\"chooseSeat\":\"neutral\"")]
    [InlineData("\"reduceByAdjacent\":{\"seat\":\"missing\"}")]
    [InlineData("\"reduceByAdjacent\":{\"seat\":\"p1\",\"match\":\"all\"}")]
    [InlineData("\"requireAdjacent\":{\"groupRef\":\"missing\"}")]
    [InlineData("\"countSpaces\":true")]
    public async Task InvalidMovementSelectionIsRejected(string property)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["setup"]!["actions"] = JsonNode.Parse($$$"""
            [{"type":"figure.grantMovement","selector":{"seat":"p1"},"regionId":"depot",
              "movementPoints":5,{{{property}}}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, imported.StatusCode);
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(4, true)]
    [InlineData(1, false)]
    [InlineData(4, false, true)]
    [InlineData(4, false, true, true)]
    public async Task StatusMovementFreezesEachFiguresBudgetAndUsesChosenSeat(
        int points, bool skip, bool requireSentry = false, bool evacuateOnEntry = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p1-unit-3")!.DeepClone();
        unit["id"] = "courier";
        unit["name"] = "信使";
        unit["side"] = null;
        package["units"]!.AsArray().Add(unit);
        var map = package["maps"]![0]!;
        map["terrain"] = new JsonArray(Enumerable.Range(0, 10).Select(_ => (JsonNode?)JsonValue.Create("............")).ToArray());
        map["edges"] = new JsonArray();
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"]![0]!["cells"] = JsonNode.Parse("[[5,4],[5,6]]");
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"first","unitDefId":"courier","seat":"neutral","cells":[[5,4]]},
             {"ref":"second","unitDefId":"courier","seat":"neutral","cells":[[5,6]]},
             {"ref":"guard","unitDefId":"p1-unit-3","seat":"p1","cells":[[4,5]]},
             {"ref":"sentry","unitDefId":"p1-unit-3","seat":"p1","cells":[[4,4]]}]
            """);
        script["events"] = JsonNode.Parse($$$"""
            [{"id":"escort","name":"护送信使","when":{"type":"timing","timing":"round.status"},
              "repeat":"perRound","actions":[
                {"type":"figure.grantMovement","selector":{"unitDefId":"courier"},"regionId":"depot",
                 "movementPoints":{{{points}}},"chooseSeat":"p2","reduceByAdjacent":{"seat":"p1"}},
                {"type":"group.setOwner","groupRef":"guard","owner":"p2"},
                {"type":"group.setOwner","groupRef":"sentry","owner":"p2"}]}]
            """);
        if (requireSentry)
            script["events"]![0]!["actions"]![0]!["requireAdjacent"] = JsonNode.Parse("""{"groupRef":"sentry"}""");
        if (evacuateOnEntry)
        {
            // 移动两格必经困难地形。按移动点结算时到不了对面。
            map["terrain"] = new JsonArray(Enumerable.Range(0, 10).Select(_ => (JsonNode?)JsonValue.Create("......~.....")).ToArray());
            script["events"]![0]!["actions"]![0]!["countSpaces"] = true;
            script["regions"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"exit","name":"出口","cells":[[6,3],[6,4],[6,5]]}
                """));
            script["events"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"leave","name":"撤离","when":{"type":"figure","selector":{"unitDefId":"courier"},
                 "state":"entered","regionId":"exit"},"actions":[
                 {"type":"figure.evacuate","selector":{"unitDefId":"courier","match":"entered"},"regionId":"exit"}]}
                """));
        }
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        var neutrals = initial.Figures.Where(figure => figure.Owner == "neutral").ToArray();
        Assert.Equal(2, neutrals.Length);
        Assert.DoesNotContain(initial.Action.Available.Where(action => action.Type == "activation.start")
            .SelectMany(action => action.TargetIds ?? []), id => neutrals.Any(figure => figure.GroupId == id));
        var pending = await hero.Apply(new { type = "round.end" }, token);
        var summary = Assert.Single(pending.Story!.Events, item => item.Id == "escort").Actions[0];
        Assert.Contains(pending.Log, item => item.Text.Contains(summary));
        if (points == 1)
        {
            Assert.Equal("符合条件的 2 枚棋子各获得 0 点移动点（因相邻的指挥官方棋子扣减 1 点）", summary);
            Assert.False(pending.StatusStarting);
            Assert.Null(pending.Action.Choice);
            Assert.All(pending.Figures.Where(figure => figure.Owner == "neutral"), figure => Assert.Equal(5, figure.X));
            return;
        }

        Assert.True(pending.StatusStarting);
        if (requireSentry)
            Assert.Equal(evacuateOnEntry
                ? "符合条件的 1 枚棋子可移动至多 2 格（因相邻的指挥官方棋子扣减 2 格）"
                : "符合条件的 1 枚棋子获得 2 点移动点（因相邻的指挥官方棋子扣减 2 点）", summary);
        else
        {
            var upper = neutrals.Single(f => f.Y == 4);
            var lower = neutrals.Single(f => f.Y == 6);
            Assert.Contains($"{upper.DisplayLabel ?? upper.Label}获得 2 点移动点（因相邻的指挥官方棋子扣减 2 点）", summary);
            Assert.Contains($"{lower.DisplayLabel ?? lower.Label}获得 3 点移动点（因相邻的指挥官方棋子扣减 1 点）", summary);
        }
        var hidden = await officer.View(view => view.Seq == pending.Seq, token);
        Assert.Null(hidden.Action.Choice?.Options);
        var first = Assert.IsType<ChoiceView>(pending.Action.Choice);
        Assert.Contains(first.Options!, option => option.Id == "cell:7:4");
        Assert.DoesNotContain(first.Options!, option => option.Id == "cell:8:4");
        var next = await hero.Apply(new { type = "choice.resolve", choiceId = first.Id,
            optionId = skip ? "pass" : "cell:7:4", seq = pending.Seq, requestId = "first-courier" }, token);
        if (requireSentry)
        {
            Assert.Null(next.Action.Choice);
            var moved = next.Figures.Single(figure => figure.Id == neutrals.Single(item => item.Y == 4).Id);
            Assert.Equal(evacuateOnEntry, moved.Evacuated);
            Assert.Equal(evacuateOnEntry ? (int?)null : 7, moved.X);
            Assert.Equal(5, next.Figures.Single(figure => figure.Owner == "neutral" && figure.Y == 6).X);
            return;
        }
        var second = Assert.IsType<ChoiceView>(next.Action.Choice);
        Assert.True(next.StatusStarting);
        Assert.Contains(second.Options!, option => option.Id == "cell:8:6");
        Assert.DoesNotContain(second.Options!, option => option.Id == "cell:9:6");
        var resolved = await hero.Apply(new { type = "choice.resolve", choiceId = second.Id,
            optionId = skip ? "pass" : "cell:8:6", seq = next.Seq, requestId = "second-courier" }, token);
        Assert.Null(resolved.Action.Choice);
        Assert.False(resolved.StatusStarting);
        Assert.All(resolved.Figures.Where(figure => neutrals.Any(neutral => neutral.Id == figure.Id)),
            figure => Assert.Equal("neutral", figure.Owner));
        var undone = await hero.Apply(new { type = "undo" }, token);
        Assert.All(undone.Figures.Where(figure => figure.Owner == "neutral"), figure => Assert.Equal(5, figure.X));
        Assert.Equal(2, undone.Figures.Count(figure => figure.Owner == "p1"));
    }
}

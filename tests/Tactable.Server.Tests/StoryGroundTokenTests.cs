using System.Text.Json.Nodes;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class StoryGroundTokenTests
{
    private static object Choose(TableView view, string id) => new
    {
        type = "choice.resolve", choiceId = view.Action.Choice!.Id, seq = view.Seq,
        optionId = id, requestId = Guid.NewGuid().ToString()
    };

    private static async Task<JsonObject> Package(HttpClient http)
    {
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"] = JsonNode.Parse("""
            [{"ref":"a","defId":"beacon","x":3,"y":1},{"ref":"b","defId":"beacon","x":4,"y":1},
             {"ref":"c","defId":"beacon","x":5,"y":1},{"ref":"d","defId":"beacon","x":6,"y":1,"faceUp":false}]
            """);
        var script = scenario["script"]!;
        script["events"] = JsonNode.Parse("""
            [{"id":"check","name":"分配","when":{"type":"manual"},"mode":"manual","hint":{"text":"分配"},
              "actions":[
                {"type":"token.claim","chooseSeat":"p1","tokenOptions":[
                  {"ref":"a"},{"ref":"b"},{"ref":"c","when":{"type":"door","doorId":"v:6,4","state":"open"}},{"ref":"d"}]},
                {"type":"token.moveEach","chooseSeat":"p1","spaces":2,"tokenOptions":[{"ref":"a"},{"ref":"b"},{"ref":"c"}]}]},
             {"id":"counted","name":"登记","when":{"type":"token","refs":["a","b"],"state":"removed","seat":"p1","reason":"claimed"},
              "story":{"text":"已登记"}}]
            """);
        return package;
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("signal")]
    [InlineData("distance")]
    public async Task InvalidSelectionIsRejected(string error)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await Package(http);
        var actions = package["scenarios"]![0]!["script"]!["events"]![0]!["actions"]!;
        var first = actions[0]!["tokenOptions"]![0]!;
        if (error == "distance")
            actions[1]!["spaces"] = 0;
        else if (error == "signal")
            first["when"] = JsonNode.Parse("""{"type":"round","timing":"end"}""");
        else
            first["ref"] = error == "missing" ? "unknown" : "b";
        using var imported = await StoryDataTests.Import(http, package);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, imported.StatusCode);
    }

    [Fact]
    public async Task GroundTokenNumbersExcludePrivateTokensAndOtherCells()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await Package(http);
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"] = JsonNode.Parse("""
            [{"ref":"a","defId":"beacon","x":3,"y":1},
             {"ref":"hidden","defId":"beacon","x":3,"y":1,"audience":"p1"},
             {"ref":"b","defId":"beacon","x":3,"y":1},
             {"ref":"c","defId":"beacon","x":4,"y":1}]
            """);
        scenario["script"]!["events"]![0]!["actions"] = JsonNode.Parse("""
            [{"type":"token.claim","chooseSeat":"p2","tokenOptions":[{"ref":"b"},{"ref":"c"},{"ref":"a"}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        await officer.Apply(new { type = "story.trigger", eventId = "check" }, token);
        var view = await hero.View(table => table.Action.Choice?.Kind == "story.chooseToken", token);
        var name = view.Tokens.First(t => t.X == 3).Label;
        Assert.Equal(new[] { $"{name}（第 2 枚） 第 2 行第 4 列", $"{name} 第 2 行第 5 列",
            $"{name}（第 1 枚） 第 2 行第 4 列" }, view.Action.Choice!.Options!.Select(o => o.Label));
    }

    [Fact]
    public async Task ClaimThenMoveOnceWithNoStackingAndUndo()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        using var imported = await StoryDataTests.Import(http, await Package(http));
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var view = await officer.Join(room, "守卫", "p1", token);
        var ids = view.Tokens.ToDictionary(t => t.X, t => t.Id);
        var pick = await officer.Apply(new { type = "story.trigger", eventId = "check" }, token);
        Assert.Equal("story.chooseToken", pick.Action.Choice!.Kind);
        Assert.Equal([ids[3], ids[4]], pick.Action.Choice.Options!.Select(o => o.Id));
        Assert.Contains(pick.Action.Choice.Options!, o => o.Id == ids[3] && o.Cell is { X: 3, Y: 1 });
        var move = await officer.Apply(Choose(pick, ids[3]), token);
        Assert.Contains(move.Log, entry => entry.Text.Contains("守卫 拿取"));
        Assert.DoesNotContain(move.Tokens, t => t.Id == ids[3]);
        var cell = await officer.Apply(Choose(move, ids[4]), token);
        Assert.Equal("story.placeCell", cell.Action.Choice!.Kind);
        Assert.DoesNotContain(cell.Action.Choice.Options!, o => o.Id == "5,1");
        Assert.Contains(cell.Action.Choice.Options!, o => o.Id == "3,1" && o.Cell is { X: 3, Y: 1 });
        var next = await officer.Apply(Choose(cell, "3,1"), token);
        Assert.Equal([ids[5], "done"], next.Action.Choice!.Options!.Select(o => o.Id));
        Assert.Null(next.Action.Choice.Options![1].Cell);
        var finished = await officer.Apply(Choose(next, "done"), token);
        Assert.Equal(3, finished.Tokens.Single(t => t.Id == ids[4]).X);
        Assert.Contains(finished.Story!.Events, e => e.Id == "counted");
        var undone = await officer.Apply(new { type = "undo" }, token);
        Assert.Equal(4, undone.Tokens.Count);
        Assert.Equal(4, undone.Tokens.Single(t => t.Id == ids[4]).X);
    }

    [Fact]
    public async Task OnlyEligibleTokenIsClaimedForChosenSeatAndCannotBeClaimedTwice()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await Package(http);
        var events = package["scenarios"]![0]!["script"]!["events"]!;
        events[0]!["actions"] = JsonNode.Parse("""
            [{"type":"token.claim","chooseSeat":"p2","tokenOptions":[{"ref":"a"},{"ref":"d"}]},
             {"type":"token.claim","chooseSeat":"p1","tokenOptions":[{"ref":"a"},{"ref":"d"}]}]
            """);
        events[1]!["when"]!["seat"] = "p2";
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        var finished = await officer.Apply(new { type = "story.trigger", eventId = "check" }, token);
        Assert.Null(finished.Action.Choice);
        Assert.Equal(3, finished.Tokens.Count);
        Assert.Contains(finished.Log, entry => entry.Text.Contains("运输队 拿取"));
        Assert.Contains(finished.Story!.Events, e => e.Id == "counted");
    }
}

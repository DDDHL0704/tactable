using System.Text.Json;
using System.Text.Json.Nodes;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class StoryRegionDistanceTests
{
    [Theory]
    [InlineData("""{"type":"figure.grantMovement","selector":{"seat":"p1"},"regionId":"depot","minDistance":0,"movementPoints":1}""")]
    [InlineData("""{"type":"figure.grantMovement","selector":{"seat":"p1"},"regionId":"unknown","minDistance":1,"movementPoints":1}""")]
    public async Task MovementRequiresPositiveDistanceAndKnownRegion(string action)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["setup"]!["actions"] = new JsonArray(JsonNode.Parse(action));
        using var response = await StoryDataTests.Import(http, package);
        Assert.False(response.IsSuccessStatusCode);
        Assert.Contains("figure.grantMovement", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task MovementUsesNearestRegionCellAndIncludesTheThreshold()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"]![0]!["cells"] = JsonNode.Parse("[[1,1],[2,1]]");
        package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p1-unit-1")!["figures"] = 1;
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"inside","unitDefId":"p1-unit-1","seat":"p1","cells":[[1,1]]},
             {"ref":"near","unitDefId":"p1-unit-1","seat":"p1","cells":[[4,1]]},
             {"ref":"far","unitDefId":"p1-unit-1","seat":"p1","cells":[[5,1]]}]
            """);
        script["setup"]!["actions"] = JsonNode.Parse("""
            [{"type":"figure.grantMovement","selector":{"seat":"p1"},"regionId":"depot",
              "minDistance":3,"movementPoints":1}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var view = await officer.Join(room, "守卫", "p1", token);
        var move = Assert.IsType<ChoiceView>(view.Action.Choice);
        var far = view.Figures.Single(f => f.Owner == "p1" && f.X == 5);
        var destination = move.Options!.First(option => option.Id.StartsWith("cell:")).Id;
        var moved = await officer.Apply(new { type = "choice.resolve", choiceId = move.Id, optionId = destination,
            seq = view.Seq, requestId = Guid.NewGuid().ToString() }, token);
        Assert.Null(moved.Action.Choice);
        var after = moved.Figures.Single(f => f.Id == far.Id);
        Assert.Equal(destination, $"cell:{after.X}:{after.Y}");
    }

    [Fact]
    public async Task AllHeroesMustBeAdjacentToTheRegionWithoutOverlappingIt()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"]![0]!["cells"] = JsonNode.Parse("[[2,2],[3,2]]");
        script["results"] = JsonNode.Parse("""
            [{"id":"done","winner":"p2","story":{"text":"集合完成"},
              "when":{"type":"figure","state":"adjacent","regionId":"depot","selector":{"heroes":true,"match":"all"}}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var view = await hero.Connect(room, "运输队", token);
        var members = view.Figures.Where(f => f.Owner == "p2").ToArray();
        await Place(0, 2, 2);
        var inside = await Place(1, 4, 3);
        Assert.Null(inside.Story?.Result);
        var far = await Place(0, 0, 2);
        Assert.Null(far.Story?.Result);
        var adjacent = await Place(0, 1, 2);
        Assert.Equal("done", adjacent.Story?.Result?.Id);

        Task<TableView> Place(int index, int x, int y) => hero.Apply(new
        {
            type = "figure.move", figureId = members[index].Id, x, y, reason = "布置队员"
        }, token);
    }

    [Theory]
    [InlineData(false, 3)]
    [InlineData(true, 3)]
    [InlineData(true, 4)]
    public async Task AllHeroesInsideRequiresAFreeSpaceWhenCrossingAnAlly(bool canGather, int destination)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var map = package["maps"]![0]!;
        map["edges"] = new JsonArray();
        map["terrain"] = JsonSerializer.SerializeToNode(Enumerable.Repeat(new string('.', (int)map["width"]!), (int)map["height"]!));
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"]!.AsArray().Add(JsonNode.Parse("""{"id":"aisle","name":"过道","cells":[[2,1]]}"""));
        script["events"] = JsonNode.Parse("""
            [{"id":"arrive","name":"进入过道","repeat":"eachMatch","when":{"type":"figure","state":"entered","regionId":"aisle",
              "selector":{"heroes":true}},"story":{"text":"队员到达"}}]
            """);
        script["regions"]![0]!["cells"] = JsonNode.Parse(canGather ? "[[2,1],[3,1]]" : "[[2,1]]");
        script["results"] = JsonNode.Parse("""
            [{"id":"done","winner":"p2","story":{"text":"集合完成"},
              "when":{"type":"figure","state":"inside","regionId":"depot","selector":{"heroes":true,"match":"all"}}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var view = await hero.Connect(room, "运输队", token);
        var members = view.Figures.Where(f => f.Owner == "p2").ToArray();
        var mover = members[0];
        await hero.Apply(new { type = "figure.move", figureId = mover.Id, x = 1, y = 1, reason = "布置队员" }, token);
        await hero.Apply(new { type = "figure.move", figureId = members[1].Id, x = 2, y = 1, reason = "布置队员" }, token);
        await hero.Apply(new { type = "activation.start", groupId = mover.GroupId }, token);
        await hero.Apply(new { type = "action.move" }, token);
        var moved = await hero.Apply(new { type = "figure.move", figureId = mover.Id, x = destination, y = 1,
            path = Enumerable.Range(2, destination - 1).Select(x => new { x, y = 1 }).ToArray() }, token);
        Assert.Contains(moved.Story!.Events, item => item.Id == "arrive" && item.Seq == moved.Seq);
        Assert.Equal(canGather ? "done" : null, moved.Story?.Result?.Id);
        Assert.Equal(3, moved.Figures.Single(f => f.Id == mover.Id).X);
    }
}

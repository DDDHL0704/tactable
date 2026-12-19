using System.Text.Json.Nodes;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class StoryTokenInteractionTests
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
        scenario["zones"]!.AsArray().Single(item => (string?)item!["seat"] == "p2")!["cells"] =
            JsonNode.Parse("[[2,1],[2,2]]");
        scenario["tokens"] = JsonNode.Parse("""
            [{"ref":"cart","defId":"beacon","x":3,"y":1},
             {"ref":"exit","defId":"beacon","x":8,"y":1,"faceUp":false}]
            """);
        scenario["script"]!["regions"] = JsonNode.Parse("""
            [{"id":"depot","name":"仓库","cells":[[4,1]]}]
            """);
        return package;
    }

    [Theory]
    [InlineData("wrongRule")]
    [InlineData("conflictingRange")]
    [InlineData("unknownGroup")]
    public async Task RejectsInvalidInteractionLinksAndModifiers(string error)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await Package(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["interactions"] = JsonNode.Parse("""
            [{"id":"shift","target":{"kind":"token","ref":"cart"},"requireAdjacent":true}]
            """);
        var rule = script["interactions"]![0]!;
        if (error == "conflictingRange")
            rule["requireSameSpace"] = true;
        if (error == "unknownGroup")
            rule["check"] = JsonNode.Parse("""
                {"attributes":["skill"],"requiredSuccesses":1,"targetAdjacentModifiers":[
                  {"figure":{"groupRef":"missing"},"delta":1}]}
                """);
        if (error == "wrongRule")
            script["events"]![0]!["when"] = JsonNode.Parse("""
                {"type":"token","state":"interacted","refs":["cart"],"interactionId":"missing"}
                """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, imported.StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PaidTokenInteractionSelectsRouteAndKeepsIntermediateEntriesAfterRestart(bool push)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var player = Guid.NewGuid().ToString();
        string room;
        int budget;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var package = await Package(http);
            var script = package["scenarios"]![0]!["script"]!;
            script["interactions"] = JsonNode.Parse("""
                [{"id":"push","label":"推车","target":{"kind":"token","ref":"cart"},
                  "actor":{"hero":true},"requireAdjacent":true,"movementPointCost":1},
                 {"id":"transfer","label":"转运","target":{"kind":"token","ref":"cart"},
                  "actor":{"hero":true},"requireAdjacent":true,"movementPointCost":2}]
                """);
            script["events"] = JsonNode.Parse("""
                [{"id":"roll","name":"推动","repeat":"eachMatch","when":{"type":"token","state":"interacted","refs":["cart"],"interactionId":"push"},
                  "actions":[{"type":"token.move","ref":"cart","placement":{"seat":"p2","pushSpaces":1,"allowOccupied":true}},
                             {"type":"token.move","ref":"cart","placement":{"seat":"p2","pushSpaces":1,"allowOccupied":true}}]},
                 {"id":"arrive","name":"进站","when":{"type":"token","state":"entered","refs":["cart"],"regionId":"depot"},
                  "story":{"text":"已过站"}},
                 {"id":"send","name":"转运","when":{"type":"token","state":"interacted","refs":["cart"],"interactionId":"transfer"},
                  "actions":[{"type":"token.move","ref":"cart","placement":{"seat":"p2","nearest":true,
                    "origin":{"kind":"token","ref":"exit"}}}]}]
                """);
            using var imported = await StoryDataTests.Import(http, package);
            Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
            await using var hero = new TableSession(app, player);
            room = await StoryEngineTests.Start(http, player, token);
            var initial = await hero.Connect(room, "运输队", token);
            var actor = initial.Figures.First(item => item.Owner == "p2");
            var cart = initial.Tokens.Single(item => item.X == 3);
            await hero.Apply(new { type = "activation.start", groupId = actor.GroupId }, token);
            var ready = await hero.Apply(new { type = "action.move" }, token);
            budget = ready.Action.MovementPoints;
            var options = await hero.Apply(new { type = "interact", figureId = actor.Id,
                target = new { kind = "token", id = cart.Id } }, token);
            Assert.Equal(budget, options.Action.MovementPoints);
            var choice = options.Action.Choice!.Options!.Single(item => item.Label == (push ? "推车" : "转运"));
            var selected = await hero.Apply(Choose(options, choice.Id), token);
            Assert.Equal(budget - (push ? 1 : 2), selected.Action.MovementPoints);
            Assert.Equal(ready.Action.ActionsLeft, selected.Action.ActionsLeft);
            if (!push)
            {
                Assert.Null(selected.Action.Choice);
                Assert.Equal(8, selected.Tokens.Single(item => item.Id == cart.Id).X);
                Assert.Equal("send", Assert.Single(selected.Story!.Events).Id);
                return;
            }
            Assert.Equal("story.placeCell", selected.Action.Choice!.Kind);
            var next = await hero.Apply(Choose(selected, "4,1"), token);
            Assert.Equal("story.placeCell", next.Action.Choice!.Kind);
        }
        await using var restarted = new TactableApp(storage.DataPath);
        await using var restored = new TableSession(restarted, player);
        var pending = await restored.Connect(room, "运输队", token);
        var finished = await restored.Apply(Choose(pending, "5,1"), token);
        Assert.Equal(new[] { "roll", "arrive" }, finished.Story!.Events.Select(item => item.Id));
        Assert.Equal(budget - 1, finished.Action.MovementPoints);
        Assert.Contains(finished.Tokens, item => item.X == 5);
        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.Equal(budget, undone.Action.MovementPoints);
        Assert.Contains(undone.Tokens, item => item.X == 3);
        Assert.Empty(undone.Story!.Events);
    }

    [Fact]
    public async Task PaidPassagePlacesOnlyActorAtNearestFreeSpace()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await Package(http);
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"]![0]!["x"] = 2;
        scenario["tokens"]![0]!["faceUp"] = false;
        scenario["zones"]!.AsArray().Single(item => (string?)item!["seat"] == "p2")!["cells"] =
            JsonNode.Parse("[[2,1],[8,1]]");
        var script = scenario["script"]!;
        script["interactions"] = JsonNode.Parse("""
            [{"id":"ride","target":{"kind":"token","ref":"cart"},"actor":{"seat":"p2"},
              "requireSameSpace":true,"movementPointCost":3}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"travel","name":"穿行","when":{"type":"token","state":"interacted","refs":["cart"],"interactionId":"ride"},
              "actions":[{"type":"figure.place","placement":{"seat":"p2","nearest":true,
                "origin":{"kind":"token","ref":"exit"}}}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        var actor = initial.Figures.Single(item => item.X == 2);
        var entrance = initial.Tokens.Single(item => item.X == 2);
        await hero.Apply(new { type = "activation.start", groupId = actor.GroupId }, token);
        var ready = await hero.Apply(new { type = "action.move" }, token);
        var pending = await hero.Apply(new { type = "interact", figureId = actor.Id,
            target = new { kind = "token", id = entrance.Id } }, token);
        Assert.Equal(ready.Action.MovementPoints - 3, pending.Action.MovementPoints);
        Assert.DoesNotContain(pending.Action.Choice!.Options!, item => item.Id is "8,1" or "6,1");
        var finished = await hero.Apply(Choose(pending, "7,1"), token);
        Assert.Equal(7, finished.Figures.Single(item => item.Id == actor.Id).X);
        Assert.Single(finished.Figures, item => item.X == 8);
        Assert.Equal(ready.Action.ActionsLeft, finished.Action.ActionsLeft);
    }

    [Theory]
    [InlineData(false, false, 1)]
    [InlineData(true, false, 2)]
    [InlineData(true, true, 0)]
    public async Task TokenTestCountsEachAdjacentModifierOnceAndExcludesActor(bool help, bool hinder, int expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await Package(http);
        var scenario = package["scenarios"]![0]!;
        scenario["zones"]!.AsArray().Single(item => (string?)item!["seat"] == "p2")!["cells"] =
            JsonNode.Parse(help ? "[[2,1],[4,2],[3,2]]" : "[[2,1],[1,2],[1,3]]");
        var units = package["units"]!.AsArray();
        units.Single(item => (string?)item!["id"] == "p2-unit-3")!["fixedAttributeSuccesses"] = 1;
        units.Single(item => (string?)item!["id"] == "p1-unit-1")!["figures"] = 1;
        var script = scenario["script"]!;
        if (hinder)
            script["setup"]!["groups"] = JsonNode.Parse("""
                [{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"}]
                """);
        script["interactions"] = JsonNode.Parse("""
            [{"id":"lift","target":{"kind":"token","ref":"cart"},"actor":{"hero":true},
              "check":{"attributes":["strength"],"requiredSuccesses":4,"targetAdjacentModifiers":[
                {"figure":{"hero":true},"delta":1},{"figure":{"groupRef":"guard"},"delta":-2}]}}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"lifted","name":"抬起","when":{"type":"token","state":"interacted","refs":["cart"],"interactionId":"lift"},
              "story":{"text":"装载完成"}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token, 3);
        var initial = await hero.Connect(room, "运输队", token);
        var actor = initial.Figures.Single(item => item.X == 2);
        var cart = initial.Tokens.Single(item => item.X == 3);
        await hero.Apply(new { type = "activation.start", groupId = actor.GroupId }, token);
        var interact = new { type = "interact", figureId = actor.Id, target = new { kind = "token", id = cart.Id } };
        var first = await hero.Apply(interact, token);
        Assert.Equal(expected, Assert.Single(first.Rolls).Test!.Retained);
        Assert.Empty(first.Story!.Events);
        var second = await hero.Apply(interact, token);
        Assert.Equal(expected * 2, second.Rolls.Single(roll => roll.Seq == second.Seq).Test!.Total);
        Assert.Equal(expected == 2, second.Story!.Events.Any(entry => entry.Id == "lifted"));
    }
}

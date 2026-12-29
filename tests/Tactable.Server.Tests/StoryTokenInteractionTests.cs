using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Server.Storage;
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
    [InlineData(false, "beacon")]
    [InlineData(false, "alternate")]
    [InlineData(true, "beacon")]
    [InlineData(true, "alternate")]
    public async Task CoveredMarkersWithDifferentFacesGiveTheSamePublicRangeHint(bool requireAdjacent, string nearerFace)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await Package(http);
        var definitions = package["tokens"]!.AsArray();
        var alternate = definitions.Single(t => (string?)t!["id"] == "beacon")!.DeepClone();
        alternate["id"] = "alternate";
        alternate["name"] = "备用装置";
        definitions.Add(alternate);
        var scene = package["scenarios"]![0]!;
        scene["tokens"] = JsonNode.Parse("""
            [{"ref":"cart","defId":"beacon","faceUp":false,"publicKind":"装置","x":5,"y":1},
             {"ref":"exit","defId":"alternate","faceUp":false,"publicKind":"装置","x":5,"y":2}]
            """);
        scene["tokens"]!.AsArray().Single(t => (string?)t!["defId"] == nearerFace)!["x"] = 4;
        scene["script"]!["interactions"] = JsonNode.Parse("""
            [{"id":"inspect-a","target":{"kind":"token","ref":"cart"},"label":"检查装置","publicWhileHidden":true},
             {"id":"inspect-b","target":{"kind":"token","ref":"exit"},"label":"检查装置","publicWhileHidden":true}]
            """);
        foreach (var rule in scene["script"]!["interactions"]!.AsArray())
            rule!["requireAdjacent"] = requireAdjacent;
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        var actor = initial.Figures.First(f => f.Owner == "p2");
        var active = await hero.Apply(new { type = "activation.start", groupId = actor.GroupId }, token);
        var markers = active.Tokens.Where(t => t.PublicKind == "装置").ToArray();
        Assert.Equal(2, markers.Length);
        foreach (var marker in markers)
        {
            var preview = await hero.Invoke<InteractionPreview>("QueryInteractionPreview",
                [new { figureId = actor.Id, target = new { kind = "token", id = marker.Id } }], token);
            Assert.False(preview.CanSubmit);
            Assert.Equal("要走到标记旁边才能互动", preview.Reason);
        }
        var button = Assert.Single(active.Action.Available, o => o.Type == "interact");
        Assert.Equal("range", button.ReasonKind);
        Assert.Equal("附近没有能互动的东西，最近的装置相距 2 格", button.Reason);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CoveredTokenShowsOnlyPublishedKindAndPossibleChecks(bool published, bool reverse)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await Package(http);
        var definitions = package["tokens"]!.AsArray();
        var alternate = definitions.Single(t => (string?)t!["id"] == "beacon")!.DeepClone();
        alternate["id"] = "alternate";
        alternate["name"] = "备用装置";
        definitions.Add(alternate);
        package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p2-unit-3")!["fixedAttributeSuccesses"] = 1;
        var scene = package["scenarios"]![0]!;
        var marker = scene["tokens"]![0]!;
        marker["faceUp"] = false;
        marker["defId"] = reverse ? "alternate" : "beacon";
        var script = scene["script"]!;
        script["interactions"] = JsonNode.Parse("""
            [{"id":"repair","target":{"kind":"token","ref":"cart"},"label":"检查装置",
              "check":{"byTokenDef":{"beacon":{"attribute":"strength","requiredSuccesses":2},
                "alternate":{"attribute":"insight","requiredSuccesses":1}}}}]
            """);
        if (published)
        {
            marker["publicKind"] = "装置";
            script["interactions"]![0]!["publicWhileHidden"] = true;
        }
        script["events"] = JsonNode.Parse("""
            [{"id":"lit","name":"亮灯","when":{"type":"token","state":"interacted","refs":["cart"]},
              "story":{"text":"修复完成"}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        var other = await guard.Join(room, "守卫", "p1", token);
        var cart = initial.Tokens.Single(t => t.X == 3);
        Assert.Null(cart.DefId);
        Assert.Null(cart.Color);
        Assert.Equal(published ? "装置" : "暗面标记", cart.Label);
        Assert.Equal(published ? "装置" : null, other.Tokens.Single(t => t.Id == cart.Id).PublicKind);
        var actor = initial.Figures.First(f => f.Owner == "p2");
        var active = await hero.Apply(new { type = "activation.start", groupId = actor.GroupId }, token);
        var labels = Assert.Single(active.Action.Available, o => o.Type == "interact").TargetLabels;
        var preview = await hero.Invoke<InteractionPreview>("QueryInteractionPreview",
            [new { figureId = actor.Id, target = new { kind = "token", id = cart.Id } }], token);
        Assert.True(preview.CanSubmit, preview.Reason);
        Assert.Equal(published ? true : (bool?)null, preview.Undecided);
        Assert.All(preview.Options, item => Assert.Null(item.OptionId));
        if (!published)
        {
            Assert.Null(labels?.GetValueOrDefault(cart.Id));
            Assert.Equal(new InteractionOptionPreview("互动", null, null), Assert.Single(preview.Options));
            return;
        }
        Assert.Equal("检查装置", labels![cart.Id]);
        Assert.Equal(new[] { "insight", "strength" }, preview.Options.Select(o => o.Check!.Attribute));
        Assert.Equal(new[] { 1, 2 }, preview.Options.Select(o => o.Check!.Required));
        Assert.Equal(new[] { 1d, 0d }, preview.Options.Select(o => o.Check!.Odds!.Pass));
        Assert.All(preview.Options, option => Assert.Null(option.Result));
    }

    [Theory]
    [InlineData("publicWithoutLabel")]
    [InlineData("wrongRule")]
    [InlineData("limitOnReference")]
    [InlineData("zeroLimit")]
    [InlineData("mixedRules")]
    [InlineData("carriedOnGround")]
    [InlineData("conflictingRange")]
    [InlineData("freeWithCost")]
    [InlineData("freeWithLimit")]
    [InlineData("freeWithCheckLimit")]
    [InlineData("unknownGroup")]
    [InlineData("sharedOnReference")]
    [InlineData("unknownClaim")]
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
        if (error == "publicWithoutLabel")
            rule["publicWhileHidden"] = true;
        if (error is "zeroLimit" or "mixedRules")
        {
            package["tokens"]!.AsArray().Single(t => (string?)t!["id"] == "beacon")!["kind"] = "objective";
            rule["target"] = JsonNode.Parse("""{"kind":"token","defId":"beacon"}""");
            rule["requireAdjacent"] = false;
            rule["carryLimit"] = error == "zeroLimit" ? 0 : 1;
            rule["carriedByActor"] = error == "mixedRules";
        }
        if (error == "limitOnReference")
            rule["carryLimit"] = 2;
        if (error == "carriedOnGround")
            rule["carriedByActor"] = true;
        if (error == "conflictingRange")
            rule["requireSameSpace"] = true;
        if (error is "freeWithCost" or "freeWithLimit" or "freeWithCheckLimit")
        {
            rule["firstFreePerActivation"] = true;
            if (error == "freeWithCost")
                rule["movementPointCost"] = 1;
            else if (error == "freeWithLimit")
                rule["oncePerActivation"] = true;
            else
                rule["check"] = JsonNode.Parse("""
                    {"attributes":["skill"],"requiredSuccesses":1,"oncePerActivation":true}
                    """);
        }
        if (error == "sharedOnReference")
            rule["check"] = JsonNode.Parse("""
                {"attributes":["skill"],"requiredSuccesses":2,"sharedProgress":true}
                """);
        if (error == "unknownClaim")
            rule["when"] = JsonNode.Parse("""
                {"type":"figure","selector":{"claimedRef":"missing"},"state":"wounded"}
                """);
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
    public async Task TokenProgressCanBeSharedAcrossTargetsOfOneRule(bool shared)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await Package(http);
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"] = JsonNode.Parse("""
            [{"ref":"left","defId":"beacon","x":3,"y":1},{"ref":"right","defId":"beacon","x":3,"y":2}]
            """);
        package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p2-unit-3")!["fixedAttributeSuccesses"] = 1;
        var script = scenario["script"]!;
        script["interactions"] = JsonNode.Parse("""
            [{"id":"repair","target":{"kind":"token","defId":"beacon"},
              "check":{"attributes":["strength"],"requiredSuccesses":2}}]
            """);
        if (shared)
            script["interactions"]![0]!["check"]!["sharedProgress"] = true;
        script["events"] = JsonNode.Parse("""
            [{"id":"lit","name":"亮灯","when":{"type":"token","state":"interacted","refs":["right"]},
              "story":{"text":"修复完成"}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        var actor = initial.Figures.First(f => f.Owner == "p2");
        await hero.Apply(new { type = "activation.start", groupId = actor.GroupId }, token);
        Task<TableView> Repair(int y) => hero.Apply(new { type = "interact", figureId = actor.Id,
            target = new { kind = "token", id = initial.Tokens.Single(t => t.Y == y).Id } }, token);
        var first = await Repair(1);
        Assert.Equal(1, Assert.Single(first.Rolls).Test!.Retained);
        string StoredState()
        {
            var saved = Assert.Single(app.Services.GetRequiredService<RoomStore>().LoadActive(), item => item.RoomId == room);
            return JsonSerializer.Serialize(new { saved.Board, saved.UndoSnapshots }, Database.Json);
        }
        var before = StoredState();
        var preview = await hero.Invoke<InteractionPreview>("QueryInteractionPreview",
            [new { figureId = actor.Id, target = new { kind = "token", id = initial.Tokens.Single(t => t.Y == 2).Id } }], token);
        Assert.True(preview.CanSubmit, preview.Reason);
        Assert.Equal(first.ViewOrder, preview.ViewOrder);
        Assert.Equal(before, StoredState());
        Assert.Null(preview.Undecided);
        var check = Assert.IsType<CheckPreview>(Assert.Single(preview.Options).Check);
        Assert.Equal(1, check.AutomaticSuccesses);
        Assert.Equal(shared ? 1 : 0, check.PriorRetained);
        Assert.Equal(shared ? 1d : 0d, check.Odds!.Pass);
        var second = await Repair(2);
        Assert.Equal(shared ? 2 : 1, second.Rolls.Single(r => r.Seq == second.Seq).Test!.Total);
        Assert.Equal(shared, second.Story!.Events.Any(e => e.Id == "lit"));
    }

    [Theory]
    [InlineData("claimed", true)]
    [InlineData("removed", false)]
    public async Task OnlyClaimantCanEvacuateAfterRestart(string reason, bool claimed)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var player = Guid.NewGuid().ToString();
        string room;
        string actorId;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var package = await Package(http);
            var script = package["scenarios"]![0]!["script"]!;
            script["regions"] = JsonNode.Parse("""
                [{"id":"depot","name":"仓库","cells":[[2,1],[2,2],[3,1]]}]
                """);
            script["interactions"] = JsonNode.Parse("""
                [{"id":"take","target":{"kind":"token","ref":"cart"},"actor":{"hero":true}}]
                """);
            script["events"] = JsonNode.Parse("""
                [{"id":"take","name":"交接","when":{"type":"token","state":"interacted","refs":["cart"]},
                  "actions":[{"type":"token.remove","byActor":true}]},
                 {"id":"leave","name":"离开","when":{"type":"round","timing":"end","rounds":[1]},
                  "actions":[{"type":"figure.evacuate","selector":{"claimedRef":"cart"},"regionId":"depot"}]}]
                """);
            script["events"]![0]!["actions"]![0]!["reason"] = reason;
            script["results"] = JsonNode.Parse("""
                [{"id":"done","winner":"p2","story":{"text":"交接完成"},
                  "when":{"type":"figure","state":"evacuated","selector":{"heroes":true,"claimedRef":"cart","match":"all"}}}]
                """);
            using var imported = await StoryDataTests.Import(http, package);
            Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
            await using var hero = new TableSession(app, player);
            room = await StoryEngineTests.Start(http, player, token);
            var initial = await hero.Connect(room, "运输队", token);
            var actor = initial.Figures.Last(f => f.Owner == "p2");
            actorId = actor.Id;
            var cart = initial.Tokens.Single(t => t.X == 3);
            await hero.Apply(new { type = "activation.start", groupId = actor.GroupId }, token);
            var taken = await hero.Apply(new { type = "interact", figureId = actor.Id,
                target = new { kind = "token", id = cart.Id } }, token);
            Assert.DoesNotContain(taken.Tokens, t => t.Id == cart.Id);
            await hero.Apply(new { type = "activation.end" }, token);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var restored = new TableSession(restarted, player);
        await restored.Connect(room, "运输队", token);
        await using var officer = new TableSession(restarted);
        await officer.Join(room, "守卫", "p1", token);
        await restored.Apply(new { type = "round.end" }, token);
        var finished = await officer.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal(claimed, finished.Figures.Single(f => f.Id == actorId).Evacuated);
        Assert.False(finished.Figures.Single(f => f.Owner == "p2" && f.Id != actorId).Evacuated);
        Assert.Equal(claimed ? "done" : null, finished.Story!.Result?.Id);
    }

    [Fact]
    public async Task UseCarriedObjectiveSpendsMovementAndFreesOneSlot()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await Package(http);
        package["tokens"]!.AsArray().Single(t => (string?)t!["id"] == "beacon")!["kind"] = "objective";
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"] = JsonNode.Parse("""
            [{"ref":"one","defId":"beacon","x":3,"y":1},{"ref":"two","defId":"beacon","x":3,"y":2},
             {"ref":"three","defId":"beacon","x":2,"y":1}]
            """);
        var script = scenario["script"]!;
        script["interactions"] = JsonNode.Parse("""
            [{"id":"take","target":{"kind":"token","defId":"beacon"},"carryLimit":2,"movementPointCost":1},
             {"id":"use","target":{"kind":"token","defId":"beacon"},"carriedByActor":true,"movementPointCost":1}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"used","name":"回收","when":{"type":"token","state":"interacted","defId":"beacon","interactionId":"use"},
              "actions":[{"type":"token.remove","byActor":true}]}]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"signal","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"passive","timing":["interact.after"],
              "conditions":{"type":"compare","ref":"interact.ruleId","operator":"eq","value":"use"},
              "operations":[{"type":"extraMovement","points":1,"target":{"kind":"context","selector":"interact.figure","objectKind":"figure"}}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        var player = Guid.NewGuid().ToString();
        await using var hero = new TableSession(app, player);
        var room = await StoryEngineTests.Start(http, player, token);
        var initial = await hero.Connect(room, "运输队", token);
        var actor = initial.Figures.First(item => item.Owner == "p2");
        var ids = initial.Tokens.Where(t => t.DefId == "beacon").Select(t => t.Id).ToArray();
        await hero.Apply(new { type = "activation.start", groupId = actor.GroupId }, token);
        var ready = await hero.Apply(new { type = "action.move" }, token);
        Task<TableView> Interact(string id) => hero.Apply(new { type = "interact", figureId = actor.Id,
            target = new { kind = "token", id } }, token);
        await Interact(ids[0]);
        var full = await Interact(ids[1]);
        Assert.Equal(ready.Action.MovementPoints - 2, full.Action.MovementPoints);
        Assert.Equal(2, full.Tokens.Count(t => t.CarrierFigureId == actor.Id));
        Assert.DoesNotContain(ids[2], full.Action.Available.Single(a => a.Type == "interact").TargetIds!);
        var used = await Interact(ids[1]);
        Assert.Equal(full.Action.MovementPoints, used.Action.MovementPoints);
        Assert.Equal(ready.Action.ActionsLeft, used.Action.ActionsLeft);
        Assert.DoesNotContain(used.Tokens, t => t.Id == ids[1]);
        Assert.Contains(used.Tokens, t => t.Id == ids[0] && t.CarrierFigureId == actor.Id);
        Assert.Contains(ids[2], used.Action.Available.Single(a => a.Type == "interact").TargetIds!);
        var refilled = await Interact(ids[2]);
        Assert.Equal(2, refilled.Tokens.Count(t => t.CarrierFigureId == actor.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PaidTokenInteractionSelectsRouteAndKeepsIntermediateEntriesAfterRestart(bool push)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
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
            var preview = await hero.Invoke<InteractionPreview>("QueryInteractionPreview",
                [new { figureId = actor.Id, target = new { kind = "token", id = cart.Id } }], token);
            Assert.True(preview.CanSubmit, preview.Reason);
            Assert.All(preview.Options, item => Assert.Null(item.Check));
            var options = await hero.Apply(new { type = "interact", figureId = actor.Id,
                target = new { kind = "token", id = cart.Id } }, token);
            Assert.Equal(options.Action.Choice!.Options!.Select(item => item.Label), preview.Options.Select(item => item.Label));
            Assert.Equal(budget, options.Action.MovementPoints);
            var choice = options.Action.Choice!.Options!.Single(item => item.Label == (push ? "推车（1 移动点）" : "转运（2 移动点）"));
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
            Assert.EndsWith("，最多还能推 2 格", selected.Action.Choice.Prompt);
            // 第一格就停下，后面那格不再问。
            var stopped = await hero.Apply(Choose(selected, "3,1"), token);
            Assert.Null(stopped.Action.Choice);
            Assert.Contains(stopped.Tokens, item => item.X == 3);
            Assert.Contains(stopped.Log, entry => entry.Text.EndsWith("留在原地", StringComparison.Ordinal));
            await hero.Apply(new { type = "undo" }, token);
            selected = await hero.Apply(new { type = "interact", figureId = actor.Id,
                target = new { kind = "token", id = cart.Id } }, token);
            selected = await hero.Apply(Choose(selected, choice.Id), token);
            var next = await hero.Apply(Choose(selected, "4,1"), token);
            Assert.Equal("story.placeCell", next.Action.Choice!.Kind);
            Assert.EndsWith("，最多还能推 1 格", next.Action.Choice.Prompt);
        }
        await using var restarted = new TactableApp(storage.DataPath);
        await using var restored = new TableSession(restarted, player);
        var pending = await restored.Connect(room, "运输队", token);
        Assert.Contains(pending.Action.Choice!.Options!, o => o.Id == "5,1" && o.Cell is { X: 5, Y: 1 });
        // 当前这格就是不再推，写成“停在这里”，不画在地图上。
        var stay = pending.Action.Choice.Options!.Single(o => o.Id == "4,1");
        Assert.Equal("停在这里", stay.Label);
        Assert.Null(stay.Cell);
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
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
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
    [InlineData(false, true, 1, true, false)]
    [InlineData(false, true, 0, true, true)]
    public async Task TokenTestCountsEachAdjacentModifierOnceAndExcludesActor(bool help, bool hinder, int expected,
        bool onTarget = false, bool includeSameSpace = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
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
        if (onTarget)
            script["regions"]![0]!["cells"] = JsonNode.Parse("[[3,1]]");
        script["interactions"]![0]!["check"]!["targetAdjacentModifiers"]![1]!["includeSameSpace"] = includeSameSpace;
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

    [Theory]
    [InlineData("use", 0)]
    [InlineData("@skip", 1)]
    public async Task OpponentResponseDuringTokenTestKeepsTheTestingFigure(string option, int successes)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await Package(http);
        var units = package["units"]!.AsArray();
        units.Single(item => (string?)item!["id"] == "p2-unit-3")!["fixedAttributeSuccesses"] = 1;
        units.Single(item => (string?)item!["id"] == "p1-unit-1")!["figures"] = 1;
        var scenario = package["scenarios"]![0]!;
        scenario["zones"]!.AsArray().Single(item => (string?)item!["seat"] == "p2")!["cells"] =
            JsonNode.Parse("[[2,1],[1,2],[1,3]]");
        var script = scenario["script"]!;
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"}]
            """);
        script["interactions"] = JsonNode.Parse("""
            [{"id":"lift","target":{"kind":"token","ref":"cart"},"actor":{"hero":true},
              "check":{"attributes":["strength"],"requiredSuccesses":1}}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"lifted","name":"抬起","when":{"type":"token","state":"interacted","refs":["cart"],"interactionId":"lift"},
              "story":{"text":"装载完成"}}]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"guard-interference","schemaVersion":1,"mode":"activated","timing":["test.beforeRoll"],"limits":{"perTask":1},
              "source":{"kind":"unit","ref":"p1-unit-1","testScope":{"kind":"enemy","objectKind":"figure"}},
              "operations":[{"type":"modifyRoll","roll":"current","field":"successes","delta":-1}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token, 3);
        await guard.Join(room, "守卫", "p1", token);
        var initial = await hero.Connect(room, "运输队", token);
        var actor = initial.Figures.Single(item => item.X == 2);
        var cart = initial.Tokens.Single(item => item.X == 3);
        await hero.Apply(new { type = "activation.start", groupId = actor.GroupId }, token);
        var request = new { figureId = actor.Id, target = new { kind = "token", id = cart.Id } };
        Assert.False((await guard.Invoke<InteractionPreview>("QueryInteractionPreview", [request], token)).CanSubmit);
        var preview = await hero.Invoke<InteractionPreview>("QueryInteractionPreview", [request], token);
        Assert.Empty(preview.Notes);
        Assert.Null(Assert.Single(preview.Options).Result);
        var asked = await hero.Apply(new { type = "interact", figureId = actor.Id, target = new { kind = "token", id = cart.Id } }, token);
        Assert.Equal("p1", asked.Action.WaitingFor);
        var pending = await guard.View(view => view.Action.Choice?.Options is not null, token);
        var picked = pending.Action.Choice!.Options!.First(item => option == "@skip" == (item.Id == "@skip"));
        await guard.Apply(Choose(pending, picked.Id), token);
        var finished = await hero.View(view => view.Action.Choice is null && view.Rolls.Any(roll => roll.Applied), token);
        Assert.Equal(successes, Assert.Single(finished.Rolls).Test!.Total);
        Assert.Equal(successes > 0, finished.Story!.Events.Any(entry => entry.Id == "lifted"));
        Assert.Equal("p2", finished.Activation!.Seat);
    }
}

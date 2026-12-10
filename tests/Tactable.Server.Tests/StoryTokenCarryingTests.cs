using System.Text.Json.Nodes;

namespace Tactable.Server.Tests;

public sealed class StoryTokenCarryingTests
{
    [Fact]
    public async Task InteractingFigureCarriesTheMarkerInTheSameBatch()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"]![0]!["defId"] = "beacon";
        scenario["tokens"]![0]!["faceUp"] = true;
        var script = scenario["script"]!;
        script["interactions"] = JsonNode.Parse("""
            [{"id":"open","target":{"kind":"token","ref":"crate"},"actor":{"seat":"p2"}}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"claim","name":"取得货物","when":{"type":"token","refs":["crate"],"state":"interacted"},
              "actions":[{"type":"token.carry","ref":"crate","byActor":true}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(roomId, "运输队", token);
        var marker = initial.Tokens[0];
        var actor = initial.Figures.First(figure => figure.Owner == "p2");
        await hero.Apply(new { type = "figure.move", figureId = actor.Id, x = marker.X, y = marker.Y, reason = "抵达货物" }, token);
        await hero.Apply(new { type = "activation.passTurn", seat = "p2", reason = "运输队开始任务" }, token);
        await hero.Apply(new { type = "activation.start", groupId = actor.GroupId }, token);

        var interacted = await hero.Apply(new { type = "interact", figureId = actor.Id, target = new { kind = "token", id = marker.Id } }, token);
        Assert.Equal(actor.Id, Assert.Single(interacted.Tokens, item => item.Id == marker.Id).CarrierFigureId);
        Assert.Equal("claim", Assert.Single(interacted.Story!.Events).Id);
        Assert.Equal(1, interacted.Action.ActionsLeft);

        var undone = await hero.Apply(new { type = "undo" }, token);
        Assert.Null(Assert.Single(undone.Tokens, item => item.Id == marker.Id).CarrierFigureId);
        Assert.Empty(undone.Story!.Events);
        Assert.Equal(2, undone.Action.ActionsLeft);
    }

    [Fact]
    public async Task HiddenMarkerDropsThenItsCarrierCanUnlockAndDeliverIt()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["tokens"]![1]!["kind"] = "objective";
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"]![0]!["defId"] = "beacon";
        scenario["tokens"]![0]!["audience"] = "p1";
        var script = scenario["script"]!;
        script["setup"] = JsonNode.Parse("""
            {"groups":[{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[5,4],[4,4],[4,5]]}],
             "actions":[{"type":"token.carry","ref":"crate","groupRef":"guard","index":1,"dropAudience":"all"}]}
            """);
        script["regions"] = JsonNode.Parse("""[{"id":"depot","name":"仓库","cells":[[6,4]]}]""");
        script["doors"] = JsonNode.Parse("""[{"id":"north","edgeIds":["v:6,4"],"locked":true}]""");
        script["interactions"] = JsonNode.Parse("""
            [
              {"id":"pickup","target":{"kind":"token","ref":"crate"},"actor":{"seat":"p2"}},
              {"id":"open","target":{"kind":"door","ref":"north"},"actor":{"seat":"p2","carries":["crate"]}}
            ]
            """);
        script["events"] = JsonNode.Parse("""
            [
              {"id":"found","name":"找到标记","when":{"type":"token","refs":["crate"],"state":"pickedUp","seat":"p2"},
               "actions":[{"type":"token.flip","ref":"crate"}]},
              {"id":"deliver","name":"交付标记","when":{"type":"token","refs":["crate"],"state":"carried","regionId":"depot"},
               "actions":[{"type":"token.remove","ref":"crate","reason":"claimed"}]}
            ]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(roomId, "运输队", token);
        var privateView = await officer.Join(roomId, "守卫", "p1", token);
        var marker = Assert.Single(privateView.Tokens, item => item.DefId == "beacon");
        Assert.DoesNotContain(initial.Tokens, item => item.Id == marker.Id);
        Assert.NotNull(marker.CarrierFigureId);
        Assert.Empty(initial.Story!.Events);

        var drop = await officer.Apply(new { type = "figure.defeat", figureId = marker.CarrierFigureId }, token);
        var shown = await hero.View(view => view.Seq == drop.Seq, token);
        var dropped = Assert.Single(shown.Tokens, item => item.Id == marker.Id);
        Assert.Null(dropped.CarrierFigureId);
        Assert.Null(dropped.DefId);
        Assert.Equal((5, 4), (dropped.X, dropped.Y));
        var actor = shown.Figures.First(figure => figure.Owner == "p2");
        await hero.Apply(new { type = "figure.move", figureId = actor.Id, x = 5, y = 4, reason = "布置运输队" }, token);
        await hero.Apply(new { type = "activation.passTurn", seat = "p2", reason = "运输队开始任务" }, token);
        var active = await hero.Apply(new { type = "activation.start", groupId = actor.GroupId }, token);
        var door = new { kind = "door", id = "north" };
        Assert.DoesNotContain(door.id, Assert.Single(active.Action.Available, option => option.Type == "interact").TargetIds!);

        var pickedUp = await hero.Apply(new { type = "token.pickup", figureId = actor.Id, tokenId = marker.Id }, token);
        Assert.Equal(actor.Id, Assert.Single(pickedUp.Tokens, item => item.DefId == "beacon").CarrierFigureId);
        Assert.Equal("found", Assert.Single(pickedUp.Story!.Events).Id);
        Assert.Contains(door.id, Assert.Single(pickedUp.Action.Available, option => option.Type == "interact").TargetIds!);
        Assert.Equal(1, pickedUp.Action.ActionsLeft);

        await hero.Apply(new { type = "interact", figureId = actor.Id, target = door }, token);
        var delivered = await hero.Apply(new { type = "figure.move", figureId = actor.Id, x = 6, y = 4, reason = "抵达仓库" }, token);
        Assert.DoesNotContain(delivered.Tokens, item => item.Id == marker.Id);
        Assert.Contains(delivered.Story!.Events, item => item.Id == "deliver");

        var restored = await hero.Apply(new { type = "undo" }, token);
        Assert.Equal(actor.Id, Assert.Single(restored.Tokens, item => item.Id == marker.Id).CarrierFigureId);
        Assert.DoesNotContain(restored.Story!.Events, item => item.Id == "deliver");
    }
}

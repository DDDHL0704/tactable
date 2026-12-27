using System.Text.Json.Nodes;

namespace Tactable.Server.Tests;

public sealed class StoryTokenCarryingTests
{
    [Fact]
    public async Task ControlConditionRequiresAPlayerSeat()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["events"] = JsonNode.Parse("""
            [{"id":"controlled","name":"标记已控制","story":{"text":"标记已控制"},"when":{"type":"token","refs":["crate"],"state":"controlled","seat":"p2"}}]
            """);
        using var accepted = await StoryDataTests.Import(http, package);
        Assert.True(accepted.IsSuccessStatusCode, await accepted.Content.ReadAsStringAsync());

        package["scenarios"]![0]!["script"]!["events"]![0]!["when"]!["seat"] = "neutral";
        using var rejected = await StoryDataTests.Import(http, package);
        Assert.False(rejected.IsSuccessStatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TokenIsControlledByTheOnlyAdjacentSide(bool neutral)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        if (neutral)
        {
            var observer = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p1-unit-3")!.DeepClone();
            observer["id"] = "observer";
            observer["side"] = null;
            package["units"]!.AsArray().Add(observer);
            package["scenarios"]![0]!["script"]!["setup"]!["groups"]!.AsArray().Add(JsonNode.Parse("""
                {"ref":"observer","unitDefId":"observer","seat":"neutral","cells":[[5,1]]}
                """));
        }
        package["scenarios"]![0]!["script"]!["events"] = JsonNode.Parse("""
            [{"id":"controlled","name":"补给点已控制","story":{"text":"补给点已控制"},"when":{"type":"token","refs":["crate"],"state":"controlled","seat":"p2"}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(roomId, "运输队", token);
        Assert.Equal(neutral, initial.Figures.Any(item => item.Owner == "neutral" && item.X == 5 && item.Y == 1));
        Assert.DoesNotContain(initial.Story!.Events, item => item.Id == "controlled");
        var figure = initial.Figures.First(item => item.Owner == "p2");

        var controlled = await hero.Apply(new { type = "figure.move", figureId = figure.Id, x = 5, y = 2, reason = "抵达补给点" }, token);
        Assert.Contains(controlled.Story!.Events, item => item.Id == "controlled");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ControlRequiresADroppedMarkerAndAnActiveFigure(bool carrying)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["units"]![0]!["figures"] = 1;
        package["tokens"]![1]!["kind"] = "objective";
        package["tokens"]![1]!["allowVoluntaryDrop"] = true;
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"]![0]!["defId"] = "beacon";
        scenario["tokens"]![0]!["faceUp"] = true;
        var script = scenario["script"]!;
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[5,2]]}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"controlled","name":"守卫控制标记","story":{"text":"守卫控制标记"},"when":{"type":"token","refs":["crate"],"state":"controlled","seat":"p1"}},
             {"id":"rescue","name":"救援","when":{"type":"manual"},"mode":"manual","hint":{"text":"救援"},
              "actions":[{"type":"figure.recover","groupRef":"guard","index":1}]}]
            """);
        if (carrying)
            script["setup"]!["actions"] = JsonNode.Parse("""
                [{"type":"token.carry","ref":"crate","groupRef":"guard","index":1}]
                """);
        else
        {
            package["effects"] = JsonNode.Parse("""
                [{"id":"take-cover","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"replacement","timing":["figure.beforeDefeat"],"operations":[
                    {"type":"replaceDefeat","operations":[{"type":"incapacitate","allowedKinds":["move"]}]}]}]
                """);
            script["setup"]!["actions"] = JsonNode.Parse("""
                [{"type":"figure.adjust","groupRef":"guard","damage":10}]
                """);
        }
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var start = await officer.Join(room, "守卫", "p1", token);
        var guard = Assert.Single(start.Figures, figure => figure.Owner == "p1");
        var marker = Assert.Single(start.Tokens, item => item.DefId == "beacon");
        Assert.Equal(carrying ? guard.Id : null, marker.CarrierFigureId);
        Assert.Equal(!carrying, guard.Flags.GetValueOrDefault("incapacitated"));
        Assert.DoesNotContain(start.Story!.Events, item => item.Id == "controlled");
        await officer.Apply(new { type = "activation.passTurn", seat = "p1", reason = "守卫行动" }, token);
        var active = await officer.Apply(new { type = "activation.start", groupId = guard.GroupId }, token);
        Assert.DoesNotContain(active.Story!.Events, item => item.Id == "controlled");
        var restored = carrying
            ? await officer.Apply(new { type = "token.drop", tokenId = marker.Id, figureId = guard.Id }, token)
            : await officer.Apply(new { type = "story.trigger", eventId = "rescue" }, token);
        Assert.Null(restored.Tokens.Single(item => item.Id == marker.Id).CarrierFigureId);
        Assert.False(restored.Figures.Single(figure => figure.Id == guard.Id).IsIncapacitated);
        Assert.Contains(restored.Story!.Events, item => item.Id == "controlled");
        var undone = await officer.Apply(new { type = "undo" }, token);
        Assert.DoesNotContain(undone.Story!.Events, item => item.Id == "controlled");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissionAffiliationOnlyCountsUnitsThatQualifyForTheSeat(bool ignored)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var unit = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
        unit["ignoreMissionAffiliation"] = ignored;
        package["scenarios"]![0]!["script"]!["events"] = JsonNode.Parse("""
            [
              {"id":"guard-nearby","name":"守卫抵达","when":{"type":"figure","state":"adjacent",
                "selector":{"seat":"p1"},"refs":["crate"]}},
              {"id":"unit-nearby","name":"指定单位抵达","when":{"type":"figure","state":"adjacent",
                "selector":{"unitDefId":"p1-unit-1"},"refs":["crate"]}},
              {"id":"guard-controls","name":"守卫控制补给点","when":{"type":"token","state":"controlled",
                "seat":"p1","refs":["crate"]}},
              {"id":"hero-controls","name":"运输队控制补给点","story":{"text":"运输队控制补给点"},"when":{"type":"token","state":"controlled",
                "seat":"p2","refs":["crate"]}}
            ]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(roomId, "运输队", token);
        var actor = initial.Figures.First(figure => figure.Owner == "p2");
        await guard.Join(roomId, "守卫", "p1", token);
        var created = await guard.Apply(new { type = "group.create", owner = "p1", unitDefId = "p1-unit-1" }, token);
        var opponent = created.Figures.Last(figure => figure.Owner == "p1");

        var moved = await guard.Apply(new { type = "figure.move", figureId = opponent.Id, x = 5, y = 1, reason = "守住补给点" }, token);
        Assert.Equal("p1", moved.Figures.Single(figure => figure.Id == opponent.Id).Owner);
        Assert.Contains(moved.Story!.Events, item => item.Id == "unit-nearby");
        Assert.Equal(!ignored, moved.Story.Events.Any(item => item.Id == "guard-nearby"));
        Assert.Equal(!ignored, moved.Story.Events.Any(item => item.Id == "guard-controls"));

        moved = await hero.Apply(new { type = "figure.move", figureId = actor.Id, x = 5, y = 2, reason = "抵达补给点" }, token);
        Assert.Equal(ignored, moved.Story!.Events.Any(item => item.Id == "hero-controls"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SeatCompanionCanBeExcludedFromControlWithoutLosingMissionAffiliation(bool excluded)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"post","name":"岗亭","cells":[[5,1]],"deployment":{"seat":"p1","active":true}}
            """));
        script["events"] = JsonNode.Parse("""
            [{"id":"near","name":"巡逻抵达","story":{"text":"巡逻抵达"},"when":{"type":"figure","state":"adjacent",
              "selector":{"seat":"p1"},"refs":["crate"]}},
             {"id":"controlled","name":"补给点已控制","story":{"text":"补给点已控制"},"when":{"type":"token","refs":["crate"],
              "state":"controlled","seat":"p2"}}]
            """);
        var rover = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-2")!;
        rover["figures"] = 1;
        package["effects"] = JsonNode.Parse("""
            [{"id":"patrol","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"script","timing":["mission.start"],
              "operations":[{"type":"deploySeatCompanion","unitDefId":"p1-unit-2"}]}]
            """);
        if (excluded)
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"observer","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-2"},
                 "mode":"passive","timing":["control.check"],"operations":[{"type":"blockControl"}]}
                """));
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        var companion = Assert.Single(initial.Groups, group => group.SeatCompanion);
        var observer = Assert.Single(initial.Figures, figure => figure.GroupId == companion.Id);
        Assert.Equal((5, 1), (observer.X, observer.Y));
        var actor = initial.Figures.First(figure => figure.Owner == "p2");
        var moved = await hero.Apply(new { type = "figure.move", figureId = actor.Id, x = 5, y = 2,
            reason = "抵达补给点" }, token);
        Assert.Contains(moved.Story!.Events, item => item.Id == "near");
        Assert.Equal(excluded, moved.Story.Events.Any(item => item.Id == "controlled"));
    }

    [Theory]
    [InlineData("enemy", true)]
    [InlineData("none", false)]
    [InlineData("self", false)]
    public async Task TokenControlExcludesFiguresBlockedByPassiveEffects(string scope, bool expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["events"] = JsonNode.Parse("""
            [{"id":"controlled","name":"补给点已控制","story":{"text":"补给点已控制"},"when":{"type":"token","refs":["crate"],"state":"controlled","seat":"p2"}}]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"control-limit","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-3"},
              "mode":"passive","timing":["control.check"],"operations":[{"type":"blockControl"}]}]
            """);
        if (scope == "enemy")
            package["effects"]![0]!["operations"]![0]!["target"] = JsonNode.Parse("""
                {"kind":"context","selector":"control.figure","objectKind":"figure","relation":"enemy","range":3}
                """);
        else if (scope == "none")
            package.Remove("effects");
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(roomId, "运输队", token);
        var actor = initial.Figures.First(figure => figure.Owner == "p2");
        if (scope != "self")
        {
            await guard.Join(roomId, "守卫", "p1", token);
            var created = await guard.Apply(new { type = "group.create", owner = "p1", unitDefId = "p1-unit-1" }, token);
            var opponent = created.Figures.Last(figure => figure.Owner == "p1");
            await guard.Apply(new { type = "figure.move", figureId = opponent.Id, x = 5, y = 1, reason = "守住补给点" }, token);
        }

        var moved = await hero.Apply(new { type = "figure.move", figureId = actor.Id, x = 5, y = 2, reason = "抵达补给点" }, token);
        Assert.Equal(expected, moved.Story!.Events.Any(item => item.Id == "controlled"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BlockingTerrainEndpointAppliesToControlAdjacencyAndInteraction(bool enabled)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["maps"]![0]!["terrain"]![2] = "....~#...#..";
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"]![0]!["defId"] = "beacon";
        scenario["tokens"]![0]!["faceUp"] = true;
        var script = scenario["script"]!;
        if (enabled)
            script["mobileDistanceEndpointRefs"] = new JsonArray("crate");
        script["interactions"] = JsonNode.Parse("""
            [{"id":"receive","target":{"kind":"token","ref":"crate"},"actor":{"seat":"p2"},
              "when":{"type":"figure","selector":{"seat":"p2"},"state":"adjacent","refs":["crate"]}}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"controlled","name":"已控制发信台","story":{"text":"已控制发信台"},
              "when":{"type":"token","refs":["crate"],"state":"controlled","seat":"p2"}},
             {"id":"received","name":"已取走发信台",
              "when":{"type":"token","refs":["crate"],"state":"interacted","seat":"p2"},
              "actions":[{"type":"token.remove","ref":"crate"}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(roomId, "运输队", token);
        var marker = Assert.Single(initial.Tokens, item => item.X == 5 && item.Y == 2);
        var actor = initial.Figures.First(figure => figure.Owner == "p2");

        var moved = await hero.Apply(new { type = "figure.move", figureId = actor.Id, x = 5, y = 3, reason = "抵达发信台" }, token);
        Assert.Equal(enabled, moved.Story!.Events.Any(item => item.Id == "controlled"));
        await hero.Apply(new { type = "activation.passTurn", seat = "p2", reason = "运输队开始任务" }, token);
        var active = await hero.Apply(new { type = "activation.start", groupId = actor.GroupId }, token);
        Assert.Equal(enabled, active.Action.Available.Where(option => option.Type == "interact")
            .SelectMany(option => option.TargetIds ?? []).Contains(marker.Id));
        var interact = new { type = "interact", figureId = actor.Id, target = new { kind = "token", id = marker.Id } };
        if (enabled)
        {
            var received = await hero.Apply(interact, token);
            Assert.Contains(received.Story!.Events, item => item.Id == "received");
            Assert.DoesNotContain(received.Tokens, item => item.Id == marker.Id);
        }
        else
        {
            Assert.False((await hero.Do(interact, token)).Ok);
        }
    }

    [Fact]
    public async Task RegionConditionMatchesMarkerAfterItMovesIntoTheRegion()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"]![0]!["faceUp"] = true;
        var script = scenario["script"]!;
        script["regions"] = JsonNode.Parse("""
            [{"id":"depot","name":"仓库","cells":[[3,3]]}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"arrived","name":"货物抵达","story":{"text":"货物抵达"},"when":{"type":"token","refs":["crate"],"regionId":"depot","state":"inside"}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(roomId, "运输队", token);
        Assert.Empty(initial.Story!.Events);
        var marker = Assert.Single(initial.Tokens, item => item.X == 5 && item.Y == 2);

        var arrived = await hero.Apply(new { type = "token.move", tokenId = marker.Id, x = 3, y = 3 }, token);
        Assert.Equal("arrived", Assert.Single(arrived.Story!.Events).Id);

        var undone = await hero.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Story!.Events);
    }

    [Fact]
    public async Task MarkerAdjacencyEndsMissionWhenBothSuppliesReachAnOpenDropPoint()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        var markers = scenario["tokens"]!.AsArray();
        markers[0]!["faceUp"] = true;
        markers[1]!["ref"] = "spare";
        markers[1]!["faceUp"] = true;
        markers.Add(JsonNode.Parse("""{"defId":"beacon","ref":"north-drop","x":5,"y":4,"faceUp":true}"""));
        markers.Add(JsonNode.Parse("""{"defId":"beacon","ref":"south-drop","x":5,"y":8,"faceUp":true}"""));
        var script = scenario["script"]!;
        script["results"] = JsonNode.Parse("""
            [{"id":"done","winner":"p2","story":{"text":"补给已送达"},
              "when":{"type":"token","state":"adjacent","refs":["crate","crate","spare"],
                      "adjacentToRefs":["north-drop","south-drop"],"minCount":2}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(roomId, "运输队", token);
        var first = Assert.Single(initial.Tokens, item => item.X == 5 && item.Y == 2);
        var second = Assert.Single(initial.Tokens, item => item.X == 7 && item.Y == 6);

        var firstArrived = await hero.Apply(new { type = "token.move", tokenId = first.Id, x = 4, y = 4 }, token);
        Assert.Null(firstArrived.Story!.Result);
        var behindDoor = await hero.Apply(new { type = "token.move", tokenId = second.Id, x = 6, y = 4 }, token);
        Assert.Null(behindDoor.Story!.Result);
        var onDropPoint = await hero.Apply(new { type = "token.move", tokenId = second.Id, x = 5, y = 8 }, token);
        Assert.Null(onDropPoint.Story!.Result);
        var bothArrived = await hero.Apply(new { type = "token.move", tokenId = second.Id, x = 5, y = 9 }, token);
        Assert.Equal("done", bothArrived.Story!.Result?.Id);
        Assert.Equal("p2", bothArrived.Story.Result?.Winner);
    }

    [Fact]
    public async Task RegionConditionCountsOnlyUncarriedInstancesOfTheDefinition()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"]![0]!["defId"] = "beacon";
        scenario["tokens"]![0]!["faceUp"] = true;
        var script = scenario["script"]!;
        script["regions"] = JsonNode.Parse("""
            [{"id":"depot","name":"仓库","cells":[[5,2],[3,3],[4,3]]}]
            """);
        script["interactions"] = JsonNode.Parse("""
            [{"id":"claim","target":{"kind":"token","ref":"crate"},"actor":{"seat":"p2"}}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"claim","name":"带走信号灯","when":{"type":"token","refs":["crate"],"state":"interacted"},
              "actions":[{"type":"token.carry","ref":"crate","byActor":true}]},
             {"id":"ready","name":"两盏信号灯就位","story":{"text":"两盏信号灯就位"},"when":{"type":"token","defId":"beacon","regionId":"depot","state":"inside","minCount":2}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(roomId, "运输队", token);
        var marker = Assert.Single(initial.Tokens, item => item.X == 5 && item.Y == 2);
        var actor = initial.Figures.First(figure => figure.Owner == "p2");

        var outside = await hero.Apply(new { type = "token.place", defId = "beacon", x = 3, y = 4 }, token);
        Assert.DoesNotContain(outside.Story!.Events, item => item.Id == "ready");
        var otherDefinition = await hero.Apply(new { type = "token.place", defId = "crate", x = 3, y = 3 }, token);
        Assert.DoesNotContain(otherDefinition.Story!.Events, item => item.Id == "ready");

        await hero.Apply(new { type = "figure.move", figureId = actor.Id, x = marker.X, y = marker.Y, reason = "抵达仓库" }, token);
        await hero.Apply(new { type = "activation.passTurn", seat = "p2", reason = "运输队开始任务" }, token);
        await hero.Apply(new { type = "activation.start", groupId = actor.GroupId }, token);
        var carried = await hero.Apply(new { type = "interact", figureId = actor.Id, target = new { kind = "token", id = marker.Id } }, token);
        Assert.Equal(actor.Id, Assert.Single(carried.Tokens, item => item.Id == marker.Id).CarrierFigureId);

        var first = await hero.Apply(new { type = "token.place", defId = "beacon", x = 3, y = 3 }, token);
        Assert.DoesNotContain(first.Story!.Events, item => item.Id == "ready");
        var second = await hero.Apply(new { type = "token.place", defId = "beacon", x = 4, y = 3 }, token);
        Assert.Contains(second.Story!.Events, item => item.Id == "ready");

        var undone = await hero.Apply(new { type = "undo" }, token);
        Assert.DoesNotContain(undone.Story!.Events, item => item.Id == "ready");
    }

    [Fact]
    public async Task InteractingFigureCarriesTheMarkerInTheSameBatch()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"]![0]!["defId"] = "beacon";
        scenario["tokens"]![0]!["faceUp"] = true;
        var script = scenario["script"]!;
        script["regions"]![0]!["cells"] = JsonNode.Parse("[[5,2]]");
        var deliveryMap = package["maps"]![0]!.DeepClone().AsObject();
        deliveryMap["id"] = "delivery";
        script["mapStages"] = new JsonArray(new JsonObject
        {
            ["id"] = "delivery",
            ["map"] = deliveryMap
        });
        script["interactions"] = JsonNode.Parse("""
            [{"id":"open","target":{"kind":"token","ref":"crate"},"actor":{"seat":"p2"}}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"claim","name":"取得货物","when":{"type":"token","refs":["crate"],"state":"interacted"},
              "actions":[{"type":"token.carry","ref":"crate","byActor":true}]},
             {"id":"deliver","name":"货物抵达","when":{"type":"token","refs":["crate"],"state":"carried","regionId":"depot"},
              "actions":[{"type":"map.switch","stageId":"delivery"}]}]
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
        Assert.Contains(interacted.Story!.Events, item => item.Id == "claim");
        Assert.Equal("delivery", interacted.Story.MapStageId);
        Assert.Contains(interacted.Story!.Events, item => item.Id == "deliver");
        Assert.Equal(1, interacted.Action.ActionsLeft);

        var undone = await hero.Apply(new { type = "undo" }, token);
        Assert.Null(Assert.Single(undone.Tokens, item => item.Id == marker.Id).CarrierFigureId);
        Assert.Equal("initial", undone.Story!.MapStageId);
        Assert.Empty(undone.Story!.Events);
        Assert.Equal(2, undone.Action.ActionsLeft);
    }

    [Fact]
    public async Task HiddenMarkerDropsThenItsCarrierCanUnlockAndDeliverIt()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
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

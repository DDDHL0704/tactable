using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class TerrainRuleTests
{
    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    public async Task AbilityPlacementChecksNeutralOccupancyOnly(bool neutral, bool transparent, bool fit)
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        MarkGroundSpace(package, neutral, transparent);
        package["scenarios"]![0]!["script"]!["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"guard","unitDefId":"p1-unit-3","seat":"p1","cells":[[4,2]]}]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"jump","name":"跳跃","source":{"kind":"unit","ref":"p1-unit-3"},"schemaVersion":1,
              "mode":"activated","timing":["effect.activate"],"cost":{"type":"action","amount":1},
              "operations":[{"type":"place","target":{"kind":"self"},"requireCandidate":true,
                "destination":{"kind":"playerChoice","objectKind":"space","anchor":"source.figure","range":1}}]}]
            """);
        package["effects"]![0]!["operations"]![0]!["fitAroundDestination"] = fit;
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "英雄方", token);
        await using var commander = new TableSession(app);
        var joined = await commander.Join(room, "指挥官方", "p1", token);
        await hero.Apply(new { type = "activation.start", groupId = joined.Groups.First(g => g.Owner == "p2").Id }, token);
        await hero.Apply(new { type = "activation.end" }, token);
        var group = joined.Groups.Single(g => g.UnitDefId == "p1-unit-3");
        var view = await commander.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var option = view.Action.Available.Single(o => o.Type == "effect.activate");
        view = await commander.Apply(new { type = "effect.activate", effectId = option.Id }, token);
        var choices = view.Action.Choice!.Options!;
        Assert.NotEmpty(choices);
        Assert.Equal(!neutral, choices.Any(o => o.Id == "cell:5:2"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BenchDeploymentCannotCoverNeutralMarkerWithoutCorrection(bool transparent)
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        MarkGroundSpace(package, true, transparent);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "英雄方", token);
        await using var commander = new TableSession(app);
        await commander.Join(room, "指挥官方", "p1", token);
        var staging = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-2", owner = "p1" }, token);
        var figureId = staging.Groups[^1].FigureIds[0];
        var op = new { type = "figure.move", figureId, x = 5, y = 2 };
        Assert.False((await commander.Do(op, token)).Ok);
        var corrected = await commander.Apply(new { op.type, figureId, op.x, op.y, reason = "修正位置" }, token);
        Assert.Contains(corrected.Figures, f => f.Id == figureId && f.X == 5 && f.Y == 2);
    }

    private static void MarkGroundSpace(JsonObject package, bool neutral, bool transparent)
    {
        var marker = package["tokens"]!.AsArray().Single(t => (string?)t!["id"] == "crate")!;
        marker["neutralFigure"] = neutral;
        marker["transparentToSight"] = transparent;
        marker["preventVoluntaryStop"] = !neutral;
        package["scenarios"]![0]!["tokens"]![0]!["faceUp"] = true;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task MassiveDeploymentRequiresEntireBaseInsideMapWithoutWallOrClosedDoor(bool vertical) =>
        CheckDeploymentBase(massive: true, vertical);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task OrdinaryDeploymentRequiresEntireBaseInsideMapWithoutWallOrClosedDoor(bool vertical) =>
        CheckDeploymentBase(massive: false, vertical);

    private static async Task CheckDeploymentBase(bool massive, bool vertical)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var map = demo.Maps[0];
        var size = vertical ? new UnitSize(1, 2) : new UnitSize(2, 1);
        var package = demo with
        {
            Id = "base-setup",
            Maps = [map with { Terrain = Enumerable.Repeat(new string('.', map.Width), map.Height).ToArray(),
                Edges = [new("v:3,1", "wall", false), new("v:5,1", "door", false), new("v:7,1", "door", true),
                    new("h:1,3", "wall", false), new("h:1,5", "door", false), new("h:1,7", "door", true)] },
                .. demo.Maps.Skip(1)],
            Units = demo.Units.Select(unit => unit.Id == "p1-unit-1"
                ? unit with { Massive = massive, Size = size } : unit).ToArray()
        };
        using var imported = await http.PutAsJsonAsync($"/api/packages/{package.Id}", package, token);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        var room = await TableSession.Create(http, token, "skirmish", package.Id);
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var group = await red.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var figureId = group.Groups[^1].FigureIds[0];
        object Place(int offset) => new { type = "figure.move", figureId, x = vertical ? 1 : offset, y = vertical ? offset : 1 };
        foreach (var offset in new[] { 2, 4, (vertical ? map.Height : map.Width) - 1 })
            Assert.False((await red.Do(Place(offset), token)).Ok);

        var placed = await red.Apply(Place(6), token);
        Assert.Equal(group.Seq + 1, placed.Seq);
        var figure = placed.Figures.Single(f => f.Id == figureId);
        Assert.Equal(vertical ? 1 : 6, figure.X);
        Assert.Equal(vertical ? 6 : 1, figure.Y);
        if (!massive)
        {
            // 只有第二格压到刚落位的棋子，普通底座也不能借用巨型推离。
            var other = group.Groups[^1].FigureIds[1];
            Assert.False((await red.Do(new { type = "figure.move", figureId = other,
                x = vertical ? 1 : 5, y = vertical ? 5 : 1 }, token)).Ok);
            var clear = await red.Apply(new { type = "figure.move", figureId = other, x = 0, y = 0 }, token);
            Assert.Equal(placed.Seq + 1, clear.Seq);
        }
    }

    [Theory]
    [InlineData("campaign")]
    [InlineData("skirmish")]
    public async Task MassiveMovementIgnoresTerrainButNotOtherMassiveFiguresOrCampaignInteriors(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var map = demo.Maps[0];
        var terrain = Enumerable.Repeat(new string('.', map.Width), map.Height).ToArray();
        terrain[1] = "..~#x" + terrain[1][5..];
        map = map with
        {
            Terrain = terrain, InteriorCells = [[5, 1]],
            Edges = [new("v:3,1", "blocking", false), new("v:4,1", "impassable", false), new("h:4,2", "wall", false)]
        };
        var package = demo with
        {
            Id = "heavy-movement", Maps = [map, .. demo.Maps.Skip(1)],
            Units = demo.Units.Select(unit => unit.Id == "p1-unit-1" ? unit with { Massive = true } : unit).ToArray()
        };
        using var imported = await http.PutAsJsonAsync("/api/packages/heavy-movement", package, token);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        var room = await TableSession.Create(http, token, mode, package.Id);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var group = await red.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var mover = group.Figures[0];
        var figureId = mover.Id;
        await red.Apply(new { type = "figure.move", figureId, x = 1, y = 1 }, token);
        if (mode == "campaign")
            Assert.False((await red.Do(new { type = "figure.move", figureId = group.Figures[1].Id, x = 5, y = 1 }, token)).Ok);
        Assert.False((await red.Do(new { type = "figure.move", figureId = group.Figures[1].Id, x = 1, y = 1 }, token)).Ok);
        await red.Apply(new { type = "figure.move", figureId = group.Figures[1].Id, x = 6, y = 1 }, token);
        var other = await blue.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token);
        await blue.Apply(new { type = "figure.move", figureId = other.Figures[^1].Id, x = 2, y = 1 }, token);
        var reach = await red.Invoke<ReachView>("QueryReach", [figureId, 6], token);
        Assert.Contains(reach.Cells, cell => cell is { X: 2, Y: 1, Cost: 1 });
        Assert.Contains(reach.Cells, cell => cell is { X: 3, Y: 1, Cost: 2, CanEnd: true });
        Assert.Equal(mode == "skirmish", reach.Cells.Any(cell => cell is { X: 5, Y: 1, CanEnd: true }));
        Assert.DoesNotContain(reach.Cells, cell => cell is { X: 6, Y: 1 });

        if (mode == "campaign")
        {
            await blue.Apply(new { type = "activation.start", groupId = other.Figures[^1].GroupId }, token);
            await blue.Apply(new { type = "activation.end" }, token);
        }
        await red.Apply(new { type = "activation.start", groupId = mover.GroupId, figureId }, token);
        var ready = await red.Apply(new { type = "action.move" }, token);
        var moved = await red.Apply(new
        {
            type = "figure.move", figureId, x = 4, y = 1,
            path = new[] { new { x = 2, y = 1 }, new { x = 3, y = 1 }, new { x = 4, y = 1 } }
        }, token);
        Assert.Equal(ready.Action.MovementPoints - 3, moved.Action.MovementPoints);
        Assert.False((await red.Do(new { type = "figure.move", figureId, x = 4, y = 2 }, token)).Ok);
        Assert.Equal(mode == "skirmish", (await red.Do(new { type = "figure.move", figureId, x = 5, y = 1 }, token)).Ok);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public async Task MassiveSightIgnoresFiguresButNotBlockingTerrain(bool massive, bool obstructed, bool visible)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var map = demo.Maps[0];
        var terrain = Enumerable.Repeat(new string('.', map.Width), map.Height).ToArray();
        // 目标位于阻挡格时只豁免它自己的格子。
        terrain[1] = ".." + (obstructed ? "#" : ".") + "." + (massive ? "#" : ".") + terrain[1][5..];
        var package = demo with
        {
            Id = "heavy-sight", Maps = [map with { Terrain = terrain, Edges = [] }, .. demo.Maps.Skip(1)],
            Units = demo.Units.Select(unit => unit.Id == "p2-unit-1" ? unit with { Massive = massive } : unit).ToArray()
        };
        using var imported = await http.PutAsJsonAsync("/api/packages/heavy-sight", package, token);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        var room = await TableSession.Create(http, token, packageId: package.Id);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var group = await red.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var attacker = group.Figures[0];
        await red.Apply(new { type = "figure.move", figureId = attacker.Id, x = 1, y = 1 }, token);
        await red.Apply(new { type = "figure.move", figureId = group.Figures[1].Id, x = 3, y = 1 }, token);
        var other = await blue.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token);
        var target = other.Figures[^1].Id;
        await blue.Apply(new { type = "figure.move", figureId = target, x = 4, y = 1 }, token);
        var from = new { figureId = attacker.Id };
        var to = new { figureId = target };
        var measure = await red.Invoke<MeasureResult>("QueryMeasure", [from, to], token);
        Assert.Equal(visible, measure.Los);
        Assert.Equal(visible, (await blue.Invoke<MeasureResult>("QueryMeasure", [to, from], token)).Los);
        if (visible)
            Assert.Equal(3, measure.Distance);
        var started = await red.Apply(new { type = "activation.start", groupId = attacker.GroupId, figureId = attacker.Id }, token);
        Assert.Equal(visible, started.Action.Available.Any(item => item.Type == "attack" && item.TargetIds!.Contains(target)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EdgePassageRequiresMatchingPublicFaceUpTokensOnBothSidesForAllGeometry(bool movementOnly)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var tokens = package["tokens"]!.AsArray();
        tokens.Add(JsonNode.Parse("""{"id":"blue-marker","name":"蓝标记"}"""));
        tokens.Add(JsonNode.Parse("""{"id":"green-marker","name":"绿标记"}"""));
        var edge = package["maps"]![0]!["edges"]!.AsArray().Single(item => (string?)item!["id"] == "v:6,4")!;
        edge["passThrough"] = JsonNode.Parse("""[{"tokenDefIds":["blue-marker","green-marker"]}]""");
        if (movementOnly)
            edge["passThrough"]![0]!["movementOnly"] = true;
        package["scenarios"]![0]!["tokens"] = JsonNode.Parse("""
            [
              {"defId":"blue-marker","x":5,"y":4},
              {"defId":"blue-marker","x":6,"y":4,"audience":"p1"}
            ]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var view = await hero.Connect(room, "运输队", token);
        var mover = view.Figures.First(figure => figure.Owner == "p2");
        await hero.Apply(new { type = "figure.move", figureId = mover.Id, x = 5, y = 4, reason = "起点" }, token);

        await AssertPassage(false);
        view = await hero.Apply(new { type = "token.place", defId = "blue-marker", x = 6, y = 4 }, token);
        var markerId = view.Tokens.Single(item => item is { X: 6, Y: 4, FaceUp: true, DefId: "blue-marker" }).Id;
        await AssertPassage(true);
        await hero.Apply(new { type = "activation.start", groupId = mover.GroupId }, token);
        await hero.Apply(new { type = "action.move" }, token);
        view = await hero.Apply(new { type = "figure.move", figureId = mover.Id, x = 6, y = 4 }, token);
        Assert.Equal(6, view.Figures.Single(figure => figure.Id == mover.Id).X);
        Assert.False(view.Map.Edges.Single(item => item.Id == "v:6,4").Open);

        await hero.Apply(new { type = "undo" }, token);
        await hero.Apply(new { type = "token.remove", tokenId = markerId }, token);
        await AssertPassage(false);

        async Task AssertPassage(bool pass)
        {
            var reach = await hero.Invoke<ReachView>("QueryReach", [mover.Id, 1], token);
            Assert.Equal(pass, reach.Cells.Any(cell => cell is { X: 6, Y: 4, Cost: 1, CanEnd: true }));
            var measure = await hero.Invoke<MeasureResult>("QueryMeasure",
                [new { x = 5, y = 4 }, new { x = 6, y = 4 }], token);
            Assert.Equal(pass && !movementOnly, measure.Distance == 1);
            Assert.Equal(pass && !movementOnly, measure.Adjacent);
            Assert.Equal(pass && !movementOnly, measure.Los);
        }
    }

    [Theory]
    [InlineData("difficultTerrain", false)]
    [InlineData("hostileFigure", false)]
    [InlineData("difficultTerrain", true)]
    [InlineData("hostileFigure", true)]
    public async Task MovementExemptionUpdatesReachAndPathCost(string cost, bool permanent)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var effect = JsonSerializer.Deserialize<EffectDef>($$$"""
            {
              "id":"field-training","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"triggered","timing":["activation.start"],
              "operations":[{"type":"ignoreMovementCost","cost":"{{{cost}}}",
                "target":{"kind":"self"},"duration":{"type":"activation"}}]
            }
            """, Database.Json)!;
        var map = demo.Maps[0];
        var terrain = Enumerable.Repeat(new string('.', map.Width), map.Height).ToArray();
        terrain[1] = "..~" + terrain[1][3..];
        const string packageId = "movement-cost-test";
        var package = demo with
        {
            Id = packageId,
            Maps = [map with { Terrain = terrain, Edges = [] }, .. demo.Maps.Skip(1)],
            Units = permanent
                ? demo.Units.Select(unit => unit.Id == "p1-unit-1" ? unit with { MovementCostExemptions = [cost] } : unit).ToArray()
                : demo.Units,
            Effects = permanent ? [] : [effect]
        };
        using var imported = await http.PutAsJsonAsync($"/api/packages/{packageId}", package, token);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        var room = await TableSession.Create(http, token, packageId: packageId);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "运输队", "p1", token);
        await blue.Join(room, "守卫", "p2", token);
        var redGroup = await red.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var mover = redGroup.Figures.First(figure => figure.Owner == "p1");
        var blueGroup = await blue.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token);
        var guard = blueGroup.Figures.First(figure => figure.Owner == "p2");
        var figureId = mover.Id;
        await blue.Apply(new { type = "figure.move", figureId = guard.Id, x = 2, y = 1 }, token);
        await red.Apply(new { type = "figure.move", figureId, x = 1, y = 1 }, token);

        var before = await red.Invoke<ReachView>("QueryReach", [figureId, 4], token);
        Assert.Contains(before.Cells, cell => cell is { X: 2, Y: 1, CanEnd: false } && cell.Cost == (permanent ? 2 : 3));
        await red.Apply(new { type = "activation.start", groupId = mover.GroupId }, token);
        var ready = await red.Apply(new { type = "action.move" }, token);
        var active = await red.Invoke<ReachView>("QueryReach", [figureId, 4], token);
        Assert.Contains(active.Cells, cell => cell is { X: 2, Y: 1, Cost: 2, CanEnd: false });

        var moved = await red.Apply(new
        {
            type = "figure.move", figureId, x = 3, y = 1,
            path = new[] { new { x = 2, y = 1 }, new { x = 3, y = 1 } }
        }, token);
        Assert.Equal(ready.Action.MovementPoints - 3, moved.Action.MovementPoints);

        await red.Apply(new { type = "activation.end" }, token);
        var ended = await red.Invoke<ReachView>("QueryReach", [figureId, 4], token);
        Assert.Contains(ended.Cells, cell => cell is { X: 2, Y: 1, CanEnd: false } && cell.Cost == (permanent ? 2 : 3));
    }

    [Fact]
    public async Task MobileGroupSharesMovementAndMeasurementRulesUntilTheEffectExpires()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var effect = JsonSerializer.Deserialize<EffectDef>("""
            {"id":"cross-rough-ground","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
             "mode":"triggered","timing":["activation.start"],"operations":[
               {"type":"grantMobile","groupRef":"activation.groupId","duration":{"type":"activation"}}]}
            """, Database.Json)!;
        var map = demo.Maps[0];
        var terrain = Enumerable.Repeat(new string('.', map.Width), map.Height).ToArray();
        terrain[1] = ".~x#" + terrain[1][4..];
        const string packageId = "mobile-movement";
        var package = demo with
        {
            Id = packageId,
            Maps = [map with { Terrain = terrain,
                Edges = [new("v:2,1", "impassable", false), new("v:3,1", "blocking", false), new("v:4,1", "door", false)] },
                .. demo.Maps.Skip(1)],
            Effects = [effect]
        };
        using var imported = await http.PutAsJsonAsync($"/api/packages/{packageId}", package, token);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        var room = await TableSession.Create(http, token, packageId: packageId);
        await using var team = new TableSession(app);
        await using var guards = new TableSession(app);
        await team.Join(room, "运输队", "p1", token);
        await guards.Join(room, "守卫", "p2", token);
        var deployed = await team.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var group = deployed.Groups.Last();
        var figureId = group.FigureIds[0];
        var guardView = await guards.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token);
        var guard = guardView.Groups.Last().FigureIds[0];
        await guards.Apply(new { type = "figure.move", figureId = guard, x = 3, y = 2 }, token);
        var obstacle = await guards.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token);
        await guards.Apply(new { type = "figure.move", figureId = obstacle.Groups.Last().FigureIds[0], x = 1, y = 1 }, token);
        await team.Apply(new { type = "figure.move", figureId, x = 0, y = 1 }, token);

        var before = await team.Invoke<ReachView>("QueryReach", [figureId, 4], token);
        Assert.DoesNotContain(before.Cells, cell => cell is { X: 3, Y: 1 });
        await team.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var ready = await team.Apply(new { type = "action.move" }, token);
        var reach = await team.Invoke<ReachView>("QueryReach", [figureId, 3], token);
        Assert.Contains(reach.Cells, cell => cell is { X: 1, Y: 1, Cost: 1, CanEnd: false });
        Assert.Contains(reach.Cells, cell => cell is { X: 2, Y: 1, Cost: 2, CanEnd: true });
        Assert.Contains(reach.Cells, cell => cell is { X: 3, Y: 1, Cost: 3, CanEnd: true });
        var moved = await team.Apply(new
        {
            type = "figure.move", figureId, x = 3, y = 1,
            path = new[] { new { x = 1, y = 1 }, new { x = 2, y = 1 }, new { x = 3, y = 1 } }
        }, token);
        Assert.Equal(ready.Action.MovementPoints - 3, moved.Action.MovementPoints);
        Assert.DoesNotContain((await team.Invoke<ReachView>("QueryReach", [figureId, 1], token)).Cells,
            cell => cell is { X: 4, Y: 1 });
        var target = await guards.Invoke<MeasureResult>("QueryMeasure", [new { figureId = guard }, new { figureId }], token);
        Assert.Equal(1, target.Distance);
        Assert.True(target.Los);
        var terrainCell = await guards.Invoke<MeasureResult>("QueryMeasure", [new { figureId = guard }, new { x = 3, y = 1 }], token);
        Assert.Null(terrainCell.Distance);

        await team.Apply(new { type = "activation.end" }, token);
        var after = await team.Invoke<ReachView>("QueryReach", [figureId, 1], token);
        Assert.DoesNotContain(after.Cells, cell => cell is { X: 3, Y: 1, CanEnd: true });
        Assert.Contains(after.Cells, cell => cell is { X: 3, Y: 0, CanEnd: true });
    }

    [Fact]
    public async Task TableViewOnlySerializesMobileWhileTheGroupHasTheEffect()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var mover = new FigureView("mover", "team", "p2", "p2-unit-1", "运输员", 0, 0, 1, 1, 0, 0, [], [], false);
        var guard = mover with { Id = "guard", GroupId = "guards", Label = "守卫", X = 1 };
        var board = new BoardState(package.Maps[0], 1, "p2") { Figures = [mover, guard] };
        var room = new RoomState("room", "code", "货运站", "skirmish", package, "supplies", DateTimeOffset.UtcNow, [], board);
        board.Effects.Stats.Add(new("", "mobile", 1, "round", "1") { GroupId = mover.GroupId });

        var active = JsonSerializer.SerializeToElement(room.View(Guid.NewGuid(), []), Database.Json);
        var figures = active.GetProperty("figures");
        Assert.True(figures[0].GetProperty("mobile").GetBoolean());
        Assert.False(figures[1].TryGetProperty("mobile", out _));

        board.Effects.Stats.Clear();
        var expired = JsonSerializer.SerializeToElement(room.View(Guid.NewGuid(), []), Database.Json);
        Assert.False(expired.GetProperty("figures")[0].TryGetProperty("mobile", out _));
    }

    [Fact]
    public async Task MassiveInteriorPermissionAppliesOnlyToTheConfiguredGroup()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p1-unit-1")!;
        unit["figures"] = 1;
        unit["massive"] = true;
        var map = package["maps"]![0]!;
        map["interiorCells"] = JsonNode.Parse("[[2,3],[3,3]]");
        map["edges"] = new JsonArray();
        var rows = map["terrain"]!.AsArray();
        rows[3] = new string('.', rows[3]!.GetValue<string>().Length);
        package["scenarios"]![0]!["script"]!["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[2,3]],
              "stats":{"allowMassiveInterior":true,"healthBonus":2}},
             {"ref":"other","unitDefId":"p1-unit-1","seat":"p1","cells":[[4,3]]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var view = await officer.Join(room, "守卫", "p1", token);
        var allowed = Assert.Single(view.Figures, f => f.UnitDefId == "p1-unit-1" && f.X == 2 && f.Y == 3);
        var other = Assert.Single(view.Figures, f => f.UnitDefId == "p1-unit-1" && f.X == 4 && f.Y == 3);
        Assert.Equal(unit["health"]!.GetValue<int>() + 2, allowed.Health);
        var reach = await officer.Invoke<ReachView>("QueryReach", [allowed.Id, 2], token);
        Assert.Contains(reach.Cells, c => c is { X: 3, Y: 3, CanEnd: true });
        Assert.DoesNotContain(reach.Cells, c => c is { X: 4, Y: 3, CanEnd: true });
        var restricted = await officer.Invoke<ReachView>("QueryReach", [other.Id, 1], token);
        Assert.DoesNotContain(restricted.Cells, c => c is { X: 3, Y: 3, CanEnd: true });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GroupPassageAffectsMovementButKeepsDoorClosed(bool passage)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!["figures"] = 1;
        var group = package["scenarios"]![0]!["script"]!["setup"]!["groups"]![0]!;
        group["reserve"] = false;
        group["cells"] = JsonNode.Parse("[[5,4]]");
        group["stats"] = new JsonObject { ["moveThroughDoors"] = passage };
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var view = await officer.Join(room, "守卫", "p1", token);
        var mover = Assert.Single(view.Figures, f => f.UnitDefId == "p1-unit-1");
        var reach = await officer.Invoke<ReachView>("QueryReach", [mover.Id, 1], token);
        Assert.Equal(passage, reach.Cells.Any(cell => cell is { X: 6, Y: 4, Cost: 1, CanEnd: true }));
        Assert.False((await officer.Invoke<MeasureResult>("QueryMeasure",
            [new { figureId = mover.Id }, new { x = 6, y = 4 }], token)).Los);
        Assert.False(view.Map.Edges.Single(edge => edge.Id == "v:6,4").Open);
    }

    [Fact]
    public async Task MidMoveDeploymentDamageAndRecoveryKeepOrderAndStep()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var map = package["maps"]![0]!;
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"] = JsonNode.Parse("""[{"id":"depot","name":"仓库","cells":[[1,1],[2,1],[3,1]]},{"id":"hall","name":"走廊","cells":[[5,3],[5,4],[5,5]]}]""");
        script["setup"]!["groups"]![0]!["regionId"] = "depot";
        script["setup"]!["trackers"] = JsonNode.Parse("""[{"id":"access","name":"通行许可","value":0}]""");
        script["events"] = JsonNode.Parse("""
            [{"id":"crossed","name":"经过走廊","story":{"text":"经过走廊"},"when":{"type":"figure","selector":{"heroes":true},"state":"entered","regionId":"hall"},
              "actions":[{"type":"deploy","groupRef":"guard"},
                {"type":"figure.adjust","groupRef":"guard","index":1,"damage":1},
                {"type":"figure.adjust","groupRef":"guard","index":1,"damage":-1}]}]
            """);
        map["edges"] = new JsonArray();
        package["effects"] = JsonNode.Parse("""
            [{"id":"march","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-3"},"mode":"triggered","timing":["activation.start"],
              "conditions":{"type":"compare","ref":"source.figure","operator":"eq","value":{"ref":"activation.figure"}},
              "operations":[{"type":"move","target":{"kind":"self"},"points":2,"destination":{"x":6,"y":4}}]}]
            """);
        var move = package["effects"]![0]!["operations"]![0]!;
        move["mode"] = "voluntary";

        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var view = await hero.Connect(room, "运输队", token);
        var mover = view.Figures.First(figure => figure.Owner == "p2");
        await hero.Apply(new { type = "figure.move", figureId = mover.Id, x = 4, y = 4, reason = "起点" }, token);

        var arrived = await hero.Apply(new { type = "activation.start", groupId = mover.GroupId, figureId = mover.Id }, token);
        Assert.Equal(6, arrived.Figures.Single(figure => figure.Id == mover.Id).X);
        var changes = arrived.Log.Where(entry => entry.Seq == arrived.Seq)
            .SelectMany(entry => entry.Changes ?? []).ToArray();
        var hurt = Assert.Single(changes, c => c.Kind == "damage");
        Assert.Equal("rule", hurt.Reason);
        var sequence = changes.Where(c => c.FigureId == hurt.FigureId).ToArray();
        Assert.Equal(new[] { "deploy", "damage", "heal" }, sequence.Select(c => c.Kind));
        Assert.All(sequence, c => Assert.Equal(1, c.PathIndex));
        var route = Assert.Single(arrived.Log, entry => entry.Seq == arrived.Seq && entry.Movement is not null);
        Assert.True(route.Order < sequence[0].Order);
        Assert.True(sequence[0].Order < hurt.Order && hurt.Order < sequence[2].Order);
        Assert.Equal(1, hurt.Amount);
        Assert.Equal(1, sequence.Last().Amount);
    }

    [Theory]
    [InlineData("voluntary", 6)]
    [InlineData("voluntary", 5)]
    [InlineData("push", 6)]
    public async Task EffectMovementTriggersPassedRegionOnce(string mode, int destination)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var map = package["maps"]![0]!;
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"] = JsonNode.Parse("""[{"id":"hall","name":"走廊","cells":[[5,3],[5,4],[5,5]]}]""");
        script["setup"]!["trackers"] = JsonNode.Parse("""[{"id":"access","name":"通行许可","value":0}]""");
        script["events"] = JsonNode.Parse("""
            [{"id":"crossed","name":"经过走廊","story":{"text":"经过走廊"},"when":{"type":"figure","selector":{"heroes":true},"state":"entered","regionId":"hall"}}]
            """);
        map["edges"] = new JsonArray();
        package["effects"] = JsonNode.Parse("""
            [{"id":"march","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-3"},"mode":"triggered","timing":["activation.start"],
              "conditions":{"type":"compare","ref":"source.figure","operator":"eq","value":{"ref":"activation.figure"}},
              "operations":[{"type":"move","target":{"kind":"self"},"points":2,"destination":{"x":6,"y":4}}]}]
            """);
        var move = package["effects"]![0]!["operations"]![0]!;
        move["mode"] = mode;
        move["destination"]!["x"] = destination;
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var view = await hero.Connect(room, "运输队", token);
        var mover = view.Figures.First(figure => figure.Owner == "p2");
        await hero.Apply(new { type = "figure.move", figureId = mover.Id, x = 4, y = 4, reason = "起点" }, token);

        var arrived = await hero.Apply(new { type = "activation.start", groupId = mover.GroupId, figureId = mover.Id }, token);
        Assert.Equal(destination, arrived.Figures.Single(figure => figure.Id == mover.Id).X);
        Assert.Single(arrived.Story!.Events, entry => entry.Id == "crossed");
    }

    [Fact]
    public async Task MovementChecksDoorAtEachStepAndTriggersPassedRegion()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var map = package["maps"]![0]!;
        var door = map["edges"]!.AsArray().Single(edge => (string?)edge!["id"] == "v:6,4")!;
        door["passThrough"] = JsonNode.Parse("""[{"seat":"p2","adjacent":true,"trackerId":"access","minValue":1}]""");
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"] = JsonNode.Parse("""[{"id":"hall","name":"走廊","cells":[[5,4]]}]""");
        script["setup"]!["trackers"] = JsonNode.Parse("""[{"id":"access","name":"通行许可","value":0}]""");
        script["events"] = JsonNode.Parse("""
            [{"id":"crossed","name":"经过走廊","story":{"text":"经过走廊"},"when":{"type":"figure","selector":{"heroes":true},"state":"entered","regionId":"hall"}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var view = await hero.Connect(room, "运输队", token);
        var mover = view.Figures.First(figure => figure.Owner == "p2");
        await hero.Apply(new { type = "figure.move", figureId = mover.Id, x = 4, y = 4, reason = "起点" }, token);
        Assert.DoesNotContain((await hero.Invoke<ReachView>("QueryReach", [mover.Id, 2], token)).Cells,
            cell => cell is { X: 6, Y: 4 });
        await hero.Apply(new { type = "tracker.adjust", trackerId = "access", delta = 1 }, token);
        Assert.Contains((await hero.Invoke<ReachView>("QueryReach", [mover.Id, 2], token)).Cells,
            cell => cell is { X: 6, Y: 4, Cost: 2, CanEnd: true });
        Assert.False((await hero.Invoke<MeasureResult>("QueryMeasure",
            [new { figureId = mover.Id }, new { x = 6, y = 4 }], token)).Los);

        await hero.Apply(new { type = "activation.start", groupId = mover.GroupId }, token);
        await hero.Apply(new { type = "action.move" }, token);
        view = await hero.Apply(new { type = "figure.move", figureId = mover.Id, x = 6, y = 4 }, token);
        Assert.Contains(view.Story!.Events, entry => entry.Id == "crossed");
        Assert.False(view.Map.Edges.Single(edge => edge.Id == "v:6,4").Open);
        Assert.True((await hero.Invoke<MeasureResult>("QueryMeasure",
            [new { figureId = mover.Id }, new { x = 5, y = 4 }], token)).Los);
        view = await hero.Apply(new { type = "undo" }, token);
        Assert.DoesNotContain(view.Story!.Events, entry => entry.Id == "crossed");
        Assert.Equal(4, view.Figures.Single(figure => figure.Id == mover.Id).X);
    }

    [Theory]
    [InlineData("p1", false)]
    [InlineData("p2", true)]
    public async Task MovementLinkChecksMovingSideAndAllowsTransitThroughAnAlly(string seat, bool allowed)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        var script = scenario["script"]!;
        var first = scenario["tokens"]![0]!;
        var second = scenario["tokens"]![1]!;
        first["ref"] = "west";
        first["faceUp"] = true;
        first["x"] = 4;
        first["y"] = 4;
        second["ref"] = "east";
        second["x"] = 10;
        second["faceUp"] = true;
        second["y"] = 8;
        script["movementLinks"] = JsonNode.Parse("""[{"fromRef":"west","toRef":"east","seat":"other"}]""");
        using var invalid = await StoryDataTests.Import(http, package);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, invalid.StatusCode);
        script["movementLinks"]![0]!["seat"] = seat;
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var view = await hero.Connect(room, "运输队", token);
        Assert.Equal([seat, seat], view.MovementLinks!.Select(link => link.Seat));
        var allies = view.Figures.Where(figure => figure.Owner == "p2").Take(2).ToArray();
        await hero.Apply(new { type = "figure.move", figureId = allies[0].Id, x = 4, y = 4, reason = "布置起点" }, token);
        await hero.Apply(new { type = "figure.move", figureId = allies[1].Id, x = 10, y = 8, reason = "布置出口" }, token);
        var reach = await hero.Invoke<ReachView>("QueryReach", [allies[0].Id, 2], token);
        Assert.Equal(allowed, reach.Cells.Any(item => item is { X: 10, Y: 8, Cost: 1, CanEnd: false }));
        Assert.Equal(allowed, reach.Cells.Any(item => item is { X: 9, Y: 8, Cost: 2, CanEnd: true }));
        Assert.DoesNotContain(reach.Cells, item => item is { X: 10, Y: 8, CanEnd: true });
    }

    [Fact]
    public async Task MovementLinksFollowPublicMarkersAndValidateTheSubmittedPath()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        var script = scenario["script"]!;
        var first = scenario["tokens"]![0]!;
        var second = scenario["tokens"]![1]!;
        first["ref"] = "west";
        first["faceUp"] = true;
        first["x"] = 4;
        first["y"] = 4;
        second["ref"] = "east";
        second["x"] = 10;
        second["faceUp"] = true;
        second["y"] = 8;
        script["movementLinks"] = JsonNode.Parse("""[{"fromRef":"west","toRef":"missing"}]""");
        using var invalid = await StoryDataTests.Import(http, package);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, invalid.StatusCode);
        script["movementLinks"] = JsonNode.Parse("""[{"fromRef":"west","toRef":"east"}]""");
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var view = await hero.Connect(room, "运输队", token);
        var mover = view.Figures.First(figure => figure.Owner == "p2");
        var endpoint = view.Tokens.Single(item => item is { X: 10, Y: 8 });
        MovementLinkView[] LinksTo(int x, int y) => [new(new(4, 4), new(x, y)), new(new(x, y), new(4, 4))];
        Assert.Equal(LinksTo(10, 8), view.MovementLinks);
        await using var commander = new TableSession(app);
        var commanderView = await commander.Join(room, "调度员", "p1", token);
        Assert.Equal(LinksTo(10, 8), commanderView.MovementLinks);
        await hero.Apply(new { type = "figure.move", figureId = mover.Id, x = 4, y = 4, reason = "布置起点" }, token);

        Task<ReachView> Reach() => hero.Invoke<ReachView>("QueryReach", [mover.Id, 1], token);
        Assert.Contains((await Reach()).Cells, item => item is { X: 10, Y: 8, Cost: 1, CanEnd: true });
        Assert.NotEqual(1, (await hero.Invoke<MeasureResult>("QueryMeasure",
            [new { figureId = mover.Id }, new { x = 10, y = 8 }], token)).Distance);
        var relocated = await hero.Apply(new { type = "token.move", tokenId = endpoint.Id, x = 9, y = 8 }, token);
        Assert.Equal(LinksTo(9, 8), relocated.MovementLinks);
        Assert.DoesNotContain((await Reach()).Cells, item => item is { X: 10, Y: 8 });
        Assert.Contains((await Reach()).Cells, item => item is { X: 9, Y: 8, Cost: 1, CanEnd: true });
        var hidden = await hero.Apply(new { type = "token.flip", tokenId = endpoint.Id }, token);
        Assert.Null(hidden.MovementLinks);
        Assert.Null((await commander.View(view => view.Seq == hidden.Seq, token)).MovementLinks);
        Assert.DoesNotContain((await Reach()).Cells, item => item is { X: 9, Y: 8 });
        var restored = await hero.Apply(new { type = "undo" }, token);
        Assert.Equal(LinksTo(9, 8), restored.MovementLinks);

        await hero.Apply(new { type = "activation.start", groupId = mover.GroupId }, token);
        var ready = await hero.Apply(new { type = "action.move" }, token);
        var moved = await hero.Apply(new
        {
            type = "figure.move", figureId = mover.Id, x = 9, y = 8, path = new[] { new { x = 9, y = 8 } }
        }, token);
        Assert.Equal(ready.Action.MovementPoints - 1, moved.Action.MovementPoints);
        Assert.Contains((await Reach()).Cells, item => item is { X: 4, Y: 4, Cost: 1, CanEnd: true });
    }

    [Fact]
    public async Task StoryRegionAllowsEntryButRejectsLeavingDuringTheSameMove()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["regions"] = JsonNode.Parse("""
            [{"id":"depot","name":"仓库","cells":[[5,4],[5,5]],"preventMovementExit":true}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var view = await hero.Connect(room, "运输队", token);
        var mover = view.Figures.First(figure => figure.Owner == "p2");
        await hero.Apply(new { type = "figure.move", figureId = mover.Id, x = 4, y = 4, reason = "布置起点" }, token);
        await hero.Apply(new { type = "activation.start", groupId = mover.GroupId }, token);
        var move = await hero.Apply(new { type = "action.move" }, token);

        Task<ReachView> Reach() => hero.Invoke<ReachView>("QueryReach", [mover.Id, move.Action.MovementPoints], token);
        Assert.Contains((await Reach()).Cells, item => item is { X: 5, Y: 4, CanEnd: true });
        var refused = await hero.Do(new
        {
            type = "figure.move", figureId = mover.Id, x = 4, y = 5,
            path = new[] { new { x = 5, y = 4 }, new { x = 4, y = 5 } }
        }, token);
        Assert.False(refused.Ok);

        view = await hero.Apply(new { type = "figure.move", figureId = mover.Id, x = 5, y = 4 }, token);
        Assert.Equal(move.Action.MovementPoints - 1, view.Action.MovementPoints);
        Assert.Contains((await Reach()).Cells, item => item is { X: 5, Y: 5, CanEnd: true });
        Assert.DoesNotContain((await Reach()).Cells, item => item.X != 5);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StoryRegionConfinesOnlyTheListedUnit(bool listed)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["regions"] = JsonNode.Parse($$"""
            [{"id":"depot","name":"仓库","cells":[[4,4],[5,4],[5,5]],"confinedUnitDefIds":["{{(listed ? "p2-unit-3" : "p1-unit-1")}}"]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var view = await hero.Connect(room, "运输队", token);
        var mover = view.Figures.First(figure => figure.UnitDefId == "p2-unit-3");
        await hero.Apply(new { type = "figure.move", figureId = mover.Id, x = 4, y = 4, reason = "布置起点" }, token);
        await hero.Apply(new { type = "activation.start", groupId = mover.GroupId }, token);
        await hero.Apply(new { type = "action.move" }, token);

        var reach = await hero.Invoke<ReachView>("QueryReach", [mover.Id, 2], token);
        Assert.Contains(reach.Cells, item => item is { X: 5, Y: 5, CanEnd: true });
        Assert.Equal(!listed, reach.Cells.Any(item => item is { X: 4, Y: 5 }));
        var outside = await hero.Do(new { type = "figure.move", figureId = mover.Id, x = 4, y = 5 }, token);
        Assert.Equal(!listed, outside.Ok);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PublicStopMarkerAllowsPassageButPreventsEndingOnIt(bool faceUp)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var marker = package["scenarios"]![0]!["tokens"]![0]!;
        marker["x"] = 5;
        marker["y"] = 4;
        marker["faceUp"] = faceUp;
        var definition = package["tokens"]!.AsArray().Single(item =>
            item!["id"]!.GetValue<string>() == marker["defId"]!.GetValue<string>());
        definition!["preventVoluntaryStop"] = true;
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var view = await hero.Connect(room, "运输队", token);
        var mover = view.Figures.First(figure => figure.Owner == "p2");
        await hero.Apply(new { type = "figure.move", figureId = mover.Id, x = 4, y = 4, reason = "布置起点" }, token);
        await hero.Apply(new { type = "activation.start", groupId = mover.GroupId }, token);
        var move = await hero.Apply(new { type = "action.move" }, token);

        var reach = await hero.Invoke<ReachView>("QueryReach", [mover.Id, 2], token);
        Assert.Contains(reach.Cells, cell => cell is { X: 5, Y: 4 } && cell.CanEnd == !faceUp);
        var stop = await hero.Do(new { type = "figure.move", figureId = mover.Id, x = 5, y = 4 }, token);
        Assert.Equal(!faceUp, stop.Ok);
        if (faceUp)
        {
            view = await hero.Apply(new
            {
                type = "figure.move", figureId = mover.Id, x = 5, y = 3,
                path = new[] { new { x = 5, y = 4 }, new { x = 5, y = 3 } }
            }, token);
            Assert.Equal(move.Action.MovementPoints - 2, view.Action.MovementPoints);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StoryGroupMayEnterAdjacencyButCannotContinueUntilOtherFigureLeaves(bool open)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["maps"]![0]!["edges"]!.AsArray().Single(edge => (string?)edge!["id"] == "v:6,4")!["open"] = open;
        var group = package["scenarios"]![0]!["script"]!["setup"]!["groups"]![0]!;
        group["reserve"] = false;
        group["cells"] = JsonNode.Parse("[[4,4],[0,0],[1,0]]");
        group["stats"] = JsonNode.Parse("""{"preventExitAdjacentTo":"p2"}""");
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var view = await officer.Join(room, "守卫", "p1", token);
        var mover = view.Figures.First(item => item.Owner == "p1" && item.X == 4);
        var other = view.Figures.First(item => item.Owner == "p2");
        await hero.Apply(new { type = "figure.move", figureId = other.Id, x = 6, y = 4, reason = "布置起点" }, token);
        await officer.Apply(new { type = "activation.passTurn", seat = "p1", reason = "守卫先行动" }, token);
        await officer.Apply(new { type = "activation.start", groupId = mover.GroupId, figureId = mover.Id }, token);
        var move = await officer.Apply(new { type = "action.move" }, token);
        Task<ReachView> Reach() => officer.Invoke<ReachView>("QueryReach", [mover.Id, 2], token);
        Assert.Contains((await Reach()).Cells, item => item is { X: 5, Y: 4, CanEnd: true });
        var refused = await officer.Do(new
        {
            type = "figure.move", figureId = mover.Id, x = 5, y = 3,
            path = new[] { new { x = 5, y = 4 }, new { x = 5, y = 3 } }
        }, token);
        if (!open)
        {
            Assert.True(refused.Ok, refused.Error);
            return;
        }
        Assert.False(refused.Ok);
        view = await officer.Apply(new { type = "figure.move", figureId = mover.Id, x = 5, y = 4 }, token);
        Assert.Equal(move.Action.MovementPoints - 1, view.Action.MovementPoints);
        Assert.DoesNotContain((await Reach()).Cells, item => item.Cost > 0);
        Assert.False((await officer.Do(new { type = "figure.move", figureId = mover.Id, x = 4, y = 4 }, token)).Ok);
        await hero.Apply(new { type = "figure.move", figureId = other.Id, x = 8, y = 4, reason = "调整站位" }, token);
        Assert.Contains((await Reach()).Cells, item => item is { X: 4, Y: 4, CanEnd: true });
        await officer.Apply(new { type = "figure.move", figureId = mover.Id, x = 4, y = 4 }, token);
    }

    [Fact]
    public async Task StoryRegionRestrictsEachVoluntaryStepFromInsideForTheConfiguredSeat()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["regions"] = JsonNode.Parse("""
            [{"id":"depot","name":"仓库","cells":[[5,4]],"voluntaryMovementDirections":{"p2":[[-1,-1],[0,-1],[1,-1]]}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var view = await hero.Connect(room, "运输队", token);
        var mover = view.Figures.First(figure => figure.Owner == "p2");
        await hero.Apply(new { type = "figure.move", figureId = mover.Id, x = 4, y = 4, reason = "布置起点" }, token);
        await hero.Apply(new { type = "activation.start", groupId = mover.GroupId }, token);
        var move = await hero.Apply(new { type = "action.move" }, token);

        Task<ReachView> Reach() => hero.Invoke<ReachView>("QueryReach", [mover.Id, 1], token);
        Assert.Contains((await Reach()).Cells, item => item is { X: 5, Y: 4, CanEnd: true });
        var refused = await hero.Do(new
        {
            type = "figure.move", figureId = mover.Id, x = 4, y = 5,
            path = new[] { new { x = 5, y = 4 }, new { x = 4, y = 5 } }
        }, token);
        Assert.False(refused.Ok);

        view = await hero.Apply(new { type = "figure.move", figureId = mover.Id, x = 5, y = 4 }, token);
        Assert.Equal(move.Action.MovementPoints - 1, view.Action.MovementPoints);
        Assert.DoesNotContain((await Reach()).Cells, item => item is { Y: >= 4, Cost: > 0 });
        Assert.Contains((await Reach()).Cells, item => item is { X: 5, Y: 3, CanEnd: true });
        view = await hero.Apply(new { type = "figure.move", figureId = mover.Id, x = 5, y = 3 }, token);
        Assert.Equal(move.Action.MovementPoints - 2, view.Action.MovementPoints);
        Assert.Contains((await Reach()).Cells, item => item is { X: 5, Y: 4, CanEnd: true });
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task GroundNeutralMarkerOccupiesSpaceWithoutAddingMovementCost(bool voluntary, bool transparent)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<JsonObject>("/api/packages/demo"))!.Deserialize<PackageDef>(Database.Json)!;
        var marker = JsonSerializer.Deserialize<TokenDef>($$"""
            {"id":"screen","name":"旅客","neutralFigure":true,"transparentToSight":{{(transparent ? "true" : "false")}}}
            """, Database.Json)!;
        package = package with { Tokens = [marker] };
        var map = new MapDef("hall", "走廊", 4, 1, ["...."], [], null);
        var mover = new FigureView("mover", "team", "p2", "p2-unit-1", "步兵", 0, 0, 1, 1, 0, 0, [], [], false);
        var board = new BoardState(map, 1, "p2") { Figures = [mover] };
        var room = new RoomState("room", "code", "货运站", "skirmish", package, "supplies", DateTimeOffset.UtcNow, [], board);
        var from = MeasureTarget.ForFigure(mover.Id);
        var end = MeasureTarget.At(new(3, 0));
        board.Tokens.Add(new("first", "screen", "旅客", null, 1, 0, true, null));
        var movement = ActionEngine.Movement(room, board, mover, voluntary: voluntary);
        Assert.False(movement.CanEnd(new Cell(1, 0)));
        Assert.Contains(movement.Reach(3), c => c.Cell == new Cell(3, 0) && c.Cost == 3 && c.CanEnd);
        var geometry = TableGeometry.For(board, package);
        Assert.Equal(transparent, geometry.HasSight(from, end));
        Assert.True(geometry.HasSight(from, end, ignoreFigures: true));
        Assert.True(geometry.HasSight(from, MeasureTarget.At(new(1, 0))));
        board.Tokens[0] = board.Tokens[0] with { FaceUp = false };
        Assert.True(ActionEngine.Movement(room, board, mover).CanEnd(new Cell(1, 0)));
        Assert.True(TableGeometry.For(board, package).HasSight(from, end));
    }

    [Fact]
    public async Task PublicGroundMarkersBlockSightOnlyBetweenEndpoints()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<JsonObject>("/api/packages/demo"))!.Deserialize<PackageDef>(Database.Json)!;
        package = package with { Tokens = [new("screen", "屏障", null, null) { BlocksSight = true }] };
        var map = new MapDef("hall", "走廊", 4, 1, ["...."], [], null);
        var mover = new FigureView("mover", "team", "p2", "p2-unit-1", "步兵", 0, 0, 1, 1, 0, 0, [], [], false);
        var board = new BoardState(map, 1, "p2") { Figures = [mover] };
        var room = new RoomState("room", "code", "货运站", "skirmish", package, "supplies", DateTimeOffset.UtcNow, [], board);
        var from = MeasureTarget.ForFigure(mover.Id);
        var middle = MeasureTarget.At(new(1, 0));
        var end = MeasureTarget.At(new(3, 0));
        board.Tokens.Add(new("first", "screen", "屏障", null, 1, 0, true, null));
        var geometry = TableGeometry.For(board, package);
        Assert.False(geometry.HasSight(from, end, ignoreFigures: true));
        Assert.False(geometry.Measure(from, end).Los);
        Assert.True(geometry.HasSight(from, middle));
        Assert.True(geometry.HasSight(middle, end));
        Assert.True(geometry.IsAdjacent(from, middle));
        Assert.Equal(3, geometry.Distance(from, end));
        Assert.Contains(ActionEngine.Movement(room, board, mover).Reach(3), c => c.Cell == new Cell(3, 0));
        board.Tokens.Add(board.Tokens[0] with { Id = "second" });
        board.Tokens[0] = board.Tokens[0] with { FaceUp = false };
        Assert.False(TableGeometry.For(board, package).HasSight(from, end));
        board.Tokens.RemoveAt(1);
        Assert.True(TableGeometry.For(board, package).HasSight(from, end));
    }

    [Fact]
    public void AdjacentGuardOpensTheWholeDoorForEveryoneUntilLeaving()
    {
        var map = new MapDef("hall", "走廊", 5, 1, ["....."],
            [new("v:2,0", "door", false) { PassThrough = [new() { Seat = "p2", Adjacent = true, OpenForAll = true }] }], null);
        var mover = new FigureView("mover", "team", "p1", "guard", "守卫", 0, 0, 1, 1, 0, 0, [], [], false);
        var board = new BoardState(map, 1, "p2") { Figures = [mover] };
        Assert.Null(TableGeometry.TraversalOverride(board, mover, true));
        board.Figures.Add(mover with { X = 1, Owner = "p2", Id = "other" });
        Assert.True(TableGeometry.TraversalOverride(board, null, false)!("v:2,0", [new Cell(0, 0)]));
        Assert.True(TableGeometry.TraversalOverride(board, mover, true)!("v:2,0", [new Cell(0, 0)]));
        board.Figures[1] = board.Figures[1] with { X = 4 };
        Assert.Null(TableGeometry.TraversalOverride(board, mover, true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TerrainUsesUnitScopeAndTracksPublicFaceUpMarkers(bool openForAll)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<JsonObject>("/api/packages/demo"))!.Deserialize<PackageDef>(Database.Json)!;
        package = package with { Tokens = [new("barrier", "路障", null, null) { Terrain = "#" }] };
        var map = new MapDef("hall", "走廊", 5, 1, ["....."],
            [new("v:2,0", "door", false) { PassThrough = [new() { Seat = "p2", Adjacent = true, OpenForAll = openForAll }] }], null)
        {
            TerrainOverrides = [new([[3, 0]], "x") { UnitDefIds = ["heavy"], MovementOnly = true }]
        };
        var mover = new FigureView("mover", "team", "p2", "heavy", "重装兵", 0, 0, 1, 1, 0, 0, [], [], false);
        var board = new BoardState(map, 1, "p2") { Figures = [mover] };
        var room = new RoomState("room", "code", "货运站", "skirmish", package, "supplies", DateTimeOffset.UtcNow, [], board);
        Assert.Contains(ActionEngine.Movement(room, board, mover).Reach(4), cell => cell.Cell == new Cell(2, 0));
        Assert.Null(ActionEngine.Movement(room, board, mover).ValidatePath([new(1, 0), new(2, 0)], 2).Reason);
        Assert.DoesNotContain(ActionEngine.Movement(room, board, mover).Reach(4), cell => cell.Cell.X >= 3);
        var opponent = mover with { Owner = "p1" };
        Assert.DoesNotContain(ActionEngine.Movement(room, board, opponent).Reach(4), cell => cell.Cell.X >= 2);

        var nearby = mover with { X = 1 };
        board.Figures[0] = nearby;
        var from = MeasureTarget.ForFigure(mover.Id);
        var end = MeasureTarget.At(new(4, 0));
        Assert.Equal(3, TableGeometry.For(board, package, nearby).Distance(from, end));
        Assert.True(TableGeometry.For(board, package, nearby).Measure(from, end).Los);
        board.Tokens.Add(new("wall", "barrier", "路障", null, 3, 0, false, null));
        Assert.True(TableGeometry.For(board, package, nearby).Measure(from, end).Los);
        board.Tokens[0] = board.Tokens[0] with { FaceUp = true };
        Assert.False(TableGeometry.For(board, package, nearby).Measure(from, end).Los);
        board.Tokens[0] = board.Tokens[0] with { X = 0 };
        Assert.True(TableGeometry.For(board, package, nearby).Measure(from, end).Los);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("gate", true)]
    public async Task GroupedPassageOnlyExtendsAdjacencyAlongSameDoor(string? group, bool cross)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<JsonObject>("/api/packages/demo"))!.Deserialize<PackageDef>(Database.Json)!;
        var passage = new EdgePassage { Seat = "p2", Adjacent = true, AdjacentGroup = group };
        var map = new MapDef("hall", "走廊", 4, 3, ["....", "....", "...."],
            [new("v:2,0", "door", false) { PassThrough = [passage] },
             new("v:2,1", "door", false) { PassThrough = [passage] },
             new("v:2,2", "door", false) { PassThrough = [passage with { AdjacentGroup = "other" }] }], null);
        var mover = new FigureView("mover", "team", "p2", "p2-unit-1", "步兵", 1, 0, 1, 1, 0, 0, [], [], false);
        var board = new BoardState(map, 1, "p2") { Figures = [mover] };
        var test = TableGeometry.TraversalOverride(board, mover, moving: true)!;
        Assert.True(test("v:2,0", [new(1, 0)]));
        Assert.Equal(cross, test("v:2,1", [new(1, 0)]));
        Assert.Equal(cross, test("v:2,0", [new(2, 1)]));
        Assert.False(test("v:2,2", [new(1, 1)]));
        Assert.False(test("v:2,1", [new(0, 1)]));
        Assert.Null(TableGeometry.TraversalOverride(board, mover with { Owner = "p1" }, moving: true));
        var geometry = TableGeometry.For(board, package, mover);
        var from = MeasureTarget.ForFigure(mover.Id);
        var to = MeasureTarget.At(new(2, 1));
        if (cross)
        {
            Assert.True(geometry.IsAdjacent(from, to));
            Assert.True(geometry.HasSight(from, to));
            Assert.Equal(1, geometry.Distance(from, to));
            var room = new RoomState("room", "code", "货运站", "campaign", package, "supplies", DateTimeOffset.UtcNow, [], board);
            Assert.Contains(ActionEngine.Movement(room, board, mover).Reach(1), c => c.Cell == new Cell(2, 1));
        }
    }
}

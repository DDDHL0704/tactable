using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class StoryMapStageTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    public async Task ForcedMassiveLandingPrefersOutdoorsThenIndoorsThenReserve(int width)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StagedPackage(http);
        var unit = package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p1-unit-4")!;
        unit["massive"] = true;
        unit["size"] = JsonNode.Parse("""{"w":2,"h":1}""");
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"] = JsonNode.Parse("""
            {"groups":[{"ref":"cart","unitDefId":"p1-unit-4","seat":"p1","cells":[[3,0]]}]}
            """);
        script["regions"]!.AsArray().Add(JsonNode.Parse("""{"id":"rear","name":"后段","cells":[[4,0]]}"""));
        var stage = script["mapStages"]![0]!;
        stage["map"]!["interiorCells"] = JsonNode.Parse("[[3,3],[4,3]]");
        stage["regions"]!.AsArray().Add(new JsonObject
        {
            ["id"] = "bay", ["name"] = "卸货区",
            ["cells"] = JsonSerializer.SerializeToNode(Enumerable.Range(3, width).Select(x => new[] { x, 3 }))
        });
        script["events"]![2]!["actions"]![0] = JsonNode.Parse("""
            {"type":"map.switch","stageId":"east-storage","departingRegionId":"rear",
             "departingLandingRegionId":"bay","nearestLanding":true,"ownerAdjustments":{"p1":{"damage":2,"strain":0}}}
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        var room = await StoryEngineTests.Start(http, Guid.NewGuid().ToString(), token);
        await using var officer = new TableSession(app);
        var before = await officer.Join(room, "守卫", "p1", token);
        var cart = Assert.Single(before.Figures, figure => figure.UnitDefId == "p1-unit-4");
        var manual = await officer.Do(new
        {
            type = "story.trigger", eventId = "reveal",
            mapMoves = new { seq = before.Seq, figures = new[] { new { figureId = cart.Id, cell = new[] { 3, 3 } } } }
        }, token);
        Assert.False(manual.Ok);
        var after = await officer.Apply(new { type = "story.trigger", eventId = "reveal" }, token);
        Assert.Equal("east-storage", after.Story!.MapStageId);
        Assert.Equal(2, after.Figures.Single(f => f.Id == cart.Id).Damage);
        if (width == 1)
        {
            Assert.Null(after.Figures.Single(f => f.Id == cart.Id).X);
            Assert.Contains(after.Log, entry => entry.Text.Contains("备战区"));
        }
        else
            Assert.Equal((width == 4 ? 5 : 3, 3), Position(after, cart.Id));
        var undo = await officer.Apply(new { type = "undo" }, token);
        Assert.Equal((3, 0), Position(undo, cart.Id));
    }

    [Fact]
    public async Task StageAssetsRoundTripAndPublicPackageOnlyContainsInitialMap()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        using var imported = await StoryDataTests.Import(http, await StagedPackage(http));
        imported.EnsureSuccessStatusCode();

        var full = app.Services.GetRequiredService<PackageStore>().Get("story-test")!;
        var east = full.Scenarios[0].Script!.MapStages![0].Map;
        var assetId = east.Background!.AssetId;
        Assert.EndsWith(".png", assetId);
        Assert.DoesNotContain("/", assetId);
        Assert.Equal(assetId, Assert.Single(east.Images).AssetId);
        var publicJson = await http.GetStringAsync("/api/packages/story-test");
        using var visible = JsonDocument.Parse(publicJson);
        Assert.Equal(full.Maps.Select(map => map.Id), visible.RootElement.GetProperty("maps").EnumerateArray()
            .Select(map => map.GetProperty("id").GetString()));
        Assert.DoesNotContain("east-storage", publicJson);
        Assert.DoesNotContain(assetId, publicJson);

        using var zip = new MemoryStream();
        await app.Services.GetRequiredService<PackageFiles>().Export(full, zip, CancellationToken.None);
        zip.Position = 0;
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read);
        await using var document = archive.GetEntry("package.json")!.Open();
        var exported = (await JsonSerializer.DeserializeAsync<JsonObject>(document))!;
        var map = exported["scenarios"]![0]!["script"]!["mapStages"]![0]!["map"]!;
        var path = $"assets/{assetId}";
        Assert.Equal(path, (string?)map["images"]?[0]?["assetId"]);
        Assert.Equal(path, (string?)map["background"]?["assetId"]);
        Assert.Single(archive.Entries, entry => entry.FullName == path);
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(zip.ToArray()), "file", "package.zip");
        using var reimported = await http.PostAsync("/api/packages/import", form);
        reimported.EnsureSuccessStatusCode();
    }

    [Theory]
    [InlineData("reserved-id")]
    [InlineData("duplicate-id")]
    [InlineData("map-id")]
    [InlineData("terrain")]
    [InlineData("region")]
    [InlineData("edge")]
    [InlineData("door")]
    [InlineData("setup")]
    [InlineData("action")]
    [InlineData("edge-action")]
    [InlineData("group-placement")]
    [InlineData("condition")]
    [InlineData("second-switch")]
    public async Task ImportRejectsInvalidMapStageDefinitionsAndReferences(string field)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StagedPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        var stage = script["mapStages"]![0]!;
        var map = stage["map"]!;
        var transition = script["events"]![2]!;
        switch (field)
        {
            case "reserved-id":
                stage["id"] = "initial";
                map["id"] = "initial";
                break;
            case "duplicate-id":
                script["mapStages"]!.AsArray().Add(stage.DeepClone());
                break;
            case "map-id":
                map["id"] = "mismatched";
                break;
            case "terrain":
                map["width"] = 1;
                break;
            case "region":
                stage["regions"]![0]!["cells"]![0] = JsonNode.Parse("[7,1]");
                break;
            case "edge":
                map["edges"]![0]!["id"] = "v:10,4";
                break;
            case "door":
                stage["doors"]![0]!["edgeIds"]![0] = "v:0,0";
                break;
            case "setup":
                script["setup"]!["actions"] = JsonNode.Parse("""[{"type":"region.setActive","regionId":"landing","active":false}]""");
                break;
            case "action":
                transition["actions"]![1]!["x"] = 10;
                break;
            case "reveal-region":
                transition["actions"]!.AsArray().Add(JsonNode.Parse("""{"type":"region.reveal","regionId":"landing"}"""));
                break;
            case "edge-action":
                script["events"]![0]!["actions"]!.AsArray().Add(JsonNode.Parse(
                    """{"type":"map.edge.set","edgeId":"missing","state":"removed"}"""));
                break;
            case "group-placement":
                script["setup"]!["groups"]![0]!["regionId"] = "landing";
                script["events"]![3]!["actions"]!.AsArray().Add(JsonNode.Parse("""{"type":"deploy","groupRef":"guard"}"""));
                break;
            case "condition":
                transition["when"]!["stageId"] = "missing";
                break;
            case "second-switch":
                transition["actions"]!.AsArray().Add(transition["actions"]![0]!.DeepClone());
                break;
        }
        using var response = await StoryDataTests.Import(http, package);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("supplies", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task HiddenRegionIsRevealedByStoryActionAndUndoRestoresIt()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var cancellation = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StagedPackage(http);
        package["scenarios"]![0]!["script"]!["regions"]![1]!["hidden"] = true;
        package["scenarios"]![0]!["script"]!["events"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"reveal-region","name":"揭示区域","mode":"manual","hint":{"text":"确认揭示"},"when":{"type":"manual"},
              "actions":[{"type":"region.reveal","regionId":"private-area"}]}
            """));
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync());

        var room = await StoryEngineTests.Start(http, Guid.NewGuid().ToString(), cancellation);
        await using var officer = new TableSession(app);
        var initial = await officer.Join(room, "守卫", "p1", cancellation);
        Assert.DoesNotContain("private-area", initial.Story!.RevealedRegions!);
        Assert.Equal('_', initial.Map.Terrain[2][1]);

        var revealed = await officer.Apply(new { type = "story.trigger", eventId = "reveal-region" }, cancellation);
        Assert.Contains("private-area", revealed.Story!.RevealedRegions!);
        Assert.NotEqual('_', revealed.Map.Terrain[2][1]);
        Assert.Contains(revealed.Log, entry => entry.Text == "揭示区域 PrivateRegion");

        var undone = await officer.Apply(new { type = "undo" }, cancellation);
        Assert.DoesNotContain("private-area", undone.Story!.RevealedRegions!);
        Assert.Equal('_', undone.Map.Terrain[2][1]);
    }

    [Fact]
    public async Task OnlyHeroMovementRevealsAdjacentHiddenRegionsUsingTableGeometry()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var json = await StoryDataTests.StoryPackage(http);
        var map = json["maps"]![0]!;
        map["edges"]!.AsArray().Add(new JsonObject { ["id"] = "v:2,1", ["kind"] = "wall" });
        var regions = json["scenarios"]![0]!["script"]!["regions"]!.AsArray();
        regions.Add(JsonNode.Parse("""{"id":"diagonal-area","name":"DiagonalArea","cells":[[2,2]],"hidden":true}"""));
        regions.Add(JsonNode.Parse("""{"id":"blocked-area","name":"BlockedArea","cells":[[2,1]],"hidden":true}"""));
        var package = json.Deserialize<PackageDef>(Database.Json)!;
        var scenario = package.Scenarios[0];
        var mapDef = package.Maps.Single(item => item.Id == scenario.MapId);
        var stage = new StoryMapStage(StoryMapStage.Initial, mapDef, scenario.Script!.Regions, scenario.Script.Doors);
        var board = new BoardState(StoryMapReveal.Apply(stage, new HashSet<string>()), 1, "p2")
        {
            Story = new("depot", "crate-run", 1),
            Figures =
            [
                new("guard", "guard-group", "p1", "p1-unit-1", "守卫", 1, 1, 1, 1, 0, 0, [], [], false),
                new("hero", "hero", "p2", "p2-unit-1", "步兵", 1, 1, 1, 1, 0, 0, [], [], false)
            ]
        };
        var room = new RoomState("room", "code", "补给点", "campaign", package, scenario.Id,
            DateTimeOffset.UtcNow, [], board);
        var engine = new StoryEngine(room, board, 1);
        engine.AfterOperation(board, "p1", movement: new(board.Map.Id, "guard", new(1, 0), [new(1, 1)]));
        Assert.Empty(board.Story!.RevealedRegions);

        engine.AfterOperation(board, "p2", movement: new(board.Map.Id, "hero", new(1, 0), [new(1, 1)]));
        Assert.Contains("diagonal-area", board.Story.RevealedRegions);
        Assert.DoesNotContain("blocked-area", board.Story.RevealedRegions);
        Assert.Contains(engine.Logs, entry => entry.Text == "揭示区域 DiagonalArea");
    }

    [Fact]
    public async Task SwitchAdjustsOnlyLandedFiguresMatchingCurrentMobility()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StagedPackage(http);
        var units = package["units"]!.AsArray();
        units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!["figures"] = 1;
        units.Single(unit => (string?)unit!["id"] == "p1-unit-2")!["figures"] = 1;
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"] = JsonNode.Parse("""
            {"groups":[
                {"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[1,0]]},
                {"ref":"escort","unitDefId":"p1-unit-2","seat":"p1","cells":[[4,0]]}
            ]}
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"transfer","name":"转移到货仓","mode":"manual","when":{"type":"manual"},
              "hint":{"text":"指定落点并转移"},"actions":[
                {"type":"map.switch","stageId":"east-storage","reset":true},
                {"type":"figure.adjust","selector":{"seat":"p1","mobile":false},"damage":1}]}]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"all-terrain","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"triggered","timing":["activation.start"],"operations":[
                {"type":"grantMobile","groupRef":"activation.groupId","duration":{"type":"round"}}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var transport = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, transport.PlayerId, token);
        await transport.Connect(room, "运输队", token);
        var ready = await officer.Join(room, "守卫", "p1", token);
        var guards = ready.Groups.Single(group => group.UnitDefId == "p1-unit-1");
        var mobile = guards.FigureIds[0];
        var convoy = ready.Figures.First(figure => figure.Owner == "p2" && figure.X is not null).Id;
        var ordinary = ready.Groups.Single(group => group.UnitDefId == "p1-unit-2").FigureIds[0];
        var reserveGroup = await officer.Apply(new { type = "group.create", owner = "p1", unitDefId = "p1-unit-2" }, token);
        var reserve = reserveGroup.Groups.Last().FigureIds[0];

        await officer.Apply(new { type = "activation.passTurn", seat = "p1", reason = "守卫开始行动" }, token);
        await officer.Apply(new { type = "activation.start", groupId = guards.Id }, token);
        var before = await officer.Apply(new { type = "activation.end" }, token);
        Assert.True(before.Figures.Single(figure => figure.Id == mobile).Mobile);

        var switched = await officer.Apply(new
        {
            type = "story.trigger", eventId = "transfer",
            mapMoves = new
            {
                seq = before.Seq,
                figures = new[]
                {
                    new { figureId = mobile, cell = new[] { 1, 1 } },
                    new { figureId = ordinary, cell = new[] { 4, 1 } },
                    new { figureId = convoy, cell = new[] { 0, 2 } }
                }
            }
        }, token);

        Assert.Equal("east-storage", switched.Story!.MapStageId);
        Assert.Equal((4, 1), Position(switched, ordinary));
        Assert.Equal(1, switched.Figures.Single(figure => figure.Id == ordinary).Damage);
        Assert.All(new[] { mobile, convoy, reserve },
            id => Assert.Equal(0, switched.Figures.Single(figure => figure.Id == id).Damage));
        Assert.Equal((null, null), Position(switched, reserve));

        var restored = await officer.Apply(new { type = "undo" }, token);
        Assert.Equal("initial", restored.Story!.MapStageId);
        Assert.Equal((4, 0), Position(restored, ordinary));
        Assert.Equal(0, restored.Figures.Single(figure => figure.Id == ordinary).Damage);
    }

    [Fact]
    public async Task ResetSwitchReturnsFiguresSplitEvenlyBetweenPoints()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StagedPackage(http);
        package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!["figures"] = 3;
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"] = JsonNode.Parse("""
            {"groups":[{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[1,0],[2,0],[3,0]]}]}
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"transfer","name":"转移到货仓","when":{"type":"round","timing":"statusStart"},"actions":[
                {"type":"map.switch","stageId":"east-storage","reset":true},
                {"type":"figure.place","offMapOnly":true,"selector":{"seat":"p1"},"placement":{"seat":"p1","nearest":true,
                  "origin":{"kind":"splitCells","cells":[[1,6],[7,6]]}}}]}]
            """);
        var invalid = package.DeepClone().AsObject();
        invalid["scenarios"]![0]!["script"]!["events"]![0]!["actions"]![1]!.AsObject().Remove("selector");
        using (var refused = await StoryDataTests.Import(http, invalid))
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var transport = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, transport.PlayerId, token);
        await transport.Connect(room, "运输队", token);
        var ready = await officer.Join(room, "守卫", "p1", token);
        var guards = ready.Groups.Single(group => group.UnitDefId == "p1-unit-1").FigureIds;
        var spare = (await officer.Apply(new { type = "group.create", owner = "p1", unitDefId = "p1-unit-2" }, token))
            .Groups.Last().FigureIds[0];
        var table = await officer.Apply(new { type = "round.end" }, token);
        // 前两枚都挑左边，左边满两枚后第三枚只能去右边。
        while (table.Action.Choice is { } choice)
            table = await officer.Apply(new { type = "choice.resolve", choiceId = choice.Id,
                optionId = choice.Options!.OrderBy(option => option.Cell!.Value.X).First().Id, table.Seq, requestId = Guid.NewGuid() }, token);

        Assert.Equal("east-storage", table.Story!.MapStageId);
        Assert.Equal([true, true, false], guards.Select(id => Position(table, id).X <= 3).ToArray());
        Assert.True(Position(table, guards[2]).X >= 6);
        Assert.Equal((null, null), Position(table, spare));
        Assert.All(table.Figures.Where(figure => figure.Owner == "p2"), figure => Assert.Null(figure.X));
    }

    [Fact]
    public async Task SwitchKeepsOrMovesInstancesAndUndoRestoresTheWholeBatch()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var cancellation = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        using var imported = await StoryDataTests.Import(http, await StagedPackage(http));
        imported.EnsureSuccessStatusCode();
        var heroId = Guid.NewGuid().ToString();
        var roomId = await StoryEngineTests.Start(http, heroId, cancellation);
        await using var officer = new TableSession(app);
        var initial = await officer.Join(roomId, "守卫", "p1", cancellation);
        Assert.Equal("initial", initial.Story!.MapStageId);
        Assert.Equal(2, initial.Story.Script!.MapStages!.Length);
        var prepared = await officer.Apply(new { type = "story.trigger", eventId = "prepare" }, cancellation);
        Assert.Empty(prepared.Story!.ActiveRegions!);
        Assert.Empty(prepared.Story.DeployRegions!);
        await officer.Apply(new { type = "door.toggle", doorId = "hinge" }, cancellation);
        await officer.Apply(new { type = "group.create", unitDefId = "p1-unit-4", owner = "p1" }, cancellation);
        var group = await officer.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, cancellation);
        var wide = group.Figures.Single(figure => figure.W == 2).Id;
        var figures = group.Figures.Where(figure => figure.W == 1).Select(figure => figure.Id).ToArray();
        var wideMoved = await officer.Apply(new { type = "figure.move", figureId = wide, x = 6, y = 1, reason = "补记剧本布置" }, cancellation);
        Assert.EndsWith($"手动修正 {group.Figures.Single(figure => figure.Id == wide).Label}，理由：补记剧本布置",
            wideMoved.Log[^1].Text);
        Assert.Equal(wide, wideMoved.Log[^1].Movement!.FigureId);
        Assert.True(wideMoved.Log[^1].Movement!.Path[^1] is { X: 6, Y: 1 });
        await officer.Apply(new { type = "figure.adjust", figureId = wide, damage = 2 }, cancellation);
        await officer.Apply(new { type = "figure.move", figureId = figures[0], x = 1, y = 2, reason = "布置换图前棋子" }, cancellation);
        var before = await officer.Apply(new { type = "figure.move", figureId = figures[1], x = 11, y = 7, reason = "布置换图前棋子" }, cancellation);

        async Task Reject(string error, object op)
        {
            var failed = await officer.Do(op, cancellation);
            Assert.False(failed.Ok);
            Assert.Equal(error, failed.Error);
        }

        object Trigger(object mapMoves, string eventId = "reveal") => new { type = "story.trigger", eventId, mapMoves };

        await Reject("只有换图事件可指定落点", Trigger(new { seq = before.Seq }, "inspect"));
        await Reject("桌面已更新，请重新指定落点", Trigger(new { seq = before.Seq - 1 }));
        await Reject("找不到地图上的棋子", Trigger(new
        {
            seq = before.Seq,
            figures = new[] { new { figureId = figures[2], cell = new[] { 0, 0 } } }
        }));
        await Reject("同一标记物只能指定一次落点", Trigger(new
        {
            seq = before.Seq,
            tokens = Enumerable.Repeat(new { tokenId = before.Tokens[0].Id, cell = new[] { 0, 0 } }, 2).ToArray()
        }));
        await Reject("字段 cell 缺失或无效", Trigger(new
        {
            seq = before.Seq,
            figures = new[] { new { figureId = wide } }
        }));
        await Reject("落点被占", Trigger(new
        {
            seq = before.Seq,
            figures = new[]
            {
                new { figureId = wide, cell = (int[]?)[4, 3] },
                new { figureId = figures[0], cell = (int[]?)[5, 3] },
                new { figureId = figures[1], cell = (int[]?)null }
            }
        }));
        var moves = new[] { new { figureId = wide, cell = (int[]?)[4, 3] }, new { figureId = figures[1], cell = (int[]?)null } };
        await Reject("有棋子或标记物在新地图外，请指定位置或收起", Trigger(new { seq = before.Seq, figures = moves[1..] }));
        await Reject("有棋子或标记物在新地图外，请指定位置或收起", Trigger(new
        {
            seq = before.Seq,
            figures = moves,
            tokens = new[] { new { tokenId = before.Tokens[0].Id, cell = new[] { 7, 1 } } }
        }));

        var switched = await officer.Apply(Trigger(new
        {
            seq = before.Seq,
            figures = moves,
            tokens = new[]
            {
                new { tokenId = before.Tokens[0].Id, cell = (int[]?)null },
                new { tokenId = before.Tokens[1].Id, cell = (int[]?)[3, 2] }
            }
        }), cancellation);
        Assert.Equal(before.Seq + 1, switched.Seq);
        Assert.Equal("east-storage", switched.Story!.MapStageId);
        Assert.Equal("east-storage", switched.Map.Id);
        Assert.Equal(before.Round, switched.Round);
        Assert.Equal("landing", Assert.Single(switched.Story.ActiveRegions!));
        Assert.True(switched.Map.Edges.Single(edge => edge.Id == "v:6,4").Open);
        Assert.True(switched.Map.Edges.Single(edge => edge.Id == "v:4,3").Open);
        Assert.DoesNotContain(switched.Map.Edges, edge => edge.Id is "v:5,4" or "v:5,5");
        Assert.DoesNotContain(switched.Story.Doors, door => door.Id == "old-only");
        Assert.Equal(["reveal", "arrival"], switched.Story.Events.Skip(before.Story!.Events.Length).Select(item => item.Id));
        Assert.All(switched.Story.Events.Skip(before.Story.Events.Length), item => Assert.Equal(switched.Seq, item.Seq));
        Assert.Contains(switched.Log, entry => entry.Seq == switched.Seq && entry.Text == "切换到地图「东侧货仓」");

        var moved = switched.Figures.Single(figure => figure.Id == wide);
        Assert.Equal((4, 3, 2), (moved.X, moved.Y, moved.Damage));
        Assert.Equal((1, 2), Position(switched, figures[0]));
        Assert.Equal((null, null), Position(switched, figures[1]));
        Assert.DoesNotContain(switched.Tokens, token => token.Id == before.Tokens[0].Id);
        Assert.Contains(before.Tokens[1] with { X = 3, Y = 2 }, switched.Tokens);
        var placed = Assert.Single(switched.Tokens, token => token.X == 8 && token.Y == 0);
        Assert.Contains(switched.Log, entry => entry.Seq == switched.Seq && entry.Text.StartsWith($"放置{placed.Label}", StringComparison.Ordinal) && !entry.Text.Contains("列"));
        Assert.Equal(1, switched.Trackers.Single(tracker => tracker.Id == "threat").Value);

        await Reject("找不到门", new { type = "story.trigger", eventId = "inspect" });
        var undone = await officer.Apply(new { type = "undo" }, cancellation);
        Assert.Equal("initial", undone.Story!.MapStageId);
        Assert.Equal(before.Map.Id, undone.Map.Id);
        Assert.Equal(before.Map.Edges, undone.Map.Edges);
        Assert.Equal(before.Story.Doors.Select(door => door.Id), undone.Story.Doors.Select(door => door.Id));
        Assert.Equal(before.Story.ActiveRegions, undone.Story.ActiveRegions);
        Assert.Equal(before.Story.Events.Select(item => item.Id), undone.Story.Events.Select(item => item.Id));
        Assert.Equal(before.Figures.Select(figure => (figure.Id, figure.X, figure.Y, figure.Damage)),
            undone.Figures.Select(figure => (figure.Id, figure.X, figure.Y, figure.Damage)));
        Assert.Equal(before.Tokens, undone.Tokens);
        Assert.Equal(before.Trackers, undone.Trackers);
        Assert.All(undone.Log.Where(entry => entry.Seq == switched.Seq), entry => Assert.True(entry.Undone));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[0]")]
    [InlineData("[0,1,2]")]
    [InlineData("[0,1.5]")]
    [InlineData("[0,\"1\"]")]
    public async Task ImportRejectsInvalidOffsets(string offset)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StagedPackage(http);
        SetOffset(package, offset);
        using var response = await StoryDataTests.Import(http, package);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("map.switch.offset", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("terminal", true)]
    [InlineData("objective", true)]
    [InlineData("crate", false)]
    public async Task ImportChecksVoluntaryDropKind(string kind, bool allowed)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StagedPackage(http);
        package["tokens"]!.AsArray().Add(new JsonObject
        {
            ["id"] = "cargo", ["name"] = "货物", ["kind"] = kind, ["allowVoluntaryDrop"] = false
        });
        using var response = await StoryDataTests.Import(http, package);
        if (allowed)
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        else
            Assert.Contains("主动放下", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(45, true, false)]
    [InlineData(90, false, false)]
    [InlineData(-90, true, true)]
    public async Task ImportChecksRegionRotation(int angle, bool region, bool departing)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StagedPackage(http);
        SetOffset(package, "[6,0]");
        var action = SetOffsetRegion(package, "loading-area");
        action["offsetRotation"] = angle;
        if (!region)
            action.AsObject().Remove("offsetRegionId");
        if (departing)
            action["departingRegionId"] = "loading-area";
        using var response = await StoryDataTests.Import(http, package);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("map.switch.offsetRotation", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(90, "[6,-1]", 2, 4, 4)]
    [InlineData(-90, "[0,7]", 3, 2, 2)]
    public async Task SwitchRotatesCompleteFootprintAndTokensOnlyInRegion(int angle, string offset,
        int cartY, int tokenX, int tokenY)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var cancellation = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StagedPackage(http);
        SetOffset(package, offset);
        SetOffsetRegion(package, "loading-area")["offsetRotation"] = angle;
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"]!.AsArray().Last()!["cells"]!.AsArray().Add(JsonNode.Parse("[4,3]"));
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(cancellation));
        var roomId = await StoryEngineTests.Start(http, Guid.NewGuid().ToString(), cancellation);
        await using var officer = new TableSession(app);
        await officer.Join(roomId, "守卫", "p1", cancellation);
        var group = await officer.Apply(new { type = "group.create", unitDefId = "p1-unit-4", owner = "p1" }, cancellation);
        var figureId = Assert.Single(group.Figures, figure => figure.UnitDefId == "p1-unit-4").Id;
        var before = await officer.Apply(new { type = "figure.move", figureId, x = 3, y = 3, reason = "布置换图前棋子" }, cancellation);
        var switched = await officer.Apply(new { type = "story.trigger", eventId = "reveal" }, cancellation);
        var cart = Assert.Single(switched.Figures, figure => figure.Id == figureId);
        Assert.Equal((3, cartY), Position(switched, figureId));
        Assert.Equal((1, 2), (cart.W, cart.H));
        Assert.Contains(before.Tokens[0] with { X = tokenX, Y = tokenY }, switched.Tokens);
        Assert.Contains(before.Tokens[1], switched.Tokens);
        var undone = await officer.Apply(new { type = "undo" }, cancellation);
        var restored = Assert.Single(undone.Figures, figure => figure.Id == figureId);
        Assert.Equal((2, 1), (restored.W, restored.H));
        Assert.Equal(Position(before, figureId), Position(undone, figureId));
    }

    [Theory]
    [InlineData("missing-area", true, false)]
    [InlineData("loading-area", false, false)]
    [InlineData("loading-area", true, true)]
    public async Task ImportRejectsInvalidOffsetRegions(string regionId, bool hasOffset, bool reset)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StagedPackage(http);
        var transition = SetOffsetRegion(package, regionId);
        if (hasOffset)
            SetOffset(package, "[1,-1]");
        if (reset)
            transition["reset"] = true;
        using var response = await StoryDataTests.Import(http, package);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("map.switch.offsetRegionId", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task SwitchOffsetsDefaultLandingsAndHonorsExplicitMoves(bool overrideLanding, bool regionOnly)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var cancellation = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StagedPackage(http);
        SetOffset(package, "[1,-1]");
        if (regionOnly)
            SetOffsetRegion(package, "loading-area");
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        var roomId = await StoryEngineTests.Start(http, Guid.NewGuid().ToString(), cancellation);
        await using var officer = new TableSession(app);
        var initial = await officer.Join(roomId, "守卫", "p1", cancellation);
        var action = initial.Story!.Script!.Events.Single(item => item.Id == "reveal").Actions![0];
        Assert.Equal(new[] { 1, -1 }, action.Offset.EnumerateArray().Select(value => value.GetInt32()));
        Assert.Equal(regionOnly ? "loading-area" : null, action.OffsetRegionId);

        var group = await officer.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, cancellation);
        var figureId = group.Figures.First(figure => figure.UnitDefId == "p1-unit-1").Id;
        var before = await officer.Apply(new { type = "figure.move", figureId, x = 1, y = 3, reason = "补记剧本布置" }, cancellation);
        string? wideId = null;
        if (regionOnly)
        {
            var groupWithWideFigure = await officer.Apply(new { type = "group.create", unitDefId = "p1-unit-4", owner = "p1" }, cancellation);
            wideId = Assert.Single(groupWithWideFigure.Figures, figure => figure.UnitDefId == "p1-unit-4").Id;
            before = await officer.Apply(new { type = "figure.move", figureId = wideId, x = 3, y = 3, reason = "布置换图前棋子" }, cancellation);
        }
        var switched = await officer.Apply(overrideLanding ? new
        {
            type = "story.trigger",
            eventId = "reveal",
            mapMoves = new
            {
                seq = before.Seq,
                figures = new[] { new { figureId, cell = new[] { 0, 1 } } },
                tokens = new[] { new { tokenId = before.Tokens[0].Id, cell = (int[]?)null } }
            }
        } : (object)new { type = "story.trigger", eventId = "reveal" }, cancellation);

        Assert.Equal(overrideLanding ? (0, 1) : (2, 2), Position(switched, figureId));
        if (wideId is not null)
            Assert.Equal((3, 3), Position(switched, wideId));
        if (overrideLanding)
            Assert.DoesNotContain(switched.Tokens, token => token.Id == before.Tokens[0].Id);
        else
            Assert.Contains(before.Tokens[0] with { X = 6, Y = 1 }, switched.Tokens);
        Assert.Contains(regionOnly ? before.Tokens[1] : before.Tokens[1] with { X = 8, Y = 5 }, switched.Tokens);
        Assert.Contains(switched.Tokens, token => token.X == 8 && token.Y == 0);
        Assert.Contains(switched.Log, entry => entry.Seq == switched.Seq && entry.Text == "切换到地图「东侧货仓」");

        var undone = await officer.Apply(new { type = "undo" }, cancellation);
        Assert.Equal("initial", undone.Story?.MapStageId);
        Assert.Equal(Position(before, figureId), Position(undone, figureId));
        Assert.Equal(before.Tokens, undone.Tokens);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SwitchStowsSourceRegionTokensAndHonorsExplicitMoves(bool explicitMove)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var cancellation = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StagedPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"loading-area","name":"装货区","cells":[[5,2]]}
            """));
        script["events"]![2]!["actions"]![0]!["stowTokensInRegionId"] = "loading-area";
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        var roomId = await StoryEngineTests.Start(http, Guid.NewGuid().ToString(), cancellation);
        await using var officer = new TableSession(app);
        var before = await officer.Join(roomId, "守卫", "p1", cancellation);
        var crate = Assert.Single(before.Tokens, token => token.X == 5 && token.Y == 2);
        var switched = await officer.Apply(explicitMove ? new
        {
            type = "story.trigger",
            eventId = "reveal",
            mapMoves = new { seq = before.Seq, tokens = new[] { new { tokenId = crate.Id, cell = new[] { 3, 2 } } } }
        } : (object)new { type = "story.trigger", eventId = "reveal" }, cancellation);

        Assert.Equal("east-storage", switched.Story?.MapStageId);
        Assert.DoesNotContain(switched.Story!.Events, item => item.Id == "wrong-removal");
        if (explicitMove)
            Assert.Contains(crate with { X = 3, Y = 2 }, switched.Tokens);
        else
            Assert.DoesNotContain(switched.Tokens, token => token.Id == crate.Id);
        Assert.All(before.Tokens.Where(token => token.Id != crate.Id), token => Assert.Contains(token, switched.Tokens));

        var undone = await officer.Apply(new { type = "undo" }, cancellation);
        Assert.Equal(before.Tokens, undone.Tokens);
    }

    [Fact]
    public async Task AutomaticSwitchStowsLooseTokensAndKeepsTokensCarriedByFigures()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var cancellation = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StagedPackage(http);
        var scenario = package["scenarios"]![0]!;
        package["tokens"]![1]!["kind"] = "objective";
        scenario["tokens"]![0]!["defId"] = "beacon";
        var loose = scenario["tokens"]![0]!.DeepClone();
        loose["ref"] = "loose-marker";
        scenario["tokens"]!.AsArray().Add(loose);
        var script = scenario["script"]!;
        script["regions"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"loading-area","name":"装货区","cells":[[5,2]]}
            """));
        script["setup"] = JsonNode.Parse("""
            {"groups":[{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[5,2],[4,4],[4,5]]}],
             "actions":[{"type":"token.carry","ref":"crate","groupRef":"guard","index":1}]}
            """);
        var reveal = script["events"]![2]!.AsObject();
        reveal.Remove("mode");
        reveal["when"] = JsonNode.Parse("""{"type":"event","eventId":"prepare"}""");
        reveal["actions"]![0]!["stowTokensInRegionId"] = "loading-area";
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(cancellation));

        var roomId = await StoryEngineTests.Start(http, Guid.NewGuid().ToString(), cancellation);
        await using var officer = new TableSession(app);
        var before = await officer.Join(roomId, "守卫", "p1", cancellation);
        var carried = Assert.Single(before.Tokens, token => token.CarrierFigureId is not null);
        var marker = Assert.Single(before.Tokens, token => token.Id != carried.Id && token.X == 5 && token.Y == 2);
        var switched = await officer.Apply(new { type = "story.trigger", eventId = "prepare" }, cancellation);
        Assert.Equal("east-storage", switched.Story?.MapStageId);
        Assert.Contains(carried, switched.Tokens);
        Assert.DoesNotContain(switched.Tokens, token => token.Id == marker.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SwitchUsesScriptTokenLandingsAndMovesFiguresOffNewBlockingTerrain(bool manualOverride)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var cancellation = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StagedPackage(http);
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"]!.AsArray().Add(JsonNode.Parse("""
            {"defId":"crate","x":7,"y":1,"ref":"spare-crate"}
            """));
        var script = scenario["script"]!;
        script["setup"] = JsonNode.Parse("""
            {"groups":[{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[7,2],[8,2],[3,4]]}]}
            """);
        script["mapStages"]![0]!["map"]!["terrain"]![2] = ".......#.";
        var reveal = script["events"]![2]!.AsObject();
        if (!manualOverride)
        {
            reveal.Remove("mode");
            reveal["when"] = JsonNode.Parse("""{"type":"event","eventId":"prepare"}""");
        }
        var transition = reveal["actions"]![0]!;
        transition["tokenLandings"] = JsonNode.Parse("""{"crate":[4,2],"east-crate":[4,1]}""");
        transition["nearestLanding"] = true;
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(cancellation));

        var roomId = await StoryEngineTests.Start(http, Guid.NewGuid().ToString(), cancellation);
        await using var officer = new TableSession(app);
        var before = await officer.Join(roomId, "守卫", "p1", cancellation);
        var crate = Assert.Single(before.Tokens, token => token.X == 5 && token.Y == 2);
        var spare = Assert.Single(before.Tokens, token => token.X == 7 && token.Y == 1);
        var guard = Assert.Single(before.Figures, figure => figure.X == 7 && figure.Y == 2);
        if (manualOverride)
        {
            var preview = Assert.Single(before.Story!.Pending!, item => item.Id == "reveal");
            Assert.Equal(new Cell(4, 2), Assert.Single(preview.TokenLandings!.Where(item => item.Key == crate.Id)).Value);
            Assert.Single(preview.TokenLandings!);
            Assert.Null(Assert.Single(before.Story.Pending!, item => item.Id == "prepare").TokenLandings);
            await using var viewer = new TableSession(app);
            var viewerBefore = await viewer.Connect(roomId, "访客", cancellation);
            Assert.Null(viewerBefore.Story!.Pending);
        }
        else
        {
            Assert.DoesNotContain(before.Story!.Pending!, item => item.Id == "reveal");
        }
        var switched = await officer.Apply(manualOverride ? new
        {
            type = "story.trigger",
            eventId = "reveal",
            mapMoves = new { seq = before.Seq, tokens = new[] { new { tokenId = crate.Id, cell = new[] { 3, 2 } } } }
        } : (object)new { type = "story.trigger", eventId = "prepare" }, cancellation);

        Assert.Equal("east-storage", switched.Story?.MapStageId);
        Assert.Contains(crate with { X = manualOverride ? 3 : 4 }, switched.Tokens);
        Assert.Contains(spare with { X = 6, Y = 0 }, switched.Tokens);
        Assert.Equal((6, 1), Position(switched, guard.Id));
        Assert.Contains(switched.Tokens, token => token.X == 8 && token.Y == 0);
        Assert.DoesNotContain(switched.Tokens, token => token.X == 4 && token.Y == 1);
        var undone = await officer.Apply(new { type = "undo" }, cancellation);
        Assert.Equal("initial", undone.Story?.MapStageId);
        Assert.Equal(before.Tokens, undone.Tokens);
        Assert.Equal((7, 2), Position(undone, guard.Id));
    }

    [Theory]
    [InlineData("""{"unknown":[4,2]}""")]
    [InlineData("""{"crate":[7,1]}""")]
    [InlineData("""{"crate":[4]}""")]
    public async Task ImportRejectsInvalidScriptTokenLandings(string landings)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StagedPackage(http);
        package["scenarios"]![0]!["script"]!["events"]![2]!["actions"]![0]!["tokenLandings"] = JsonNode.Parse(landings);
        using var response = await StoryDataTests.Import(http, package);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("map.switch.tokenLandings", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ImportRejectsStowingTokensFromRegionAbsentInSourceStages()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StagedPackage(http);
        var transition = package["scenarios"]![0]!["script"]!["events"]![2]!["actions"]![0]!;
        transition["stowTokensInRegionId"] = "landing";

        using var response = await StoryDataTests.Import(http, package);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("map.switch.stowTokensInRegionId", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("[2,0]", 5)]
    [InlineData("[1,-1]", 6)]
    [InlineData("[2147483647,0]", 5)]
    public async Task InvalidOffsetLandingRollsBackTheWholeSwitch(string offset, int tokenX)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var cancellation = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StagedPackage(http);
        SetOffset(package, offset);
        package["scenarios"]![0]!["tokens"]![0]!["x"] = tokenX;
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        var roomId = await StoryEngineTests.Start(http, Guid.NewGuid().ToString(), cancellation);
        await using var officer = new TableSession(app);
        await officer.Join(roomId, "守卫", "p1", cancellation);
        var group = await officer.Apply(new { type = "group.create", unitDefId = "p1-unit-4", owner = "p1" }, cancellation);
        var figureId = Assert.Single(group.Figures, figure => figure.UnitDefId == "p1-unit-4").Id;
        var before = await officer.Apply(new { type = "figure.move", figureId, x = 3, y = 3, reason = "补记剧本布置" }, cancellation);

        var failed = await officer.Do(new { type = "story.trigger", eventId = "reveal" }, cancellation);
        Assert.False(failed.Ok);
        Assert.Equal("有棋子或标记物在新地图外，请指定位置或收起", failed.Error);
        await using var rejoined = new TableSession(app, officer.PlayerId);
        var after = await rejoined.Connect(roomId, "守卫", cancellation);
        Assert.Equal(before.Seq, after.Seq);
        Assert.Equal("initial", after.Story?.MapStageId);
        Assert.Equal(before.Map.Id, after.Map.Id);
        Assert.Equal(Position(before, figureId), Position(after, figureId));
        Assert.Equal(before.Tokens, after.Tokens);
        // 重连会重新创建路径数组，按实际下发的字段比较。
        Assert.Equal(JsonSerializer.Serialize(before.Log, Database.Json), JsonSerializer.Serialize(after.Log, Database.Json));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StageSwitchHonorsMassiveInteriorPermission(bool allowed)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StagedPackage(http);
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p1-unit-1")!;
        unit["figures"] = 1;
        unit["massive"] = true;
        var script = package["scenarios"]![0]!["script"]!;
        var group = script["setup"]!["groups"]![0]!;
        group["reserve"] = false;
        group["cells"] = JsonNode.Parse("[[5,4]]");
        group["stats"] = new JsonObject { ["allowMassiveInterior"] = allowed };
        script["mapStages"]![0]!["map"]!["interiorCells"] = JsonNode.Parse("[[5,4]]");
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        var room = await StoryEngineTests.Start(http, Guid.NewGuid().ToString(), token);
        await using var officer = new TableSession(app);
        var before = await officer.Join(room, "守卫", "p1", token);
        var figure = Assert.Single(before.Figures, f => f.UnitDefId == "p1-unit-1");
        Assert.Equal((5, 4), Position(before, figure.Id));
        var reveal = new { type = "story.trigger", eventId = "reveal" };
        if (!allowed)
        {
            Assert.False((await officer.Do(reveal, token)).Ok);
            return;
        }
        var after = await officer.Apply(reveal, token);
        Assert.Equal("east-storage", after.Story?.MapStageId);
        Assert.Equal((5, 4), Position(after, figure.Id));
    }

    [Fact]
    public async Task SwitchUsesNearestLandingAndAdjustsDepartingFactionBeforeMoving()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var cancellation = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StagedPackage(http);
        package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!["faction"] = "watch";
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"]!.AsArray().Add(JsonNode.Parse("""{"id":"departing","name":"離場區","cells":[[1,3]]}"""));
        var transition = (JsonObject)script["events"]!.AsArray().Single(item => (string?)item!["id"] == "reveal")!["actions"]![0]!;
        transition["offset"] = JsonNode.Parse("[8,0]");
        transition["departingRegionId"] = "departing";
        transition["factionAdjustments"] = JsonNode.Parse("""{"watch":{"damage":1,"strain":0}}""");
        transition["nearestLanding"] = true;
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(cancellation));

        var roomId = await StoryEngineTests.Start(http, Guid.NewGuid().ToString(), cancellation);
        await using var officer = new TableSession(app);
        var before = await officer.Join(roomId, "守衛", "p1", cancellation);
        var group = await officer.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, cancellation);
        var figureId = group.Figures.First(figure => figure.UnitDefId == "p1-unit-1").Id;
        before = await officer.Apply(new { type = "figure.move", figureId, x = 1, y = 3, reason = "补记剧本布置" }, cancellation);

        var switched = await officer.Apply(new { type = "story.trigger", eventId = "reveal" }, cancellation);

        Assert.Equal("east-storage", switched.Story!.MapStageId);
        Assert.Equal((8, 4), Position(switched, figureId));
        Assert.Equal(1, switched.Figures.Single(figure => figure.Id == figureId).Damage);
        Assert.Contains(switched.Tokens, token => token.X == 8 && token.Y == 0);
        var undone = await officer.Apply(new { type = "undo" }, cancellation);
        Assert.Equal("initial", undone.Story!.MapStageId);
        Assert.Equal((1, 3), Position(undone, figureId));
        Assert.Equal(0, undone.Figures.Single(figure => figure.Id == figureId).Damage);
    }

    [Fact]
    public async Task DepartingFiguresUseControllerAdjustmentsAndLandEntirelyInTargetRegion()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var cancellation = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StagedPackage(http);
        var units = package["units"]!.AsArray();
        units.Single(unit => (string?)unit!["id"] == "p1-unit-4")!["faction"] = "crew";
        units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!["figures"] = 1;
        var escort = units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
        escort["faction"] = "crew";
        escort["figures"] = 1;
        escort["health"] = 9;

        var script = package["scenarios"]![0]!["script"]!;
        script["setup"] = JsonNode.Parse("""
            {"groups":[
                {"ref":"cart","unitDefId":"p1-unit-4","seat":"p1","cells":[[3,0]]},
                {"ref":"escort","unitDefId":"p2-unit-1","seat":"p2","cells":[[7,0]]},
                {"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[2,2]]}
            ]}
            """);
        script["regions"]!.AsArray().Add(JsonNode.Parse("""{"id":"rear","name":"后段","cells":[[4,0],[7,0]]}"""));
        script["regions"]!.AsArray().Add(JsonNode.Parse("""{"id":"retained","name":"保留段","cells":[[2,2]]}"""));
        script["mapStages"]![0]!["regions"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"next-rear","name":"新后段","cells":[[3,1],[2,3],[3,3],[4,3],[7,3]]}
            """));
        script["events"]![2]!["actions"]![0] = JsonNode.Parse("""
            {"type":"map.switch","stageId":"east-storage","offset":[0,1],"offsetRegionId":"retained",
             "departingRegionId":"rear","departingLandingRegionId":"next-rear","nearestLanding":true,
             "ownerAdjustments":{"p1":{"damage":2,"strain":0},"p2":{"damage":0,"strain":4}}}
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(cancellation));

        var roomId = await StoryEngineTests.Start(http, Guid.NewGuid().ToString(), cancellation);
        await using var officer = new TableSession(app);
        var before = await officer.Join(roomId, "守卫", "p1", cancellation);
        var cart = Assert.Single(before.Figures, figure => figure.UnitDefId == "p1-unit-4");
        var escortId = Assert.Single(before.Figures, figure => figure.UnitDefId == "p2-unit-1").Id;
        var guardId = Assert.Single(before.Figures, figure => figure.UnitDefId == "p1-unit-1").Id;

        var switched = await officer.Apply(new { type = "story.trigger", eventId = "reveal" }, cancellation);

        Assert.Equal("east-storage", switched.Story!.MapStageId);
        Assert.Equal((2, 3), Position(switched, guardId));
        Assert.Equal((3, 3), Position(switched, cart.Id));
        Assert.Equal((7, 3), Position(switched, escortId));
        Assert.Equal(0, switched.Figures.Single(figure => figure.Id == guardId).Damage);
        Assert.Equal(2, switched.Figures.Single(figure => figure.Id == cart.Id).Damage);
        // 非英雄没有耐力，四点疲劳都转为伤害。
        Assert.Equal(4, switched.Figures.Single(figure => figure.Id == escortId).Damage);

        var undone = await officer.Apply(new { type = "undo" }, cancellation);
        Assert.Equal(before.Story!.MapStageId, undone.Story!.MapStageId);
        Assert.Equal((3, 0), Position(undone, cart.Id));
        Assert.All(undone.Figures, figure => Assert.Equal(0, figure.Damage));
    }

    [Fact]
    public async Task SwitchFindsDistinctNearestLandingsAroundAStationaryFootprint()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var cancellation = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StagedPackage(http);
        package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!["figures"] = 2;
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"]![0]!["x"] = 8;
        scenario["tokens"]![0]!["y"] = 1;
        var script = scenario["script"]!;
        script["setup"] = JsonNode.Parse("""
            {"groups":[
                {"ref":"patrol","unitDefId":"p1-unit-1","seat":"p1","cells":[[10,0],[10,1]]},
                {"ref":"cart","unitDefId":"p1-unit-4","seat":"p1","cells":[[7,0]]}
            ]}
            """);
        script["events"]![2]!["actions"]![0]!["nearestLanding"] = true;
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(cancellation));

        var roomId = await StoryEngineTests.Start(http, Guid.NewGuid().ToString(), cancellation);
        await using var officer = new TableSession(app);
        var before = await officer.Join(roomId, "守卫", "p1", cancellation);
        var first = Assert.Single(before.Figures, figure => figure.X == 10 && figure.Y == 0);
        var second = Assert.Single(before.Figures, figure => figure.X == 10 && figure.Y == 1);
        var stationary = Assert.Single(before.Figures, figure => figure.UnitDefId == "p1-unit-4");

        var switched = await officer.Apply(new { type = "story.trigger", eventId = "reveal" }, cancellation);

        Assert.Equal((7, 0), Position(switched, stationary.Id));
        Assert.Equal((8, 1), Position(switched, first.Id));
        Assert.Equal((8, 2), Position(switched, second.Id));
        Assert.Contains(switched.Tokens, token => token.X == 8 && token.Y == 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestoresDoorsInPlaceAndOnStageSwitchWithoutLosingSurvivingDamage(bool automatic)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StagedPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        var stage = script["mapStages"]![0]!;
        foreach (var doors in new[] { script["doors"]!, stage["doors"]! })
            foreach (var door in doors.AsArray().Take(2))
                door!["attackable"] = JsonNode.Parse("""{"health":8}""");
        stage["doors"]![0]!["attackable"]!["health"] = 10;
        stage["doors"]![0]!["locked"] = true;
        script["events"] = JsonNode.Parse("""
            [
              {"id":"restore","name":"恢复东门","mode":"manual","when":{"type":"manual"},"hint":{"text":"恢复东门"},
                "actions":[{"type":"door.restore","doorId":"removed-door"}]},
              {"id":"close","name":"关门","mode":"manual","when":{"type":"manual"},"hint":{"text":"关闭全部门"},
                "actions":[{"type":"door.restore","state":"closed"}]},
              {"id":"switch","name":"移到东侧","mode":"manual","when":{"type":"manual"},"hint":{"text":"移到东侧"},
                "actions":[{"type":"map.switch","stageId":"east-storage","restoreDoors":true}]}
            ]
            """);
        if (automatic)
        {
            var transition = script["events"]![2]!;
            transition["mode"] = "auto";
            transition["when"] = JsonNode.Parse("""{"type":"round","round":1,"timing":"statusStart"}""");
        }
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync());
        var room = await StoryEngineTests.Start(http, Guid.NewGuid().ToString(), token);
        await using var officer = new TableSession(app);
        await officer.Join(room, "守卫", "p1", token);

        await officer.Apply(new { type = "object.adjust", target = new { kind = "door", id = "hinge" }, damage = 3 }, token);
        await officer.Apply(new { type = "door.toggle", doorId = "hinge" }, token);
        var destroy = new { type = "door.destroy", target = new { kind = "door", id = "removed-door" } };
        await officer.Apply(destroy, token);
        var restored = await officer.Apply(new { type = "story.trigger", eventId = "restore" }, token);
        Assert.True(restored.Map.Edges.Single(edge => edge.Id == "v:6,4").Open);
        Assert.Equal(3, restored.Story!.Doors.Single(door => door.Id == "hinge").Damage);
        Assert.Equal(0, restored.Story.Doors.Single(door => door.Id == "removed-door").Damage);
        Assert.Equal(2, restored.Map.Edges.Count(edge => edge.Id is "v:5,4" or "v:5,5"));

        var closed = await officer.Apply(new { type = "story.trigger", eventId = "close" }, token);
        Assert.False(closed.Map.Edges.Single(edge => edge.Id == "v:6,4").Open);
        Assert.Equal(3, closed.Story!.Doors.Single(door => door.Id == "hinge").Damage);
        await officer.Apply(destroy, token);
        var switched = automatic
            ? await officer.Apply(new { type = "round.end" }, token)
            : await officer.Apply(new { type = "story.trigger", eventId = "switch" }, token);
        var hinge = switched.Story!.Doors.Single(door => door.Id == "hinge");
        Assert.Equal(3, hinge.Damage);
        Assert.Equal(10, hinge.Health);
        Assert.True(hinge.Locked);
        Assert.Equal(0, switched.Story.Doors.Single(door => door.Id == "removed-door").Damage);

        var undone = await officer.Apply(new { type = "undo" }, token);
        Assert.Equal("initial", undone.Story!.MapStageId);
        Assert.DoesNotContain(undone.Map.Edges, edge => edge.Id is "v:5,4" or "v:5,5");
        Assert.Equal(3, undone.Story.Doors.Single(door => door.Id == "hinge").Damage);
    }

    [Fact]
    public async Task HeroSpendsStrainToPlaceAndReclaimADoorOncePerActivation()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StagedPackage(http);
        package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-3")!["strain"] = 1;
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["trackers"] = JsonNode.Parse("""
            [{"id":"door-supply","name":"备用门","owner":"p2","value":0}]
            """);
        script["doorPlacement"] = JsonNode.Parse("""
            {"afterEventId":"claim-door","reserveTrackerId":"door-supply","edgeCount":2,
             "strainCost":1,"health":{"trackerId":"threat-level","multiplier":1},"block":1}
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"claim-door","name":"领取仓门","mode":"manual","when":{"type":"manual"},
              "hint":{"text":"领走仓门"},"actions":[
                {"type":"door.set","doorId":"removed-door","state":"removed"},
                {"type":"tracker.adjust","id":"door-supply","delta":1},
                {"type":"deploy.openWindow"}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        await guard.Join(room, "守卫", "p1", token);
        var heroes = initial.Figures.Where(figure => figure.Owner == "p2").ToArray();
        var actor = heroes[0];
        var place = new { type = "story.doorPlacement", edgeId = "v:5,4" };
        var active = await hero.Apply(new { type = "activation.start", groupId = actor.GroupId }, token);
        Assert.Null(active.Story!.DoorPlacement);
        Assert.NotNull((await hero.Do(place, token)).Error);

        var enabled = await guard.Apply(new { type = "story.trigger", eventId = "claim-door" }, token);
        Assert.Null(enabled.Story!.DoorPlacement);
        var waiting = await hero.View(view => view.Seq == enabled.Seq, token);
        Assert.Equal("p1", waiting.Action.DeploymentWindowSeat);
        Assert.Null(waiting.Story!.DoorPlacement);
        Assert.Empty(waiting.Action.Available);
        Assert.NotNull((await hero.Do(place, token)).Error);

        var closed = await guard.Apply(new { type = "status.deployDone" }, token);
        Assert.Null(closed.Story!.DoorPlacement);
        var heroView = await hero.View(view => view.Seq == closed.Seq, token);
        Assert.Equal(actor.Strain, heroView.Figures.Single(figure => figure.Id == actor.Id).Strain);
        Assert.Equal(1, heroView.Trackers.Single(tracker => tracker.Id == "door-supply").Value);
        Assert.Contains(place.edgeId, heroView.Story!.DoorPlacement!.EdgeIds);
        Assert.DoesNotContain("v:6,4", heroView.Story.DoorPlacement.EdgeIds);
        Assert.NotNull((await guard.Do(place, token)).Error);
        Assert.NotNull((await hero.Do(new { type = "story.doorPlacement", edgeId = "v:6,4" }, token)).Error);

        var placed = await hero.Apply(place, token);
        var door = Assert.Single(placed.Story!.Doors, door => door.Id != "removed-door"
            && door.EdgeIds.Contains(place.edgeId));
        Assert.Equal(new[] { "v:5,4", "v:5,5" }, door.EdgeIds);
        Assert.True(door.Locked);
        Assert.Equal(placed.Trackers.Single(tracker => tracker.Id == "threat-level").Value, door.Health);
        Assert.Equal(actor.Strain + 1, placed.Figures.Single(figure => figure.Id == actor.Id).Strain);
        Assert.Equal(active.Action.ActionsLeft, placed.Action.ActionsLeft);
        Assert.Equal(0, placed.Trackers.Single(tracker => tracker.Id == "door-supply").Value);
        Assert.Null(placed.Story.DoorPlacement);
        Assert.NotNull((await hero.Do(new { type = "story.doorPlacement", doorId = door.Id }, token)).Error);

        var undone = await hero.Apply(new { type = "undo" }, token);
        Assert.Contains(place.edgeId, undone.Story!.DoorPlacement!.EdgeIds);
        Assert.DoesNotContain(undone.Map.Edges, edge => door.EdgeIds.Contains(edge.Id));
        Assert.Equal(actor.Strain, undone.Figures.Single(figure => figure.Id == actor.Id).Strain);
        placed = await hero.Apply(place, token);
        door = Assert.Single(placed.Story!.Doors, door => door.Id != "removed-door"
            && door.EdgeIds.Contains(place.edgeId));

        await hero.Apply(new { type = "activation.end" }, token);
        await guard.Apply(new { type = "activation.passTurn", seat = "p2", reason = "运输队继续" }, token);
        var next = await hero.Apply(new { type = "activation.start", groupId = heroes[1].GroupId }, token);
        Assert.Equal(door.Id, Assert.Single(next.Story!.DoorPlacement!.DoorIds));
        Assert.Empty(next.Story.DoorPlacement.EdgeIds);

        var tired = await hero.Apply(new { type = "figure.strain", figureId = heroes[1].Id, amount = 1, mode = "pay" }, token);
        Assert.Null(tired.Story!.DoorPlacement);
        Assert.NotNull((await hero.Do(new { type = "story.doorPlacement", doorId = door.Id }, token)).Error);
        await hero.Apply(new { type = "undo" }, token);

        var opened = await hero.Apply(new { type = "story.doorPlacement", doorId = door.Id }, token);
        Assert.DoesNotContain(opened.Map.Edges, edge => door.EdgeIds.Contains(edge.Id));
        Assert.DoesNotContain(opened.Story!.Doors, item => item.Id == door.Id);
        Assert.Equal(1, opened.Trackers.Single(tracker => tracker.Id == "door-supply").Value);
        Assert.Equal(heroes[1].Strain + 1, opened.Figures.Single(figure => figure.Id == heroes[1].Id).Strain);
    }

    [Fact]
    public async Task StoryActionRemovesAndRestoresNonDoorMapEdges()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var cancellation = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StagedPackage(http);
        var edge = new JsonObject { ["id"] = "v:2,2", ["kind"] = "wall" };
        package["maps"]![0]!["edges"]!.AsArray().Add(edge);
        var events = package["scenarios"]![0]!["script"]!["events"]!.AsArray();
        events.Add(JsonNode.Parse("""
            {"id":"remove-wall","name":"移除墙边","mode":"manual","when":{"type":"manual"},
              "hint":{"text":"移除墙边"},"actions":[{"type":"map.edge.set","edgeId":"v:2,2","state":"removed"}]}
            """));
        events.Add(JsonNode.Parse("""
            {"id":"restore-wall","name":"恢复墙边","mode":"manual","when":{"type":"manual"},
              "hint":{"text":"恢复墙边"},"actions":[{"type":"map.edge.set","edgeId":"v:2,2","state":"present"}]}
            """));

        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync());
        var room = await StoryEngineTests.Start(http, Guid.NewGuid().ToString(), cancellation);
        await using var officer = new TableSession(app);
        var initial = await officer.Join(room, "守卫", "p1", cancellation);
        Assert.Contains(initial.Map.Edges, current => current.Id == "v:2,2");

        var removed = await officer.Apply(new { type = "story.trigger", eventId = "remove-wall" }, cancellation);
        Assert.DoesNotContain(removed.Map.Edges, current => current.Id == "v:2,2");

        var restored = await officer.Apply(new { type = "story.trigger", eventId = "restore-wall" }, cancellation);
        Assert.Equal("wall", restored.Map.Edges.Single(current => current.Id == "v:2,2").Kind);

        var undone = await officer.Apply(new { type = "undo" }, cancellation);
        Assert.DoesNotContain(undone.Map.Edges, current => current.Id == "v:2,2");
    }

    [Fact]
    public async Task OffsetClearChecksRotatedFootprintsWithoutMovingStraddlingFigures()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var json = await StagedPackage(http);
        SetOffsetRegion(json, "loading-area")["offsetRotation"] = 90;
        SetOffset(json, "[6,0]");
        var script = json["scenarios"]![0]!["script"]!;
        script["regions"]!.AsArray().Last()!["cells"] = JsonNode.Parse("[[1,3],[2,3],[3,2]]");
        var condition = new StoryCondition("offsetClear") { EventId = "reveal" };
        script["events"]![0]!["when"] = JsonSerializer.SerializeToNode(condition, Database.Json);
        using var imported = await StoryDataTests.Import(http, json);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync());

        var package = json.Deserialize<PackageDef>(Database.Json)!;
        var scenario = package.Scenarios[0];
        var map = package.Maps.Single(item => item.Id == scenario.MapId);
        var board = new BoardState(map, 1, "p1")
        {
            Story = new("depot", "crate-run", 1),
            Figures =
            [
                new("cart", "cart", "p1", "p1-unit-1", "货车", 1, 3, 2, 1, 0, 0, [], [], false),
                new("guard", "guard", "p2", "p2-unit-1", "守卫", 3, 2, 2, 1, 0, 0, [], [], false)
            ]
        };
        var room = new RoomState("room", "code", "补给点", "campaign", package, scenario.Id,
            DateTimeOffset.UtcNow, [], board);
        // 旋转后第二格为 (3,2)，与跨界而留在原处的守卫重叠。
        Assert.False(StoryEngine.MatchesBoard(room, board, condition));
        Assert.Equal(StoryMapStage.Initial, board.Story.MapStageId);
        Assert.Equal(1, board.Figures[0].X);
        board.Figures[1] = board.Figures[1] with { X = 4 };
        Assert.True(StoryEngine.MatchesBoard(room, board, condition));
        board.Story.MapStageId = "east-storage";
        Assert.False(StoryEngine.MatchesBoard(room, board, condition));
    }

    [Fact]
    public async Task OffsetClearRequiresARegionShift()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var json = await StagedPackage(http);
        json["scenarios"]![0]!["script"]!["events"]![0]!["when"] =
            JsonNode.Parse("""{"type":"offsetClear","eventId":"reveal"}""");
        using var imported = await StoryDataTests.Import(http, json);
        Assert.Equal(HttpStatusCode.BadRequest, imported.StatusCode);
    }

    private static void SetOffset(JsonObject package, string offset) =>
        package["scenarios"]![0]!["script"]!["events"]![2]!["actions"]![0]!["offset"] = JsonNode.Parse(offset);

    private static JsonNode SetOffsetRegion(JsonObject package, string regionId)
    {
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"loading-area","name":"装货区","cells":[[1,3],[3,3],[5,2]]}
            """));
        var transition = script["events"]![2]!["actions"]![0]!;
        transition["offsetRegionId"] = regionId;
        return transition;
    }

    [Fact]
    public async Task HeroOnlyReceivesTheRevealedStageAndReconnectAndRestartKeepIt()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var cancellation = timeout.Token;
        await using var storage = new TactableApp();
        var officerId = Guid.NewGuid().ToString();
        var heroId = Guid.NewGuid().ToString();
        string roomId;
        long stageSeq;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            using var imported = await StoryDataTests.Import(http, await StagedPackage(http));
            imported.EnsureSuccessStatusCode();
            roomId = await StoryEngineTests.Start(http, heroId, cancellation);

            await using var hero = TableClient.ConnectTo(app);
            var pushes = Channel.CreateUnbounded<JsonElement>();
            hero.On<JsonElement>("View", view => pushes.Writer.TryWrite(view));
            await hero.StartAsync(cancellation);
            var initial = await hero.InvokeAsync<JsonElement>("JoinRoom", roomId, heroId, "运输队", cancellation);
            AssertPrivate(initial);
            var startingRegion = Assert.Single(initial.GetProperty("story").GetProperty("deployRegions").EnumerateArray());
            Assert.Equal("depot", startingRegion.GetProperty("id").GetString());
            Assert.DoesNotContain("PrivateRegion", initial.GetRawText());
            Assert.DoesNotContain("east-storage", initial.GetRawText());

            await using var officer = new TableSession(app, officerId);
            var p1 = await officer.Join(roomId, "守卫", "p1", cancellation);
            Assert.Equal("east-storage", p1.Story?.Script?.MapStages?[0].Id);
            Assert.Equal("depot", Assert.Single(p1.Story!.DeployRegions!).Id);
            Assert.Contains(p1.Story.Script!.Regions!, region => region.Name == "PrivateRegion");
            Assert.Contains(p1.Story.Pending!, item => item.Hint.Text == "PrivateLandingHint");
            var denied = await hero.InvokeAsync<JsonElement>("Do", new { type = "story.trigger", eventId = "reveal" }, cancellation);
            var missing = await hero.InvokeAsync<JsonElement>("Do", new { type = "story.trigger", eventId = "missing" }, cancellation);
            Assert.Equal(missing.GetRawText(), denied.GetRawText());

            var switched = await officer.Apply(new { type = "story.trigger", eventId = "reveal" }, cancellation);
            stageSeq = switched.Seq;
            var landing = Assert.Single(switched.Story!.DeployRegions!, region => region.Id == "landing");
            Assert.Equal("卸货点", landing.NameZh);
            Assert.Equal([4, 3], Assert.Single(landing.Cells));
            Assert.All(p1.Tokens, token => Assert.Contains(token, switched.Tokens));
            while (true)
            {
                var view = await pushes.Reader.ReadAsync(cancellation);
                AssertPrivate(view);
                if (view.GetProperty("seq").GetInt64() == stageSeq)
                {
                    var zones = view.GetProperty("story").GetProperty("deployRegions");
                    Assert.Equal(["depot", "landing"], zones.EnumerateArray().Select(zone => zone.GetProperty("id").GetString()));
                    var heroLanding = zones[1];
                    Assert.Equal("卸货点", heroLanding.GetProperty("nameZh").GetString());
                    Assert.Equal([4, 3], heroLanding.GetProperty("cells")[0].EnumerateArray().Select(cell => cell.GetInt32()));
                    Assert.Equal("p1", heroLanding.GetProperty("deployment").GetProperty("seat").GetString());
                    Assert.DoesNotContain("PrivateRegion", view.GetRawText());
                    Assert.Equal("east-storage", view.GetProperty("map").GetProperty("id").GetString());
                    Assert.Contains(view.GetProperty("log").EnumerateArray(), entry =>
                        entry.GetProperty("text").GetString() == "切换到地图「东侧货仓」");
                    Assert.DoesNotContain(view.GetProperty("story").GetProperty("events").EnumerateArray(), item =>
                        item.GetProperty("id").GetString() == "reveal");
                    break;
                }
                Assert.DoesNotContain("east-storage", view.GetRawText());
            }

            await using var reconnected = new TableSession(app, heroId);
            var restored = await reconnected.Connect(roomId, "运输队", cancellation);
            Assert.Equal("east-storage", restored.Story?.MapStageId);
            Assert.Null(restored.Story?.Script);
        }

        await using (var app = new TactableApp(storage.DataPath))
        {
            await using var officer = new TableSession(app, officerId);
            var restored = await officer.Connect(roomId, "守卫", cancellation);
            Assert.Equal(stageSeq, restored.Seq);
            Assert.Equal("p1", restored.You);
            Assert.Equal("east-storage", restored.Story?.MapStageId);
            Assert.Equal("east-storage", restored.Map.Id);
            Assert.Contains(restored.Story!.Events, item => item.Id == "arrival");
            Assert.Contains(restored.Tokens, token => token.X == 8 && token.Y == 0);
            var door = await officer.Apply(new { type = "door.toggle", edgeId = "v:4,3" }, cancellation);
            Assert.Contains(door.Log, entry => entry.Seq == door.Seq && entry.Text.Contains("新闸门"));

            await officer.Apply(new { type = "door.toggle", doorId = "hinge" }, cancellation);
            await officer.Apply(new { type = "story.trigger", eventId = "prepare" }, cancellation);
            var group = await officer.Apply(new { type = "group.create", unitDefId = "p1-unit-4", owner = "p1" }, cancellation);
            var figureId = Assert.Single(group.Figures, figure => figure.UnitDefId == "p1-unit-4").Id;
            var placed = await officer.Apply(new { type = "figure.move", figureId, x = 2, y = 2, reason = "补记剧本布置" }, cancellation);
            var kept = Assert.Single(restored.Tokens, token => !token.FaceUp);
            var reset = await officer.Apply(new
            {
                type = "story.trigger", eventId = "return",
                mapMoves = new { seq = placed.Seq, tokens = new[] { new { tokenId = kept.Id, cell = new[] { 0, 0 } } } }
            }, cancellation);
            Assert.Equal("initial", reset.Story?.MapStageId);
            Assert.Equal("yard", reset.Map.Id);
            Assert.Equal("depot", Assert.Single(reset.Story!.ActiveRegions!));
            Assert.False(reset.Map.Edges.Single(edge => edge.Id == "v:6,4").Open);
            Assert.Equal(kept with { X = 0, Y = 0 }, Assert.Single(reset.Tokens));
            Assert.Equal((null, null), Position(reset, figureId));
            Assert.Contains(reset.Map.Edges, edge => edge.Id == "v:5,4");
        }

        static void AssertPrivate(JsonElement view)
        {
            var story = view.GetProperty("story");
            Assert.False(story.TryGetProperty("script", out _));
            Assert.False(story.TryGetProperty("pending", out _));
            var json = view.GetRawText();
            foreach (var secret in new[] { "future-storage", "FutureStorage", "PrivateLandingHint", "PrivateLandingStory" })
                Assert.DoesNotContain(secret, json);
        }
    }

    private static (int? X, int? Y) Position(TableView view, string id)
    {
        var figure = view.Figures.Single(figure => figure.Id == id);
        return (figure.X, figure.Y);
    }

    private static async Task<JsonObject> StagedPackage(HttpClient http)
    {
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["zones"] = JsonNode.Parse("""
            [{"seat":"p2","name":"英雄方部署区","cells":[[0,2],[0,3]]}]
            """);
        var map = package["maps"]![0]!;
        foreach (var edge in new[] { "v:5,4", "v:5,5", "v:4,4", "v:3,3" })
            map["edges"]!.AsArray().Add(new JsonObject { ["id"] = edge, ["kind"] = "door", ["open"] = false });
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"]![0]!["deployment"] = JsonNode.Parse("""{"seat":"p1","active":true}""");
        script["regions"]!.AsArray().Add(JsonNode.Parse("""{"id":"private-area","name":"PrivateRegion","cells":[[1,2]]}"""));
        script["doors"] = JsonNode.Parse("""
            [
              {"id":"hinge","edgeIds":["v:6,4"]},
              {"id":"removed-door","edgeIds":["v:5,4","v:5,5"]},
              {"id":"moving","edgeIds":["v:4,4"]},
              {"id":"old-only","edgeIds":["v:3,3"]}
            ]
            """);
        script["mapStages"] = JsonNode.Parse("""
            [{
              "id":"east-storage",
              "map":{"id":"east-storage","name":"East Storage","nameZh":"东侧货仓","width":9,"height":8,
                "terrain":[".........","......._.",".........",".........",".........",".........",".........","........."],
                "edges":[{"id":"v:6,4","kind":"door","open":false},{"id":"v:5,4","kind":"door"},
                  {"id":"v:5,5","kind":"door"},{"id":"v:4,3","kind":"door","open":true}],
                "background":{"assetId":"assets/guard.png","x":0,"y":0,"w":9,"h":8,"opacity":1},
                "images":[{"assetId":"assets/guard.png","x":0,"y":0,"w":1,"h":1}]},
              "regions":[{"id":"depot","name":"仓库","cells":[[1,1]],"deployment":{"seat":"p1","active":true}},
                {"id":"landing","name":"Landing","nameZh":"卸货点","cells":[[4,3]],"deployment":{"seat":"p1","active":true}}],
              "doors":[{"id":"hinge","edgeIds":["v:6,4"]},{"id":"removed-door","edgeIds":["v:5,5","v:5,4"]},
                {"id":"moving","name":"新闸门","edgeIds":["v:4,3"]}]
            },{
              "id":"future-storage","map":{"id":"future-storage","name":"FutureStorage","width":1,"height":1,"terrain":["."],"edges":[]}
            }]
            """);
        script["events"] = JsonNode.Parse("""
            [
              {"id":"prepare","name":"封存入口","mode":"manual","when":{"type":"manual"},"hint":{"text":"确认封存"},
                "actions":[{"type":"region.setActive","regionId":"depot","active":false},
                  {"type":"door.set","doorId":"removed-door","state":"removed"}]},
              {"id":"inspect","name":"检查旧门","mode":"manual","when":{"type":"manual"},"hint":{"text":"检查旧门"},
                "actions":[{"type":"door.set","doorId":"old-only","state":"open"}]},
              {"id":"reveal","name":"打开货仓","mode":"manual","audience":"p1","when":{"type":"mapStage","stageId":"initial"},
                "hint":{"text":"PrivateLandingHint"},"story":{"text":"PrivateLandingStory"},
                "actions":[{"type":"map.switch","stageId":"east-storage"},
                  {"type":"token.place","ref":"east-crate","defId":"crate","x":8,"y":0}]},
              {"id":"return","name":"返回入口","mode":"manual","when":{"type":"mapStage","stageId":"east-storage"},
                "hint":{"text":"确认返回"},"actions":[{"type":"map.switch","stageId":"initial","reset":true,"offset":[1,1]}]},
              {"id":"arrival","name":"货仓就绪","when":{"type":"mapStage","stageId":"east-storage"},
                "actions":[{"type":"tracker.adjust","id":"threat","delta":1}]},
              {"id":"wrong-entry","name":"误判进入","when":{"type":"figure","selector":{"unitDefId":"p1-unit-4"},
                "state":"entered","regionId":"landing"}},
              {"id":"wrong-removal","name":"误判移除","when":{"type":"token","refs":["crate"],"state":"removed"}},
              {"id":"wrong-door","name":"误判拆门","when":{"type":"door","doorId":"old-only","state":"removed"}},
              {"id":"wrong-open","name":"误判开门","when":{"type":"door","doorId":"moving","state":"opened"}}
            ]
            """);
        return package;
    }
}

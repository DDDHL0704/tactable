using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

public sealed class SkirmishRegionTests
{
    // 有棋子在大厅得 6 分，独占大厅得 3 分，独占对方部署区得 2 分。
    private const string RegionScoring = """
        [{"id":"areas","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["round.end"],"operations":[
            {"type":"forEachSeat","operations":[
              {"type":"if","condition":{"type":"hasTargets","target":{"kind":"region","selector":"hall",
                "objectKind":"figure","relation":"ally"}},"then":[{"type":"score","points":6,"reason":"进入大厅"}]},
              {"type":"if","condition":{"type":"regionControlled","ref":"hall","value":"owner"},
                "then":[{"type":"score","points":3,"reason":"控制大厅"}]},
              {"type":"if","condition":{"type":"regionControlled","ref":"zone.opponent","value":"owner"},
                "then":[{"type":"score","points":2,"reason":"控制对方部署区"}]}]}]}]
        """;

    // 先手掷骰，按精度在对应的点位放补给箱。点位有多个格子时由先手选。
    private const string RollForSpawn = """
        [{"id":"resupply","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["round.end"],"operations":[
            {"type":"forEachSeat","limit":1,"operations":[
              {"type":"roll","dice":["aim"],"storeAs":"spawn","visibility":"all"},
              {"type":"if","condition":{"type":"compare","ref":"spawn.accuracy","operator":"eq","value":2},
                "then":[{"type":"placeToken","tokenDefId":"beacon",
                  "destination":{"kind":"region","selector":"point-2","objectKind":"space"}}]},
              {"type":"if","condition":{"type":"compare","ref":"spawn.accuracy","operator":"eq","value":3},
                "then":[{"type":"placeToken","tokenDefId":"beacon",
                  "destination":{"kind":"region","selector":"point-3","objectKind":"space"}}]}]}]}]
        """;

    private static StoryRegion Region(string id, params int[][] cells) => new(id, "大厅", null, cells, null);

    private static async Task<PackageDef> Package(Game game, string effects, params StoryRegion[] regions)
    {
        var demo = await game.Demo();
        return demo with
        {
            Scenarios = demo.Scenarios.Select(s => s.Id != "supplies" ? s : s with
            {
                Tokens = [], Regions = regions,
                Zones = [new("p1", "甲区", [[0, 0], [1, 0]]), new("p2", "乙区", [[10, 0], [11, 0]])]
            }).ToArray(),
            Effects = JsonSerializer.Deserialize<EffectDef[]>(effects, Database.Json)!
        };
    }

    private static async Task Place(Game game, string owner, int x, int y)
    {
        var figure = (await game.Group(owner, 3)).FigureIds.Single();
        await (owner == "p1" ? game.Red : game.Blue).Apply(new { type = "figure.move", figureId = figure, x, y }, game.Token);
    }

    private static int[] Points(TableView view) =>
        [.. new[] { "vp-p1", "vp-p2" }.Select(id => view.Trackers.Single(t => t.Id == id).Value)];

    [Theory]
    [InlineData(5, 0, 11, 0, 9, 0)] // 红方独占大厅，蓝方在自己部署区
    [InlineData(5, 0, 6, 0, 6, 6)] // 双方都在大厅，没有人控制
    [InlineData(10, 0, 1, 0, 2, 2)] // 双方互换部署区
    [InlineData(4, 0, 7, 0, 0, 0)] // 只挨着区域不算
    public async Task RegionsAndDeploymentZonesScoreByOccupancy(int redX, int redY, int blueX, int blueY, int red, int blue)
    {
        await using var game = new Game();
        await game.Join(await Package(game, RegionScoring, Region("hall", [5, 0], [6, 0])));
        await Place(game, "p1", redX, redY);
        await Place(game, "p2", blueX, blueY);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        await game.Restart();
        var ended = await game.Blue.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal([red, blue], Points(ended));
        var undone = await game.Blue.Apply(new { type = "undo" }, game.Token);
        Assert.Equal([0, 0], Points(undone));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task InitiativePlayerPlacesTokenOnTheRolledPoint(int accuracy)
    {
        await using var game = new Game();
        var package = await Package(game, RollForSpawn, Region("point-2", [3, 0]), Region("point-3", [5, 0], [8, 0]));
        await game.Join(package with
        {
            Dice = package.Dice.Select(d => d with
            {
                Faces = Enumerable.Repeat(new DieFace(0, 0, accuracy, 0, 0, 0, null), 6).ToArray()
            }).ToArray()
        });
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var ended = await game.Blue.Apply(new { type = "round.end" }, game.Token);
        if (accuracy == 3)
        {
            // 两个点位都符合时由先手选，对方看不到选项。重启后接着选，不重掷。
            Assert.Null(ended.Action.Choice!.Options);
            Assert.Empty(ended.Tokens);
            await game.Restart();
            var red = await game.Red.View(view => view.Action.Choice?.Options is not null, game.Token);
            Assert.Equal(["cell:5:0", "cell:8:0"], red.Action.Choice!.Options!.Select(option => option.Id).Order());
            ended = await game.Choose(game.Red, red, "cell:8:0");
        }
        Assert.Single(ended.Rolls);
        Assert.Equal(accuracy switch { 2 => [3], 3 => [8], _ => Array.Empty<int>() }, ended.Tokens.Select(token => token.X));
        Assert.Equal(2, ended.Round);
        var undone = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Empty(undone.Tokens);
        Assert.Equal(1, undone.Round);
    }

    [Fact]
    public async Task DrawnMissionUsesItsOwnZonesAfterTheyAreSwapped()
    {
        await using var game = new Game();
        var demo = await game.Demo();
        var upgrade = new CardDef("scout", "侦察", "upgrade", 1, null, null, null)
            { SkirmishUpgrade = new(null, "regular") { ChooseZoneDeployLast = true } };
        var start = demo.Scenarios.Single(s => s.Id == "supplies") with
        {
            SkirmishMissionDecks = new() { ["p1"] = ["supplies"], ["p2"] = ["signals"] }
        };
        var mission = demo.Scenarios.Single(s => s.Id == "signals") with
        {
            Zones = [new("p1", "北区", [[0, 0]]), new("p2", "南区", [[11, 9]])]
        };
        await game.JoinStandard(demo with
        {
            Cards = [.. demo.Cards, upgrade], Scenarios = [start, mission],
            Units = demo.Units.Select(u => u.Id == "p2-unit-3" ? u with { Cost = 9 } : u).ToArray(),
            Effects = JsonSerializer.Deserialize<EffectDef[]>("""
                [{"id":"hold","schemaVersion":1,"source":{"kind":"scenario","ref":"signals"},
                  "mode":"triggered","timing":["round.end"],"operations":[
                    {"type":"forEachSeat","operations":[
                      {"type":"if","condition":{"type":"regionControlled","ref":"zone.self","value":"owner"},
                        "then":[{"type":"score","points":1}]},
                      {"type":"if","condition":{"type":"regionControlled","ref":"zone.opponent","value":"opponent"},
                        "then":[{"type":"score","points":4}]}]}]}]
                """, Database.Json)!
        });
        await game.Group("p1", 3);
        await game.Group("p2", 3);
        await game.Blue.Apply(new { type = "card.add", defId = "scout", zoneId = "p2-play" }, game.Token);
        await game.Decks();
        await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        var drawn = await game.Choose(game.Red, await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token), "p2");
        // 蓝方选了原来标给红方的北区，红方去南区。
        var chosen = await game.Choose(game.Blue, await game.Pending(game.Blue, drawn), "p1");
        var placed = await game.Choose(game.Red, await game.Pending(game.Red, chosen), "11,9");
        await game.Choose(game.Blue, await game.Pending(game.Blue, placed), "0,0");
        var ended = await game.Red.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal([5, 5], Points(ended));
    }

    [Theory]
    [InlineData("""[{"id":"hall","name":"大厅","cells":[]}]""")]
    [InlineData("""[{"id":"hall","name":"大厅","cells":[[99,0]]}]""")]
    [InlineData("""[{"id":"hall","name":"大厅","cells":[[5,0],[5,0]]}]""")]
    [InlineData("""[{"id":"hall","name":"","cells":[[5,0]]}]""")]
    [InlineData("""[{"id":"zone.self","name":"大厅","cells":[[5,0]]}]""")]
    [InlineData("""[{"id":"dock","name":"和板块重名","cells":[[5,0]]}]""")]
    [InlineData("""[{"id":"hall","name":"大厅","cells":[[5,0]],"hidden":true}]""")]
    [InlineData("""[{"id":"hall","name":"大厅","cells":[[5,0]]},{"id":"hall","name":"另一间","cells":[[6,0]]}]""")]
    public async Task InvalidRegionsAreRejected(string regions)
    {
        await using var game = new Game();
        var package = await Package(game, "[]", JsonSerializer.Deserialize<StoryRegion[]>(regions, Database.Json)!);
        var mapId = package.Scenarios.Single(s => s.Id == "supplies").MapId;
        package = package with
        {
            Id = "invalid-region",
            Maps = package.Maps.Select(m => m.Id != mapId ? m : m with { TileCells = new() { ["dock"] = [[1, 1]] } }).ToArray()
        };
        using var http = game.App.CreateClient();
        using var response = await http.PutAsJsonAsync("/api/packages/invalid-region", package, game.Token);
        Assert.False(response.IsSuccessStatusCode);
        Assert.Contains("regions", await response.Content.ReadAsStringAsync(game.Token));
    }
}

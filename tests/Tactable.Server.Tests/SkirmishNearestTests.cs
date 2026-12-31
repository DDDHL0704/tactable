using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

// 就近选目标、就近落位，以及自己会动的中立标记。
public sealed class SkirmishNearestTests
{
    private static async Task<PackageDef> Package(Game game, ScenarioToken[] tokens, params string[] operations)
    {
        var demo = await game.Demo();
        return demo with
        {
            Tokens = [.. demo.Tokens, new("rover", "巡逻兵", "#808080", null), new("exit", "出口", "#606060", null)],
            Scenarios = demo.Scenarios.Select(s => s.Id != "supplies" ? s : s with { Tokens = tokens }).ToArray(),
            Effects = operations.Select((json, index) => JsonSerializer.Deserialize<EffectDef>($$"""
                {"id":"rule-{{index}}","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
                  "mode":"triggered","timing":["round.end"],"operations":{{json}}}
                """, Database.Json)!).ToArray()
        };
    }

    private static async Task<string> Place(Game game, string owner, int unit, int x, int y)
    {
        var figure = (await game.Group(owner, unit)).FigureIds[0];
        await (owner == "p1" ? game.Red : game.Blue).Apply(new { type = "figure.move", figureId = figure, x, y }, game.Token);
        return figure;
    }

    private static async Task<TableView> EndRound(Game game)
    {
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        return await game.Red.Apply(new { type = "round.end" }, game.Token);
    }

    private static int Damage(TableView view, string id) => view.Figures.Single(f => f.Id == id).Damage;
    private static (int, int) Cell(TableView view, string defId) => view.Tokens.Where(t => t.DefId == defId).Select(t => (t.X, t.Y)).Single();
    private static string[] Options(TableView view) => view.Action.Choice!.Options!.Select(o => o.Id).ToArray();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RoundPlacementUsesDesignatedSpaceOrInitiativeChoosesNearestVacancy(bool occupied)
    {
        await using var game = new Game();
        var package = await Package(game, occupied ? [new("exit", 8, 0)] : [], """
            [{"type":"forEachSeat","limit":1,"operations":[
              {"type":"forEachTarget","limit":1,"target":{"kind":"region","selector":"yard","objectKind":"space"},
               "operations":[{"type":"placeToken","tokenDefId":"rover",
               "destination":{"kind":"range","range":120,"objectKind":"space","anchor":"iteration.target","nearest":true,"emptySpaceOnly":true}}]}]}]
            """);
        await game.Join(package with
        {
            Tokens = package.Tokens.Select(t => t.Id == "exit" ? t with { NeutralFigure = true } : t).ToArray(),
            Scenarios = package.Scenarios.Select(s => s.Id != "supplies" ? s : s with
            {
                Regions = [new("yard", "Yard", null, [[8, 0]], null)]
            }).ToArray()
        });
        await Place(game, "p1", 3, 0, 0);
        await Place(game, "p2", 3, 11, 0);
        var asked = await EndRound(game);
        if (!occupied)
        {
            Assert.Equal((8, 0), Cell(asked, "rover"));
            return;
        }
        Assert.All(asked.Action.Choice!.Options!, option => Assert.Equal(1,
            Math.Max(Math.Abs(option.Cell!.Value.X - 8), Math.Abs(option.Cell.Value.Y))));
        var placed = await game.Choose(game.Red, asked, "cell:7:0");
        Assert.Equal((7, 0), Cell(placed, "rover"));
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(3, 2)]
    [InlineData(4, 2)]
    public async Task TokenHitsOnlyTheClosestFigures(int redDistance, int blueDamage)
    {
        await using var game = new Game();
        // 蓝方固定在 3 格外。红方更近只打红方，一样近两边都打，更远只打蓝方。
        await game.Join(await Package(game, [new("rover", 5, 1)], """
            [{"type":"forEachTarget","limit":8,"target":{"kind":"all","objectKind":"token","tokenDefIds":["rover"]},"operations":[
              {"type":"collectTargets","storeAs":"hit","target":{"kind":"all","objectKind":"figure","anchor":"iteration.target","lineOfSight":true,"nearest":true}}]},
             {"type":"forEachTarget","limit":8,"target":{"kind":"context","objectKind":"figure","selector":"hit"},"operations":[{"type":"damage","amount":2}]}]
            """));
        var red = await Place(game, "p1", 3, 5 - redDistance, 1);
        var blue = await Place(game, "p2", 3, 8, 1);
        var ended = await EndRound(game);
        Assert.Equal((redDistance <= 3 ? 2 : 0, blueDamage), (Damage(ended, red), Damage(ended, blue)));
    }

    private const string Hunt = """
        [{"type":"forEachSeat","limit":1,"operations":[{"type":"forEachTarget","limit":8,"target":{"kind":"all","objectKind":"token","tokenDefIds":["rover"]},"operations":[
          {"type":"choose","choiceId":"prey","required":true,"prompt":"选择追赶谁",
            "source":{"kind":"playerChoice","objectKind":"figure","anchor":"iteration.target","nearest":true}},
          {"type":"pushToken","spaces":2,"toward":"choice.prey",
            "target":{"kind":"context","objectKind":"token","selector":"iteration.target"}}]}]}]
        """;

    [Fact]
    public async Task TokenWalksTowardTheClosestFigure()
    {
        await using var game = new Game();
        await game.Join(await Package(game, [new("rover", 5, 0)], Hunt));
        var red = await Place(game, "p1", 3, 1, 0);
        await Place(game, "p2", 3, 11, 0);
        var asked = await EndRound(game);
        Assert.Equal([red], Options(asked));
        var moving = await game.Choose(game.Red, asked, red);
        // 只列离目标最近的终点，不能停在原地，也不能绕远。
        Assert.All(moving.Action.Choice!.Options!, option => Assert.Equal(3, option.Cell!.Value.X));
        Assert.DoesNotContain("@skip", Options(moving));
        var moved = await game.Choose(game.Red, moving, "cell:3:0");
        Assert.Equal((3, 0), Cell(moved, "rover"));
        Assert.Equal((3, 0), Cell(await game.Restart(), "rover"));
        Assert.Equal((5, 0), Cell(await game.Red.Apply(new { type = "undo" }, game.Token), "rover"));
    }

    [Fact]
    public async Task TokenAlreadyNextToItsTargetStays()
    {
        await using var game = new Game();
        await game.Join(await Package(game, [new("rover", 2, 0)], Hunt));
        var red = await Place(game, "p1", 3, 1, 0);
        await Place(game, "p2", 3, 11, 0);
        var ended = await game.Choose(game.Red, await EndRound(game), red);
        Assert.Null(ended.Action.Choice);
        Assert.Equal((2, 0), Cell(ended, "rover"));

        // 第二轮蓝方先手，由蓝方选，红方看不到选项。
        var second = await game.Red.Apply(new { type = "round.end" }, game.Token);
        Assert.Null(second.Action.Choice!.Options);
        Assert.Equal([red], Options(await game.Pending(game.Blue, second)));
    }

    [Theory]
    [InlineData(5, false)]
    [InlineData(2, true)]
    public async Task DestinationTouchesAsManyFiguresAsPossible(int x, bool canStay)
    {
        await using var game = new Game();
        await game.Join(await Package(game, [new("rover", x, 0)], """
            [{"type":"forEachTarget","limit":1,"target":{"kind":"all","objectKind":"token","tokenDefIds":["rover"]},"operations":[
              {"type":"pushToken","spaces":3,"mostAdjacent":{"kind":"all","objectKind":"figure"},
                "target":{"kind":"context","objectKind":"token","selector":"iteration.target"}}]}]
            """));
        await Place(game, "p1", 3, 1, 0);
        await Place(game, "p2", 3, 3, 0);
        var asked = await EndRound(game);
        var options = Options(asked);
        // 夹在两枚棋子中间的格子才挨着两枚。
        Assert.Contains("cell:2:1", options);
        Assert.All(asked.Action.Choice!.Options!.Where(o => o.Cell is not null), option => Assert.Equal(2, option.Cell!.Value.X));
        Assert.Equal(canStay, options.Contains("@skip"));
    }

    [Fact]
    public async Task SidesTakeTurnsUntilEveryTokenHasMoved()
    {
        const string unmoved = """{"kind":"playerChoice","objectKind":"token","tokenDefIds":["rover"],"withoutMark":"moved"}""";
        await using var game = new Game();
        await game.Join(await Package(game, [new("rover", 4, 4), new("rover", 6, 4), new("rover", 8, 4)], $$$"""
            [{"type":"forEachSeat","repeatWhile":{"type":"hasTargets","target":{{{unmoved}}}},"operations":[
              {"type":"if","condition":{"type":"hasTargets","target":{{{unmoved}}}},"then":[
                {"type":"choose","choiceId":"rover","required":true,"prompt":"选择移动哪个","source":{{{unmoved}}}},
                {"type":"markOnce","key":"moved","scope":"round","per":"effect","limit":1,"targetRef":"choice.rover","onSuccess":[
                  {"type":"pushToken","spaces":1,"target":{"kind":"context","objectKind":"token","selector":"choice.rover"}}]}]}]}]
            """));
        await Place(game, "p1", 3, 0, 0);
        await Place(game, "p2", 3, 11, 0);
        var view = await EndRound(game);
        foreach (var (player, left) in new[] { (game.Red, 3), (game.Blue, 2), (game.Red, 1) })
        {
            if (left < 3)
                view = await game.Pending(player, view);
            Assert.Equal(left, Options(view).Length);
            view = await game.Choose(player, view, Options(view)[0]);
            view = await game.Choose(player, view, "@skip");
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(2, view.Round);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public async Task FigureLandsOnTheClosestLegalSpace(int unit)
    {
        await using var game = new Game();
        await game.Join(await Package(game, [new("exit", 8, 0)], """
            [{"type":"collectTargets","storeAs":"lander","target":{"kind":"all","objectKind":"figure","seat":"p1"}},
             {"type":"forEachTarget","limit":1,"target":{"kind":"all","objectKind":"token","tokenDefIds":["exit"]},"operations":[
              {"type":"place","fitAroundDestination":true,"target":{"kind":"context","objectKind":"figure","selector":"lander"},
                "destination":{"kind":"playerChoice","objectKind":"space","emptySpaceOnly":true,"anchor":"iteration.target","nearest":true}}]}]
            """));
        var red = await Place(game, "p1", unit, 0, 0);
        await Place(game, "p2", 3, 8, 0);
        // 出口被占，只能落在相邻格。大型棋子也按放得下的格子算最近。
        var asked = await EndRound(game);
        Assert.All(asked.Action.Choice!.Options!, option => Assert.Equal(1,
            Math.Max(Math.Abs(option.Cell!.Value.X - 8), Math.Abs(option.Cell.Value.Y))));
        var placed = await game.Choose(game.Red, asked, "cell:7:0");
        if (placed.Action.Choice?.Options is { Length: > 0 } footprints)
            placed = await game.Choose(game.Red, placed, footprints[0].Id);
        var figure = placed.Figures.Single(f => f.Id == red);
        Assert.True(figure.X <= 7 && figure.X + figure.W > 7 && figure.Y == 0);
    }

    [Theory]
    [InlineData("""{"type":"pushToken","spaces":1,"toward":"choice.a","mostAdjacent":{"kind":"all","objectKind":"figure"},"target":{"kind":"playerChoice","objectKind":"token"}}""")]
    [InlineData("""{"type":"pushToken","spaces":1,"mostAdjacent":{"kind":"all","objectKind":"token"},"target":{"kind":"playerChoice","objectKind":"token"}}""")]
    [InlineData("""{"type":"forEachSeat","repeatWhile":{"type":"nothing"},"operations":[{"type":"score","points":1}]}""")]
    [InlineData("""{"type":"pushToken","spaces":1,"toward":"","target":{"kind":"playerChoice","objectKind":"token"}}""")]
    public async Task InvalidMovementRulesAreRejected(string operation)
    {
        await using var game = new Game();
        using var http = game.App.CreateClient();
        using var response = await http.PutAsJsonAsync("/api/packages/invalid-moves",
            await Package(game, [], $"[{operation}]") with { Id = "invalid-moves" }, Database.Json, game.Token);
        Assert.False(response.IsSuccessStatusCode);
    }
}

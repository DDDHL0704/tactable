using System.Text.Json;
using System.Net.Http.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

public sealed class SkirmishPlacementTests
{
    // 先手把手上的 2 个箱子放到对方棋子 2 格内，每格只放一个。
    private static string Drop(string kind, int range) => $$$"""
        {"id":"drop","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["round.end"],"operations":[
            {"type":"forEachSeat","limit":1,"operations":[{"type":"placeToken","tokenDefId":"beacon","count":2,
              "destination":{"kind":"playerChoice","objectKind":"space",
                "nearFigure":{"kind":"{{{kind}}}","range":{{{range}}},"objectKind":"figure","relation":"enemy"},
                "nearToken":{"defIds":["beacon"],"range":0,"none":true} } }]}]}
        """;

    private static async Task<PackageDef> Package(Game game, string effect)
    {
        var demo = await game.Demo();
        return demo with
        {
            // 空旷的小图，便于直接写出预期格子。
            Maps = demo.Maps.Select(m => m with { Width = 8, Height = 1, Terrain = ["........"], Edges = [], TileCells = null }).ToArray(),
            Scenarios = demo.Scenarios.Where(s => s.Id == "supplies").Select(s => s with
            {
                Tokens = [new("beacon", 5, 0)], Zones = [], Script = null
            }).ToArray(),
            Storybooks = [],
            Effects = [JsonSerializer.Deserialize<EffectDef>(effect, Database.Json)!]
        };
    }

    [Theory]
    [InlineData("range", 2, new[] { "cell:2:0", "cell:3:0", "cell:4:0", "cell:6:0" })] // 5 号格已有箱子
    [InlineData("adjacent", 1, new[] { "cell:3:0" })] // 相邻不含对方所在的格子
    public async Task CratesGoNearEnemiesOnSpacesWithoutOne(string kind, int range, string[] expected)
    {
        await using var game = new Game();
        await game.Join(await Package(game, Drop(kind, range)));
        foreach (var (owner, session, x) in new[] { ("p1", game.Red, 0), ("p2", game.Blue, 4) })
        {
            var group = await game.Group(owner, 3);
            await session.Apply(new { type = "figure.move", figureId = group.FigureIds.Single(), x, y = 0 }, game.Token);
        }
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var asked = await game.Pending(game.Red, await game.Blue.Apply(new { type = "round.end" }, game.Token));
        Assert.Equal(expected,
            asked.Action.Choice!.Options!.Select(option => option.Id).Order(StringComparer.Ordinal));
        if (kind != "range")
            return;

        asked = await game.Choose(game.Red, asked, "cell:4:0");
        Assert.DoesNotContain(asked.Action.Choice!.Options!, option => option.Id == "cell:4:0");
        var placed = await game.Choose(game.Red, asked, "cell:6:0");
        Assert.Equal([4, 5, 6], placed.Tokens.Select(t => t.X).Order());
        var undone = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal([5], undone.Tokens.Select(t => t.X));
    }
}

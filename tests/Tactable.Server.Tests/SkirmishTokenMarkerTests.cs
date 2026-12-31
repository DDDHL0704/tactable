using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

public sealed class SkirmishTokenMarkerTests
{
    // 控制没有补给的信标得 3 分并放上补给，双方都做完后，再按有补给的信标每个 2 分。
    private const string Stock = """
        {"id":"stock","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["round.end"],"operations":[
            {"type":"forEachSeat","operations":[{"type":"forEachTarget","limit":16,
              "target":{"kind":"all","objectKind":"token","tokenDefIds":["beacon"],"controlledBy":"owner",
                "markerCount":{"markerId":"stock","operator":"eq","value":0}},
              "operations":[{"type":"score","points":3},{"type":"changeMarker","markerId":"stock","delta":1,"label":"补给"}]}]},
            {"type":"forEachSeat","operations":[{"type":"score","points":2,
              "per":{"kind":"all","objectKind":"token","tokenDefIds":["beacon"],"controlledBy":"owner",
                "markerCount":{"markerId":"stock","operator":"gte","value":1}}}]}]}
        """;

    // 开局给每个信标放两种强化。轮末控制者把它们分给信标所在格或相邻的友军，再得 2 分。
    private const string Fill = """
        {"id":"fill","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["skirmish.setupComplete"],"operations":[
            {"type":"forEachTarget","limit":16,"target":{"kind":"all","objectKind":"token","tokenDefIds":["beacon"]},
              "operations":[{"type":"changeMarker","markerId":"power.damage","delta":1},
                {"type":"changeMarker","markerId":"power.block","delta":1}]}]}
        """;

    private const string Share = """
        {"id":"share","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["round.end"],"operations":[
            {"type":"forEachSeat","operations":[{"type":"forEachTarget","limit":16,
              "target":{"kind":"all","objectKind":"token","tokenDefIds":["beacon"],"controlledBy":"owner"},
              "operations":[
                {"type":"transferMarker","markerId":"power","amount":"all",
                  "target":{"kind":"context","objectKind":"token","selector":"iteration.target"},
                  "destination":{"kind":"playerChoice","objectKind":"figure","relation":"ally",
                    "anchor":"iteration.target","range":1}},
                {"type":"score","points":2}]}]}]}
        """;

    private static async Task<PackageDef> Package(Game game, params string[] effects)
    {
        var demo = await game.Demo();
        return demo with
        {
            Scenarios = demo.Scenarios.Select(s => s.Id != "supplies" ? s : s with
            {
                Tokens = [new("beacon", 1, 1), new("beacon", 5, 1)]
            }).ToArray(),
            Effects = effects.Select(json => JsonSerializer.Deserialize<EffectDef>(json, Database.Json)!).ToArray()
        };
    }

    private static int Points(TableView view, string seat) => view.Trackers.Single(t => t.Id == $"vp-{seat}").Value;

    private static int Count(InstanceMarkerView[]? markers, string id) => markers?.SingleOrDefault(m => m.Id == id)?.Count ?? 0;

    private static async Task<GroupView> Place(Game game, string owner, int unit, int x, int y)
    {
        var group = await game.Group(owner, unit);
        await (owner == "p1" ? game.Red : game.Blue).Apply(
            new { type = "figure.move", figureId = group.FigureIds[0], x, y }, game.Token);
        return group;
    }

    [Fact]
    public async Task TokensAreScoredByWhetherTheyAlreadyHoldAMarker()
    {
        await using var game = new Game();
        await game.Join(await Package(game, Stock));
        await Place(game, "p1", 3, 0, 1);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);

        // 第一轮：没有补给得 3 分，刚放上的也算有补给，再得 2 分。没人控制的信标不动。
        var first = await game.Blue.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal(5, Points(first, "p1"));
        Assert.Equal([1, 0], first.Tokens.OrderBy(t => t.X).Select(t => Count(t.Markers, "stock")));

        // 标记留在信标上，重启后第二轮只得 2 分。
        await game.Restart();
        var second = await game.Blue.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal(7, Points(second, "p1"));
        Assert.Equal(0, Points(second, "p2"));

        await game.Blue.Apply(new { type = "undo" }, game.Token);
        var undone = await game.Blue.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(0, Points(undone, "p1"));
        Assert.All(undone.Tokens, token => Assert.Null(token.Markers));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TransferCanStopOnlyAfterTheFirstMarker(bool stop)
    {
        await using var game = new Game();
        var share = Share.Replace("\"amount\":\"all\"", "\"amount\":\"all\",\"allowStop\":true");
        await game.Join(await Package(game, Fill.Replace("power.block", "power.damage"), share));
        var receiver = (await Place(game, "p1", 3, 0, 1)).FigureIds[0];
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);

        var ended = await game.Blue.Apply(new { type = "round.end" }, game.Token);
        var first = await game.Pending(game.Red, ended);
        Assert.Equal(receiver, Assert.Single(first.Action.Choice!.Options!).Id);
        await game.Choose(game.Red, first, receiver);
        await game.Restart();
        var second = await game.Red.View(v => v.Action.Choice?.Options is not null, game.Token);
        Assert.Equal(0, Points(second, "p1"));
        var skip = Assert.Single(second.Action.Choice!.Options!, option => option.Label == "停止转交");
        var done = await game.Choose(game.Red, second, stop ? skip.Id : receiver);
        Assert.Null(done.Action.Choice);
        Assert.Equal(stop ? 1 : 2, Count(done.Figures.Single(f => f.Id == receiver).Markers, "power.damage"));
        Assert.Equal(stop ? 1 : 0, Count(done.Tokens.Single(t => t.X == 1).Markers, "power.damage"));
        Assert.Equal(2, Points(done, "p1"));
    }

    [Fact]
    public async Task ControllerSharesTheTokensPowerWithNearbyFriends()
    {
        await using var game = new Game();
        await game.Join(await Package(game, Fill, Share));
        var near = await Place(game, "p1", 3, 0, 1);
        var other = await Place(game, "p1", 2, 1, 2);
        var far = await Place(game, "p1", 4, 9, 1);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);

        var ended = await game.Blue.Apply(new { type = "round.end" }, game.Token);
        // 分给谁由控制者决定，对方看不到选项。
        Assert.Null(ended.Action.Choice?.Options);
        var asked = await game.Pending(game.Red, ended);
        Assert.DoesNotContain(asked.Action.Choice!.Options!, option => option.Id == far.FigureIds[0]);
        asked = await game.Choose(game.Red, asked, near.FigureIds[0]);
        asked = await game.Choose(game.Red, asked, "power.damage");

        // 第二枚另选接收者。中途重启不影响已转出的那枚。
        await game.Restart();
        asked = await game.Red.View(v => v.Action.Choice?.Options is not null, game.Token);
        var done = await game.Choose(game.Red, asked, other.FigureIds[0]);
        Assert.Equal(1, Count(done.Figures.Single(f => f.Id == near.FigureIds[0]).Markers, "power.damage"));
        Assert.Equal(1, Count(done.Figures.Single(f => f.Id == other.FigureIds[0]).Markers, "power.block"));
        Assert.Equal(2, Points(done, "p1"));
        var tokens = done.Tokens.OrderBy(t => t.X).ToArray();
        Assert.Null(tokens[0].Markers);
        Assert.Equal(1, Count(tokens[1].Markers, "power.damage"));
    }

    [Theory]
    [InlineData("""{"kind":"all","objectKind":"space","markerCount":{"markerId":"stock","operator":"gte","value":1}}""")]
    [InlineData("""{"kind":"all","objectKind":"token","markerCount":{"operator":"gte","value":1}}""")]
    [InlineData("""{"kind":"all","objectKind":"token","markerCount":{"markerId":"stock","operator":"near","value":1}}""")]
    public async Task InvalidMarkerFiltersAreRejected(string per)
    {
        await using var game = new Game();
        var package = await Package(game, $$$"""
            {"id":"bad","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},"mode":"triggered","timing":["round.end"],
              "operations":[{"type":"score","points":1,"per":{{{per}}}}]}
            """);
        using var http = game.App.CreateClient();
        using var response = await http.PutAsJsonAsync("/api/packages/invalid-marker", package with { Id = "invalid-marker" }, game.Token);
        Assert.False(response.IsSuccessStatusCode);
        Assert.Contains("markerCount", await response.Content.ReadAsStringAsync(game.Token));
    }
}

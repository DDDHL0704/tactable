using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

// 任务移动标记和棋子：标记换位、暗放一批标记、朝一个方向推动。
public sealed class SkirmishTokenMoveTests
{
    // 轮末双方依次可以交换两枚信标，同一枚一轮只动一次。
    private const string Swap = """
        {"id":"shift","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["round.end"],"operations":[{"type":"forEachSeat","operations":[
            {"type":"swapTokens","optional":true,"storeAs":"moved",
              "target":{"kind":"playerChoice","objectKind":"token","tokenDefIds":["relay"],"withoutMark":"moved"},
              "with":{"kind":"playerChoice","objectKind":"token","tokenDefIds":["relay"],"withoutMark":"moved"}},
            {"type":"forEachTarget","limit":2,"target":{"kind":"context","objectKind":"token","selector":"moved"},
              "operations":[{"type":"markOnce","key":"moved","scope":"round","limit":1,"targetRef":"iteration.target",
                "onSuccess":[{"type":"collectTargets","storeAs":"done","target":{"kind":"context","objectKind":"token","selector":"iteration.target"}}]}]}]}]}
        """;

    // 开局双方各暗放两枚假坐标和一枚真坐标，彼此超过 3 格。轮末翻开，真坐标同格和相邻的一切各受 2 伤。
    private const string Hide = """
        {"id":"aim","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["skirmish.setupComplete"],"operations":[{"type":"forEachSeat","operations":[
            {"type":"placeHiddenTokens","tokenDefIds":["real","fake","fake"],"apart":3,
              "destination":{"kind":"playerChoice","objectKind":"space","terrain":"."}}]}]}
        """;

    private const string Reveal = """
        {"id":"fire","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["round.end"],"operations":[
            {"type":"forEachTarget","limit":16,"target":{"kind":"all","objectKind":"token","tokenSide":"back"},
              "operations":[{"type":"flipToken","side":"front","target":{"kind":"context","objectKind":"token","selector":"iteration.target"}}]},
            {"type":"forEachTarget","limit":16,"target":{"kind":"all","objectKind":"token","tokenDefIds":["real"]},
              "operations":[
                {"type":"forEachTarget","limit":64,"target":{"kind":"range","range":1,"anchor":"iteration.target","objectKind":"damageable"},
                  "operations":[{"type":"damage","amount":2}]}]}]}
        """;

    // 轮末从最东边开始，把每枚棋子向东推 1 格。
    private const string Wind = """
        {"id":"wind","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["round.end"],"operations":[{"type":"forEachTarget","limit":64,"order":"east",
            "target":{"kind":"all","objectKind":"figure"},"operations":[
              {"type":"move","mode":"push","direction":"east","points":1,"resolveMovementHooks":true,
                "target":{"kind":"context","objectKind":"figure","selector":"iteration.target"}}]}]}
        """;

    private const string Pit = """
        {"id":"pit","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["figure.enterSpace"],"conditions":
            {"type":"compare","ref":"movement.mode","operator":"eq","value":"push"},
          "operations":[
            {"type":"collectTargets","storeAs":"fallen","target":{"kind":"region","selector":"pit","objectKind":"figure"}},
            {"type":"if","condition":{"type":"compare","ref":"movement.figure","operator":"in","value":{"ref":"fallen"}},
              "then":[{"type":"defeat","target":{"kind":"context","objectKind":"figure","selector":"movement.figure"}}]}]}
        """;

    private static async Task<PackageDef> Package(Game game, ScenarioToken[] tokens, params string[] effects)
    {
        var demo = await game.Demo();
        return demo with
        {
            Tokens = [.. demo.Tokens, new("relay", "信标", "#808080", null), new("real", "真坐标", "#00ff00", null),
                new("fake", "假坐标", "#ff0000", null), new("box", "木箱", "#808080", null) { Attackable = new(5) }],
            Scenarios = demo.Scenarios.Select(s => s.Id != "supplies" ? s : s with
            {
                Tokens = tokens, Regions = [new("pit", "深坑", null, [[7, 9]], null)]
            }).ToArray(),
            Effects = effects.Select(json => JsonSerializer.Deserialize<EffectDef>(json, Database.Json)!).ToArray()
        };
    }

    private static async Task<string> Place(Game game, string owner, int unit, int x, int y)
    {
        var group = await game.Group(owner, unit);
        await (owner == "p1" ? game.Red : game.Blue).Apply(
            new { type = "figure.move", figureId = group.FigureIds[0], x, y }, game.Token);
        return group.FigureIds[0];
    }

    // 操作由哪一方提交，哪一方的快照就已经取走，不用再等。
    private static async Task<TableView> Turn(Game game, TableSession player, TableView view) =>
        view.Action.Choice?.Options is not null ? view : await game.Pending(player, view);

    private static (int?, int?) At(TableView view, string figureId) =>
        view.Figures.Single(f => f.Id == figureId) is var figure ? (figure.X, figure.Y) : default;

    [Fact]
    public async Task EachPlayerMaySwapTwoTokensThatHaveNotMoved()
    {
        await using var game = new Game();
        await game.Join(await Package(game, [new("relay", 2, 1), new("relay", 8, 1), new("relay", 5, 8), new("relay", 9, 8)], Swap));
        await Place(game, "p1", 3, 1, 4);
        await Place(game, "p2", 3, 10, 4);
        var ready = await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        string TokenAt(TableView view, int x) => view.Tokens.Single(t => t.X == x).Id;
        var (first, second) = (TokenAt(ready, 2), TokenAt(ready, 8));

        var asked = await game.Blue.Apply(new { type = "round.end" }, game.Token);
        var lead = asked.Initiative == "p1" ? game.Red : game.Blue;
        var other = asked.Initiative == "p1" ? game.Blue : game.Red;
        asked = await Turn(game, lead, asked);
        asked = await game.Choose(lead, asked, first);
        Assert.DoesNotContain(asked.Action.Choice!.Options!, option => option.Id == first);
        asked = await game.Choose(lead, asked, second);
        Assert.Equal((first, second), (TokenAt(asked, 8), TokenAt(asked, 2)));

        // 另一方只能动还没换过的两枚，也可以不换。
        asked = await Turn(game, other, asked);
        Assert.Equal(new[] { TokenAt(ready, 5), TokenAt(ready, 9), "@skip" }.Order(), asked.Action.Choice!.Options!.Select(o => o.Id).Order());
        var ended = await game.Choose(other, asked, "@skip");
        Assert.Equal(2, ended.Round);

        await game.Restart();
        var undone = await game.Red.Apply(new { type = "undo" }, game.Token);
        while (undone.Round == 2 || TokenAt(undone, 8) == first)
            undone = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal((first, second), (TokenAt(undone, 2), TokenAt(undone, 8)));
    }

    [Fact]
    public async Task HiddenTokensKeepTheirDistanceAndStaySecretUntilRevealed()
    {
        await using var game = new Game();
        await game.Join(await Package(game, [new("box", 5, 6)], Hide, Reveal));
        var near = await Place(game, "p2", 3, 4, 5);
        var far = await Place(game, "p2", 4, 9, 1);
        await Place(game, "p1", 3, 1, 4);

        var asked = await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var (lead, other) = asked.Initiative == "p1" ? (game.Red, game.Blue) : (game.Blue, game.Red);
        var leadSeat = asked.Initiative;
        asked = await Turn(game, lead, asked);
        Assert.Contains("真坐标", asked.Action.Choice!.Prompt);
        asked = await game.Choose(lead, asked, "cell:4:6");
        // 3 格以内的不再列出，正好 4 格的可以。
        var options = asked.Action.Choice!.Options!.Select(o => o.Id).ToArray();
        Assert.DoesNotContain("cell:4:6", options);
        Assert.DoesNotContain("cell:1:6", options);
        Assert.Contains("cell:0:6", options);
        asked = await game.Choose(lead, asked, "cell:0:0");

        // 选到一半，对手的快照里没有标记，也没有待选内容。
        var peek = await other.View(view => view.Seq >= asked.Seq && view.Action.Choice is not null, game.Token);
        Assert.Equal(0, peek.Action.Choice!.OptionCount);
        Assert.DoesNotContain("坐标", JsonSerializer.Serialize(peek, Database.Json));
        Assert.DoesNotContain(peek.Tokens, token => token.Owner == leadSeat);

        asked = await game.Choose(lead, asked, "cell:11:9");
        peek = await other.View(view => view.Tokens.Count(token => token.Owner == leadSeat) == 3, game.Token);
        var hidden = peek.Tokens.Where(token => token.Owner == leadSeat).ToArray();
        Assert.All(hidden, token => Assert.Null(token.DefId));
        Assert.All(hidden, token => Assert.False(token.FaceUp));
        Assert.Contains(asked.Tokens, token => token is { DefId: "real", X: 4, Y: 6, FaceUp: false });

        var next = await Turn(game, other, peek);
        foreach (var cell in new[] { "cell:0:9", "cell:5:0", "cell:11:5" })
            next = await game.Choose(other, next, cell);
        Assert.Equal(6, next.Tokens.Count(token => token.Owner is not null));
        Assert.Equal(3, next.Tokens.Count(token => token.Owner == leadSeat && token.DefId is null));

        await game.Restart();
        var fired = await game.Blue.Apply(new { type = "round.end" }, game.Token);
        Assert.All(fired.Tokens, token => Assert.True(token.FaceUp));
        Assert.Equal(2, fired.Figures.Single(f => f.Id == near).Damage);
        Assert.Equal(0, fired.Figures.Single(f => f.Id == far).Damage);
        Assert.Equal(2, fired.Tokens.Single(t => t.DefId == "box").Damage);

        var undone = await game.Blue.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(6, undone.Tokens.Count(token => !token.FaceUp));
        Assert.Equal(0, undone.Figures.Single(f => f.Id == near).Damage);
    }

    [Fact]
    public async Task PushStartsFromTheFarSideAndDefeatsFiguresThatFallIn()
    {
        await using var game = new Game();
        await game.Join(await Package(game, [], Wind, Pit));
        var back = await Place(game, "p1", 3, 2, 0);
        var front = await Place(game, "p2", 3, 3, 0);
        var wall = await Place(game, "p1", 4, 4, 3);     // 2×1，东边是墙
        var edge = await Place(game, "p2", 4, 10, 9);    // 贴着地图东边
        var doomed = await Place(game, "p2", 1, 6, 9);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);

        var pushed = await game.Blue.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal((3, 0), At(pushed, back));
        Assert.Equal((4, 0), At(pushed, front));
        Assert.Equal((4, 3), At(pushed, wall));
        Assert.Equal((10, 9), At(pushed, edge));
        Assert.True(pushed.Figures.Single(f => f.Id == doomed).Defeated);

        await game.Restart();
        var undone = await game.Blue.Apply(new { type = "undo" }, game.Token);
        Assert.Equal((2, 0), At(undone, back));
        Assert.False(undone.Figures.Single(f => f.Id == doomed).Defeated);
    }

    [Theory]
    [InlineData("""{"type":"swapTokens","target":{"kind":"playerChoice","objectKind":"figure"},"with":{"kind":"playerChoice","objectKind":"token"}}""")]
    [InlineData("""{"type":"placeHiddenTokens","tokenDefIds":["missing"],"destination":{"kind":"playerChoice","objectKind":"space"}}""")]
    [InlineData("""{"type":"move","direction":"east","points":1,"target":{"kind":"playerChoice","objectKind":"figure"}}""")]
    public async Task InvalidOperationsAreRejected(string operation)
    {
        await using var game = new Game();
        var package = await Package(game, [], "{\"id\":\"bad\",\"schemaVersion\":1,\"source\":{\"kind\":\"scenario\",\"ref\":\"supplies\"},"
            + "\"mode\":\"triggered\",\"timing\":[\"round.end\"],\"operations\":[" + operation + "]}");
        using var http = game.App.CreateClient();
        using var response = await http.PutAsJsonAsync("/api/packages/invalid-move", package with { Id = "invalid-move" }, game.Token);
        Assert.False(response.IsSuccessStatusCode);
    }
}

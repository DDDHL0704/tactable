using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

// 双面标记、效果翻面、开局随机暗放和放在一旁的随机堆。
public sealed class SkirmishTokenSideTests
{
    private static EffectOp[] Ops(string json) => JsonSerializer.Deserialize<EffectOp[]>(json, Database.Json)!;

    private static EffectDef Effect(string id, string[] timing, string operations, string? conditions = null) =>
        new(id, 1, new("scenario", "supplies"), "triggered", timing, Ops(operations))
        {
            Conditions = conditions is null ? null : JsonSerializer.Deserialize<ConditionExpr>(conditions, Database.Json)
        };

    private static async Task<PackageDef> Package(Game game, TokenDef[] tokens, Func<ScenarioDef, ScenarioDef> scenario,
        params EffectDef[] effects)
    {
        var demo = await game.Demo();
        return demo with
        {
            Tokens = [.. demo.Tokens, .. tokens],
            Scenarios = demo.Scenarios.Select(s => s.Id == "supplies" ? scenario(s) : s).ToArray(),
            Effects = effects
        };
    }

    private static int Points(TableView view, string seat) => view.Trackers.Single(t => t.Id == $"vp-{seat}").Value;
    private static int Marks(TableView view, string defId) => view.Tokens.Where(t => t.DefId == defId)
        .Sum(t => t.Markers?.Where(m => m.Id == "charge").Sum(m => m.Count) ?? 0);

    private static async Task<GroupView> Deploy(Game game, string seat, int x, int y)
    {
        var group = await game.Group(seat, 3);
        await (seat == "p1" ? game.Red : game.Blue).Apply(
            new { type = "figure.move", figureId = group.FigureIds.Single(), x, y }, game.Token);
        return group;
    }

    [Fact]
    public async Task RandomDarkItemsStaySecretUntilPickedUp()
    {
        await using var game = new Game();
        var colors = new[] { "red", "blue" };
        await game.Join(await Package(game,
            colors.Select(c => new TokenDef($"item-{c}", $"{c}物品", c, null) { Kind = "objective" }).ToArray(),
            s => s with
            {
                Tokens = [], RandomTokens = [new(["item-red", "item-red", "item-blue", "item-blue"], [[1, 1], [5, 1], [6, 1]])]
            },
            Effect("reveal", [RuleTiming.InteractAfter],
                """[{"type":"flipToken","side":"front","target":{"kind":"context","objectKind":"token","selector":"interact.target"}}]""")));
        var group = await Deploy(game, "p1", 0, 1);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var red = await game.Red.Apply(new { type = "activation.start", groupId = group.Id }, game.Token);
        var blue = await game.Blue.View(v => v.Seq == red.Seq, game.Token);
        foreach (var view in new[] { red, blue })
        {
            Assert.Equal([1, 5, 6], view.Tokens.Select(t => t.X).Order());
            // 只公开“这是可拾取的物品”，不公开颜色。
            Assert.All(view.Tokens, t => Assert.Equal((null, "暗面标记", null, false, "objective"),
                (t.DefId, t.Label, t.Color, t.FaceUp, t.Kind)));
            Assert.DoesNotContain("item-", JsonSerializer.Serialize(view));
        }

        var id = red.Tokens.Single(t => t.X == 1).Id;
        var figureId = group.FigureIds.Single();
        red = await game.Red.Apply(new { type = "interact", figureId, target = new { kind = "token", id } }, game.Token);
        blue = await game.Blue.View(v => v.Seq == red.Seq, game.Token);
        foreach (var view in new[] { red, blue })
        {
            var item = view.Tokens.Single(t => t.Id == id);
            Assert.Equal((figureId, true), (item.CarrierFigureId, item.FaceUp));
            Assert.StartsWith("item-", item.DefId);
            Assert.All(view.Tokens.Where(t => t.Id != id), t => Assert.Null(t.DefId));
        }
        var face = red.Tokens.Single(t => t.Id == id).DefId;

        red = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal((null, false), (red.Tokens.Single(t => t.Id == id).DefId, red.Tokens.Single(t => t.Id == id).FaceUp));
        await game.Restart();
        // 撤销再拾取还是同一件，不会重新随机。
        red = await game.Red.Apply(new { type = "interact", figureId, target = new { kind = "token", id } }, game.Token);
        Assert.Equal(face, red.Tokens.Single(t => t.Id == id).DefId);
    }

    [Fact]
    public async Task PublicBackAndFrontShareNumbersForEffectChoices()
    {
        await using var game = new Game();
        await game.Join(await Package(game,
            [new("panel", "面板", "#888888", null) { TwoSided = true }],
            s => s with { Tokens = [new("panel", 1, 1), new("panel", 1, 1) { FaceUp = false }] },
            Effect("flip", [RuleTiming.SkirmishSetupComplete], """
                [{"type":"flipToken","optional":true,"target":{"kind":"playerChoice","objectKind":"token","tokenDefIds":["panel"]}}]
                """)));
        var view = await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var options = view.Action.Choice!.Options!;
        Assert.Equal("面板（第 1 枚） 第 2 行第 2 列", options.Single(o => o.Id == view.Tokens[0].Id).Label);
        Assert.Equal("面板（第 2 枚） 第 2 行第 2 列", options.Single(o => o.Id == view.Tokens[1].Id).Label);
    }

    [Fact]
    public async Task TwoSidedTokenStaysPublicAndScoresBySide()
    {
        const string figures = "\"objectKind\":\"figure\",\"includeSelf\":true,\"nearToken\":{\"defIds\":[\"hub\"],\"range\":2}";
        await using var game = new Game();
        await game.Join(await Package(game,
            [new("panel", "面板", "#888888", null) { TwoSided = true }, new("hub", "中枢", "#999999", null)],
            s => s with { Tokens = [new("hub", 1, 1), new("panel", 0, 0), new("panel", 6, 1), new("panel", 9, 1) { FaceUp = false }] },
            // 中枢附近本方人多才能翻一块面板。
            Effect("flip", [RuleTiming.SkirmishSetupComplete], $$$"""
                [{"type":"forEachSeat","operations":[{"type":"if",
                  "condition":{"type":"moreTargets","target":{"kind":"all","relation":"ally",{{{figures}}}},"than":{"kind":"all","relation":"enemy",{{{figures}}}}},
                  "then":[{"type":"flipToken","optional":true,"target":{"kind":"playerChoice","objectKind":"token","tokenDefIds":["panel"]}}]}]}]
                """),
            Effect("score", [RuleTiming.RoundEnd], """
                [{"type":"forEachSeat","operations":[
                  {"type":"score","points":5,"per":{"kind":"all","objectKind":"token","tokenDefIds":["panel"],"tokenSide":"front","controlledBy":"owner"}},
                  {"type":"score","points":2,"per":{"kind":"all","objectKind":"token","tokenDefIds":["panel"],"tokenSide":"back","controlledBy":"owner"}}]}]
                """)));
        await Deploy(game, "p1", 0, 1);
        await Deploy(game, "p2", 7, 1);
        var view = await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        // 只有红方在中枢附近人多。朝下的双面标记也列名字和定义。
        var choice = view.Action.Choice!;
        Assert.Equal(4, choice.Options!.Length);
        Assert.DoesNotContain(choice.Options, option => option.Label.Contains("暗面"));
        var id = view.Tokens.Single(t => t.X == 0).Id;
        view = await game.Choose(game.Red, view, id);
        Assert.Null(view.Action.Choice);
        // 待选前后共用同一个 seq，等到翻面后的那份快照。
        var blue = await game.Blue.View(v => v.Seq == view.Seq && v.Action.Choice is null && v.Log.Any(e => e.Text.EndsWith("翻到背面")), game.Token);
        Assert.Equal(("panel", "面板", false), blue.Tokens.Where(t => t.Id == id).Select(t => (t.DefId, t.Label, t.FaceUp)).Single());
        Assert.Contains(blue.Log, entry => entry.Text.Contains("面板") && entry.Text.EndsWith("翻到背面"));

        view = await game.Red.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal((2, 5), (Points(view, "p1"), Points(view, "p2")));
    }

    [Fact]
    public async Task EachSeatDrawsDifferentPoolTokenThenAllTurnBack()
    {
        await using var game = new Game();
        string[] colors = ["red", "green", "blue"];
        var cases = string.Join(",", colors.Select(c => $$$"""
            "chip-{{{c}}}":[{"type":"forEachTarget","limit":8,"target":{"kind":"all","objectKind":"token","tokenDefIds":["light-{{{c}}}"]},
              "operations":[{"type":"changeMarker","markerId":"charge","label":"充能","delta":1}]}]
            """));
        await game.Join(await Package(game,
            [.. colors.SelectMany(c => new[] { new TokenDef($"chip-{c}", $"{c}签", c, null), new TokenDef($"light-{c}", $"{c}灯", c, null) })],
            s => s with
            {
                Tokens = colors.Select((c, i) => new ScenarioToken($"light-{c}", i, 0)).ToArray(),
                TokenPools = [new("chips", "信号签", colors.Select(c => $"chip-{c}").ToArray())]
            },
            Effect("draw", [RuleTiming.SkirmishSetupComplete, RuleTiming.RoundStart], $$$"""
                [{"type":"forEachSeat","operations":[{"type":"drawPoolToken","pool":"chips","cases":{ {{{cases}}} }}]},
                 {"type":"hidePoolTokens","pool":"chips"}]
                """)));
        var before = await game.Red.Apply(new { type = "dice.roll", dice = new[] { "guard" }, label = "看一眼" }, game.Token);
        var pool = Assert.Single(before.TokenPools!);
        Assert.Equal(("chips", "信号签", 0, 3), (pool.Id, pool.Name, pool.FaceUp.Length, pool.FaceDown));

        var view = await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        // 双方各翻一枚，后一方抽不到前一方正亮着的那枚。
        Assert.Equal([0, 1, 1], colors.Select(c => Marks(view, $"light-{c}")).Order());
        pool = Assert.Single(view.TokenPools!);
        Assert.Equal((0, 3), (pool.FaceUp.Length, pool.FaceDown));
        Assert.Equal(2, view.Log.Count(entry => entry.Text.Contains("从「信号签」翻开")));

        var blue = await game.Restart();
        Assert.Equal(3, Assert.Single(blue.TokenPools!).FaceDown);
        view = await game.Red.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal(4, colors.Sum(c => Marks(view, $"light-{c}")));
    }

    [Theory]
    [InlineData("hide", 1, 3)]
    [InlineData("discard", 1, 2)]
    [InlineData("keep", 2, 2)]
    public async Task DrawingFromPoolHandlesPreviousFaceAndUndo(string previous, int faceUp, int faceDown)
    {
        await using var game = new Game();
        string[] colors = ["red", "green", "blue", "gold"];
        await game.Join(await Package(game, colors.Select(c => new TokenDef($"chip-{c}", $"{c}签", c, null)).ToArray(),
            s => s with
            {
                TokenPools = [new("core", "核心签", colors.Select(c => $"chip-{c}").ToArray()) { FaceUpDefIds = ["chip-red"] }]
            },
            Effect("draw", [RuleTiming.RoundEnd], $$$"""
                [{"type":"drawPoolToken","pool":"core","previous":"{{{previous}}}"},
                 {"type":"if","condition":{"type":"poolToken","ref":"core","value":"chip-red"},"then":[{"type":"score","points":3}]}]
                """)));
        var setup = await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        Assert.Equal(["chip-red"], Assert.Single(setup.TokenPools!).FaceUp);
        var ended = await game.Red.Apply(new { type = "round.end" }, game.Token);
        var pool = Assert.Single(ended.TokenPools!);
        Assert.Equal((faceUp, faceDown), (pool.FaceUp.Length, pool.FaceDown));
        // 新翻的一枚来自暗面，不会是原来亮着的红签。
        Assert.Contains(pool.FaceUp, id => id != "chip-red");
        Assert.Equal(previous == "keep", pool.FaceUp.Contains("chip-red"));
        Assert.Equal(previous == "keep" ? 3 : 0, Points(ended, "p1") + Points(ended, "p2"));

        var undone = await game.Red.Apply(new { type = "undo" }, game.Token);
        pool = Assert.Single(undone.TokenPools!);
        Assert.Equal((1, 3), (pool.FaceUp.Length, pool.FaceDown));
    }

    // 契约第 9 节的示例：翻到大雾，正面的补给箱全部翻到背面，轮末只算正面。
    [Fact]
    public async Task PoolCaseFlipsEveryMatchingTokenOnTheBoard()
    {
        await using var game = new Game();
        await game.Join(await Package(game,
            [new("box", "补给", null, null) { TwoSided = true, BackColor = "#333333" }, new("fog", "大雾", null, null)],
            s => s with
            {
                Tokens = [new("box", 1, 1), new("box", 1, 2), new("box", 6, 1) { FaceUp = false }],
                TokenPools = [new("weather", "天气", ["fog"])]
            },
            Effect("weather-draw", [RuleTiming.SkirmishSetupComplete, RuleTiming.RoundStart], """
                [{"type":"drawPoolToken","pool":"weather","previous":"hide","cases":{"fog":[{"type":"forEachTarget","limit":8,
                  "target":{"kind":"all","objectKind":"token","tokenDefIds":["box"],"tokenSide":"front"},
                  "operations":[{"type":"flipToken","side":"back",
                    "target":{"kind":"context","objectKind":"token","selector":"iteration.target"}}]}]}}]
                """)));
        await Deploy(game, "p1", 0, 1);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var view = await game.Restart();
        Assert.Equal(3, view.Tokens.Count(token => token is { DefId: "box", FaceUp: false }));
        Assert.Equal(["fog"], view.TokenPools!.Single().FaceUp);
    }

    // 进格时点触发时棋子可能已经走到终点，要按这一步进入的格判断。
    [Fact]
    public async Task PassingOverATokenCountsAsEnteringItsSpace()
    {
        await using var game = new Game();
        await game.Join(await Package(game, [new("panel", "面板", null, null) { TwoSided = true }],
            s => s with { Tokens = [new("panel", 1, 1) { FaceUp = false }] },
            Effect("enter", [RuleTiming.FigureEnterSpace], """
                [{"type":"forEachSeat","operations":[{"type":"if","condition":{"type":"all","all":[
                    {"type":"hasTargets","target":{"kind":"context","objectKind":"figure","selector":"movement.figure","relation":"ally","includeSelf":true}},
                    {"type":"hasTargets","target":{"kind":"context","objectKind":"space","selector":"movement.enteredSpaces",
                      "nearToken":{"defIds":["panel"],"range":0}}}]},
                  "then":[{"type":"score","points":2}]}]}]
                """)));
        var group = await Deploy(game, "p2", 0, 1);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        await game.Red.Apply(new { type = "initiative.set", seat = "p2" }, game.Token);
        await game.Blue.Apply(new { type = "activation.start", groupId = group.Id }, game.Token);
        await game.Blue.Apply(new { type = "action.move" }, game.Token);
        var view = await game.Blue.Apply(new { type = "figure.move", figureId = group.FigureIds[0], x = 2, y = 1,
            path = new[] { new { x = 1, y = 1 }, new { x = 2, y = 1 } } }, game.Token);
        Assert.Equal((0, 2), (Points(view, "p1"), Points(view, "p2")));
    }

    [Theory]
    [InlineData("p1")]
    [InlineData("p2")]
    public async Task SelectedZoneFollowsOpeningChoiceForBothSeats(string zone)
    {
        await using var game = new Game();
        var package = await Package(game, [], s => s with
            {
                Zones = [new("p1", "北区", [[0, 0]]), new("p2", "南区", [[11, 9]])]
            },
            Effect("side", [RuleTiming.RoundEnd], """
                [{"type":"forEachSeat","operations":[{"type":"if","condition":{"type":"selectedZone","value":"p1"},
                  "then":[{"type":"score","points":4}],"else":[{"type":"score","points":1}]}]}]
                """));
        await game.JoinStandard(package with
        {
            Units = package.Units.Select(u => u.Id == "p2-unit-3" ? u with { Cost = 9 } : u).ToArray()
        });
        await game.Group("p1", 3);
        await game.Group("p2", 3);
        await game.Decks();
        await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        var initial = await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token);
        var choosing = await game.Pending(game.Blue, await game.Choose(game.Red, initial, "p2"));
        var first = await game.Choose(game.Blue, choosing, zone);
        var placed = await game.Choose(game.Blue, first, zone == "p1" ? "0,0" : "11,9");
        await game.Choose(game.Red, await game.Pending(game.Red, placed), zone == "p1" ? "11,9" : "0,0");
        await game.Restart();
        // 先手轮换后再算一轮，归属不变。
        await game.Blue.Apply(new { type = "round.end" }, game.Token);
        var view = await game.Red.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal(zone == "p2" ? (8, 2) : (2, 8), (Points(view, "p1"), Points(view, "p2")));
    }

    [Theory]
    [InlineData("random", "随机暗放无效")]
    [InlineData("back", "随机暗放无效")]
    [InlineData("pool", "随机堆无效")]
    [InlineData("case", "cases 引用了堆里没有的标记")]
    [InlineData("missing", "pool")]
    [InlineData("side", "tokenSide")]
    public async Task RejectsInvalidDefinitions(string broken, string error)
    {
        await using var game = new Game();
        var package = await Package(game,
            [new("chip-a", "甲签", null, null), new("chip-b", "乙签", null, null) { BackColor = broken == "back" ? "#111111" : null }],
            s => s with
            {
                RandomTokens = [new(["chip-a", "chip-b"], broken == "random" ? [[1, 1], [2, 1], [3, 1]] : [[1, 1]])],
                TokenPools = [new("chips", "签", ["chip-a", "chip-a"]) { FaceUpDefIds = broken == "pool" ? ["chip-b"] : null }]
            },
            Effect("draw", [RuleTiming.RoundEnd], broken switch
            {
                "case" => """[{"type":"drawPoolToken","pool":"chips","cases":{"chip-b":[{"type":"score","points":1}]}}]""",
                "missing" => """[{"type":"hidePoolTokens","pool":"absent"}]""",
                "side" => """[{"type":"flipToken","target":{"kind":"playerChoice","objectKind":"token","tokenSide":"top"}}]""",
                _ => """[{"type":"hidePoolTokens","pool":"chips"}]"""
            }));
        using var http = game.App.CreateClient();
        using var result = await http.PutAsJsonAsync("/api/packages/sides", package with { Id = "sides" }, game.Token);
        Assert.False(result.IsSuccessStatusCode);
        Assert.Contains(error, JsonDocument.Parse(await result.Content.ReadAsStringAsync(game.Token)).RootElement.GetProperty("error").GetString());
    }
}

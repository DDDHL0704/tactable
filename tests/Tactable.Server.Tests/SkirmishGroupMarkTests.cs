using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

// 开局双方选部署组：暗选后同时公开、组上暗放标记、按组标记改击败分。
public sealed class SkirmishGroupMarkTests
{
    // 双方依次选一组，都选完才放标记。
    private const string Pick = """
        [{"type":"forEachSeat","operations":[
           {"type":"choose","choiceId":"pick","required":true,"prompt":"选择本方一组","source":{"kind":"playerChoice","objectKind":"deploymentGroup","deploymentState":"army","relation":"ally"}},
           {"type":"collectTargets","storeAs":"picked","target":{"kind":"context","objectKind":"deploymentGroup","selector":"choice.pick"}}]},
         {"type":"forEachTarget","limit":2,"target":{"kind":"context","objectKind":"deploymentGroup","selector":"picked"},"operations":[
           {"type":"changeMarker","markerId":"scout","label":"侦察组","delta":1,
            "target":{"kind":"context","objectKind":"deploymentGroup","selector":"iteration.target"}}]}]
        """;

    private static EffectDef Effect(string id, string timing, string operations, string? conditions = null, string scenario = "supplies") =>
        new(id, 1, new("scenario", scenario), "triggered", [timing], JsonSerializer.Deserialize<EffectOp[]>(operations, Database.Json)!)
        {
            Conditions = conditions is null ? null : JsonSerializer.Deserialize<ConditionExpr>(conditions, Database.Json)
        };

    // 红方总费用低，由红方选先手。
    private static async Task<PackageDef> Package(Game game, params EffectDef[] effects)
    {
        var demo = await game.Demo();
        return demo with
        {
            Units = demo.Units.Select(u => u.Id == "p2-unit-3" ? u with { Cost = 9 } : u.Id == "p1-unit-3" ? u with { Cost = 4 } : u).ToArray(),
            Effects = effects
        };
    }

    // 手动击败不触发规则，用轮末效果击败先手选中的一枚。
    private static readonly EffectDef Kill = Effect("kill", RuleTiming.RoundEnd,
        """[{"type":"forEachSeat","limit":1,"operations":[{"type":"defeat","target":{"kind":"playerChoice","objectKind":"figure"}}]}]""");

    private static async Task<TableView> Defeat(Game game, string figureId)
    {
        await game.Red.Apply(new { type = "initiative.set", seat = "p1" }, game.Token);
        return await game.Choose(game.Red, await game.Red.Apply(new { type = "round.end" }, game.Token), figureId);
    }

    private static int Points(TableView view, string seat) => view.Trackers.Single(t => t.Id == $"vp-{seat}").Value;
    private static string[] Marked(TableView view, string id) =>
        view.Groups.Where(g => g.Markers?.Any(m => m.Id == id) == true).Select(g => g.Id).ToArray();

    [Theory]
    [InlineData(RuleTiming.SkirmishBeforeZones)]
    [InlineData(RuleTiming.SkirmishBeforeDeployment)]
    public async Task PicksStaySecretUntilBothSeatsChose(string timing)
    {
        await using var game = new Game();
        var package = await Package(game, Effect("pick", timing, Pick, scenario: "vault"));
        var supplies = package.Scenarios.Single(s => s.Id == "supplies");
        await game.JoinStandard(package with
        {
            // 效果只写在抽到的任务上，同一批次里就要生效。
            Scenarios = [supplies with { SkirmishMissionDecks = new() { ["p1"] = ["vault"], ["p2"] = ["vault"] } },
                supplies with { Id = "vault", Name = "库房" }]
        });
        var red = new[] { await game.Group("p1", 3), await game.Group("p1", 3) };
        var blue = new[] { await game.Group("p2", 3), await game.Group("p2", 3) };
        await game.Decks();
        await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        var prepared = await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token);
        // 建组日志本来就公开，只查选组之后的。
        var built = prepared.Log.Count;
        var view = await game.Choose(game.Red, prepared, "p1");
        if (timing == RuleTiming.SkirmishBeforeDeployment)
            view = await game.Choose(game.Red, view, "p1");
        Assert.Equal(red.Select(g => g.Id).Order(), view.Action.Choice!.Options!.Select(o => o.Id).Order());
        await game.Choose(game.Red, view, red[1].Id);
        // 蓝方还没选。双方的桌面和日志都看不出红方选了哪组。
        var other = await game.Restart();
        Assert.Empty(Marked(other, "scout"));
        Assert.DoesNotContain(other.Log.Skip(built), entry => entry.Text.Contains("侦察组") || entry.Text.Contains(red[1].Label));
        Assert.Equal(blue.Select(g => g.Id).Order(), other.Action.Choice!.Options!.Select(o => o.Id).Order());
        view = await game.Choose(game.Blue, other, blue[0].Id);
        Assert.Equal(new[] { red[1].Id, blue[0].Id }.Order(), Marked(view, "scout").Order());
        // 选完接着走原来的开局流程。
        view = await game.Red.View(v => v.Action.Choice?.Options is not null && Marked(v, "scout").Length == 2, game.Token);
        Assert.Equal(timing == RuleTiming.SkirmishBeforeZones, view.Action.Choice!.Options!.Any(o => o.Id == "p2"));
        view = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Empty(Marked(view, "scout"));
    }

    [Theory]
    [InlineData(true, 18)]
    [InlineData(false, 9)]
    public async Task MarkedGroupDoublesPointsForItsLastDefeat(bool marked, int points)
    {
        await using var game = new Game();
        await game.Join(await Package(game, Effect("pick", RuleTiming.SkirmishSetupComplete, Pick),
            Effect("double", RuleTiming.FigureDefeated, """[{"type":"doubleDefeatPoints"}]""", """
                {"type":"all","all":[{"type":"compare","ref":"defeat.lastInGroup","operator":"eq","value":true},
                  {"type":"markerCount","ref":"defeat.groupId","markerId":"scout","operator":"gte","value":1}]}
                """), Kill));
        await game.Group("p1", 3);
        var groups = new[] { await game.Group("p2", 3), await game.Group("p2", 3) };
        foreach (var index in new[] { 0, 1 })
            await game.Blue.Apply(new { type = "figure.move", figureId = groups[index].FigureIds[0], x = 11, y = 3 + index }, game.Token);
        var view = await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        view = await game.Choose(game.Red, view, view.Action.Choice!.Options!.Single().Id);
        await game.Choose(game.Blue, await game.Pending(game.Blue, view), groups[0].Id);
        view = await Defeat(game, groups[marked ? 0 : 1].FigureIds[0]);
        Assert.Equal(points, Points(view, "p1"));
        await game.Restart();
        view = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(0, Points(view, "p1"));
    }

    // 有标记组的棋子在场才得分；每击败目标组一枚，按单体费用得分。
    [Fact]
    public async Task GroupMarkerFiltersFiguresAndFigureCostScores()
    {
        await using var game = new Game();
        await game.Join(await Package(game, Effect("pick", RuleTiming.SkirmishSetupComplete, Pick),
            Effect("hunt", RuleTiming.FigureDefeated, """
                [{"type":"forEachSeat","operations":[{"type":"if",
                  "condition":{"type":"compare","ref":"defeat.figure.owner","operator":"neq","value":{"ref":"source.seat"}},
                  "then":[{"type":"score","points":{"ref":"defeat.figure.cost"}}]}]}]
                """, """{"type":"markerCount","ref":"defeat.groupId","markerId":"scout","operator":"gte","value":1}"""),
            Effect("upkeep", RuleTiming.RoundEnd, """
                [{"type":"forEachSeat","operations":[{"type":"if","condition":{"type":"hasTargets",
                  "target":{"kind":"all","objectKind":"figure","relation":"ally","groupMarker":"scout"}},
                  "then":[{"type":"score","points":2}]}]}]
                """), Kill));
        var red = new[] { await game.Group("p1", 3), await game.Group("p1", 3) };
        var blue = new[] { await game.Group("p2", 3), await game.Group("p2", 3) };
        await game.Red.Apply(new { type = "figure.move", figureId = red[0].FigureIds[0], x = 0, y = 3 }, game.Token);
        await game.Blue.Apply(new { type = "figure.move", figureId = blue[0].FigureIds[0], x = 11, y = 3 }, game.Token);
        await game.Blue.Apply(new { type = "figure.move", figureId = blue[1].FigureIds[0], x = 11, y = 4 }, game.Token);
        var view = await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        view = await game.Choose(game.Red, view, red[1].Id);
        await game.Choose(game.Blue, await game.Pending(game.Blue, view), blue[0].Id);
        // 红方的标记组不在场，只有蓝方得分。
        // 红方另得单体费用 9，加上全组被击败的 9。
        view = await Defeat(game, blue[0].FigureIds[0]);
        Assert.Equal((18, 2), (Points(view, "p1"), Points(view, "p2")));
    }

    [Fact]
    public async Task MarkedGroupStaysReadyAfterItsFirstActivationEachRound()
    {
        await using var game = new Game();
        await game.Join(await Package(game, Effect("pick", RuleTiming.SkirmishSetupComplete, Pick),
            Effect("again", RuleTiming.ActivationGroupEnd, """
                [{"type":"markOnce","key":"first","scope":"round","targetRef":"activation.groupId","limit":1,"onSuccess":[
                  {"type":"readyGroup","groupRef":"activation.groupId"}]}]
                """, """{"type":"markerCount","ref":"activation.groupId","markerId":"scout","operator":"gte","value":1}""")));
        var group = await game.Group("p1", 3);
        var other = await game.Group("p2", 3);
        await game.Red.Apply(new { type = "figure.move", figureId = group.FigureIds[0], x = 0, y = 3 }, game.Token);
        var view = await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        view = await game.Choose(game.Red, view, group.Id);
        await game.Choose(game.Blue, await game.Pending(game.Blue, view), other.Id);
        foreach (var activated in new[] { false, true })
        {
            await game.Red.Apply(new { type = "activation.start", groupId = group.Id }, game.Token);
            view = await game.Red.Apply(new { type = "activation.end" }, game.Token);
            Assert.Equal(activated, view.Groups.Single(g => g.Id == group.Id).Activated);
        }
        await game.Red.Apply(new { type = "round.end" }, game.Token);
        await game.Red.Apply(new { type = "initiative.set", seat = "p1" }, game.Token);
        await game.Red.Apply(new { type = "activation.start", groupId = group.Id }, game.Token);
        view = await game.Red.Apply(new { type = "activation.end" }, game.Token);
        Assert.False(view.Groups.Single(g => g.Id == group.Id).Activated);
    }

    [Fact]
    public async Task SecretMarkersShowOnlyToTheirSeatUntilTheGroupFalls()
    {
        await using var game = new Game();
        await game.Join(await Package(game, Effect("hide", RuleTiming.SkirmishSetupComplete, """
                [{"type":"forEachSeat","limit":1,"operations":[
                  {"type":"placeSecretMarkers","target":{"kind":"playerChoice","objectKind":"deploymentGroup","deploymentState":"army","relation":"ally"},
                   "markers":[{"markerId":"trap","label":"陷阱"},{"markerId":"cache","label":"储备","optional":true},
                     {"markerId":"cache","label":"储备","optional":true}]}]}]
                """),
            Effect("reveal", RuleTiming.FigureDefeated, """
                [{"type":"revealSecretMarkers","target":{"kind":"context","objectKind":"deploymentGroup","selector":"defeat.groupId"}},
                 {"type":"if","condition":{"type":"markerCount","ref":"defeat.groupId","markerId":"trap","operator":"gte","value":1},
                  "then":[{"type":"forEachSeat","operations":[{"type":"if",
                    "condition":{"type":"compare","ref":"defeat.figure.owner","operator":"neq","value":{"ref":"source.seat"}},
                    "then":[{"type":"score","points":10}]}]}]}]
                """, """{"type":"compare","ref":"defeat.lastInGroup","operator":"eq","value":true}"""), Kill));
        var groups = new[] { await game.Group("p1", 3), await game.Group("p1", 3), await game.Group("p1", 3) };
        await game.Group("p2", 3);
        foreach (var index in new[] { 0, 1 })
            await game.Red.Apply(new { type = "figure.move", figureId = groups[index].FigureIds[0], x = 0, y = 3 + index }, game.Token);
        SecretMarkerView[]? Secret(TableView table, int index) => table.Groups.Single(g => g.Id == groups[index].Id).SecretMarkers;
        var view = await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        Assert.Contains("陷阱", view.Action.Choice!.Prompt);
        // 先选靠后的组，好看出记录有没有跟着选的先后走。
        view = await game.Choose(game.Red, view, groups[1].Id);
        // 选过的组不再列出。没全部选完时，对手看不到先选了哪一组，重启后也一样。
        Assert.DoesNotContain(view.Action.Choice!.Options!, option => option.Id == groups[1].Id);
        Assert.Contains("储备", view.Action.Choice.Prompt);
        var waiting = await game.Restart();
        Assert.Equal(0, waiting.Action.Choice!.OptionCount);
        Assert.All(waiting.Groups, group => Assert.Null(group.SecretMarkers));
        Assert.DoesNotContain("陷阱", JsonSerializer.Serialize(waiting, Database.Json));
        view = await game.Choose(game.Red, view, groups[0].Id);
        view = await game.Choose(game.Red, view, "@skip");
        Assert.Contains($"在 {groups[0].Label}、{groups[1].Label} 上各暗放 1 枚标记", view.Log.Last(l => l.Text.Contains("暗放")).Text);
        Assert.Equal([("cache", "储备")], Secret(view, 0)!.Select(m => (m.Id!, m.Label!)));
        Assert.Equal([("trap", "陷阱")], Secret(view, 1)!.Select(m => (m.Id!, m.Label!)));
        Assert.Null(Secret(view, 2));

        var blue = await game.Restart();
        foreach (var index in new[] { 0, 1 })
            Assert.Equal([(null, null)], Secret(blue, index)!.Select(m => (m.Id, m.Label)));
        var json = JsonSerializer.Serialize(blue, Database.Json);
        Assert.DoesNotContain("陷阱", json);
        Assert.DoesNotContain("储备", json);
        Assert.DoesNotContain("\"trap\"", json);
        // 全灭时揭示，变成普通的组标记。
        var fallen = await Defeat(game, groups[0].FigureIds[0]);
        Assert.Null(Secret(fallen, 0));
        Assert.Equal([groups[0].Id], Marked(fallen, "cache"));
        Assert.Equal(4, Points(fallen, "p2"));
        // 场上只剩最后一枚，轮末必发效果直接击败它。
        await game.Red.Apply(new { type = "initiative.set", seat = "p1" }, game.Token);
        view = await game.Red.Apply(new { type = "round.end" }, game.Token);
        Assert.Null(view.Action.Choice);
        Assert.True(view.Figures.Single(f => f.Id == groups[1].FigureIds[0]).Defeated);
        Assert.Equal(4 + 4 + 10, Points(view, "p2"));
        view = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(("trap", 4), (Secret(view, 1)!.Single().Id, Points(view, "p2")));
        blue = await game.Blue.View(v => v.Seq >= view.Seq, game.Token);
        Assert.Null(Secret(blue, 1)!.Single().Id);
    }

    [Theory]
    [InlineData("round.end", """{"type":"doubleDefeatPoints"}""")]
    [InlineData("round.end", """{"type":"placeSecretMarkers","markers":[{"markerId":"trap","label":"陷阱"}],"target":{"kind":"playerChoice","objectKind":"figure"}}""")]
    [InlineData("round.end", """{"type":"placeSecretMarkers","markers":[{"markerId":"trap"}],"target":{"kind":"playerChoice","objectKind":"deploymentGroup"}}""")]
    [InlineData("round.end", """{"type":"score","points":1,"per":{"kind":"all","objectKind":"token","groupMarker":"scout"}}""")]
    public async Task RejectsInvalidDefinitions(string timing, string operation)
    {
        await using var game = new Game();
        var package = await Package(game, Effect("bad", timing, $"[{operation}]"));
        await Assert.ThrowsAnyAsync<Exception>(() => game.Join(package));
    }
}

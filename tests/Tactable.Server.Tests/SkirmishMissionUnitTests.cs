using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

// 任务里半路加入一方的单位：普通部署组，或不算部署组的随行单位。
public sealed class SkirmishMissionUnitTests
{
    // 轮初控制营房的一方把向导带走，轮末得 6 分。向导被击败时对方得 10 分。
    private const string Join = """
        {"id":"join","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["round.start"],"operations":[{"type":"forEachSeat","operations":[
            {"type":"if","condition":{"type":"regionControlled","ref":"camp","value":"owner"},"then":[
              {"type":"forEachTarget","limit":1,"target":{"kind":"all","objectKind":"token","tokenDefIds":["guide"]},"operations":[
                {"type":"tokenToUnit","unitDefId":"guide-unit"},
                {"type":"resource","resourceId":"joined","delta":1,"target":"owner"}]}]}]}]}
        """;

    private const string Keep = """
        {"id":"keep","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["round.end"],"operations":[{"type":"forEachSeat","operations":[
            {"type":"score","points":{"ref":"joined","multiplier":6}}]}]}
        """;

    private const string Lost = """
        {"id":"lost","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["figure.defeated"],"conditions":{"type":"tag","ref":"defeat.figure","tag":"guide"},
          "operations":[{"type":"forEachSeat","operations":[
            {"type":"if","condition":{"type":"counter","ref":"joined","operator":"eq","value":0},"then":[{"type":"score","points":10}]}]}]}
        """;

    private const string Trap = """
        {"id":"trap","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["round.end"],
          "operations":[{"type":"forEachTarget","limit":8,"target":{"kind":"all","objectKind":"figure","tags":["guide"]},
            "operations":[{"type":"damage","amount":8}]}]}
        """;

    // 开局把同色的向导换成随行单位。
    private const string Escort = """
        {"id":"escort","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["skirmish.setupComplete"],"operations":[{"type":"forEachSeat","operations":[
            {"type":"forEachTarget","limit":8,"target":{"kind":"all","objectKind":"token","tokenDefIds":["guide"],"relation":"ally"},
              "operations":[{"type":"tokenToUnit","unitDefId":"guide-unit","companion":true}]}]}]}
        """;

    // 轮末每有一名向导得 1 分，再把它移动至多 4 格，走到另一枚友军旁边。
    private const string Walk = """
        {"id":"walk","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["round.end"],"operations":[{"type":"forEachSeat","operations":[
            {"type":"score","points":1,"per":{"kind":"all","objectKind":"figure","relation":"ally","includeSelf":true,"tags":["guide"]}},
            {"type":"forEachTarget","limit":8,"target":{"kind":"all","objectKind":"figure","relation":"ally","includeSelf":true,"tags":["guide"]},
              "operations":[{"type":"move","mode":"voluntarySpaces","points":4,"allowStay":true,"resolveMovementHooks":true,
                "target":{"kind":"context","objectKind":"figure","selector":"iteration.target"},
                "destination":{"kind":"playerChoice","objectKind":"space",
                  "nearFigure":{"kind":"adjacent","objectKind":"figure","relation":"ally","includeSelf":true,"excludeRef":"iteration.target"}}}]}]}]}
        """;

    private const string Leave = """
        {"id":"leave","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["figure.enterSpace"],"operations":[{"type":"forEachSeat","operations":[
            {"type":"forEachTarget","limit":8,"target":{"kind":"region","selector":"exit","objectKind":"figure","relation":"ally","includeSelf":true,"tags":["guide"]},
              "operations":[{"type":"removeMissionUnit"},{"type":"score","points":5}]}]}]}
        """;

    private static async Task<PackageDef> Package(Game game, ScenarioToken[] tokens, params string[] effects)
    {
        var demo = await game.Demo();
        var model = demo.Units.Single(unit => unit.Id == "p1-unit-3");
        return demo with
        {
            Tokens = [.. demo.Tokens, new("guide", "向导", "#808080", null)],
            Units = [.. demo.Units.Select(unit => unit with { Defense = [] }), model with
            {
                Id = "guide-unit", Name = "向导", NameZh = null, Cost = 0, Health = 8, Speed = 4, Tags = ["guide"], Defense = [],
                HasDeploymentCard = false, Mode = "skirmish", Side = null
            }],
            Scenarios = demo.Scenarios.Select(s => s.Id != "supplies" ? s : s with
            {
                Tokens = tokens, Trackers = [new("joined", "带走向导", null, true, 0)],
                Regions = [new("camp", "营房", null, [[4, 5], [5, 5], [5, 6]], null), new("exit", "出口", null, [[8, 1]], null)]
            }).ToArray(),
            Effects = effects.Select(json => JsonSerializer.Deserialize<EffectDef>(json, Database.Json)!).ToArray()
        };
    }

    private static int Points(TableView view, string seat) => view.Trackers.Single(t => t.Id == $"vp-{seat}").Value;

    private static async Task<string> Place(Game game, string owner, int unit, int x, int y)
    {
        var group = await game.Group(owner, unit);
        await (owner == "p1" ? game.Red : game.Blue).Apply(
            new { type = "figure.move", figureId = group.FigureIds[0], x, y }, game.Token);
        return group.FigureIds[0];
    }

    [Theory]
    [InlineData(4, 5, 5, 5, true)]
    [InlineData(4, 5, 5, 5, false)]   // 标记所在格空着
    [InlineData(5, 5, null, null, false)] // 被占了就选最近的空位
    public async Task ControllingSideGainsAFullGroupOnce(int x, int y, int? unitX, int? unitY, bool neutral)
    {
        await using var game = new Game();
        var package = await Package(game, [new("guide", 5, 5)], Join, Keep, Lost);
        await game.Join(package with
        {
            Tokens = package.Tokens.Select(t => t.Id == "guide" ? t with { NeutralFigure = neutral } : t).ToArray()
        });
        var owner = await Place(game, "p1", 3, x, y);
        await Place(game, "p2", 3, 11, 5);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var released = await game.Red.Apply(new { type = "round.end" }, game.Token);
        if (released.Action.Choice?.Options is not null || unitX is null)
            released = await game.Choose(game.Red, released.Action.Choice?.Options is null ? await game.Pending(game.Red, released) : released, "cell:5:6");

        var unit = released.Figures.Single(f => f.UnitDefId == "guide-unit");
        Assert.Equal(("p1", unitX ?? 5, unitY ?? 6), (unit.Owner, unit.X, unit.Y));
        Assert.Empty(released.Tokens);
        Assert.False(released.Groups.Single(g => g.Id == unit.GroupId).SeatCompanion);
        Assert.Equal(0, Points(released, "p1"));

        // 重启后仍在，单独成组，本轮就能激活。
        await game.Restart();
        if (released.Initiative == "p2")
        {
            await game.Blue.Apply(new { type = "activation.start", groupId = released.Groups.Single(g => g.Owner == "p2").Id }, game.Token);
            await game.Blue.Apply(new { type = "activation.end" }, game.Token);
        }
        var active = await game.Red.Apply(new { type = "activation.start", groupId = unit.GroupId }, game.Token);
        Assert.Equal(unit.GroupId, active.Activation!.GroupId);
        await game.Red.Apply(new { type = "activation.end" }, game.Token);
        var kept = await game.Red.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal((6, 0), (Points(kept, "p1"), Points(kept, "p2")));

        // 自己的部署组全灭，向导还在，不算输。
        var alone = await game.Red.Apply(new { type = "figure.defeat", figureId = owner }, game.Token);
        Assert.Null(alone.SkirmishResult);
        Assert.NotNull(alone.Figures.Single(f => f.Id == unit.Id).X);
    }

    [Fact]
    public async Task OpponentScoresWhenTheReleasedUnitFalls()
    {
        await using var game = new Game();
        await game.Join(await Package(game, [new("guide", 5, 5)], Join, Lost, Trap));
        await Place(game, "p1", 3, 4, 5);
        await Place(game, "p2", 3, 11, 5);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        await game.Red.Apply(new { type = "round.end" }, game.Token);
        var fallen = await game.Red.Apply(new { type = "round.end" }, game.Token);
        Assert.True(fallen.Figures.Single(f => f.UnitDefId == "guide-unit").Defeated);
        Assert.Equal((0, 10), (Points(fallen, "p1"), Points(fallen, "p2")));
    }

    [Fact]
    public async Task EscortsJoinTheirZoneOwnerWithoutCountingAsAGroup()
    {
        await using var game = new Game();
        await game.Join(await Package(game, [new("guide", 3, 1) { Zone = "p1" }, new("guide", 6, 1) { Zone = "p2" }], Escort, Walk, Leave));
        await Place(game, "p1", 3, 1, 1);
        await Place(game, "p2", 3, 9, 1);
        var ready = await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var escorts = ready.Figures.Where(f => f.UnitDefId == "guide-unit").ToArray();
        Assert.Equal(["p1", "p2"], escorts.Select(f => f.Owner).Order());
        Assert.All(escorts, f => Assert.True(ready.Groups.Single(g => g.Id == f.GroupId).SeatCompanion));
        var refused = await game.Red.Do(new { type = "activation.start", groupId = escorts.Single(f => f.Owner == "p1").GroupId,
            seq = ready.Seq, requestId = Guid.NewGuid().ToString("N") }, game.Token);
        Assert.False(refused.Ok);

        // 红方先到 40 分，但蓝方的向导同时走出去，一起算完是蓝方多。
        await game.Red.Apply(new { type = "tracker.adjust", trackerId = "vp-p1", delta = 39 }, game.Token);
        await game.Red.Apply(new { type = "tracker.adjust", trackerId = "vp-p2", delta = 36 }, game.Token);
        var asked = await game.Blue.Apply(new { type = "round.end" }, game.Token);
        foreach (var seat in new[] { asked.Initiative, asked.Initiative == "p1" ? "p2" : "p1" })
        {
            var player = seat == "p1" ? game.Red : game.Blue;
            if (asked.Action.Choice?.Options is null)
                asked = await game.Pending(player, asked);
            Assert.Null(asked.SkirmishResult);
            var options = asked.Action.Choice!.Options!.Select(o => o.Id).ToArray();
            // 自己旁边的空格不算“友军旁边”。
            Assert.DoesNotContain(seat == "p1" ? "cell:4:2" : "cell:6:2", options);
            asked = await game.Choose(player, asked, seat == "p1" ? "cell:2:1" : "cell:8:1");
        }
        Assert.Equal((40, 42), (Points(asked, "p1"), Points(asked, "p2")));
        Assert.Equal("p2", asked.SkirmishResult!.Winner);
        Assert.Equal("p1", Assert.Single(asked.Figures, f => f.UnitDefId == "guide-unit").Owner);

        await game.Restart();
        var undone = await game.Blue.Apply(new { type = "undo" }, game.Token);
        while (undone.Figures.Count(f => f.UnitDefId == "guide-unit") == 1)
            undone = await game.Blue.Apply(new { type = "undo" }, game.Token);
        Assert.Null(undone.SkirmishResult);
    }

    // 回合末五名向导各走 4 格，进格效果在同一次结算里触发 20 次。
    [Fact]
    public async Task SeveralEscortsCanWalkInOneRoundEnd()
    {
        const string march = """
            {"id":"march","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"triggered","timing":["round.end"],"operations":[
                {"type":"forEachTarget","limit":8,"target":{"kind":"all","objectKind":"figure","tags":["guide"]},
                  "operations":[{"type":"move","mode":"voluntarySpaces","points":4,"allowStay":true,"resolveMovementHooks":true,
                    "target":{"kind":"context","objectKind":"figure","selector":"iteration.target"},
                    "destination":{"kind":"playerChoice","objectKind":"space"}}]}]}
            """;
        const string step = """
            {"id":"step","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"triggered","timing":["figure.enterSpace"],"conditions":{"type":"tag","ref":"movement.figure","tag":"guide"},
              "operations":[{"type":"forEachSeat","operations":[{"type":"score","points":1}]}]}
            """;
        int[] columns = [0, 1, 3, 5, 10];
        await using var game = new Game();
        await game.Join(await Package(game, columns.Select(x => new ScenarioToken("guide", x, 0) { Zone = "p1" }).ToArray(), Escort, march, step));
        await Place(game, "p1", 3, 2, 8);
        await Place(game, "p2", 3, 9, 8);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var view = await game.Red.Apply(new { type = "round.end" }, game.Token);
        foreach (var _ in columns)
        {
            if (view.Action.Choice?.Options is null)
                view = await game.Pending(game.Red, view);
            // 行走顺序跟着随机编号变。向导可以同格，不用避开先走的。
            var cell = view.Action.Choice!.Options!.First(o => columns.Any(x => o.Id == $"cell:{x}:4"));
            view = await game.Choose(game.Red, view, cell.Id);
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(columns.Length, view.Figures.Count(f => f.UnitDefId == "guide-unit" && f.Y == 4));
        Assert.Equal((20, 20), (Points(view, "p1"), Points(view, "p2")));

        await game.Restart();
        var undone = await game.Red.Apply(new { type = "undo" }, game.Token);
        while (undone.Figures.Any(f => f.UnitDefId == "guide-unit" && f.Y != 0))
            undone = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(0, Points(undone, "p1"));
    }

    [Fact]
    public async Task LosingAnEscortDoesNotEndTheGameOrAwardAGroup()
    {
        await using var game = new Game();
        await game.Join(await Package(game, [new("guide", 3, 1) { Zone = "p1" }], Escort));
        var red = await Place(game, "p1", 3, 1, 1);
        await Place(game, "p2", 3, 9, 1);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        // 只剩随行单位时照样判负。
        var ended = await game.Blue.Apply(new { type = "figure.defeat", figureId = red }, game.Token);
        Assert.Equal(("p2", "elimination"), (ended.SkirmishResult!.Winner, ended.SkirmishResult.Reason));
    }

    [Theory]
    [InlineData("p1-unit-3")]
    [InlineData("missing")]
    public async Task OnlyUnitsWithoutADeploymentCardCanJoin(string unitDefId)
    {
        await using var game = new Game();
        var package = await Package(game, [], "{\"id\":\"bad\",\"schemaVersion\":1,\"source\":{\"kind\":\"scenario\",\"ref\":\"supplies\"},"
            + "\"mode\":\"triggered\",\"timing\":[\"round.end\"],\"operations\":[{\"type\":\"tokenToUnit\",\"unitDefId\":\"" + unitDefId
            + "\",\"target\":{\"kind\":\"playerChoice\",\"objectKind\":\"token\"}}]}");
        using var http = game.App.CreateClient();
        using var response = await http.PutAsJsonAsync("/api/packages/invalid-unit", package with { Id = "invalid-unit" }, game.Token);
        Assert.False(response.IsSuccessStatusCode);
        Assert.Contains("unitDefId", await response.Content.ReadAsStringAsync(game.Token));
    }
}

using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

public sealed class SkirmishMissionActionTests
{
    // 每组每轮可和相邻的信标互动一次，得 2 分。
    private const string Contact = """
        {"id":"contact","schemaVersion":1,"nameZh":"联络",
          "source":{"kind":"scenario","ref":"supplies","activationActor":true},
          "mode":"activated","timing":["effect.activate"],
          "cost":{"type":"action","amount":1},"limits":{"perRoundPerGroup":1},
          "conditions":{"type":"all","all":[
            {"type":"canInteract","ref":"source.figure"},
            {"type":"hasTargets","target":{"kind":"range","anchor":"source.figure","range":1,
              "objectKind":"token","tokenDefIds":["beacon"]}}]},
          "operations":[{"type":"score","points":2,"reason":"联络"}]}
        """;

    // 和相邻的信标互动，大厅里的棋子各受 2 点伤害。每个信标每轮只能用一次。
    private const string Vent = """
        {"id":"vent","schemaVersion":1,"nameZh":"排气",
          "source":{"kind":"scenario","ref":"supplies","activationActor":true},
          "mode":"activated","timing":["effect.activate"],
          "cost":{"type":"action","amount":1},
          "conditions":{"type":"all","all":[
            {"type":"canInteract","ref":"source.figure"},
            {"type":"hasTargets","target":{"kind":"range","anchor":"source.figure","range":1,
              "objectKind":"token","tokenDefIds":["beacon"],"withoutMark":"vented"}}]},
          "operations":[
            {"type":"choose","choiceId":"panel","prompt":"选择信标","required":true,
              "source":{"kind":"playerChoice","anchor":"source.figure","range":1,
                "objectKind":"token","tokenDefIds":["beacon"],"withoutMark":"vented"}},
            {"type":"markOnce","key":"vented","scope":"round","per":"effect","limit":1,"targetRef":"choice.panel",
              "onSuccess":[{"type":"forEachTarget","limit":32,
                "target":{"kind":"region","selector":"hall","objectKind":"figure"},
                "operations":[{"type":"damage","amount":2}]}]}]}
        """;

    private const string CannotInteract = """
        {"id":"clumsy","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-3"},
          "mode":"passive","timing":["interact.check"],"operations":[{"type":"blockInteraction"}]}
        """;

    private const string Report = """
        {"id":"report","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
          "mode":"triggered","timing":["interact.after"],"operations":[{"type":"score","points":3}]}
        """;

    // 标记只有在任务会响应互动时才列成互动目标。终端只看控制权，从不列出。
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TokensAreInteractableOnlyWhenTheMissionResponds(bool responds)
    {
        await using var game = new Game();
        var package = await Package(game, responds ? [Report] : []);
        await game.Join(package with
        {
            Tokens = [.. package.Tokens, new("terminal", "终端", "#4080c0", null)],
            Scenarios = package.Scenarios.Select(s => s.Id != "supplies" ? s : s with
                { Tokens = [new("beacon", 1, 0), new("terminal", 3, 0)] }).ToArray()
        });
        var group = await Place(game, "p1", 3, (2, 0));
        await Place(game, "p2", 3, (9, 8));
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var view = await Activate(game, group);
        string Id(string defId) => view.Tokens.Single(t => t.DefId == defId).Id;
        var targets = view.Action.Available.Where(o => o.Type == "interact" && o.Enabled).SelectMany(o => o.TargetIds!).ToArray();
        Assert.Equal(responds ? [Id("beacon")] : [], targets);
        foreach (var defId in new[] { "terminal", "beacon" })
        {
            var result = await game.Red.Do(new { type = "interact", figureId = group.FigureIds[0],
                target = new { kind = "token", id = Id(defId) }, seq = view.Seq, requestId = Guid.NewGuid().ToString("N") }, game.Token);
            Assert.Equal(responds && defId == "beacon", result.Ok);
        }
        // 被拒的操作不推新画面，只有互动成功时才等。
        if (responds)
            Assert.Equal(3, Points(await game.Red.View(v => v.Seq > view.Seq, game.Token)));
    }

    private static async Task<PackageDef> Package(Game game, params string[] effects)
    {
        var demo = await game.Demo();
        return demo with
        {
            Units = demo.Units.Select(u => u.Id == "p1-unit-1" ? u with { Figures = 2 } : u).ToArray(),
            Scenarios = demo.Scenarios.Select(s => s.Id != "supplies" ? s : s with
            {
                Tokens = [new("beacon", 1, 0), new("beacon", 3, 0)],
                Regions = [new("hall", "大厅", null, [[8, 0], [9, 0]], null)]
            }).ToArray(),
            Effects = effects.Select(json => JsonSerializer.Deserialize<EffectDef>(json, Database.Json)!).ToArray()
        };
    }

    private static async Task<GroupView> Place(Game game, string owner, int unit, params (int X, int Y)[] cells)
    {
        var group = await game.Group(owner, unit);
        for (var i = 0; i < cells.Length; i++)
            await (owner == "p1" ? game.Red : game.Blue).Apply(new { type = "figure.move",
                figureId = group.FigureIds[i], x = cells[i].X, y = cells[i].Y }, game.Token);
        return group;
    }

    private static Task<TableView> Activate(Game game, GroupView group, int figure = 0) => game.Red.Apply(new
        { type = "activation.start", groupId = group.Id, figureId = group.FigureIds[figure] }, game.Token);

    private static string? Ability(TableView view) =>
        view.Action.Available.SingleOrDefault(item => item.Type == "effect.activate")?.Id;

    private static int Points(TableView view) => view.Trackers.Single(t => t.Id == "vp-p1").Value;

    [Fact]
    public async Task CompanionCannotInteractButMaySpendMovementOnASharedBeacon()
    {
        await using var game = new Game();
        var package = await Package(game, Contact, Report, """
            {"id":"deploy","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-3"},
             "mode":"triggered","timing":["activation.start"],
             "operations":[{"type":"deployCompanion","unitDefId":"helper","owner":{"kind":"self"}}]}
            """, """
            {"id":"assist","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-3"},
             "mode":"triggered","timing":["activation.start"],"operations":[{"type":"insertCompanionActivation"}]}
            """, """
            {"id":"collect","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies","activationActor":true},
             "mode":"activated","timing":["effect.activate"],"cost":{"type":"action","amount":0,"movementPoints":2},
             "conditions":{"type":"hasTargets","target":{"kind":"adjacent","anchor":"source.figure",
               "objectKind":"token","tokenDefIds":["beacon"]}},
             "operations":[{"type":"score","points":2,"reason":"取件"}]}
            """);
        var helper = package.Units.Single(u => u.Id == "p1-unit-3") with { Id = "helper", Name = "小助手" };
        await game.Join(package with
        {
            Units = [.. package.Units, helper],
            Scenarios = package.Scenarios.Select(s => s.Id == "supplies" ? s with
                { Tokens = [new("beacon", 5, 4)] } : s).ToArray()
        });
        var host = await Place(game, "p1", 3, (5, 4));
        await Place(game, "p2", 3, (9, 8));
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var view = await Activate(game, host);
        var id = view.Figures.Single(f => f.UnitDefId == "helper").Id;
        Assert.Equal(id, view.Activation!.FigureId);
        Assert.Null(Ability(view));
        Assert.DoesNotContain(view.Action.Available, option => option.Type == "interact" && option.Enabled);
        Assert.False((await game.Red.Do(new { type = "interact", figureId = id,
            target = new { kind = "token", id = view.Tokens.Single().Id } }, game.Token)).Ok);
        Assert.False((await game.Red.Do(new { type = "door.toggle", figureId = id, edgeId = "v:6,4" }, game.Token)).Ok);
        var move = await game.Red.Apply(new { type = "action.move" }, game.Token);
        var effectId = Assert.IsType<string>(Ability(move));
        var used = await game.Red.Apply(new { type = "effect.activate", effectId }, game.Token);
        Assert.Equal(2, Points(used));
        Assert.Equal(move.Action.MovementPoints - 2, used.Action.MovementPoints);
    }

    [Fact]
    public async Task GroupSharesOneMissionInteractionPerRound()
    {
        await using var game = new Game();
        await game.Join(await Package(game, Contact));
        var group = await Place(game, "p1", 1, (0, 0), (1, 1));
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var first = await Activate(game, group);
        var effectId = Assert.IsType<string>(Ability(first));
        var used = await game.Red.Apply(new { type = "effect.activate", effectId }, game.Token);
        Assert.Equal(2, Points(used));
        Assert.Equal(first.Action.ActionsLeft - 1, used.Action.ActionsLeft);
        Assert.Null(Ability(used));

        // 同组另一枚棋子也不能再用，重启后仍然如此。
        await game.Restart();
        var second = await game.Red.Apply(new { type = "activation.figure", figureId = group.FigureIds[1] }, game.Token);
        Assert.Null(Ability(second));
        Assert.Equal(2, Points(second));
    }

    // 任务效果不在公开内容包里，说明和费用要跟着按钮一起给。
    [Theory]
    [InlineData("""{"type":"action","amount":1}""", "联络", "1 个行动")]
    [InlineData("""{"type":"action","amount":2}""", "联络", "2 个行动")]
    [InlineData("""{"type":"action","amount":1}""", "联络（1 个行动）", null)]
    public async Task MissionActionsTellTheirTextAndCost(string cost, string name, string? expected)
    {
        await using var game = new Game();
        await game.Join(await Package(game, Contact.Replace("""{"type":"action","amount":1}""", cost)
            .Replace("\"nameZh\":\"联络\"", $"\"nameZh\":\"{name}\",\"textZh\":\"和相邻的信标联络，得 2 分。\"")));
        var group = await Place(game, "p1", 1, (0, 0));
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var view = await Activate(game, group);
        var option = Assert.Single(view.Action.Available, item => item.Type == "effect.activate");
        Assert.Equal(name, option.Label);
        Assert.Equal("和相邻的信标联络，得 2 分。", option.Description);
        Assert.Equal(expected, option.Cost);
    }

    [Fact]
    public async Task UndoRestoresTheGroupLimit()
    {
        await using var game = new Game();
        await game.Join(await Package(game, Contact));
        var group = await Place(game, "p1", 1, (0, 0));
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var effectId = Ability(await Activate(game, group));
        await game.Red.Apply(new { type = "effect.activate", effectId }, game.Token);
        var undone = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(0, Points(undone));
        Assert.Equal(effectId, Ability(undone));
    }

    [Fact]
    public async Task EachTokenCanBeUsedOncePerRound()
    {
        await using var game = new Game();
        await game.Join(await Package(game, Vent));
        // 站在 (2,0) 时两个信标都相邻。
        var group = await Place(game, "p1", 3, (2, 0));
        var hall = await Place(game, "p2", 3, (8, 0));
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var ready = await Activate(game, group);
        var effectId = Assert.IsType<string>(Ability(ready));
        var beacons = ready.Tokens.Select(token => token.Id).ToArray();

        var asked = await game.Red.Apply(new { type = "effect.activate", effectId }, game.Token);
        Assert.Equal(beacons.Order(), asked.Action.Choice!.Options!.Select(option => option.Id).Order());
        var first = await game.Choose(game.Red, asked, beacons[0]);
        Assert.Equal(2, first.Figures.Single(f => f.Id == hall.FigureIds[0]).Damage);
        Assert.Equal(0, first.Figures.Single(f => f.Id == group.FigureIds[0]).Damage);

        // 第二次只剩另一个信标可选。两个都用过后不再提供。
        asked = await game.Red.Apply(new { type = "effect.activate", effectId }, game.Token);
        Assert.Equal([beacons[1]], asked.Action.Choice!.Options!.Select(option => option.Id));
        var second = await game.Choose(game.Red, asked, beacons[1]);
        Assert.Equal(4, second.Figures.Single(f => f.Id == hall.FigureIds[0]).Damage);
        Assert.Null(Ability(second));
    }

    [Theory]
    [InlineData(false, 0, true)]
    [InlineData(true, 0, false)] // 不能互动的棋子
    [InlineData(false, 6, false)] // 不相邻
    public async Task InteractionIsOfferedOnlyWhenTheFigureCanReachAndInteract(bool blocked, int x, bool offered)
    {
        await using var game = new Game();
        await game.Join(await Package(game, blocked ? [Contact, CannotInteract] : [Contact]));
        var group = await Place(game, "p1", 3, (x, 0));
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        Assert.Equal(offered, Ability(await Activate(game, group)) is not null);
    }

    [Theory]
    [InlineData("""{"id":"loop","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-3"},"mode":"passive","timing":["interact.check"],"conditions":{"type":"not","not":{"type":"canInteract","ref":"source.figure"}},"operations":[{"type":"blockInteraction"}]}""", "canInteract")]
    [InlineData("""{"id":"limit","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},"mode":"triggered","timing":["round.end"],"limits":{"perRoundPerGroup":1},"operations":[{"type":"score","points":1}]}""", "perRoundPerGroup")]
    public async Task InvalidLimitsAreRejected(string effect, string expected)
    {
        await using var game = new Game();
        var package = await Package(game, effect);
        using var http = game.App.CreateClient();
        using var response = await http.PutAsJsonAsync("/api/packages/invalid-action", package with { Id = "invalid-action" }, game.Token);
        Assert.False(response.IsSuccessStatusCode);
        Assert.Contains(expected, await response.Content.ReadAsStringAsync(game.Token));
    }
}

using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

// 任务改动开局部署：双方轮流各摆一组，或先把一部分组放在一旁。
public sealed class SkirmishGroupDeploymentTests
{
    private static EffectDef Effect(string id, string timing, string operations, string? conditions = null) =>
        new(id, 1, new("scenario", "supplies"), "triggered", [timing], JsonSerializer.Deserialize<EffectOp[]>(operations, Database.Json)!)
        {
            Conditions = conditions is null ? null : JsonSerializer.Deserialize<ConditionExpr>(conditions, Database.Json)
        };

    // 红方总费用低，由红方选先手。
    private static async Task<PackageDef> Package(Game game, Func<ScenarioDef, ScenarioDef> change, params EffectDef[] effects)
    {
        var demo = await game.Demo();
        return demo with
        {
            Units = demo.Units.Select(u => u.Id == "p2-unit-3" ? u with { Cost = 9 } : u.Id == "p1-unit-3" ? u with { Cost = 4 } : u).ToArray(),
            Scenarios = demo.Scenarios.Select(s => s.Id == "supplies" ? change(s) : s).ToArray(),
            Effects = effects
        };
    }

    private static async Task<TableView> Place(Game game, TableSession player, TableView view, string? cell = null)
    {
        view = await Mine(game, player, view);
        Assert.NotNull(view.Action.Choice!.Placement);
        return await game.Choose(player, view, cell ?? view.Action.Choice.Options![0].Id);
    }

    private static async Task<TableView> Mine(Game game, TableSession player, TableView view) =>
        view.Action.Choice?.Options is not null ? view : await game.Pending(player, view);

    private static string[] Options(TableView view) => view.Action.Choice!.Options!.Select(o => o.Id).ToArray();

    [Fact]
    public async Task SeatsTakeTurnsDeployingGroupsAndTheShorterSideMayPass()
    {
        await using var game = new Game();
        await game.JoinStandard(await Package(game, s => s with { AlternateDeployment = true }));
        var red = await game.Group("p1", 3);
        var blue = new[] { await game.Group("p2", 3), await game.Group("p2", 3), await game.Group("p2", 3) };
        await game.Decks();
        await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        var view = await game.Choose(game.Red, await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token), "p1");
        view = await game.Choose(game.Red, view, "p1");
        // 红方只剩一组，比对方少，可以让过。
        Assert.Equal([red.Id, "@pass"], Options(view));
        view = await game.Choose(game.Red, view, "@pass");
        view = await Mine(game, game.Blue, view);
        Assert.Equal(blue.Select(g => g.Id), Options(view));
        view = await game.Choose(game.Blue, view, blue[1].Id);
        Assert.Equal(blue[1].FigureIds[0], view.Action.Choice!.Placement!.FigureId);
        view = await Place(game, game.Blue, view);
        Assert.All(view.Figures.Where(f => f.Id != blue[1].FigureIds[0]), f => Assert.Null(f.X));

        // 摆到一半重启，仍记得轮到谁。
        view = await game.Restart();
        view = await game.Pending(game.Red, view);
        Assert.Equal([red.Id, "@pass"], Options(view));
        var redCell = await game.Choose(game.Red, view, red.Id);
        view = await Place(game, game.Red, redCell);
        view = await Mine(game, game.Blue, view);
        Assert.Equal([blue[0].Id, blue[2].Id], Options(view));
        view = await Place(game, game.Blue, await game.Choose(game.Blue, view, blue[2].Id));
        // 红方已摆完，蓝方连着摆，只剩一组时不再询问。
        view = await Place(game, game.Blue, view);
        Assert.Null(view.Action.Choice);
        Assert.All(view.Figures, f => Assert.NotNull(f.X));
        Assert.All(view.Zones.Where(z => z.Kind == "hand"), hand => Assert.Equal(3, hand.Count));

        view = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(redCell.Action.Choice!.Id, view.Action.Choice?.Id);
        Assert.Equal(blue[1].FigureIds[0], Assert.Single(view.Figures, f => f.X is not null).Id);
        view = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.All(view.Figures, f => Assert.Null(f.X));
        Assert.Contains(view.Action.Available, action => action.Type == "skirmish.prepare");
    }

    [Theory]
    [InlineData(RuleTiming.SkirmishGroupDeployed)]
    [InlineData(RuleTiming.DeployAfter)]
    public async Task DeployedGroupCanMoveBeforeTheOpponentDeploys(string timing)
    {
        await using var game = new Game();
        await game.JoinStandard(await Package(game, s => s with { AlternateDeployment = true }, Effect("advance", timing, """
            [{"type":"forEachTarget","limit":8,"target":{"kind":"context","objectKind":"figure","selector":"deploy.figures"},"operations":[
              {"type":"move","target":{"kind":"context","objectKind":"figure","selector":"iteration.target"},"points":3,"mode":"voluntarySpaces","allowStay":true,
               "destination":{"kind":"playerChoice","objectKind":"space"}}]}]
            """)));
        var red = await game.Group("p1", 3);
        var blue = await game.Group("p2", 3);
        await game.Decks();
        await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        var view = await game.Choose(game.Red, await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token), "p1");
        view = await Place(game, game.Red, await game.Choose(game.Red, view, "p1"), "1,4");
        // 移动没做完，对方还不能部署。
        Assert.Contains("cell:4:4", Options(view));
        Assert.DoesNotContain("cell:5:4", Options(view));
        view = await game.Choose(game.Red, view, "cell:4:4");
        Assert.Equal((4, 4), (view.Figures.Single(f => f.Id == red.FigureIds[0]).X, view.Figures.Single(f => f.Id == red.FigureIds[0]).Y));
        view = await Mine(game, game.Blue, view);
        Assert.Equal(blue.FigureIds[0], view.Action.Choice!.Placement?.FigureId);
    }

    [Fact]
    public async Task DeployCellsWidenPlacementWithoutChangingTheZone()
    {
        await using var game = new Game();
        await game.JoinStandard(await Package(game, s => s with
        {
            Zones = s.Zones.Select(z => z.Seat == "p1" ? z with { DeployCells = [[5, 4], [6, 4]] } : z).ToArray()
        }));
        await game.Group("p1", 3);
        await game.Group("p2", 3);
        await game.Decks();
        await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        var view = await game.Choose(game.Red, await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token), "p1");
        view = await game.Choose(game.Red, view, "p1");
        Assert.Equal(["5,4", "6,4"], Options(view));
    }

    // 先手把一组放在一旁，第一轮结束时部署到命名区域。
    private static readonly EffectDef[] Aside =
    [
        Effect("aside", RuleTiming.SkirmishBeforeDeployment, """
            [{"type":"forEachSeat","limit":1,"operations":[
              {"type":"setAsideGroup","target":{"kind":"playerChoice","objectKind":"deploymentGroup","deploymentState":"army","relation":"ally"}}]}]
            """),
        Effect("arrive", RuleTiming.RoundEnd, """
            [{"type":"forEachSeat","operations":[
              {"type":"forEachTarget","limit":16,"target":{"kind":"ally","objectKind":"deploymentGroup","deploymentState":"army"},"operations":[
                {"type":"deployAsideGroup","regionId":"lift","target":{"kind":"context","objectKind":"deploymentGroup","selector":"iteration.target"}}]}]}]
            """)
    ];

    [Fact]
    public async Task SetAsideGroupArrivesInARegionAtTheEndOfTheRound()
    {
        await using var game = new Game();
        await game.JoinStandard(await Package(game, s => s with
        {
            Regions = [new("lift", "升降台", null, [[5, 4], [6, 4], [7, 4]], null)]
        }, Aside));
        var red = new[] { await game.Group("p1", 3), await game.Group("p1", 3) };
        var blue = await game.Group("p2", 3);
        await game.Decks();
        await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        var view = await game.Choose(game.Red, await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token), "p1");
        view = await game.Choose(game.Red, view, "p1");
        Assert.Equal(red.Select(g => g.Id).Order(), Options(view).Order());
        view = await game.Choose(game.Red, view, red[1].Id);
        Assert.True(view.Groups.Single(g => g.Id == red[1].Id).SetAside);
        view = await Place(game, game.Red, view);
        view = await Place(game, game.Blue, view);
        Assert.Null(view.Action.Choice);
        Assert.Null(view.Figures.Single(f => f.Id == red[1].FigureIds[0]).X);

        view = await game.Red.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal(red[1].FigureIds[0], view.Action.Choice?.Placement?.FigureId);
        view = await game.Restart();
        view = await game.Pending(game.Red, view);
        Assert.Equal(["5,4", "6,4", "7,4"], Options(view));
        view = await game.Choose(game.Red, view, "6,4");
        Assert.Null(view.Action.Choice);
        Assert.Equal(2, view.Round);
        var group = view.Groups.Single(g => g.Id == red[1].Id);
        Assert.False(group.SetAside || group.Activated);
        Assert.Equal((6, 4), (view.Figures.Single(f => f.Id == group.FigureIds[0]).X, view.Figures.Single(f => f.Id == group.FigureIds[0]).Y));

        view = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.True(view.Groups.Single(g => g.Id == red[1].Id).SetAside);
        Assert.Null(view.Figures.Single(f => f.Id == group.FigureIds[0]).X);
    }

    [Fact]
    public async Task UpgradeThatOnlyFitsTheSetAsideGroupWaitsForItsArrival()
    {
        await using var game = new Game();
        var package = await Package(game, s => s with
        {
            Regions = [new("lift", "升降台", null, [[5, 4], [6, 4], [7, 4]], null)]
        }, Aside);
        var kit = new CardDef("kit", "备用装备", "upgrade", 1, null, null, null)
        {
            SkirmishUpgrade = new(null, "regular") { Attachment = new(), RequiredUnitId = "p1-unit-2" }
        };
        await game.JoinStandard(package with
        {
            Cards = [.. package.Cards, kit],
            Units = package.Units.Select(u => u.Id == "p1-unit-2" ? u with { Cost = 1, Unique = true } : u).ToArray()
        });
        await game.Group("p1", 3);
        var late = await game.Group("p1", 2);
        await game.Group("p2", 3);
        await game.Red.Apply(new { type = "card.add", defId = "kit", zoneId = "p1-play" }, game.Token);
        await game.Decks();
        await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        var view = await game.Choose(game.Red, await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token), "p1");
        view = await game.Choose(game.Red, await game.Choose(game.Red, view, "p1"), late.Id);
        view = await Place(game, game.Blue, await Place(game, game.Red, view));
        Assert.Null(view.Action.Choice);
        Assert.Null(view.Zones.Single(z => z.Id == "p1-play").Cards.Single().AttachedToGroupId);

        view = await game.Red.Apply(new { type = "round.end" }, game.Token);
        for (var i = 0; i < 8 && view.Action.Choice?.Options is { } options; i++)
            view = await game.Choose(game.Red, view, options[0].Id);
        Assert.Null(view.Action.Choice);
        Assert.False(view.Groups.Single(g => g.Id == late.Id).SetAside);
        Assert.Equal(late.Id, view.Zones.Single(z => z.Id == "p1-play").Cards.Single().AttachedToGroupId);
    }

    [Theory]
    [InlineData("alternate-one-zone")]
    [InlineData("deploy-cells-empty")]
    [InlineData("deploy-cells-off-map")]
    [InlineData("unknown-region")]
    [InlineData("aside-late")]
    public async Task InvalidDeploymentContentIsRejected(string kind)
    {
        await using var game = new Game();
        ScenarioZone Zone(ScenarioZone zone, int[][] cells) => zone with { DeployCells = cells };
        var package = await Package(game, s => kind switch
        {
            "alternate-one-zone" => s with { AlternateDeployment = true, Zones = [s.Zones[0]] },
            "deploy-cells-empty" => s with { Zones = [Zone(s.Zones[0], []), s.Zones[1]] },
            "deploy-cells-off-map" => s with { Zones = [Zone(s.Zones[0], [[99, 1]]), s.Zones[1]] },
            _ => s with { Regions = [new("lift", "升降台", null, [[5, 4]], null)] }
        }, kind switch
        {
            "unknown-region" => [Effect("bad", RuleTiming.RoundEnd, """
                [{"type":"deployAsideGroup","regionId":"roof","target":{"kind":"playerChoice","objectKind":"deploymentGroup","deploymentState":"army"}}]
                """)],
            "aside-late" => [Effect("bad", RuleTiming.RoundEnd, """
                [{"type":"setAsideGroup","target":{"kind":"playerChoice","objectKind":"deploymentGroup","deploymentState":"army"}}]
                """)],
            _ => []
        });
        using var http = game.App.CreateClient();
        using var result = await http.PutAsJsonAsync($"/api/packages/{package.Id}", package, game.Token);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, result.StatusCode);
    }
}

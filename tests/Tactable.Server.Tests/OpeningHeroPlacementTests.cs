using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Tactable.Server.Table;
using PreparationGame = Tactable.Server.Tests.CampaignAgendaTests.PreparationGame;

namespace Tactable.Server.Tests;

public sealed class OpeningHeroPlacementTests
{
    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    public async Task HeroesChooseTheirOrderAndNearestOpeningCells(bool? choosePlacement)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            package["tokens"]!.AsArray().Add(JsonNode.Parse("""{"id":"entrance","name":"入口"}""")!);
            var scenario = package["scenarios"]!.AsArray().Single(item => (string?)item!["id"] == "supplies")!;
            if (choosePlacement.HasValue)
                scenario["script"]!["chooseOpeningHeroPlacement"] = choosePlacement.Value;
            scenario["tokens"]!.AsArray().Add(JsonNode.Parse("""{"defId":"entrance","x":5,"y":4}""")!);
        });
        await game.JoinHero();

        var package = await game.OfficerHttp.GetFromJsonAsync<JsonObject>("/api/packages/story-test", game.Token);
        var heroZone = package!["scenarios"]!.AsArray().Single(scenario =>
            (string?)scenario!["id"] == "supplies")!["zones"]!.AsArray().Single(zone =>
            (string?)zone!["seat"] == "p2")!["cells"]!.AsArray()
            .Select(cell => $"{(int)cell![0]!},{(int)cell[1]}").ToHashSet();

        var room = await game.Open("first");
        await using var hero = new TableSession(app, game.HeroId);
        var opening = await hero.Connect(room, "运输队", game.Token);
        var chooseOrder = Assert.IsType<ChoiceView>(opening.Action.Choice);
        Assert.Equal("story.chooseOpeningHero", chooseOrder.Kind);
        var heroGroups = opening.Groups.Where(group => group.Owner == "p2").ToArray();
        Assert.Equal(2, heroGroups.Length);
        Assert.Equal(heroGroups.Select(group => group.Id).Order(), chooseOrder.Options!.Select(option => option.Id).Order());

        var selectedFirst = await Pick(hero, opening, heroGroups[1].Id, game.Token);
        var placeFirst = Assert.IsType<ChoiceView>(selectedFirst.Action.Choice);
        Assert.Equal("story.placeCell", placeFirst.Kind);
        Assert.All(selectedFirst.Figures.Where(figure => figure.Owner == "p2"), figure => Assert.Null(figure.X));
        Assert.All(placeFirst.Options!, option =>
        {
            Assert.DoesNotContain(option.Id, heroZone);
            var coordinates = option.Id.Split(',').Select(int.Parse).ToArray();
            Assert.InRange(Math.Abs(coordinates[0] - 5), 0, 1);
            Assert.InRange(Math.Abs(coordinates[1] - 4), 0, 1);
        });
        var firstCell = placeFirst.Options![0].Id;
        var chooseNext = await PlaceRemaining(hero, selectedFirst, game.Token);
        var nextOrder = Assert.IsType<ChoiceView>(chooseNext.Action.Choice);
        Assert.Equal("story.chooseOpeningHero", nextOrder.Kind);
        Assert.Equal(heroGroups[0].Id, Assert.Single(nextOrder.Options!).Id);
        Assert.Contains("5,4", FigureCells(chooseNext, heroGroups[1].Id));
        Assert.Contains(firstCell, FigureCells(chooseNext, heroGroups[1].Id));
        Assert.All(FigureGroup(chooseNext, heroGroups[0].Id), figure => Assert.Null(figure.X));

        var selectedNext = await Pick(hero, chooseNext, heroGroups[0].Id, game.Token);
        var placeNext = Assert.IsType<ChoiceView>(selectedNext.Action.Choice);
        Assert.Equal("story.placeCell", placeNext.Kind);
        Assert.DoesNotContain(placeNext.Options!, option => option.Id == firstCell);
        Assert.All(placeNext.Options!, option =>
        {
            var coordinates = option.Id.Split(',').Select(int.Parse).ToArray();
            Assert.InRange(Math.Abs(coordinates[0] - 5), 0, 1);
            Assert.InRange(Math.Abs(coordinates[1] - 4), 0, 1);
        });
        var ready = await PlaceRemaining(hero, selectedNext, game.Token);

        Assert.Null(ready.Action.Choice);
        var placedFigures = heroGroups.SelectMany(group => FigureGroup(ready, group.Id)).ToArray();
        Assert.All(placedFigures, figure => Assert.NotNull(figure.X));
        Assert.Equal(placedFigures.Length, placedFigures.Select(figure => $"{figure.X},{figure.Y}").Distinct().Count());
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(null, false)]
    public async Task FixedHeroDeploysBeforeTheOthers(bool? choosePlacement, bool hasEntrance)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            var guide = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            guide["figures"] = 1;
            var scenario = package["scenarios"]!.AsArray().Single(item => (string?)item!["id"] == "supplies")!;
            scenario["zones"]!.AsArray().Single(zone => (string?)zone!["seat"] == "p2")!["cells"] =
                JsonNode.Parse("[[5,4]]");
            if (hasEntrance)
            {
                package["tokens"]!.AsArray().Add(JsonNode.Parse("""{"id":"entrance","name":"入口"}""")!);
                scenario["tokens"]!.AsArray().Add(JsonNode.Parse("""{"defId":"entrance","x":4,"y":4}""")!);
            }
            if (choosePlacement.HasValue)
                scenario["script"]!["chooseOpeningHeroPlacement"] = choosePlacement.Value;
            scenario["script"]!["setup"]!["fixedHeroPlacements"] =
                JsonNode.Parse("""[{"unitDefId":"p2-unit-3","cell":[1,1]}]""");
        });
        await game.JoinHero();

        var room = await game.Open("first");
        await using var hero = new TableSession(app, game.HeroId);
        var table = await hero.Connect(room, "运输队", game.Token);
        var scout = Assert.Single(table.Figures, figure => figure.UnitDefId == "p2-unit-3");
        var guideFigure = Assert.Single(table.Figures, figure => figure.UnitDefId == "p2-unit-1");
        Assert.Equal((1, 1), (scout.X, scout.Y));

        if (choosePlacement == true)
        {
            Assert.Null(guideFigure.X);
            var choice = Assert.IsType<ChoiceView>(table.Action.Choice);
            Assert.Equal("story.chooseOpeningHero", choice.Kind);
            Assert.Equal(guideFigure.GroupId, Assert.Single(choice.Options!).Id);
            table = await Pick(hero, table, guideFigure.GroupId, game.Token);
        }

        Assert.Null(table.Action.Choice);
        Assert.Equal("1,1", Assert.Single(FigureCells(table, scout.GroupId)));
        Assert.Equal("5,4", Assert.Single(FigureCells(table, guideFigure.GroupId)));
    }

    private static async Task<TableView> PlaceRemaining(TableSession player, TableView table, CancellationToken token)
    {
        while (table.Action.Choice is { Kind: "story.placeCell" } choice)
            table = await Pick(player, table, choice.Options![0].Id, token);
        return table;
    }

    private static Task<TableView> Pick(TableSession player, TableView table, string optionId, CancellationToken token) =>
        player.Apply(new { type = "choice.resolve", choiceId = table.Action.Choice!.Id, optionId,
            table.Seq, requestId = Guid.NewGuid() }, token);

    private static FigureView[] FigureGroup(TableView table, string groupId) =>
        table.Figures.Where(figure => figure.GroupId == groupId).ToArray();

    private static string[] FigureCells(TableView table, string groupId) =>
        FigureGroup(table, groupId).Where(figure => figure.X is not null && figure.Y is not null)
            .Select(figure => $"{figure.X},{figure.Y}").ToArray();
}

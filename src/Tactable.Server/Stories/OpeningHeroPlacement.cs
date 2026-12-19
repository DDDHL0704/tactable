using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Stories;

internal static class OpeningHeroPlacement
{
    private const string ChooseHero = "story.chooseOpeningHero";
    private const string PlaceHero = "story.placeOpeningHero";
    private const string Seat = "p2";

    private sealed record Order(string[] RemainingGroupIds);
    private sealed record Placement(string[] RemainingGroupIds, string GroupId, Cell[] Cells);

    internal static void Register(RuleHooks hooks)
    {
        hooks.RegisterChoice(ChooseHero, (rules, option, data) =>
        {
            var order = data!.Value.Deserialize<Order>(Database.Json)!;
            ChooseCells(rules, new(order.RemainingGroupIds.Where(id => id != option).ToArray(), option, []));
        });
        hooks.RegisterChoice(PlaceHero, (rules, option, data) =>
        {
            var placement = data!.Value.Deserialize<Placement>(Database.Json)!;
            var pieces = option.Split(',');
            var cell = new Cell(int.Parse(pieces[0], System.Globalization.CultureInfo.InvariantCulture),
                int.Parse(pieces[1], System.Globalization.CultureInfo.InvariantCulture));
            ChooseCells(rules, placement with { Cells = [.. placement.Cells, cell] });
        });
    }

    internal static string[] PlaceFixed(RuleBatchContext rules, StoryFixedHeroPlacement[]? placements)
    {
        var remaining = rules.Board.Story!.HeroGroups.ToList();
        foreach (var placement in placements ?? [])
        {
            var group = rules.Board.Groups.FirstOrDefault(group =>
                group.UnitDefId == placement.UnitDefId && remaining.Contains(group.Id));
            if (group is null)
                continue;

            var index = rules.Board.Figures.FindIndex(figure => figure.GroupId == group.Id);
            var figure = rules.Board.Figures[index];
            var cell = new Cell(placement.Cell[0], placement.Cell[1]);
            var legal = StoryPlacement.Candidates(rules.Room, rules.Board, new(Seat), [cell], [], figure, deploy: true);
            if (legal.Length == 0)
                throw new OperationError($"英雄 {group.Label} 的固定开局部署格不可用");
            rules.Board.Figures[index] = figure with { X = cell.X, Y = cell.Y };
            remaining.Remove(group.Id);
            rules.Log("deploy", $"部署英雄 {group.Label}。");
        }
        return [.. remaining];
    }

    internal static bool Begin(RuleBatchContext rules, string[] remaining)
    {
        var scenario = rules.Room.Package.Scenarios.Single(item => item.Id == rules.Room.ScenarioId);
        // 只有公开入口标记能默认触发选格。单有部署区的剧本可能要求分队或指定站位。
        var enabled = scenario.Script?.ChooseOpeningHeroPlacement ?? (EntranceTokens(rules).Length > 0);
        if (!enabled || remaining.Length == 0 || Origins(rules).Length == 0)
            return false;

        OfferNext(rules, remaining);
        return true;
    }

    private static void OfferNext(RuleBatchContext rules, string[] groupIds)
    {
        if (groupIds.Length == 0)
        {
            rules.Story!.RunOpeningSetupActions();
            return;
        }
        var origins = Origins(rules);
        var options = groupIds.Where(id =>
        {
            var figures = Figures(rules.Board, id);
            return StoryPlacement.NearestDeploymentCells(rules.Room, rules.Board, figures[0], origins,
                [], figures.Length - 1).Length > 0;
        }).Select(id => new ChoiceOptionView(id, rules.Board.Groups.Single(group => group.Id == id).Label)).ToArray();
        if (options.Length == 0)
            throw new OperationError("没有足够的合法英雄开局部署格");
        rules.Ask(Seat, ChooseHero, "选择本次部署的英雄", options, ChooseHero,
            JsonSerializer.SerializeToElement(new Order(groupIds), Database.Json));
    }

    private static void ChooseCells(RuleBatchContext rules, Placement placement)
    {
        var figures = Figures(rules.Board, placement.GroupId);
        var origins = Origins(rules);
        var selected = placement.Cells;
        while (selected.Length < figures.Length)
        {
            var figure = figures[selected.Length];
            var candidates = StoryPlacement.NearestDeploymentCells(rules.Room, rules.Board, figure, origins,
                selected, figures.Length - selected.Length - 1);
            if (candidates.Length == 0)
                throw new OperationError("没有足够的合法英雄开局部署格");
            if (candidates.Length == 1)
            {
                selected = [.. selected, candidates[0]];
                continue;
            }
            var options = candidates.Select(cell => new ChoiceOptionView(
                FormattableString.Invariant($"{cell.X},{cell.Y}"), CellLabel.For(cell.X, cell.Y))).ToArray();
            rules.Ask(Seat, StoryEngine.PlacementChoiceKind, "选择英雄部署格", options, PlaceHero,
                JsonSerializer.SerializeToElement(placement with { Cells = selected }, Database.Json),
                new(figure.Id, GroupDisplay.Figure(rules.Board, figure), selected.Length + 1, figures.Length, selected));
            return;
        }
        for (var i = 0; i < figures.Length; i++)
        {
            var figure = figures[i];
            var cell = selected[i];
            rules.Board.Figures[rules.Board.Figures.FindIndex(item => item.Id == figure.Id)] =
                figure with { X = cell.X, Y = cell.Y };
        }
        var group = rules.Board.Groups.Single(item => item.Id == placement.GroupId);
        rules.Log("deploy", $"部署英雄 {group.Label}。");
        OfferNext(rules, placement.RemainingGroupIds);
    }

    private static Cell[] EntranceTokens(RuleBatchContext rules) =>
        rules.Board.Tokens.Where(token => token.DefId == "entrance" && token.FaceUp
                && token.CarrierFigureId is null && StoryVisibility.CanSeeToken(rules.Board.Story!, token.Id, null))
            .Select(token => new Cell(token.X, token.Y)).Distinct().ToArray();

    private static Cell[] Origins(RuleBatchContext rules)
    {
        var entrances = EntranceTokens(rules);
        if (entrances.Length > 0)
            return entrances;

        var entranceRegions = StoryDeploymentCells.ResolveRegions(
                StoryDeploymentCells.CurrentStage(rules.Room, rules.Board), rules.Board)
            .Where(region => region.Id == "entrance")
            .SelectMany(region => region.Cells)
            .Select(cell => new Cell(cell[0], cell[1])).Distinct().ToArray();
        if (entranceRegions.Length > 0)
            return entranceRegions;

        var deploymentPoints = StoryDeploymentCells.ActivePoints(rules.Room, rules.Board, Seat);
        if (deploymentPoints.Count > 0)
            return [.. deploymentPoints];

        var scenario = rules.Room.Package.Scenarios.Single(item => item.Id == rules.Room.ScenarioId);
        return scenario.Zones.Where(zone => zone.Seat == Seat).SelectMany(zone => zone.Cells)
            .Select(cell => new Cell(cell[0], cell[1])).Distinct().ToArray();
    }

    private static FigureView[] Figures(BoardState board, string groupId) =>
        board.Figures.Where(figure => figure.GroupId == groupId).ToArray();
}

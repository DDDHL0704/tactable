using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Campaigns;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Stories;

internal static class OpeningAllies
{
    internal const string ChooseAlly = "story.openingAlly";
    private const string PlaceAlly = "story.placeOpeningAlly";
    private const string FinishAlly = "story.finishOpeningAlly";
    private const string Skip = "skip";
    private const string Seat = "p2";

    private sealed record Placement(string GroupId, Cell[] Cells);

    internal static void Register(RuleHooks hooks)
    {
        hooks.RegisterChoice(ChooseAlly, (rules, option, _) =>
        {
            if (option == Skip)
                return;
            var unit = rules.Room.Package.Units.Single(item => item.Id == option["unit:".Length..]);
            var group = BoardActions.AddGroup(rules.Board, unit, Seat, ContentName.Display(unit.Name, unit.NameZh));
            ChooseCells(rules, new(group.Id, []));
        });
        hooks.RegisterChoice(PlaceAlly, (rules, option, data) =>
        {
            var placement = data!.Value.Deserialize<Placement>(Database.Json)!;
            var parts = option.Split(',');
            var cell = new Cell(int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture),
                int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture));
            ChooseCells(rules, placement with { Cells = [.. placement.Cells, cell] });
        });
        hooks.RegisterContinuation(FinishAlly, (rules, trigger) =>
            FinishPlacement(rules, trigger.Data!.Value.Deserialize<Placement>(Database.Json)!));
    }

    internal static bool Offer(RuleBatchContext rules, Campaign? campaign)
    {
        if (campaign is null)
            return false;
        var origins = Origins(rules);
        if (origins.Length == 0)
            return false;

        var owned = from card in campaign.OwnedCards
                    where card.Seat == Seat
                    join definition in rules.Room.Package.Cards on card.CardDefId equals definition.Id
                    where definition.Preparation?.AllyUnitDefId is not null
                    select definition.Preparation;
        var eligible = owned.GroupBy(item => item.AllyUnitDefId!).SelectMany(awards =>
            new[] { awards.Key }.Concat(awards.Skip(1).Any()
                ? awards.Select(item => item.AllyEliteUnitDefId).OfType<string>() : []))
            .ToHashSet();
        var excluded = Scenario(rules).Script?.RosterExclusions?.GetValueOrDefault(Seat) ?? [];
        var options = rules.Room.Package.Units.Where(unit => eligible.Contains(unit.Id) && !excluded.Contains(unit.Id)
                && CanDeploy(rules, unit, origins))
            .Select(unit => new ChoiceOptionView($"unit:{unit.Id}", ContentName.Display(unit.Name, unit.NameZh))).ToArray();
        if (options.Length == 0)
            return false;
        rules.Ask(Seat, ChooseAlly, "选择开场部署的盟友", [.. options, new(Skip, "不部署盟友")], ChooseAlly);
        return true;
    }

    private static bool CanDeploy(RuleBatchContext rules, UnitDef unit, Cell[] origins)
    {
        var figure = new FigureView("", "", Seat, unit.Id, "", null, null,
            unit.Size.W, unit.Size.H, 0, 0, [], [], false);
        return NearestCells(rules, rules.Board, figure, origins, [], unit.Figures - 1).Length > 0;
    }

    private static void ChooseCells(RuleBatchContext rules, Placement placement)
    {
        var board = rules.Board;
        var figures = Figures(board, placement.GroupId);
        var origins = Origins(rules);
        var selected = placement.Cells;
        while (selected.Length < figures.Length)
        {
            var figure = figures[selected.Length];
            var remaining = figures.Length - selected.Length - 1;
            var cells = NearestCells(rules, board, figure, origins, selected, remaining);
            if (cells.Length == 0)
                throw new OperationError("没有足够的合法盟友部署格");
            if (cells.Length == 1)
            {
                selected = [.. selected, cells[0]];
                continue;
            }
            var options = cells.Select(cell => new ChoiceOptionView(CellId(cell), CellLabel.For(cell.X, cell.Y))).ToArray();
            rules.Ask(Seat, StoryEngine.PlacementChoiceKind, "选择盟友部署格", options, PlaceAlly,
                JsonSerializer.SerializeToElement(placement with { Cells = selected }, Database.Json),
                new(figure.Id, GroupDisplay.Figure(board, figure), selected.Length + 1, figures.Length, selected));
            return;
        }

        // 先选齐落点，再结算费用。整组落位和入账在同一次续跑提交。
        var group = board.Groups.Single(item => item.Id == placement.GroupId);
        var unit = rules.Room.Package.Units.Single(item => item.Id == group.UnitDefId);
        DeploymentCost.Enqueue(rules, group, figures[0].Id, "deploy", unit.Cost);
        rules.EnqueueContinuation(FinishAlly,
            JsonSerializer.SerializeToElement(placement with { Cells = selected }, Database.Json));
    }

    private static Cell[] NearestCells(RuleBatchContext rules, BoardState board, FigureView figure, Cell[] origins,
        Cell[] selected, int remaining)
    {
        var distances = TableGeometry.For(board, rules.Room.Package, figure).CellsByDistance(origins)
            .ToDictionary(item => item.Cell, item => item.Distance);
        var candidates = StoryPlacement.Candidates(rules.Room, board, new(Seat), null, [], figure, deploy: true)
            .Where(cell => selected.All(other => Math.Abs(cell.X - other.X) >= figure.W
                || Math.Abs(cell.Y - other.Y) >= figure.H))
            .Select(cell => (Cell: cell, Distance: StoryPlacement.Footprint(figure, cell)
                .Min(point => distances.GetValueOrDefault(point, int.MaxValue))))
            .Where(item => item.Distance < int.MaxValue).OrderBy(item => item.Distance).ToArray();
        var spaces = candidates.Select(item => item.Cell).ToArray();
        foreach (var range in candidates.GroupBy(item => item.Distance))
        {
            var viable = range.Where(item => BoardActions.CanFitRemaining(spaces, item.Cell, figure, remaining))
                .Select(item => item.Cell).ToArray();
            if (viable.Length > 0)
                return viable;
        }
        return [];
    }

    private static void FinishPlacement(RuleBatchContext rules, Placement placement)
    {
        var board = rules.Board;
        var group = board.Groups.Single(item => item.Id == placement.GroupId);
        var unit = rules.Room.Package.Units.Single(item => item.Id == group.UnitDefId);
        var figures = Figures(board, group.Id);
        var cost = DeploymentCost.Resolve(board, rules, group, figures[0].Id, "deploy", unit.Cost);
        var origins = Origins(rules);
        for (var i = 0; i < figures.Length; i++)
        {
            if (!NearestCells(rules, board, figures[i], origins, placement.Cells[..i], figures.Length - i - 1)
                    .Contains(placement.Cells[i]))
                throw new OperationError("盟友部署格已变化");
        }
        for (var i = 0; i < figures.Length; i++)
        {
            var cell = placement.Cells[i];
            board.Figures[board.Figures.FindIndex(figure => figure.Id == figures[i].Id)] = figures[i] with { X = cell.X, Y = cell.Y };
        }
        var index = board.Trackers.FindIndex(tracker => tracker.Id == ModePreset.Threat);
        var tracker = board.Trackers[index];
        if (ResourceIncrease.CanRespond(rules, tracker, cost.Total, "openingAlly"))
        {
            ResourceIncrease.Begin(rules, tracker, cost.Total, "openingAlly");
            rules.Log("deploy", $"部署盟友 {group.Label} ×{figures.Length}。");
        }
        else
        {
            var updated = ModePreset.SetTracker(rules.Room, board, index, (long)tracker.Value + cost.Total);
            rules.Log("deploy", $"部署盟友 {group.Label} ×{figures.Length}，威胁 {tracker.Value} → {updated.Value}。");
        }
        board.Story!.OpeningAllyDeploymentPending = true;
        GroupAttachments.Deployed(rules, group, cost.Cards);
    }

    private static Cell[] Origins(RuleBatchContext rules)
    {
        var points = StoryDeploymentCells.ActivePoints(rules.Room, rules.Board, Seat);
        return points.Count > 0 ? [.. points] : Scenario(rules).Zones.Where(zone => zone.Seat == Seat)
            .SelectMany(zone => zone.Cells).Select(cell => new Cell(cell[0], cell[1])).Distinct().ToArray();
    }

    private static FigureView[] Figures(BoardState board, string groupId) =>
        board.Figures.Where(figure => figure.GroupId == groupId).ToArray();

    private static ScenarioDef Scenario(RuleBatchContext rules) =>
        rules.Room.Package.Scenarios.Single(item => item.Id == rules.Room.ScenarioId);

    private static string CellId(Cell cell) => FormattableString.Invariant($"{cell.X},{cell.Y}");
}

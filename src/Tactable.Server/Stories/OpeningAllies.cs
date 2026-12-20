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
        var rule = Scenario(rules).Script?.OpeningAlly?.ForBook(rules.Board.Story!.StorybookId);
        if (campaign is null || rule?.Disabled == true)
            return false;
        var origins = OpeningDeployment.For(rules, true, Origins).Origins;
        if (origins.Length == 0 && rule?.RequiredUnitDefIds is null)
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
        if (rule?.RequiredUnitDefIds is { } required)
        {
            eligible.IntersectWith(required);
            // 只有尚未获得任何指定盟友时才可借用。出场限制和禁用名单不能触发借用。
            if (eligible.Count == 0 && rule.LoanIfUnowned)
                eligible.UnionWith(required);
            if (rule.UnusedOnly)
                eligible.RemoveWhere(id => campaign.Tasks.Any(task =>
                    task.Status == "settled" && task.OpeningAllyUnitDefId == id));
        }
        var excluded = Scenario(rules).Script?.RosterExclusions?.GetValueOrDefault(Seat) ?? [];
        var options = rules.Room.Package.Units.Where(unit => eligible.Contains(unit.Id) && !excluded.Contains(unit.Id)
                && CanDeploy(rules, unit, origins))
            .Select(unit => new ChoiceOptionView($"unit:{unit.Id}", ContentName.Display(unit.Name, unit.NameZh))).ToArray();
        if (rule?.RequiredUnitDefIds is not null && options.Length == 0)
            throw new OperationError("本任务必须部署盟友，但没有符合条件且能落位的小组");
        if (options.Length == 0)
            return false;
        rules.Ask(Seat, ChooseAlly, "选择开场部署的盟友",
            rule?.RequiredUnitDefIds is null ? [.. options, new(Skip, "不部署盟友")] : options, ChooseAlly);
        return true;
    }

    private static bool CanDeploy(RuleBatchContext rules, UnitDef unit, Cell[] origins)
    {
        var figure = new FigureView("", "", Seat, unit.Id, "", null, null,
            unit.Size.W, unit.Size.H, 0, 0, [], [], false);
        return StoryPlacement.NearestDeploymentCells(rules.Room, rules.Board, figure, origins, [], unit.Figures - 1).Length > 0;
    }

    private static void ChooseCells(RuleBatchContext rules, Placement placement)
    {
        var board = rules.Board;
        var figures = Figures(board, placement.GroupId);
        var deployment = OpeningDeployment.For(rules, true, Origins);
        var selected = placement.Cells;
        var cells = deployment.Next(rules, figures, ref selected);
        if (cells.Length > 0)
        {
            var figure = figures[selected.Length];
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

    private static void FinishPlacement(RuleBatchContext rules, Placement placement)
    {
        var board = rules.Board;
        var group = board.Groups.Single(item => item.Id == placement.GroupId);
        var unit = rules.Room.Package.Units.Single(item => item.Id == group.UnitDefId);
        var figures = Figures(board, group.Id);
        var cost = DeploymentCost.Resolve(board, rules, group, figures[0].Id, "deploy", unit.Cost);
        var deployment = OpeningDeployment.For(rules, true, Origins);
        var selected = placement.Cells;
        deployment.Next(rules, figures, ref selected);
        for (var i = 0; i < figures.Length; i++)
        {
            var cell = placement.Cells[i];
            board.Figures[board.Figures.FindIndex(figure => figure.Id == figures[i].Id)] = figures[i] with { X = cell.X, Y = cell.Y };
            BoardActions.DeploymentPush(rules, figures[i]);
        }
        var index = board.Trackers.FindIndex(tracker => tracker.Id == ModePreset.Threat);
        var tracker = board.Trackers[index];
        var story = board.Story!;
        story.OpeningAllyGroupId = group.Id;
        story.OpeningAllyUnitDefId = unit.Id;
        story.AllyThreatPayments = Scenario(rules).Script?.OpeningAlly?.ForBook(story.StorybookId)?.SplitCost == true
            ? cost.Total / 2 : 0;
        var immediate = cost.Total - story.AllyThreatPayments;
        if (story.AllyThreatPayments > 0)
            rules.Log("deploy", $"盟友部署后剩余 {story.AllyThreatPayments} 次状态阶段追加威胁。");
        if (ResourceIncrease.CanRespond(rules, tracker, immediate, "openingAlly"))
        {
            ResourceIncrease.Begin(rules, tracker, immediate, "openingAlly");
            rules.Log("deploy", $"部署盟友 {group.Label} ×{figures.Length}。");
        }
        else
        {
            var updated = ModePreset.SetTracker(rules.Room, board, index, tracker.Value + immediate);
            rules.Log("deploy", $"部署盟友 {group.Label} ×{figures.Length}，威胁 {tracker.Value} → {updated.Value}。");
        }
        story.OpeningAllyDeploymentPending = true;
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

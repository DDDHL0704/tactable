using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Stories;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    private const string StatusPlacementHandler = "status.placeCell";

    private sealed record StatusPlacementOrder(string GroupId, FigureView[] Figures, bool Reinforce, long Cost,
        Cell[] Selected, long? BaseCost = null, long CostDelta = 0, string[]? CostCards = null,
        bool OptionalDeployment = false);

    internal static void RegisterStatusPlacement(RuleHooks hooks) =>
        hooks.RegisterChoice(StatusPlacementHandler, (context, option, data) =>
        {
            var pending = data!.Value.Deserialize<StatusPlacementOrder>(Database.Json)!;
            var selection = option.Split(',');
            var cell = new Cell(int.Parse(selection[0], System.Globalization.CultureInfo.InvariantCulture),
                int.Parse(selection[1], System.Globalization.CultureInfo.InvariantCulture));
            var actions = new BoardActions(context.Room, context.Board, "p1", default, context);
            var log = actions.PlaceAnywhere(pending with { Selected = [.. pending.Selected, cell] });
            context.Log(pending.Reinforce ? "status.reinforce" : "status.deploy", log);
        });

    private string PlaceAnywhere(StatusPlacementOrder pending, JsonElement requested = default)
    {
        var placing = pending.Figures;
        var selected = pending.Selected;
        var stepBoard = board with { Figures = [.. board.Figures] };
        for (var i = 0; i < selected.Length; i++)
            WriteStatusPlacement(stepBoard, placing[i], selected[i]);

        Cell[]? explicitCells = requested.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
            ? null
            : pending.Reinforce ? [ReadCell(requested)] : OperationInput.Elements(requested, "cells").Select(ReadCell).ToArray();
        if (explicitCells is not null && explicitCells.Length != placing.Length)
            throw new OperationError("请给每枚部署棋子指定一个格子");

        var excluded = pending.OptionalDeployment ? StoryDeploymentCells.NearHeroes(room, board, placing[0]) : null;
        while (selected.Length < placing.Length)
        {
            var figure = placing[selected.Length];
            var candidates = StoryPlacement.Candidates(room, stepBoard, new("p1"), null, [], figure,
                deploy: true, excluded: excluded);
            Cell cell;
            if (explicitCells is not null)
            {
                cell = explicitCells[selected.Length];
                if (!candidates.Contains(cell))
                    throw new OperationError("指定的部署格不可用");
            }
            else
            {
                // 同组共用一个底座尺寸。只提供仍能放下其余棋子的落点。
                candidates = candidates.Where(cell =>
                    CanFitRemaining(candidates, cell, figure, placing.Length - selected.Length - 1)).ToArray();
                if (candidates.Length == 0)
                    throw new OperationError("没有足够的合法部署格");
                if (candidates.Length > 1 && rules is { IsPreview: false })
                {
                    var options = candidates.Select(cell => new ChoiceOptionView(
                        FormattableString.Invariant($"{cell.X},{cell.Y}"), CellLabel.For(cell.X, cell.Y)) { Cell = cell }).ToArray();
                    rules.Ask("p1", StoryEngine.PlacementChoiceKind, "选择部署格", options, StatusPlacementHandler,
                        JsonSerializer.SerializeToElement(pending with { Selected = selected }, Database.Json),
                        new(figure.Id, GroupDisplay.Figure(board, figure), selected.Length + 1, placing.Length, selected));
                    return "等待选择部署格";
                }
                cell = candidates[0];
            }
            WriteStatusPlacement(stepBoard, figure, cell);
            selected = [.. selected, cell];
        }

        for (var i = 0; i < placing.Length; i++)
        {
            WriteStatusPlacement(board, placing[i], selected[i]);
            DeploymentPush(rules, placing[i]);
        }
        var group = board.Groups[GroupIndex(pending.GroupId)];
        var index = Index(board.Trackers, ModePreset.Threat, tracker => tracker.Id, "威胁计数器");
        return PayForStatusPlacement(group, placing.Length, pending.Reinforce, pending.Cost, index,
            pending.BaseCost ?? pending.Cost, pending.CostDelta, costCards: pending.CostCards,
            optionalDeployment: pending.OptionalDeployment);
    }

    internal static GroupView[] FreeDeploymentGroups(RuleBatchContext rules, string[] unitDefIds)
    {
        var board = rules.Board;
        if (board.Story is { BlockStatusDeployment: true, DeploymentWindowOpen: false })
            return [];

        var origins = FreeDeploymentOrigins(rules);
        var figuresByGroup = board.Figures.ToLookup(figure => figure.GroupId);
        return board.Groups.Where(group =>
        {
            if (group.Owner != "p1" || !unitDefIds.Contains(group.UnitDefId))
                return false;
            var unit = rules.Room.Package.Units.Single(unit => unit.Id == group.UnitDefId);
            var figures = figuresByGroup[group.Id].ToArray();
            if (!StatusDeployment.Options(board, rules.Room.Package, group, unit, figures).Deploy)
                return false;

            var points = origins is null ? new Cell?[] { null } : origins.Select(point => (Cell?)point);
            return points.Any(point => FreeDeploymentCells(rules.Room, board, figures[0], figures.Length - 1, point).Length > 0);
        }).ToArray();
    }

    // null 表示剧本允许从整张地图选择空格。空数组表示当前没有可用部署点。
    internal static Cell[]? FreeDeploymentOrigins(RuleBatchContext rules)
    {
        var scenario = rules.Room.Package.Scenarios.Single(item => item.Id == rules.Room.ScenarioId);
        var regionId = rules.Board.Story?.DeploymentWindow?.RegionId;
        if (regionId is null && scenario.Script?.StatusPlacementAnywhere == true)
            return null;

        var actions = new BoardActions(rules.Room, rules.Board, "p1", default, rules);
        return actions.DeploymentOrigins(regionId, allActive: true).OrderBy(cell => cell.Y).ThenBy(cell => cell.X).ToArray();
    }

    internal static Cell[] FreeDeploymentCells(RoomState room, BoardState board, FigureView figure,
        int remaining, Cell? origin)
    {
        var window = board.Story?.DeploymentWindow;
        var strict = window?.StrictRegion == true;
        var area = strict ? new BoardActions(room, board, "p1", default)
            .DeploymentOrigins(window!.RegionId, allActive: true) : null;
        var candidates = StoryPlacement.Candidates(room, board, new("p1") { StrictRegion = strict }, area, [], figure,
            deploy: true);
        if (origin is not { } point || strict)
            return candidates.Where(cell => CanFitRemaining(candidates, cell, figure, remaining)).ToArray();

        // 只考虑从部署点可达、还能放下同组其余棋子的最近格。
        var distances = TableGeometry.For(board, room.Package, figure).CellsByDistance([point])
            .ToDictionary(item => item.Cell, item => item.Distance);
        var reachable = candidates.Select(cell => (Cell: cell, Distance: Footprint(figure, cell)
                .Min(occupied => distances.GetValueOrDefault(occupied, int.MaxValue))))
            .Where(item => item.Distance < int.MaxValue).ToArray();
        var reachableCells = reachable.Select(item => item.Cell).ToArray();
        var viable = reachable.Where(item => CanFitRemaining(reachableCells, item.Cell, figure, remaining)).ToArray();
        var nearest = viable.Length == 0 ? int.MaxValue : viable.Min(item => item.Distance);
        return viable.Where(item => item.Distance == nearest).Select(item => item.Cell).ToArray();
    }

    internal static string PlaceFreeDeploymentGroup(RuleBatchContext rules, string groupId, FigureView[] figures,
        IReadOnlyList<Cell> cells)
    {
        var actions = new BoardActions(rules.Room, rules.Board, "p1", default, rules);
        var requested = JsonSerializer.SerializeToElement(cells.Select(cell => new { x = cell.X, y = cell.Y }));
        return actions.PlaceAnywhere(new(groupId, figures, false, 0, []), requested);
    }

    internal static bool CanFitRemaining(Cell[] candidates, Cell placed, FigureView figure, int remaining)
    {
        if (remaining == 0)
            return true;
        var available = candidates.Where(cell =>
            Math.Abs(cell.X - placed.X) >= figure.W || Math.Abs(cell.Y - placed.Y) >= figure.H).ToArray();
        if (available.Length < remaining)
            return false;
        if (figure.W == 1 && figure.H == 1)
            return true;
        return available.Any(cell => CanFitRemaining(available, cell, figure, remaining - 1));
    }
}

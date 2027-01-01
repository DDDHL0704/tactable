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
        bool OptionalDeployment = false, bool Ranked = false);

    private const string ChoosingPosition = "正在选部署位置";

    internal static void RegisterStatusPlacement(RuleHooks hooks) =>
        hooks.RegisterChoice(StatusPlacementHandler, (context, option, data) =>
        {
            var pending = data!.Value.Deserialize<StatusPlacementOrder>(Database.Json)!;
            var selection = option.Split(':')[0].Split(',');
            if (option.EndsWith(":turn", StringComparison.Ordinal))
            {
                var figure = pending.Figures[pending.Selected.Length];
                pending.Figures[pending.Selected.Length] = figure with { W = figure.H, H = figure.W };
            }
            var cell = new Cell(int.Parse(selection[0], System.Globalization.CultureInfo.InvariantCulture),
                int.Parse(selection[1], System.Globalization.CultureInfo.InvariantCulture));
            var actions = new BoardActions(context.Room, context.Board, "p1", default, context);
            var log = actions.PlaceStatusGroup(pending with { Selected = [.. pending.Selected, cell] });
            if (log != ChoosingPosition)
                context.Log(pending.Reinforce ? "status.reinforce" : "status.deploy", log, changes: context.TakePlacements());
        });

    private string PlaceStatusGroup(StatusPlacementOrder pending, JsonElement requested = default)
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

        var excluded = !pending.Ranked && pending.OptionalDeployment ? StoryDeploymentCells.NearHeroes(room, board, placing[0]) : null;
        var ranked = pending.Ranked ? RankedStatusCells(pending, board.Story?.DeploymentWindow?.RegionId) : null;
        while (selected.Length < placing.Length)
        {
            var figure = placing[selected.Length];
            var candidates = ranked?.Invoke(selected) ?? StoryPlacement.Fits(room, stepBoard, new("p1"), null, [], figure,
                deploy: true, excluded: excluded);
            Cell cell;
            if (explicitCells is not null)
            {
                cell = explicitCells[selected.Length];
                if (!candidates.Contains(new(cell, figure.W, figure.H)))
                    throw new OperationError(board.Story?.DeploymentWindow is { RegionId: not null, StrictRegion: false }
                        ? "指定的部署格必须在剧本部署区最近的可用格内" : "指定的部署格不可用");
            }
            else
            {
                // 同组共用一个底座尺寸。只提供仍能放下其余棋子的落点。
                if (ranked is null)
                    candidates = candidates.Where(cell =>
                        CanFitRemaining(candidates, cell, placing.Length - selected.Length - 1)).ToArray();
                if (candidates.Length == 0)
                    throw new DeploymentError("noSpace", "没有足够的合法部署格");
                if (candidates.Length > 1 && rules is { IsPreview: false })
                {
                    var options = candidates.Select(fit => fit.Option(figure.W)).ToArray();
                    rules.Ask("p1", StoryEngine.PlacementChoiceKind, "部署在哪格？", options, StatusPlacementHandler,
                        JsonSerializer.SerializeToElement(pending with { Selected = selected }, Database.Json),
                        new(figure.Id, GroupDisplay.InSentence(room, board, figure, seat), selected.Length + 1, placing.Length, selected),
                        hideOptionCount: !StoryVisibility.CanSeeGroup(board, pending.GroupId, null), deploymentCell: true);
                    rules.ReportPlacement(ChoosingPosition, "");
                    return ChoosingPosition;
                }
                cell = candidates[0].Cell;
                placing[selected.Length] = figure = candidates[0].Orient(figure);
            }
            WriteStatusPlacement(stepBoard, figure, cell);
            selected = [.. selected, cell];
        }

        PlaceSelected(placing, selected);
        var group = board.Groups[GroupIndex(pending.GroupId)];
        var index = Index(board.Trackers, ModePreset.Threat, tracker => tracker.Id, "威胁计数器");
        var log = PayForStatusPlacement(group, placing.Length, pending.Reinforce, pending.Cost, index,
            pending.BaseCost ?? pending.Cost, pending.CostDelta, costCards: pending.CostCards,
            optionalDeployment: pending.OptionalDeployment);
        foreach (var member in placing)
            rules?.Note(new(pending.Reinforce ? "reinforce" : "deploy", member.Id));
        return log;
    }

    // 同组底座相同。每放一枚就排除占格，并保留仍能解释全部已选位置的部署点。
    private Func<IReadOnlyList<Cell>, MovementFootprint[]> RankedStatusCells(StatusPlacementOrder pending, string? regionId,
        Cell? point = null, bool automatic = false)
    {
        var figure = pending.Figures[0];
        var strict = board.Story?.DeploymentWindow?.StrictRegion == true;
        HashSet<Cell> origins = point is { } fixedPoint ? [fixedPoint] : DeploymentOrigins(regionId);
        if (origins.Count == 0)
            throw new DeploymentError("noSpace", "没有可用部署区");
        var massive = ActionEngine.IsMassive(room, figure);
        var occupied = board.Figures.Where(StatusDeployment.IsOnMap)
            .Where(other => !massive || !ActionEngine.CanBePushed(room, board, other))
            .SelectMany(other => Footprint(other, new(other.X!.Value, other.Y!.Value))).ToHashSet();
        if (OpeningHeroPlacement.ReservedCells(room, board) is { } reserved)
            occupied.UnionWith(reserved);
        if (TableGeometry.NeutralCells(board, room.Package) is { } neutral)
            occupied.UnionWith(neutral);
        if (pending.OptionalDeployment && StoryDeploymentCells.NearHeroes(room, board, figure) is { } excluded)
            occupied.UnionWith(excluded);
        if (ActionEngine.ForbiddenInterior(room, board, figure) is { } interior)
            occupied.UnionWith(interior);
        var area = StoryDeploymentCells.AllowedCells(StoryDeploymentCells.CurrentStage(room, board), board, figure);
        if (strict)
            area = area is null ? origins : area.Intersect(origins).ToHashSet();
        // 多格底座还要检查内部边，筛过合法落点再比较到部署点的距离。
        var checkBase = massive || figure.W > 1 || figure.H > 1;
        var terrain = checkBase ? null : TableGeometry.Terrain(board, room.Package, figure, moving: true);
        var allowed = checkBase ? StoryPlacement.Fits(room, board, new(figure.Owner), area, [],
            figure, deploy: true).ToHashSet() : null;
        var geometry = TableGeometry.For(board, room.Package);
        IEnumerable<(MovementFootprint Cell, int Distance)> Rank(HashSet<Cell> points)
        {
            IEnumerable<(Cell Cell, int Distance)> ranked = strict
                ? points.OrderBy(c => c.Y).ThenBy(c => c.X).Select(cell => (cell, 0))
                : geometry.CellsByDistance(points);
            if (figure is { W: 1, H: 1 })
                return ranked.Select(item => (new MovementFootprint(item.Cell, 1, 1), item.Distance));
            var shape = new MovementFootprint(default, figure.W, figure.H);
            return ranked.SelectMany(item => shape.Covering(item.Cell).Select(fit => (Cell: fit, item.Distance)))
                .DistinctBy(item => item.Cell);
        }

        // 增援每次可另选一点。部署和增援都逐点算最近格，剧本限区才合并计算。
        var separate = board.Story?.DeploymentWindow?.RegionId is null && point is null;
        IEnumerable<HashSet<Cell>> groups = separate ? origins.Select(cell => new HashSet<Cell> { cell }) : [origins];
        var viable = groups.Select(points => Rank(points)
            .Where(item => allowed?.Contains(item.Cell) != false && CanPlace(item.Cell.Orient(figure), item.Cell.Cell, occupied, area, terrain))
            .ToArray()).Where(rank => rank.Length > 0);
        // 自动增援先选有位置的点，不能因为别处有空点就跳过它。
        var ranks = (pending.Reinforce ? viable : viable.OrderBy(rank => rank[0].Distance)).ToArray();
        return selected =>
        {
            var choices = new HashSet<MovementFootprint>();
            foreach (var rank in ranks)
            {
                var remaining = rank;
                for (var i = 0; remaining.Length > 0; i++)
                {
                    var nearest = remaining.TakeWhile(item => item.Distance == remaining[0].Distance);
                    if (i == selected.Count)
                    {
                        foreach (var item in nearest)
                        {
                            if (pending.Figures.Length > i + 1 && !CanFitRemaining(remaining.Select(r => r.Cell).ToArray(),
                                item.Cell, pending.Figures.Length - i - 1))
                                continue;
                            if (automatic)
                                return [item.Cell];
                            choices.Add(item.Cell);
                        }
                        break;
                    }
                    var placed = new MovementFootprint(selected[i], pending.Figures[i].W, pending.Figures[i].H);
                    if (!nearest.Any(item => item.Cell == placed))
                        break;
                    remaining = remaining.Where(item => !item.Cell.Overlaps(placed)).ToArray();
                }
            }
            return [.. choices];
        };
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
        return actions.DeploymentOrigins(regionId).OrderBy(cell => cell.Y).ThenBy(cell => cell.X).ToArray();
    }

    internal static MovementFootprint[] FreeDeploymentCells(RoomState room, BoardState board, FigureView figure,
        int remaining, Cell? origin)
    {
        var window = board.Story?.DeploymentWindow;
        var strict = window?.StrictRegion == true;
        var area = strict ? new BoardActions(room, board, "p1", default)
            .DeploymentOrigins(window!.RegionId) : null;
        var candidates = StoryPlacement.Fits(room, board, new("p1") { StrictRegion = strict }, area, [], figure,
            deploy: true);
        if (origin is not { } point || strict)
            return candidates.Where(cell => CanFitRemaining(candidates, cell, remaining)).ToArray();

        // 只考虑从部署点可达、还能放下同组其余棋子的最近格。
        var distances = TableGeometry.For(board, room.Package, figure).CellsByDistance([point])
            .ToDictionary(item => item.Cell, item => item.Distance);
        var reachable = candidates.Select(cell => (Cell: cell, Distance: cell.Cells()
                .Min(occupied => distances.GetValueOrDefault(occupied, int.MaxValue))))
            .Where(item => item.Distance < int.MaxValue).ToArray();
        var reachableCells = reachable.Select(item => item.Cell).ToArray();
        var viable = reachable.Where(item => CanFitRemaining(reachableCells, item.Cell, remaining)).ToArray();
        var nearest = viable.Length == 0 ? int.MaxValue : viable.Min(item => item.Distance);
        return viable.Where(item => item.Distance == nearest).Select(item => item.Cell).ToArray();
    }

    internal static string PlaceFreeDeploymentGroup(RuleBatchContext rules, string groupId, FigureView[] figures,
        IReadOnlyList<Cell> cells)
    {
        var actions = new BoardActions(rules.Room, rules.Board, "p1", default, rules);
        var requested = JsonSerializer.SerializeToElement(cells.Select(cell => new { x = cell.X, y = cell.Y }));
        return actions.PlaceStatusGroup(new(groupId, figures, false, 0, []), requested);
    }

    internal static bool CanFitRemaining(MovementFootprint[] candidates, MovementFootprint placed, int remaining)
    {
        if (remaining == 0)
            return true;
        var available = candidates.Where(fit => !fit.Overlaps(placed)).ToArray();
        if (available.Length < remaining)
            return false;
        if (placed.W == 1 && placed.H == 1)
            return true;
        return available.Any(cell => CanFitRemaining(available, cell, remaining - 1));
    }
}

using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed record StatusDeploymentOrder(string GroupId, bool Reinforce, JsonElement Cells, string? RegionId)
{
    public string CostKind => Reinforce ? "reinforce" : "deploy";
    public bool PreviewCostOnly { get; init; }

    internal static StatusDeploymentOrder Automatic(string groupId, bool reinforce) => new(groupId, reinforce, default, null);
}

internal sealed partial class BoardActions
{
    private string DeployInStatus(bool reinforce)
    {
        var order = new StatusDeploymentOrder(input.Text("groupId"), reinforce,
            input.Property(reinforce ? "cell" : "cells"), input.OptionalText("regionId"));
        order = order with { Cells = order.Cells.ValueKind == JsonValueKind.Undefined
            ? JsonSerializer.SerializeToElement<object?>(null) : order.Cells.Clone() };
        return DeployInStatus(order, finish: false);
    }

    internal static void PreviewStatusDeployment(RuleBatchContext rules, StatusDeploymentOrder order) =>
        new BoardActions(rules.Room, rules.Board, rules.Seat, default, rules).DeployInStatus(order, finish: false);

    internal static void FinishStatusDeployment(RuleBatchContext rules, StatusDeploymentOrder order)
    {
        // 效果可以让另一方选择，部署仍由发起操作的指挥官方执行。
        var actions = new BoardActions(rules.Room, rules.Board, "p1", default, rules);
        rules.Log($"status.{order.CostKind}", actions.DeployInStatus(order, finish: true));
    }

    internal static string DeployUsingSurges(RuleBatchContext rules, string groupId, bool reinforce, int alreadyPaid,
        Cell? deploymentPoint = null) =>
        new BoardActions(rules.Room, rules.Board, "p1", default, rules)
            .DeployInStatus(StatusDeploymentOrder.Automatic(groupId, reinforce), finish: false, surgeAlreadyPaid: alreadyPaid,
                deploymentPoint: deploymentPoint);

    internal static bool CanDeployUsingSurges(RuleBatchContext rules, string groupId, bool reinforce, int alreadyPaid,
        bool choosePoint = false, int? remainingSurges = null)
    {
        var actions = new BoardActions(rules.Room, rules.Board, "p1", default, rules);
        var order = StatusDeploymentOrder.Automatic(groupId, reinforce);
        return choosePoint
            ? actions.SurgeDeploymentPoints().Any(point => actions.CanPlaceUsingSurges(order, alreadyPaid, point, remainingSurges))
            : actions.CanPlaceUsingSurges(order, alreadyPaid, remainingSurges: remainingSurges);
    }

    internal static Cell[] EligibleSurgeDeploymentPoints(RuleBatchContext rules, string groupId, bool reinforce, int alreadyPaid)
    {
        var actions = new BoardActions(rules.Room, rules.Board, "p1", default, rules);
        var order = StatusDeploymentOrder.Automatic(groupId, reinforce);
        return actions.SurgeDeploymentPoints().Where(point => actions.CanPlaceUsingSurges(order, alreadyPaid, point))
            .OrderBy(point => point.Y).ThenBy(point => point.X).ToArray();
    }

    private HashSet<Cell> SurgeDeploymentPoints() =>
        DeploymentOrigins(board.Story?.DeploymentWindow?.RegionId, allActive: true);

    private bool CanPlaceUsingSurges(StatusDeploymentOrder order, int alreadyPaid, Cell? deploymentPoint = null,
        int? remainingSurges = null)
    {
        try
        {
            DeployInStatus(order, finish: false, surgeAlreadyPaid: alreadyPaid, previewPlacement: true,
                remainingSurges: remainingSurges,
                deploymentPoint: deploymentPoint);
            return true;
        }
        catch (OperationError)
        {
            return false;
        }
    }

    private string DeployInStatus(StatusDeploymentOrder order, bool finish, int? surgeAlreadyPaid = null,
        bool previewPlacement = false, int? remainingSurges = null, Cell? deploymentPoint = null)
    {
        var surgeFunded = surgeAlreadyPaid.HasValue;
        var reinforce = order.Reinforce;
        var storyWindow = board.Story?.DeploymentWindowOpen == true;
        var window = storyWindow ? board.Story!.DeploymentWindow : null;
        if (room.Mode != "campaign" || !surgeFunded && (storyWindow
                ? reinforce && window?.AllowReinforcement != true : board.Phase != BoardState.StatusPhase))
            throw new OperationError(reinforce ? "当前没有可用的增援窗口" : "当前没有可用的部署窗口");
        if (seat != "p1")
            throw new OperationError("仅指挥官方可以部署或增援");
        if (!reinforce && !storyWindow && !surgeFunded && board.Story?.BlockStatusDeployment == true)
            throw new OperationError("本次状态阶段不能部署");

        var group = board.Groups[GroupIndex(order.GroupId)];
        var unit = Find(room.Package.Units, group.UnitDefId, definition => definition.Id, "单位");
        var figures = board.Figures.Where(figure => figure.GroupId == group.Id).ToArray();
        var requiredRegion = window?.RegionId;
        if (requiredRegion is not null && order.RegionId is not null && order.RegionId != requiredRegion)
            throw new OperationError("本次只能在剧本指定的部署区部署");
        var (canDeploy, canReinforce) = StatusDeployment.Options(board, room.Package, group, unit, figures);
        if (reinforce && !canReinforce)
            throw new OperationError("这个部署组当前不能增援");
        if (!reinforce && !canDeploy)
            throw new OperationError("这个部署组当前不能部署");

        FigureView[] placing = reinforce ? [figures.First(figure => figure.IsGroupVacancy)] : figures;
        var costs = surgeFunded ? null : window?.WindowCosts;
        var baseCost = reinforce ? costs?.Reinforce ?? unit.ReinforceCost!.Value : costs?.Deploy ?? unit.Cost;
        var targetId = placing[0].Id;
        var optionalDeployment = !reinforce && !surgeFunded && (!storyWindow || window?.OptionalDeployment == true);
        if (!surgeFunded && !finish && rules is not null)
        {
            DeploymentCost.Enqueue(rules, group, targetId, order.CostKind, baseCost, optionalDeployment);
            if (rules.DeferStatusDeployment(order))
                return $"{(reinforce ? "准备增援" : "准备部署")} {group.Label}，进入费用窗口";
        }

        var price = surgeFunded ? new DeploymentCost(baseCost, 0, [])
            : DeploymentCost.Resolve(board, finish ? rules : null, group, targetId, order.CostKind, baseCost);
        if (price.FigureCount is { } count)
            placing = placing[..count];
        // 保留费用时点的基础费用，开窗减费与其他费用修正一起结算。
        if (!surgeFunded && !reinforce && window?.DeploymentDiscount is { } discount
            && unit.Tags?.Any(discount.TagsAny.Contains) == true)
            price = price with { Delta = price.Delta - discount.Amount };
        var cost = price.Total;
        var additionalSurges = surgeFunded ? baseCost - surgeAlreadyPaid!.Value : 0;
        if (surgeFunded && (additionalSurges < 0 || (remainingSurges ?? FinalAttackResolution().Surges.Remaining) < additionalSurges))
            throw new OperationError("涌动不足以支付部署费用");
        var index = Index(board.Trackers, ModePreset.Threat, tracker => tracker.Id, "威胁计数器");
        var threat = board.Trackers[index];
        if (!surgeFunded && cost > threat.Value)
            throw new OperationError($"威胁值不足，需要 {cost}，当前 {threat.Value}");
        if (!surgeFunded && window?.MaxTotalCost is { } maximum && cost > maximum - window.SpentThreat)
            throw new OperationError($"超过本次部署剩余费用上限 {maximum - window.SpentThreat}");
        if (order.PreviewCostOnly)
            return "";

        var requested = order.Cells;
        // 旧客户端先选整组落点，费用待选随后才确定人数。
        if (placing.Length < figures.Length && price.FigureCount is not null
            && requested.ValueKind == JsonValueKind.Array && requested.GetArrayLength() == figures.Length)
            requested = JsonSerializer.SerializeToElement(requested.EnumerateArray().Take(placing.Length));
        var regionId = order.RegionId;
        var script = room.Package.Scenarios.Single(item => item.Id == room.ScenarioId).Script;
        if (!surgeFunded && requiredRegion is null && board.Story is not null && script?.StatusPlacementAnywhere == true)
        {
            if (regionId is not null)
                throw new OperationError("此任务的状态阶段部署请选择空格");
            return PlaceAnywhere(new(group.Id, placing, reinforce, cost, [], baseCost, price.Delta, price.Cards,
                optionalDeployment), requested);
        }
        var excluded = optionalDeployment ? StoryDeploymentCells.NearHeroes(room, board, placing[0]) : null;
        var strictArea = window?.StrictRegion == true ? RequireDeploymentOrigins(requiredRegion) : null;
        IEnumerable<(Cell Cell, int Distance)> RankedCells(IEnumerable<(Cell Cell, int Distance)> points)
        {
            if (!unit.Massive || placing[0] is { W: 1, H: 1 })
                return points;
            // 从部署点向外按格距枚举。底座覆盖部署点即为零距，左上角可以在别格。
            return points.SelectMany(item =>
                from dy in Enumerable.Range(0, placing[0].H)
                from dx in Enumerable.Range(0, placing[0].W)
                select (Cell: new Cell(item.Cell.X - dx, item.Cell.Y - dy), item.Distance))
                .DistinctBy(item => item.Cell);
        }

        if (requested.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            IEnumerable<Cell> candidates;
            if (deploymentPoint is { } point)
            {
                candidates = RankedCells(TableGeometry.For(board, room.Package).CellsByDistance([point])).Select(item => item.Cell);
            }
            else
            {
                candidates = strictArea is not null
                    ? strictArea.OrderBy(cell => cell.Y).ThenBy(cell => cell.X)
                    : RankedCells(DeploymentCells(requiredRegion ?? regionId)).Select(item => item.Cell);
            }
            PlaceStatusFigures(placing, candidates, excluded, automatic: true, strictArea: strictArea,
                previewPlacement: previewPlacement);
        }
        else
        {
            if (regionId is not null)
                throw new OperationError("请只提供部署区或指定坐标");
            Cell[] cells = reinforce ? [ReadCell(requested)]
                : OperationInput.Elements(requested, "cells").Select(ReadCell).ToArray();
            if (cells.Length != placing.Length)
                throw new OperationError("请给每枚部署棋子指定一个格子");
            var regionCells = requiredRegion is null || strictArea is not null
                ? null : RankedCells(DeploymentCells(requiredRegion)).ToArray();
            PlaceStatusFigures(placing, cells, excluded, automatic: false, regionCells, strictArea);
        }

        if (previewPlacement)
            return "";
        var log = PayForStatusPlacement(group, placing.Length, reinforce, cost, index, baseCost, price.Delta,
            payThreat: !surgeFunded, costCards: price.Cards, optionalDeployment: optionalDeployment);
        if (surgeFunded)
            board.Attack = CurrentAttack with
            {
                SurgeFundedDeploymentSpent = checked(CurrentAttack.SurgeFundedDeploymentSpent + additionalSurges)
            };
        return log;
    }

    private string PayForStatusPlacement(GroupView group, int count, bool reinforce, long cost, int index,
        long baseCost, long delta, bool payThreat = true, string[]? costCards = null, bool optionalDeployment = false)
    {
        var threat = board.Trackers[index];
        var window = board.Story?.DeploymentWindow;
        var exhaust = window?.ExhaustGroups == true;
        if (exhaust || !reinforce)
            UpdateActivations(board, GroupIndex(group.Id), group.ActivationTokens, exhaust ? group.ActivationTokens : 0);
        if (payThreat)
        {
            ModePreset.SetTracker(room, board, index, threat.Value - cost);
            if (window?.MaxTotalCost is not null)
                window.SpentThreat += cost;
        }
        if (!reinforce)
        {
            // 未出场的组员可在之后增援。它们没有被击败，不触发击败效果。
            if (count < group.FigureIds.Length)
                for (var i = 0; i < board.Figures.Count; i++)
                    if (board.Figures[i] is { X: null } member && member.GroupId == group.Id)
                        board.Figures[i] = member with { AwaitingReinforcement = true };
            board.Story?.UnrevealedReserveGroups.Remove(group.Id);
            if (rules is not null && !rules.IsPreview)
                GroupAttachments.Deployed(rules, group, costCards, optionalDeployment);
        }
        if (window is { MaxGroups: not null })
            window.DeployedGroups++;
        var adjustment = delta == 0 ? "" : $"，费用修正 {delta:+0;-0;0}";
        return payThreat
            ? $"{(reinforce ? "增援" : "部署")} {group.Label} ×{count}，基础费用 {baseCost}{adjustment}。"
                + $"花费 {cost} 点威胁，{threat.Value} → {board.Trackers[index].Value}。"
            : $"{(reinforce ? "增援" : "部署")} {group.Label} ×{count}，使用 {cost} 点涌动支付费用。";
    }

    // 普通部署从启用区向外数格，棋子占位只影响落点。
    private IEnumerable<(Cell Cell, int Distance)> DeploymentCells(string? regionId) =>
        TableGeometry.For(board, room.Package).CellsByDistance(RequireDeploymentOrigins(regionId));

    private HashSet<Cell> RequireDeploymentOrigins(string? regionId)
    {
        var origins = DeploymentOrigins(regionId);
        if (origins.Count == 0)
            throw new OperationError("没有可用部署区，请指定落点");
        return origins;
    }

    private HashSet<Cell> DeploymentOrigins(string? regionId, bool allActive = false)
    {
        var scenario = room.Package.Scenarios.Single(item => item.Id == room.ScenarioId);
        var story = board.Story;
        var stageId = story?.MapStageId ?? StoryMapStage.Initial;
        var stage = StoryDeploymentCells.CurrentStage(room, board);
        var regions = StoryDeploymentCells.ResolveRegions(stage, board)
            .Where(region => region.Deployment?.Seat == "p1").ToArray();
        var active = regions.Where(region => (regionId is null || region.Id == regionId)
            && (story?.ActiveRegions.Contains(region.Id) == true
                || story?.DeploymentWindow?.AllowsInactiveRegion(region.Id) == true));
        if (story?.DeploymentWindow is { UseRegionOrigin: true } window)
            active = active.Select(window.DeploymentArea);
        var cells = allActive ? active.SelectMany(region => region.Cells) : active.FirstOrDefault()?.Cells ?? [];
        if (regionId is null && regions.Length == 0 && stageId == StoryMapStage.Initial)
            cells = scenario.Zones.FirstOrDefault(zone => zone.Seat == "p1")?.Cells ?? [];
        var origins = cells.Select(cell => new Cell(cell[0], cell[1])).ToHashSet();
        if (regionId is null && story is not null)
            origins.UnionWith(StoryDeploymentCells.FromTokens(board, room.Package, "p1"));
        return origins;
    }

    private static Cell ReadCell(JsonElement value)
    {
        var cell = new OperationInput(value);
        return new(cell.Int("x"), cell.Int("y"));
    }

    private void PlaceStatusFigures(FigureView[] placing, IEnumerable<Cell> cells, HashSet<Cell>? excluded, bool automatic,
        (Cell Cell, int Distance)[]? regionCells = null, HashSet<Cell>? strictArea = null, bool previewPlacement = false)
    {
        var massive = ActionEngine.IsMassive(room, placing[0]);
        var occupied = board.Figures.Where(StatusDeployment.IsOnMap)
            .Where(other => !massive || !ActionEngine.CanBePushed(room, board, other))
            .SelectMany(figure => Footprint(figure, new(figure.X!.Value, figure.Y!.Value))).ToHashSet();
        if (excluded is not null)
            occupied.UnionWith(excluded);
        var deploymentArea = StoryDeploymentCells.AllowedCells(StoryDeploymentCells.CurrentStage(room, board), placing[0].UnitDefId, board.Story);
        if (deploymentArea is not null && strictArea is not null)
            deploymentArea.IntersectWith(strictArea);
        deploymentArea ??= strictArea;
        if (ActionEngine.ForbiddenInterior(room, board, placing[0]) is { } interior)
            occupied.UnionWith(interior);
        using var candidates = cells.GetEnumerator();
        foreach (var figure in placing)
        {
            // 巨型底座已由剧情部署候选校验地形，不能再套用普通棋子的停格限制。
            var terrain = massive ? null : TableGeometry.Terrain(board, room.Package, figure, moving: true);
            var allowed = massive ? StoryPlacement.Candidates(room, board, new(figure.Owner), deploymentArea, [],
                figure, deploy: true).ToHashSet() : null;
            bool Available(Cell anchor) => allowed?.Contains(anchor) != false
                && CanPlace(figure, anchor, occupied, deploymentArea, terrain);
            Cell? selected = null;
            while (candidates.MoveNext())
            {
                var cell = candidates.Current;
                if (Available(cell))
                {
                    selected = cell;
                    break;
                }
                if (!automatic)
                    throw new OperationError("指定的部署格不可用");
            }

            if (selected is not { } target)
                throw new OperationError(strictArea is not null
                    ? "指定部署区放不下全部棋子" : "部署区附近放不下全部棋子，请指定落点");
            if (regionCells is not null)
            {
                // 手选可在同距离的合法格之间挑选。已放下的同组棋子也占位。
                var nearestDistance = regionCells.Where(item => Available(item.Cell))
                    .Select(item => (int?)item.Distance).FirstOrDefault();
                if (!regionCells.Any(item => item.Cell == target && item.Distance == nearestDistance))
                    throw new OperationError("指定的部署格必须在剧本部署区最近的可用格内");
            }
            occupied.UnionWith(Footprint(figure, target));
            // 预览只累加占格，用同一套落点规则校验完整组。
            if (!previewPlacement)
            {
                WriteStatusPlacement(board, figure, target);
                DeploymentPush(rules, figure);
            }
        }
    }

    internal static void RestoreDefeatedFigure(RuleBatchContext rules, FigureView figure, Cell cell)
    {
        // 即使同一批次就重新部署，击败也已结束这枚棋子的激活。
        var board = rules.Board;
        if (board.Activation is { } active && active.FigureId == figure.Id)
            ActionEngine.EndActivation(rules, active);
        WriteStatusPlacement(board, figure, cell);
        DeploymentPush(rules, figure);
        var unit = FigureDamage.Unit(rules.Room.Package, figure);
        if (unit.Unique)
            board.DefeatedUniqueUnits.Remove(unit.Name);
    }

    internal static void WriteStatusPlacement(BoardState target, FigureView figure, Cell cell)
    {
        var index = target.Figures.FindIndex(item => item.Id == figure.Id);
        target.Figures[index] = figure with
        {
            X = cell.X, Y = cell.Y, Defeated = false, AwaitingReinforcement = false, Damage = 0, Strain = 0, Conditions = [], Flags = []
        };
    }

    private bool CanPlace(FigureView figure, Cell cell, HashSet<Cell> occupied, HashSet<Cell>? deploymentArea,
        string[]? terrain) =>
        PackageValidation.InMap(board.Map, cell.X, cell.Y)
        && figure.W <= board.Map.Width - cell.X && figure.H <= board.Map.Height - cell.Y
        && Footprint(figure, cell).All(point => !occupied.Contains(point) && deploymentArea?.Contains(point) != false
            && (terrain is null || TableGeometry.IsDeployableTerrain(terrain[point.Y][point.X])));

    private static IEnumerable<Cell> Footprint(FigureView figure, Cell cell)
    {
        for (var y = 0; y < figure.H; y++)
        for (var x = 0; x < figure.W; x++)
            yield return new(cell.X + x, cell.Y + y);
    }
}

internal static class StatusDeployment
{
    public static StatusDeploymentView View(RoomState room, Func<StatusDeploymentOrder, bool>? canComplete = null)
    {
        if (room.PendingBatch is not null)
            return new([], []);
        var units = room.Package.Units.ToDictionary(unit => unit.Id);
        var figures = room.Board.Figures.ToLookup(figure => figure.GroupId);
        var deployable = new List<string>();
        var reinforceable = new List<string>();
        foreach (var group in room.Board.Groups.Where(group => group.Owner == "p1"))
        {
            var (canDeploy, canReinforce) = Options(room.Board, room.Package, group, units[group.UnitDefId],
                figures[group.Id].ToArray());
            // 剧本窗口可手选落点，常规状态阶段的候选对应默认落点的请求。
            if (canDeploy && (canComplete is null || canComplete(StatusDeploymentOrder.Automatic(group.Id, reinforce: false))))
                deployable.Add(group.Id);
            if (canReinforce && (canComplete is null || canComplete(StatusDeploymentOrder.Automatic(group.Id, reinforce: true))))
                reinforceable.Add(group.Id);
        }
        return new(deployable.ToArray(), reinforceable.ToArray());
    }

    public static bool Placed(BoardState before, BoardState after, StatusDeploymentOrder order)
    {
        var onMap = after.Figures.Count(figure => figure.GroupId == order.GroupId && IsOnMap(figure));
        return order.Reinforce
            ? onMap > before.Figures.Count(figure => figure.GroupId == order.GroupId && IsOnMap(figure))
            : onMap > 0;
    }

    public static (bool Deploy, bool Reinforce) Options(BoardState board, PackageDef package, GroupView group, UnitDef unit,
        FigureView[] figures)
    {
        if (group.Owner != "p1" || group.SeatCompanion || group.SetAside || unit.Side == "p2" || figures.Length == 0
            || board.Story is { } story && story.UnrevealedReserveGroups.ContainsKey(group.Id)
                && story.OpenDeploymentGroups?.Contains(group.Id) != true
                && !story.AdditionalOpenDeploymentGroups.Contains(group.Id)
            || unit.Unique && board.DefeatedUniqueUnits.Contains(unit.Name))
            return (false, false);

        var onMap = figures.Count(IsOnMap);
        var missing = figures.Count(figure => figure.IsGroupVacancy);
        var window = board.Story?.DeploymentWindow;
        if (board.Story?.DeploymentWindowOpen == true)
        {
            if (window?.Allows(unit.Id) == false || onMap > 0 && window?.AllowReinforcement != true)
                return (false, false);
        }
        if (onMap > 0)
            return (false, unit.ReinforceCost is not null && missing > 0
                && board.Story?.NoReinforceGroups.Contains(group.Id) != true
                && board.Effects.DeploymentRestrictions.Any(item => item.GroupId == group.Id && item.NoReinforce) != true);

        var anotherUniqueInPlay = unit.Unique && board.Groups.Any(other => other.Id != group.Id && other.Owner == "p1"
            && package.Units.Any(definition => definition.Id == other.UnitDefId && definition.Unique && definition.Name == unit.Name)
            && board.Figures.Any(figure => figure.GroupId == other.Id && IsOnMap(figure)));
        var allowsRedeploy = !unit.Unique && board.Story?.NoRedeployGroups.Contains(group.Id) != true
            && board.Effects.DeploymentRestrictions.Any(item => item.GroupId == group.Id && item.NoRedeploy) != true;
        return (!anotherUniqueInPlay && !figures.Any(figure => board.Story?.EvacuatedFigures.Contains(figure.Id) == true)
            && (missing == 0 || missing == figures.Length && allowsRedeploy), false);
    }

    public static bool IsOnMap(FigureView figure) =>
        !figure.Defeated && figure.X is not null && figure.Y is not null;

    public static void RecordDefeatedUniqueGroup(BoardState board, PackageDef package, string groupId)
    {
        var group = board.Groups.Find(group => group.Id == groupId && group.Owner == "p1");
        if (group is not null && group.FigureIds.Length > 0
            && package.Units.FirstOrDefault(unit => unit.Id == group.UnitDefId) is { Unique: true } unit
            && board.Figures.Where(figure => figure.GroupId == groupId).All(figure => figure.IsGroupVacancy))
            board.DefeatedUniqueUnits.Add(unit.Name);
    }
}

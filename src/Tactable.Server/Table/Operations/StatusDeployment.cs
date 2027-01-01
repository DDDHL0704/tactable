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
    public int? PrintedCost(UnitDef unit) => Reinforce ? unit.ReinforceCost : unit.Cost;
    public int? BaseCost(UnitDef unit, StoryWindowCosts? costs) =>
        (Reinforce ? costs?.Reinforce : costs?.Deploy) ?? PrintedCost(unit);

    public bool ChooseCells { get; init; }
    public bool PreviewWithoutPlacement { get; init; }

    internal static StatusDeploymentOrder Automatic(string groupId, bool reinforce) => new(groupId, reinforce, default, null);
}

internal sealed class DeploymentError(string code, string message, long? shortfall = null) : OperationError(message)
{
    internal string Code { get; } = code;
    internal long? Shortfall { get; } = shortfall;
}

internal sealed record DeploymentPreview(long? ActualCost = null, long? Shortfall = null, bool CostPending = false,
    string? ReasonCode = null, string? Reason = null)
{
    public bool Available => ReasonCode is null;
    public static DeploymentPreview Blocked(string reason, string code = "restricted") =>
        new(ReasonCode: code, Reason: reason);
}

internal sealed partial class BoardActions
{
    private string DeployInStatus(bool reinforce)
    {
        var order = new StatusDeploymentOrder(input.Text("groupId"), reinforce,
            input.Property(reinforce ? "cell" : "cells"), input.OptionalText("regionId"))
        { ChooseCells = input.OptionalBool("chooseCells") == true };
        if (order.ChooseCells && (order.RegionId is not null || order.Cells.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)))
            throw new OperationError("逐枚选择时请省略坐标和部署区");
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
        rules.Log($"status.{order.CostKind}", actions.DeployInStatus(order, finish: true), changes: rules.TakePlacements());
    }

    internal static string DeployUsingSurges(RuleBatchContext rules, string groupId, bool reinforce, int alreadyPaid,
        Cell? deploymentPoint, Func<FigureView, MovementFootprint[], MovementFootprint?> chooseFit) =>
        new BoardActions(rules.Room, rules.Board, "p1", default, rules)
            .DeployInStatus(StatusDeploymentOrder.Automatic(groupId, reinforce), finish: false, surgeAlreadyPaid: alreadyPaid,
                deploymentPoint: deploymentPoint, chooseFit: chooseFit);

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
        DeploymentOrigins(board.Story?.DeploymentWindow?.RegionId);

    private bool CanPlaceUsingSurges(StatusDeploymentOrder order, int alreadyPaid, Cell? deploymentPoint = null,
        int? remainingSurges = null)
    {
        try
        {
            DeployInStatus(order, finish: false, surgeAlreadyPaid: alreadyPaid, previewPlacement: true,
                remainingSurges: remainingSurges, deploymentPoint: deploymentPoint);
            return true;
        }
        catch (OperationError)
        {
            return false;
        }
    }

    private string DeployInStatus(StatusDeploymentOrder order, bool finish, int? surgeAlreadyPaid = null,
        bool previewPlacement = false, int? remainingSurges = null, Cell? deploymentPoint = null,
        Func<FigureView, MovementFootprint[], MovementFootprint?>? chooseFit = null)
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
            throw new DeploymentError("restricted", "本次状态阶段不能部署");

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
            throw new OperationError("现在不能部署这组，换一组");

        FigureView[] placing = reinforce ? [figures.First(figure => figure.IsGroupVacancy)] : figures;
        var costs = surgeFunded ? null : window?.WindowCosts;
        var baseCost = order.BaseCost(unit, costs)!.Value;
        var targetId = placing[0].Id;
        var optionalDeployment = !reinforce && !surgeFunded && (!storyWindow || window?.OptionalDeployment == true);
        if (!surgeFunded && !finish && rules is not null)
        {
            DeploymentCost.Enqueue(rules, group, targetId, order.CostKind, baseCost, optionalDeployment);
            if (rules.DeferStatusDeployment(order))
                return board.Story?.UnrevealedReserveGroups.ContainsKey(group.Id) == true
                    ? "正在选择部署费用"
                    : $"{(reinforce ? "准备增援" : "准备部署")} {group.Label}，进入费用窗口";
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
        int? surgesLeft = null;
        var additionalSurges = surgeFunded ? baseCost - surgeAlreadyPaid!.Value : 0;
        if (surgeFunded)
        {
            if (additionalSurges < 0)
                throw new OperationError("部署费用已变，重新选择");
            var available = remainingSurges ?? FinalAttackResolution().Surges.Remaining;
            if (available < additionalSurges)
                throw new OperationError($"部署还差{additionalSurges - available}电");
            surgesLeft = available - additionalSurges;
        }
        var index = Index(board.Trackers, ModePreset.Threat, tracker => tracker.Id, "威胁计数器");
        var threat = board.Trackers[index];
        if (!surgeFunded && rules is { IsPreview: true })
            rules.PreviewDeploymentCost = cost;
        if (!surgeFunded && cost > threat.Value)
            throw new DeploymentError("shortfall", $"还差{cost - threat.Value}威胁，需要{cost}，现有{threat.Value}",
                cost - threat.Value);
        if (!surgeFunded && window?.MaxTotalCost is { } maximum && cost > maximum - window.SpentThreat)
            throw new DeploymentError("limit", $"超过本次部署剩余费用上限 {maximum - window.SpentThreat}");
        var pending = new StatusPlacementOrder(group.Id, placing, reinforce, cost, [], OptionalDeployment: optionalDeployment);
        var script = room.Package.Scenarios.Single(item => item.Id == room.ScenarioId).Script;
        var anywhere = !surgeFunded && requiredRegion is null && board.Story is not null && script?.StatusPlacementAnywhere == true;
        if (order.PreviewWithoutPlacement)
        {
            // 减费可能改变人数。首格候选已保证其余棋子也放得下，不必替玩家选落点。
            if (anywhere)
            {
                var excluded = optionalDeployment ? StoryDeploymentCells.NearHeroes(room, board, placing[0]) : null;
                var available = StoryPlacement.Fits(room, board, new("p1"), null, [], placing[0], deploy: true, excluded: excluded);
                if (!available.Any(cell => CanFitRemaining(available, cell, placing.Length - 1)))
                    throw new DeploymentError("noSpace", "没有足够的合法部署格");
            }
            else if (RankedStatusCells(pending, requiredRegion, automatic: true)([]).Length == 0)
                throw new DeploymentError("noSpace", "部署区放不下全部棋子");
            return "";
        }

        var requested = order.Cells;
        // 旧客户端先选整组落点，费用待选随后才确定人数。
        if (placing.Length < figures.Length && price.FigureCount is not null
            && requested.ValueKind == JsonValueKind.Array && requested.GetArrayLength() == figures.Length)
            requested = JsonSerializer.SerializeToElement(requested.EnumerateArray().Take(placing.Length));
        var regionId = order.RegionId;
        if (anywhere)
        {
            if (regionId is not null)
                throw new OperationError("此任务的状态阶段部署请选择空格");
            return PlaceStatusGroup(new(group.Id, placing, reinforce, cost, [], baseCost, price.Delta, price.Cards,
                optionalDeployment), requested);
        }
        if (!surgeFunded && (order.ChooseCells || requested.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)))
        {
            if (regionId is not null)
                throw new OperationError("请只提供部署区或指定坐标");
            return PlaceStatusGroup(new(group.Id, placing, reinforce, cost, [], baseCost, price.Delta, price.Cards,
                optionalDeployment, Ranked: true), requested);
        }

        var chooseOrientation = chooseFit is not null && placing[0].W != placing[0].H;
        var cells = RankedStatusCells(pending, requiredRegion ?? regionId, deploymentPoint, automatic: !chooseOrientation);
        var selected = new List<Cell>();
        while (selected.Count < placing.Length)
        {
            var choices = cells(selected);
            if (choices.Length == 0)
                throw new DeploymentError("noSpace", window?.StrictRegion == true
                    ? "指定部署区放不下全部棋子" : "部署区附近放不下全部棋子，请指定落点");
            var figure = placing[selected.Count];
            var fit = chooseOrientation ? chooseFit!(figure, choices) : choices[0];
            if (fit is null)
                return "";
            placing[selected.Count] = fit.Orient(figure);
            selected.Add(fit.Cell);
        }
        if (previewPlacement)
            return "";
        PlaceSelected(placing, selected);
        var log = PayForStatusPlacement(group, placing.Length, reinforce, cost, index, baseCost, price.Delta,
            surgesLeft: surgesLeft, costCards: price.Cards, optionalDeployment: optionalDeployment);
        foreach (var member in placing)
            rules?.Note(new(reinforce ? "reinforce" : "deploy", member.Id));
        if (surgeFunded)
        {
            board.Attack = CurrentAttack with
            {
                SurgeFundedDeploymentSpent = checked(CurrentAttack.SurgeFundedDeploymentSpent + additionalSurges)
            };
            // 部署后的响应可能由对席回答，此时骰卡也要包含刚补交的电。
            var roll = CurrentAttackRoll;
            var abilities = SurgeAbilities(roll.Target!.Kind == "figure");
            UpdateAttackTally(roll, ResolveAttack(roll, abilities, CurrentAttack.Purchases), abilities);
        }
        return log;
    }

    private string PayForStatusPlacement(GroupView group, int count, bool reinforce, long cost, int index,
        long baseCost, long delta, int? surgesLeft = null, string[]? costCards = null, bool optionalDeployment = false)
    {
        var payThreat = surgesLeft is null;
        var threat = board.Trackers[index];
        var window = board.Story?.DeploymentWindow;
        var exhaust = window?.ExhaustGroups == true;
        if (exhaust || !reinforce)
            UpdateActivations(board, GroupIndex(group.Id), group.ActivationTokens, exhaust ? group.ActivationTokens : 0);
        if (payThreat)
        {
            ModePreset.SetTracker(room, board, index, threat.Value - cost, rules, reinforce ? "增援" : "部署");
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
        var text = payThreat
            ? $"{(reinforce ? "增援" : "部署")} {group.Label} ×{count}，基础费用 {baseCost}{adjustment}。"
                + $"花费 {cost} 点威胁，{threat.Value} → {board.Trackers[index].Value}。"
            : $"{(reinforce ? "增援" : "部署")} {group.Label} ×{count}，花 {cost} 点电，剩余 {surgesLeft} 点电。";
        rules?.ReportPlacement(text, BattleReport.Deployment(group.Label, reinforce, count, baseCost, cost,
            payThreat ? threat.Value : null, surgesLeft ?? board.Trackers[index].Value));
        return text;
    }

    private HashSet<Cell> DeploymentOrigins(string? regionId)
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
        var cells = active.SelectMany(region => region.Cells);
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

    private void PlaceSelected(FigureView[] figures, IReadOnlyList<Cell> selected)
    {
        for (var i = 0; i < figures.Length; i++)
        {
            WriteStatusPlacement(board, figures[i], selected[i]);
            DeploymentPush(rules, figures[i]);
        }
    }

    internal static void RestoreDefeatedFigure(RuleBatchContext rules, FigureView figure, Cell cell)
    {
        // 即使同一批次就重新部署，击败也已结束这枚棋子的激活。
        var board = rules.Board;
        if (board.Activation is { } active && active.FigureId == figure.Id)
            ActionEngine.EndActivation(rules, active);
        // 同一击败响应中提前返场时，延后的退牌检查会看见新组员，必须在落位前结清旧附属。
        GroupAttachments.AfterDefeat(board, figure.GroupId, FigureDefeatKind.Defeated, rules);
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
    public static StatusDeploymentView View(RoomState room, Func<StatusDeploymentOrder, DeploymentPreview>? preview = null)
    {
        if (room.PendingBatch is not null)
            return new([], []);
        var board = room.Board;
        var storyWindow = board.Story?.DeploymentWindowOpen == true;
        var window = storyWindow ? board.Story!.DeploymentWindow : null;
        var checkDistance = window?.OptionalDeployment == true && room.Package.Scenarios
            .Single(item => item.Id == room.ScenarioId).Script?.OptionalDeploymentMinHeroDistance is not null;
        var units = room.Package.Units.ToDictionary(unit => unit.Id);
        var figures = board.Figures.ToLookup(figure => figure.GroupId);
        var candidates = new List<DeploymentOptionView>();
        var unavailable = new List<DeploymentOptionView>();
        foreach (var group in board.Groups.Where(group => group.Owner == "p1" && !group.SeatCompanion))
        {
            var unit = units[group.UnitDefId];
            var members = figures[group.Id].ToArray();
            if (unit.Side == "p2" || members.Length == 0)
                continue;
            var onMap = members.Count(IsOnMap);
            var order = StatusDeploymentOrder.Automatic(group.Id, reinforce: onMap > 0) with
            {
                // 剧本限区可手选落点，有限距的部署和普通状态阶段沿用完整试放。
                PreviewWithoutPlacement = storyWindow && (!checkDistance || onMap > 0)
            };
            var result = Restriction(board, room.Package, group, unit, members, onMap)
                ?? preview?.Invoke(order) ?? new DeploymentPreview();
            var option = new DeploymentOptionView(group.Id, unit.Id, order.CostKind, ModePreset.Threat,
                onMap, members.Length, order.PrintedCost(unit), order.BaseCost(unit, window?.WindowCosts))
            {
                ActualCost = result.ActualCost, Shortfall = result.Shortfall, CostPending = result.CostPending,
                ReasonCode = result.ReasonCode, Reason = result.Reason, RegionId = window?.RegionId
            };
            (result.Available ? candidates : unavailable).Add(option);
        }
        return new(candidates.Where(item => item.Kind == "deploy").Select(item => item.GroupId).ToArray(),
            candidates.Where(item => item.Kind == "reinforce").Select(item => item.GroupId).ToArray())
        {
            Candidates = candidates.ToArray(), Unavailable = unavailable.ToArray()
        };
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
        var onMap = figures.Count(IsOnMap);
        if (Restriction(board, package, group, unit, figures, onMap) is not null)
            return (false, false);
        return (onMap == 0, onMap > 0);
    }

    private static DeploymentPreview? Restriction(BoardState board, PackageDef package, GroupView group, UnitDef unit,
        FigureView[] figures, int onMap)
    {
        if (group.Owner != "p1" || group.SeatCompanion || unit.Side == "p2" || figures.Length == 0)
            return DeploymentPreview.Blocked("这组不能参加部署或增援");
        if (group.SetAside || board.Story is { } story && story.UnrevealedReserveGroups.ContainsKey(group.Id)
            && story.OpenDeploymentGroups?.Contains(group.Id) != true && !story.AdditionalOpenDeploymentGroups.Contains(group.Id))
            return DeploymentPreview.Blocked("本关尚未开放这组");
        if (unit.Unique && board.DefeatedUniqueUnits.Contains(unit.Name))
            return DeploymentPreview.Blocked("该唯一单位已被击败");
        if (onMap == figures.Length)
            return DeploymentPreview.Blocked($"已满编（{onMap}/{figures.Length}）", "full");

        var window = board.Story?.DeploymentWindow;
        if (board.Story?.DeploymentWindowOpen == true)
        {
            if (window?.Allows(unit.Id) == false)
                return DeploymentPreview.Blocked("本次窗口不允许这组上场");
            if (onMap > 0 && window?.AllowReinforcement != true)
                return DeploymentPreview.Blocked("本次窗口不能增援");
        }
        var missing = figures.Count(figure => figure.IsGroupVacancy);
        if (onMap > 0)
        {
            if (unit.ReinforceCost is null)
                return DeploymentPreview.Blocked("这组没有增援费用，不能增援");
            if (missing == 0)
                return DeploymentPreview.Blocked("这组没有可补回的成员");
            return AllowsReturn(board, group.Id, reinforce: true) ? null : DeploymentPreview.Blocked("这组当前不能增援");
        }

        if (unit.Unique && board.Groups.Any(other => other.Id != group.Id && other.Owner == "p1"
            && package.Units.Any(definition => definition.Id == other.UnitDefId && definition.Unique && definition.Name == unit.Name)
            && board.Figures.Any(figure => figure.GroupId == other.Id && IsOnMap(figure))))
            return DeploymentPreview.Blocked("该唯一单位已在场");
        if (figures.Any(figure => board.Story?.EvacuatedFigures.Contains(figure.Id) == true))
            return DeploymentPreview.Blocked("这组已有成员撤离");
        if (missing != 0 && (missing != figures.Length || unit.Unique || !AllowsReturn(board, group.Id, reinforce: false)))
            return DeploymentPreview.Blocked("这组当前不能重新部署");
        return null;
    }

    internal static bool AllowsReturn(BoardState board, string groupId, bool reinforce) =>
        (reinforce ? board.Story?.NoReinforceGroups : board.Story?.NoRedeployGroups)?.Contains(groupId) != true
        && !board.Effects.DeploymentRestrictions.Any(item =>
            item.GroupId == groupId && (reinforce ? item.NoReinforce : item.NoRedeploy));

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

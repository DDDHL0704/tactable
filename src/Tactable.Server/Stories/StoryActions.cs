using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    internal const string TrackerAdjustmentContinuation = "story.tracker.adjust.continue";
    internal const string InsertedActionsContinuation = "story.resumeAfterInsertedActions";
    private sealed record ActionContinuation(PlacementFrame[] Frames, ChoiceContinuation Signals);

    private StoryLog? WaitForInsertedActions(string? timing)
    {
        if (batch is null)
            return null;
        // 同批的任务事件效果可能还在规则队列里，等它们排入插入行动后再续跑。
        var pending = new ActionContinuation([.. placementFrames], SaveChoiceSignals(timing));
        batch.DeferAfterInsertedActions(InsertedActionsContinuation,
            JsonSerializer.SerializeToElement(pending, Storage.Database.Json));
        waitingForInsertedActions = true;
        return null;
    }

    internal void ResumeAfterInsertedActions(JsonElement data)
    {
        if (IsEnded)
            return;
        var pending = data.Deserialize<ActionContinuation>(Storage.Database.Json)!;
        RestoreChoiceSignals(pending.Signals);
        placementFrames.AddRange(pending.Frames);
        ResumeActionFrames(pending.Signals.Timing);
    }

    internal void ResumeTrackerAdjustment(JsonElement data)
    {
        var pending = data.Deserialize<ActionContinuation>(Storage.Database.Json)!;
        state.TrackerAdjustmentPending = false;
        RestoreChoiceSignals(pending.Signals);
        placementFrames.AddRange(pending.Frames);
        // 直接关闭部署窗口触发的资源响应没有待续跑的剧情动作。
        CheckResult(placementFrames.LastOrDefault()?.Timing);
        ResumeActionFrames(pending.Signals.Timing);
    }

    private StoryLog? Apply(StoryAction action, JsonElement mapMoves, string? timing, StoryEventDef? item) => action.Type switch
    {
        "map.switch" => SwitchMap(action, mapMoves),
        "deploy" => Deploy(action.GroupRef!, action.RegionId, action.Cells),
        "deploy.reserved" => DeployReservedGroups(action.ReservationId!, action.RegionId!),
        "deploy.addOpen" => AddOpenStoryGroup(action.GroupRef!),
        "deploy.openWindow" => OpenDeploymentWindow(action),
        "status.setRules" => SetStatusRules(action),
        "region.setActive" => SetRegion(action.RegionId!, action.Active!.Value),
        "region.reveal" => RevealRegion(action.RegionId!),
        "token.place" => PlaceToken(action.Ref, action.DefId!, action.X!.Value, action.Y!.Value, action.FaceUp ?? true, action.Audience,
            action.Attackable, action.Name, action.NameZh),
        "object.set" => SetObject(action, item),
        "token.remove" or "token.flip" => ChangeToken(action, item),
        "token.assign" => AssignTokenFaces(action),
        "token.reveal" => RevealTokenFace(action.Ref),
        "token.carry" => CarryToken(action),
        "token.dropOn" => DropOnToken(action),
        "token.consume" => ConsumeToken(action),
        "token.attachToGroup" => AttachTokenToGroup(action),
        "token.settleGroup" => SettleGroupTokens(action),
        "door.set" => SetDoor(action.DoorId!, action.State!, timing),
        "door.restore" => RestoreDoors(action, timing),
        "map.edge.set" => SetMapEdge(action.EdgeId!, action.State!),
        "tracker.set" => SetTracker(action.Id!, Amount(action.Value), false),
        "tracker.adjust" => SetTracker(action.Id!, action.FigureCount is { } count
            ? FigureCount(count) : action.CardCount is { } cards ? CardCount(cards) : Amount(action.Delta), true, timing),
        "tracker.blockIncrease" => BlockTrackerIncrease(action.Id!, action.Active!.Value),
        "figure.adjust" => AdjustFigures(action, item?.Audience),
        "figure.recover" => RecoverFigures(action),
        "figure.grantMovement" => GrantRegionMovement(action),
        "waitForInsertedActions" => WaitForInsertedActions(timing),
        "moveAction.reducePoints" => ReduceMoveActionPoints(action.Value.GetInt32(), timing),
        "figure.test" => TestFigure(action, timing, item),
        "figure.testTargets" => StartFigureTestTargets(action, timing),
        "figure.evacuate" => EvacuateFigures(action),
        "figure.replace" => ReplaceFigure(action, timing),
        "group.setOwner" => SetGroupOwner(action),
        "group.changeUnit" => ChangeGroupUnit(action),
        "heroCards.hold" => HoldHeroCards(action.Decks, action.CardDefIds),
        "heroCards.release" => ReleaseHeroCards(),
        "group.setActivated" => SetActivated(action.GroupRef!, action.Activated!.Value),
        "objective.set" => SetObjective(action.Objective!),
        "objective.remove" => RemoveObjective(action.ObjectiveId!),
        "event.run" or "event.skip" => FollowEvent(action.EventId!, action.Type, timing),
        "mission.end" => EndMission(script.Results.Single(result => result.Id == action.ResultId)),
        _ => throw new OperationError("未知剧本动作")
    };

    private StoryLog? ReduceMoveActionPoints(int amount, string? timing)
    {
        if (timing != RuleTiming.AfterAction || moveGrant is not { } grant
            || board.Activation is not { } active || active.Id != grant.ActivationId || active.FigureId != grant.FigureId)
            return null;

        // 本次行动最多扣除尚未花掉的新增点数，保留行动前的余额。
        var balance = board.ActionState.MovementPoints;
        var reduction = Math.Min(amount, Math.Min(grant.Points, Math.Max(0, balance - grant.PreviousPoints)));
        if (reduction <= 0)
            return null;

        board.ActionState = board.ActionState with { MovementPoints = balance - reduction };
        moveGrant = grant with { Points = grant.Points - reduction };
        return new("moveAction.reducePoints", $"本次移动行动少获得 {reduction} 点移动");
    }

    internal static bool HasHeldCards(BoardState board, string groupId) =>
        board.Story is { } story && story.HeroIdsByGroup.TryGetValue(groupId, out var heroId) &&
        board.Zones.Any(zone => zone.Id == $"p2-hero-{heroId}" && !zone.Disabled &&
            zone.Cards.Any(card => !card.FaceUp && story.HeldHeroCards.Contains(card.Id)));

    private StoryLog HoldHeroCards(string[]? decks, string[]? cardDefIds)
    {
        // 每次暂扣开启一轮新登记。默认仍须每名英雄亲自互动。
        state.ReleasedHeroGroups.Clear();
        var definitions = room.Package.Cards.Where(definition =>
                decks?.Contains(definition.Deck) == true || cardDefIds?.Contains(definition.Id) == true)
            .Select(definition => definition.Id).ToHashSet();
        foreach (var zone in board.Zones.Where(zone => zone.Id.StartsWith("p2-hero-", StringComparison.Ordinal) && !zone.Disabled))
        {
            for (var index = 0; index < zone.Cards.Count; index++)
            {
                var card = zone.Cards[index];
                if (card is not { FaceUp: true, Disabled: false, DefId: { } id } || !definitions.Contains(id))
                    continue;
                state.HeldHeroCards.Add(card.Id);
                zone.Cards[index] = card with { FaceUp = false, Disabled = true };
                batch?.MoveCard(zone, zone, card, zone.Cards[index]);
                EffectRuntime.SyncEquipment(room, board, zone, zone.Cards[index]);
            }
        }
        // 只能取回自己的牌时，未暂扣任何牌的英雄不能成为事件的前置障碍。
        if (script.Interactions?.Any(rule => rule.RequiresHeldCards) == true)
            foreach (var groupId in state.HeroIdsByGroup.Keys.Where(id => !HasHeldCards(board, id)))
                state.ReleasedHeroGroups.Add(groupId);
        return new("heroCards.hold", "暂扣英雄的指定卡牌");
    }

    private StoryLog ReleaseHeroCards()
    {
        var groupId = InteractingGroupId;
        var heroId = groupId is null ? null : state.HeroIdsByGroup.GetValueOrDefault(groupId);
        var zone = heroId is null ? null : board.Zones.Find(zone => zone.Id == $"p2-hero-{heroId}" && !zone.Disabled);
        if (zone is null || groupId is null)
            return new("heroCards.release", "没有可取回卡牌的互动英雄");
        for (var index = 0; index < zone.Cards.Count; index++)
        {
            var card = zone.Cards[index];
            if (state.HeldHeroCards.Remove(card.Id))
            {
                zone.Cards[index] = card with { FaceUp = true, Disabled = false };
                batch?.MoveCard(zone, zone, card, zone.Cards[index]);
                EffectRuntime.SyncEquipment(room, board, zone, zone.Cards[index]);
            }
        }
        state.ReleasedHeroGroups.Add(groupId);
        return new("heroCards.release", $"取回{zone.Name}的暂扣卡牌");
    }

    private StoryLog SetStatusRules(StoryAction action)
    {
        if (action.IncreaseThreat is { } increaseThreat)
            state.SkipStatusThreatIncrease = !increaseThreat;
        if (action.OptionalDeployment is { } optionalDeployment)
            state.BlockStatusDeployment = !optionalDeployment;
        var threat = state.SkipStatusThreatIncrease ? "跳过" : "执行";
        var deployment = state.BlockStatusDeployment ? "禁止" : "允许";
        return new("status.setRules", $"状态阶段{threat}按威胁等级增加威胁，{deployment}可选部署");
    }

    private StoryLog OpenDeploymentWindow(StoryAction action) =>
        OpenDeploymentWindow(action.RegionId, action.UnitDefIds, action.ExcludeUnitDefIds,
            action.MaxGroups, action.AllowInactiveRegion, action.AllowReinforcement, action.ExhaustGroups, action.StrictRegion,
            optionalDeployment: action.OptionalDeployment == true, useRegionOrigin: action.NearestToClaimedTokenRefs is not null,
            windowCosts: action.WindowCosts, queue: action.Queue);

    public StoryLog OpenDeploymentWindow(string? regionId, string[]? unitDefIds, string[]? excludeUnitDefIds,
        int? maxGroups, bool allowInactiveRegion, bool allowReinforcement, bool exhaustGroups, bool strictRegion,
        int? maxTotalCost = null, bool optionalDeployment = false, StoryDeploymentDiscount? deploymentDiscount = null,
        bool useRegionOrigin = false, StoryWindowCosts? windowCosts = null, bool queue = false)
    {
        // 另定费用的窗口可能同时提供免费增援、部署和增加威胁，公开记录只写实际结果。
        StoryLog Offer(string text) => new("deploy.openWindow", text, windowCosts is null ? null : "p1");

        if (state.DeploymentWindowOpen && !queue)
            return Offer("剧本部署窗口已打开");

        if (regionId is { } id && !Regions.Any(region => region.Id == id
                && region.Deployment?.Seat == "p1" && (allowInactiveRegion || state.ActiveRegions.Contains(id))))
            throw new OperationError("当前地图没有启用该部署区");

        // 临时部署点只存进窗口，其他规则仍按地图的启用状态判断。
        var window = new StoryDeploymentWindow(regionId, unitDefIds, excludeUnitDefIds, maxGroups, allowInactiveRegion,
            allowReinforcement, exhaustGroups, strictRegion, maxTotalCost, optionalDeployment, deploymentDiscount)
        { UseRegionOrigin = useRegionOrigin, WindowCosts = windowCosts };
        if (state.DeploymentWindowOpen)
        {
            // 一步可以同时揭示几块板，每块各有一次部署，不能并成一个窗口。
            (state.QueuedDeploymentWindows ??= []).Add(window);
            return Offer("本次部署排在当前部署窗口之后");
        }

        state.DeploymentWindow = window;
        state.DeploymentWindowOpen = true;
        if (windowCosts is not null)
            return Offer("指挥官方用哪种支援？");
        return Offer(allowReinforcement
            ? "指挥官方可以花费威胁部署或增援" : "指挥官方可以花费威胁部署");
    }

    public string CloseDeploymentWindow()
    {
        if (!state.DeploymentWindowOpen)
            throw new OperationError("当前没有剧本部署窗口");
        var window = state.DeploymentWindow;
        state.DeploymentWindowOpen = false;
        state.DeploymentWindow = null;
        // 免费增援也占用名额。只有一次都没落位才领取放弃部署的威胁。
        var gain = window is { DeployedGroups: 0, WindowCosts.UnusedThreat: { } amount }
            ? SetTracker(ModePreset.Threat, amount, true) : null;
        // 直接入账时在关窗前记序。等响应的收入由 ResourceIncrease.Complete 记一次。
        if (gain?.Changes is { } changes)
            foreach (var change in changes)
                batch!.Note(change);
        batch!.Enqueue(RuleTiming.DeployWindowClosed, "deploy-window-closed");
        var text = gain?.Text ?? "完成剧本部署";
        if (state.QueuedDeploymentWindows is not [var next, ..])
            return text;

        state.QueuedDeploymentWindows.RemoveAt(0);
        if (state.QueuedDeploymentWindows.Count == 0)
            state.QueuedDeploymentWindows = null;
        state.DeploymentWindow = next;
        state.DeploymentWindowOpen = true;
        return next.WindowCosts is null ? $"{text}，接着处理下一次部署" : text;
    }

    private sealed record DeploymentOrigin(string Name, bool Private)
    {
        public static DeploymentOrigin? FromRegion(StoryRegion? point) =>
            point is null ? null : new(LogLocation.PointName(point), point.PrivateLocation);
    }

    // 公开实际落格，指挥官方的专属起点只写进本席战报。
    private StoryLog DeploymentReport(string names, (GroupView Group, int Count)[] groups,
        DeploymentOrigin? point, IEnumerable<Cell> cells, LogChange[] changes)
    {
        string Summary(string? origin) => string.Join("。", groups.Select(group =>
            LogLocation.DeploymentSummary(GroupDisplay.Group(board, group.Group), group.Count, origin)));
        var origin = point?.Name;
        var location = $"落在{LogLocation.Cells(cells)}";
        var text = $"部署 {names}，{location}";
        var named = origin is null ? text : $"部署 {names}，从{origin}进场，{location}";
        return point?.Private == true
            ? new("deploy", text, Changes: changes, Summary: Summary(null))
                { CommanderText = named, CommanderSummary = Summary(origin) }
            : new("deploy", named, Changes: changes, Summary: Summary(origin));
    }

    private static StoryLog CombineDeployments(string type, StoryLog[] entries) =>
        new(type, string.Join("。", entries.Select(entry => entry.Text)),
            Changes: entries.SelectMany(entry => entry.Changes ?? []).ToArray(),
            Summary: string.Join("。", entries.Select(entry => entry.Summary)))
        {
            CommanderText = entries.Any(entry => entry.CommanderText is not null)
                ? string.Join("。", entries.Select(entry => entry.CommanderText ?? entry.Text)) : null,
            CommanderSummary = entries.Any(entry => entry.CommanderSummary is not null)
                ? string.Join("。", entries.Select(entry => entry.CommanderSummary ?? entry.Summary)) : null
        };

    private StoryLog? Deploy(string reference, string? regionId = null, int[][]? cells = null,
        Func<FigureView, MovementFootprint[], MovementFootprint?>? choose = null)
    {
        var definition = script.Setup!.Groups.Single(group => group.Ref == reference);
        var requestedRegion = regionId ?? definition.RegionId;
        var region = Regions.FirstOrDefault(item => item.Id == requestedRegion);
        var explicitCells = cells ?? (regionId is null ? definition.Cells : null);
        if (region is null && (regionId is not null || definition.RegionId is not null && explicitCells is null))
            throw new OperationError("当前地图找不到部署区");
        if (explicitCells?.Any(cell => !PackageValidation.IsPlayableCell(board.Map, cell[0], cell[1])) == true)
            throw new OperationError("部署坐标不在当前地图内");

        var group = GetOrCreateStoryGroup(definition);
        return PlaceGroup(group, explicitCells ?? region?.Cells ?? [], explicitCells is null ? region : null, choose);
    }

    private GroupView GetOrCreateStoryGroup(StoryGroup definition)
    {
        if (board.Groups.Find(item => item.Id == state.Groups.GetValueOrDefault(definition.Ref)) is { } existing)
            return existing;

        var unit = room.Package.Units.Single(item => item.Id == definition.UnitDefId);
        var group = BoardActions.AddGroup(board, unit, definition.Seat, ContentName.Display(unit.Name, unit.NameZh));
        // 只在建组时调整初始朝向。再次部署沿用棋子当前的底座。
        if (definition.RotateOnSetup)
            foreach (var id in group.FigureIds)
            {
                var index = board.Figures.FindIndex(f => f.Id == id);
                var figure = board.Figures[index];
                board.Figures[index] = figure with { W = figure.H, H = figure.W };
            }
        state.Groups[definition.Ref] = group.Id;
        if (definition.Reserve)
            state.UnrevealedReserveGroups.Add(group.Id, group.FigureIds);
        if (definition.ActivateAtRoundEnd)
            state.RoundEndGroups.Add(group.Id);
        if (definition.NoReinforce)
            state.NoReinforceGroups.Add(group.Id);
        if (definition.SetAsideOnDefeat)
            state.SetAsideOnDefeatGroups.Add(group.Id);
        if (definition.NoRedeploy)
            state.NoRedeployGroups.Add(group.Id);
        if (definition.Stats is { } stats)
        {
            state.GroupStats.Add(group.Id, stats);
            foreach (var id in group.FigureIds)
                EffectRuntime.RefreshHealth(room, board, id);
        }
        return group;
    }

    private GroupView FinishDeployment(GroupView group, bool newlyDeployed)
    {
        state.UnrevealedReserveGroups.Remove(group.Id);
        // 规则参考手册第 10 页。整组重新部署时就绪，补员不能刷新本轮激活。
        var placed = group with { SetAside = false };
        if (newlyDeployed)
            placed = placed.WithActivations(group.ActivationTokens, 0);
        board.Groups[board.Groups.IndexOf(group)] = placed;
        return placed;
    }

    private StoryLog? AddOpenStoryGroup(string reference)
    {
        var definition = script.Setup!.Groups.Single(group => group.Ref == reference);
        var group = GetOrCreateStoryGroup(definition);
        // 固定追加的组公开进入备战区，实际落点和费用仍由部署流程决定。
        if (!state.UnrevealedReserveGroups.Remove(group.Id))
            return null;
        state.AdditionalOpenDeploymentGroups.Add(group.Id);
        return new("deploy.addOpen", $"将 {group.Label} 加入开放部署组");
    }

    private StoryLog? PlaceGroup(GroupView group, int[][] cells, StoryRegion? point,
        Func<FigureView, MovementFootprint[], MovementFootprint?>? choose = null) =>
        PlaceGroupAndDeferReport(group, cells, point, choose)?.Invoke();

    private Func<StoryLog>? PlaceGroupAndDeferReport(GroupView group, int[][] cells, StoryRegion? point,
        Func<FigureView, MovementFootprint[], MovementFootprint?>? choose = null)
    {
        var wasDeployed = board.Figures.Any(figure => figure.GroupId == group.Id && IsDeployed(figure));
        var figures = board.Figures.Where(figure => figure.GroupId == group.Id && !figure.Defeated
            && !state.EvacuatedFigures.Contains(figure.Id)).ToArray();
        var massive = batch is not null && figures.Length > 0 && ActionEngine.IsMassive(room, figures[0]);
        var occupied = board.Figures.Where(figure => figure.GroupId != group.Id && IsDeployed(figure)
                && (!massive || !ActionEngine.CanBePushed(room, board, figure)))
            .SelectMany(figure => Footprint(figure, figure.X!.Value, figure.Y!.Value)).ToHashSet();
        if (TableGeometry.NeutralCells(board, room.Package) is { } neutral)
            occupied.UnionWith(neutral.Select(cell => (cell.X, cell.Y)));
        var placements = new List<FigureView>();
        foreach (var figure in figures)
        {
            var deploymentArea = StoryDeploymentCells.AllowedCells(CurrentStage, board, figure);
            if (choose is not null && figure.W != figure.H)
            {
                var area = cells.Select(c => new Cell(c[0], c[1])).ToHashSet();
                var fits = StoryPlacement.Fits(room, board, new(figure.Owner), area, [], figure, deploy: true)
                    .Where(fit => placements.All(other => !fit.Overlaps(MovementFootprint.Of(other)))).ToArray();
                if (fits.Length == 0)
                    return CannotPlace();
                if (choose(figure, fits) is not { } fit)
                    return null;
                placements.Add(fit.Orient(figure) with { X = fit.Cell.X, Y = fit.Cell.Y });
                continue;
            }
            // 固定部署仍只能使用剧本给出的坐标。巨型棋子与动态部署共用底座和推离校验。
            var legal = massive
                ? StoryPlacement.Candidates(room, board, new(figure.Owner), cells.Select(c => new Cell(c[0], c[1])).ToHashSet(),
                    [], figure, deploy: true).ToHashSet() : null;
            var cell = cells.FirstOrDefault(cell => legal?.Contains(new(cell[0], cell[1])) != false
                && Footprint(figure, cell[0], cell[1]).All(point =>
                PackageValidation.IsPlayableCell(board.Map, point.X, point.Y)
                && !occupied.Contains(point) && deploymentArea?.Contains(new(point.X, point.Y)) != false));
            if (cell is null)
                return CannotPlace();
            occupied.UnionWith(Footprint(figure, cell[0], cell[1]));
            placements.Add(figure with { X = cell[0], Y = cell[1] });
        }

        foreach (var figure in placements)
        {
            board.Figures[board.Figures.FindIndex(item => item.Id == figure.Id)] = figure;
            BoardActions.DeploymentPush(batch, figure);
        }
        group = FinishDeployment(group, !wasDeployed);
        if (!wasDeployed && batch is not null)
            GroupAttachments.Deployed(batch, group);
        return () => DeploymentReport($"{group.Label} ×{placements.Count}", [(group, placements.Count)], DeploymentOrigin.FromRegion(point),
            placements.Select(f => new Cell(f.X!.Value, f.Y!.Value)),
            placements.Select(f => new LogChange(wasDeployed ? "reinforce" : "deploy", f.Id)).ToArray());

        Func<StoryLog> CannotPlace()
        {
            var destination = point is { PrivateLocation: false } ? LogLocation.PointName(point) : "指定位置";
            var note = $"部署组 {group.Label} 无法完整放入{destination}，请手动摆放";
            state.SetupNotes.Add(note);
            return () => new("deploy", note, "p1");
        }
    }

    private StoryLog? DeployReservedGroups(string id, string regionId)
    {
        var groups = ReservedGroups(id).ToArray();
        if (groups.Length == 0)
            return null;
        var region = Regions.FirstOrDefault(item => item.Id == regionId)
            ?? throw new OperationError("当前地图找不到指定的部署区");
        // 全批落位后再按公开的同名组编号，未能落位的组仍保密。
        var reports = groups.Select(group => PlaceGroupAndDeferReport(group, region.Cells, region)!).ToArray();
        var publicLogs = reports.Select(report => report()).Where(entry => entry.Audience is null).ToArray();
        return publicLogs.Length == 0 ? null : CombineDeployments("deploy.reserved", publicLogs);
    }

    private IEnumerable<GroupView> ReservedGroups(string id) =>
        (state.DeploymentReservations.GetValueOrDefault(id) ?? []).Where(state.UnrevealedReserveGroups.ContainsKey)
            .Select(groupId => board.Groups.Find(group => group.Id == groupId)).OfType<GroupView>();

    private static IEnumerable<(int X, int Y)> Footprint(FigureView figure, int x, int y)
    {
        for (var dy = 0; dy < figure.H; dy++)
        for (var dx = 0; dx < figure.W; dx++)
            yield return (checked(x + dx), checked(y + dy));
    }

    private StoryLog SetRegion(string id, bool active)
    {
        var region = Regions.FirstOrDefault(item => item.Id == id) ?? throw new OperationError("当前地图找不到区域");
        if (active)
            state.ActiveRegions.Add(id);
        else
            state.ActiveRegions.Remove(id);
        return new("region.setActive", $"{(active ? "启用" : "停用")}部署区 {ContentName.Display(region.Name, region.NameZh)}",
            region.PrivateLocation ? "p1" : null);
    }

    private StoryLog? RevealRegion(string id)
    {
        var stage = CurrentStage;
        var region = stage.Regions?.FirstOrDefault(item => item.Id == id && item.Hidden)
            ?? throw new OperationError("当前地图找不到可揭示的区域");
        var hiddenEdges = StoryMapReveal.HiddenEdges(stage, state.RevealedRegions);
        if (!state.RevealedRegions.Add(id))
            return null;

        var stillHiddenEdges = StoryMapReveal.HiddenEdges(stage, state.RevealedRegions);
        var revealed = StoryMapReveal.Apply(stage, state.RevealedRegions);
        // 保留地图上已经开关或拆除的边，只补本次新揭示的边。
        var edges = board.Map.Edges.ToDictionary(edge => edge.Id);
        foreach (var edge in revealed.Edges.Where(edge => hiddenEdges.Contains(edge.Id) && !stillHiddenEdges.Contains(edge.Id)))
            edges.TryAdd(edge.Id, edge);
        board.Map = revealed with { Edges = [.. edges.Values] };
        DoorObjects.Initialize(board, [.. Doors, .. state.PlacedDoors.Values], board.DoorObjects.Keys);
        return new("region.reveal", $"揭示区域 {ContentName.Display(region.Name, region.NameZh)}",
            region.PrivateLocation ? "p1" : null);
    }

    private StoryLog PlaceToken(string? reference, string defId, int x, int y, bool faceUp, string? audience, JsonElement attackable,
        string? name = null, string? nameZh = null, string? publicKind = null)
    {
        if ((script.MapStages is { Length: > 0 } || CurrentStage.Regions?.Any(region => region.Hidden) == true)
            && !PackageValidation.IsPlayableCell(board.Map, x, y))
            throw new OperationError("标记物坐标不在当前地图内");
        if (reference is not null && (ObjectToken(reference) is not null
            || state.TokenGroupAttachments.Keys.Any(id => state.Tokens[id].Ref == reference)))
            throw new OperationError("标记物已在桌上");
        var definition = room.Package.Tokens.Single(token => token.Id == defId);
        var id = RoomState.NewId();
        var label = ScenarioToken.Label(definition, name, nameZh);
        var token = new TokenView(id, definition.Id, label, definition.Color, x, y, faceUp, null)
        {
            PublicKind = publicKind,
            BackImage = definition.BackImage,
            BackColor = definition.BackColor
        };
        board.Tokens.Add(AttackableOptions.Initialize(token, AttackableOptions.Read(attackable, definition.Attackable)));
        state.Tokens.Add(id, new(reference, audience));
        if (reference is not null)
            state.RemovedTokens.Remove(reference);
        return new("token.place", $"放置{(faceUp ? label : "暗面标记")}{LogLocation.To(room, board, x, y)}", audience);
    }

    private TokenView? ObjectToken(string reference) =>
        board.Tokens.Find(token => state.Tokens.GetValueOrDefault(token.Id)?.Ref == reference);

    private StoryLog? MissingToken(StoryAction action, StoryEventDef? item)
    {
        // 剧本把统一处理多枚标记写成逐枚动作。已离场的跳过，单独点名的仍提醒指挥官。
        var actions = item is null ? script.Setup?.Actions : item.Actions;
        var hasOtherTarget = actions?.Any(other => other.Type == action.Type && (action.Type switch
        {
            "object.set" => other.Target is { Kind: "token" } target && target.Ref != action.Target!.Ref
                && Same(other.Attackable, action.Attackable) && Same(other.HealthDelta, action.HealthDelta),
            _ => action.Ref is not null && other.Ref is not null && other.Ref != action.Ref
                && (other.Reason ?? "removed") == (action.Reason ?? "removed")
        })) == true;
        return hasOtherTarget ? null : new(action.Type, "标记物当前不在桌上", "p1");

        static bool Same(JsonElement a, JsonElement b) => a.ValueKind == b.ValueKind
            && (a.ValueKind == JsonValueKind.Undefined || JsonElement.DeepEquals(a, b));
    }

    private StoryLog? SetObject(StoryAction action, StoryEventDef? item)
    {
        var target = action.Target!;
        if (target.Kind == "token")
        {
            var token = ObjectToken(target.Ref!);
            if (token is null)
                return MissingToken(action, item);
            var (health, attackRules) = AttackableOptions.Update(action.Attackable, token.Health, token.AttackRules);
            health = AdjustObjectHealth(health, action.HealthDelta);
            board.Tokens[board.Tokens.IndexOf(token)] = token with { Health = health, AttackRules = attackRules, Damage = token.Damage ?? 0 };
            return new("object.set", ObjectChange(token.FaceUp ? token.Label : "暗面标记", action, token.Health, health, attackRules),
                state.Tokens[token.Id].Audience);
        }

        var door = DoorObjects.Find(board, Doors, target.DoorId!);
        if (door is null || !board.DoorObjects.TryGetValue(door.Id, out var previous))
            return new("object.set", "门当前不在桌上", "p1");
        var updated = AttackableOptions.Update(action.Attackable, previous.Health, previous.AttackRules);
        var doorHealth = AdjustObjectHealth(updated.Health, action.HealthDelta);
        board.DoorObjects[door.Id] = previous with { Health = doorHealth, AttackRules = updated.Rules, Locked = action.Locked ?? previous.Locked };
        return new("object.set", ObjectChange(DoorLabel.ForLog(room, board, door), action, previous.Health, doorHealth, updated.Rules));
    }

    // 写清物件变成什么样：锁没锁，谁能攻击，还有多少生命。
    private static string ObjectChange(string label, StoryAction action, int? before, int? health, ObjectAttackRules? rules)
    {
        var parts = new List<string>();
        if (action.Locked is { } locked)
            parts.Add(locked ? "已上锁" : "已解锁");
        if (action.Attackable.ValueKind == JsonValueKind.Undefined)
        {
            if (health != before)
                parts.Add($"生命改为 {health}");
        }
        else if (health is null)
            parts.Add("不能再被攻击");
        else
        {
            var attackers = rules?.HeroAttackersOnly == true ? "被英雄" : rules?.AttackerSeats switch
            {
                ["p1"] => "被指挥官方",
                ["p2"] => "被英雄方",
                _ => "被"
            };
            parts.Add($"可以{attackers}攻击，生命 {health}");
            if (rules?.Defense?.Block > 0)
                parts.Add($"格挡 {rules.Defense.Block}");
        }
        return parts.Count == 0 ? $"{label}没有变化" : $"{label}{string.Join("，", parts)}";
    }

    private int? AdjustObjectHealth(int? health, JsonElement delta)
    {
        if (delta.ValueKind == JsonValueKind.Undefined)
            return health;
        if (health is null)
            throw new OperationError("只能增减可攻击物件的生命");
        return (int)Math.Clamp(health.Value + Amount(delta), 1, int.MaxValue);
    }

    private StoryLog? ChangeToken(StoryAction action, StoryEventDef? source)
    {
        var reference = action.Ref;
        var tokenId = interacted;
        string? actorSeat = null;
        if (action.Type == "token.remove" && reference is null && action.ByActor)
        {
            tokenId = tokenCheck?.TokenId ?? interacted;
            actorSeat = tokenCheck?.Seat ?? interactionSeat;
        }
        if (reference is null && tokenId is null)
            throw new OperationError("当前没有互动的标记物");
        var index = board.Tokens.FindIndex(item => reference is null
            ? item.Id == tokenId : state.Tokens.GetValueOrDefault(item.Id)?.Ref == reference);
        if (index < 0)
            return MissingToken(action, source);
        var token = board.Tokens[index];
        var audience = state.Tokens[token.Id].Audience;
        var label = token.FaceUp ? token.Label : "暗面标记";
        if (action.Type == "token.remove")
        {
            // 领取后物件已离场。只记实际互动者，不从当前激活组或座位反推。
            var claimant = action.ByActor && reference is null && action.Reason == "claimed"
                ? tokenCheck?.FigureId ?? interactingFigureId : null;
            var faces = LogChange.TokenFaceAudience(board, token);
            RemoveStoryToken(token, action.Reason ?? "removed", actorSeat, claimant);
            return new(action.Type, $"{BoardActions.TokenRemovalVerb(action.Reason)}标记物 {label}", audience,
                Changes: [new(action.Reason == "destroyed" ? "token.destroy" : "token.remove", TokenId: token.Id, Audience: audience)
                    { FaceAudience = faces }]);
        }

        board.Tokens[index] = token with { FaceUp = !token.FaceUp };
        if (token.FaceUp)
            state.Tokens[token.Id] = state.Tokens[token.Id] with { FaceKnownToHeroes = false };
        flipped[token.Id] = null;
        return new(action.Type, $"翻面标记物 {label}", audience);
    }

    private void RecordRemoval(string id, string reason, string? seat, TokenView? token = null, string? claimant = null)
    {
        if (state.Tokens.GetValueOrDefault(id)?.Ref is not { } reference)
            return;

        // 标记离场后按实际认领顺序取坐标，不能用剧本引用顺序或开局位置推断。
        StoryClaim? claim = reason == "claimed" && token is { CarrierFigureId: null }
            && StoryVisibility.CanSeeToken(state, id, "p1")
            && (script.Setup?.Actions ?? []).Concat(script.Events.SelectMany(item => item.Actions ?? []))
                .Any(action => action.Type == "deploy.openWindow" && action.NearestToClaimedTokenRefs?.Contains(reference) == true)
            ? new(++state.ClaimSequence, state.MapStageId, token.X, token.Y) : null;
        state.RemovedTokens[reference] = new(reason, seat, claim, claimant);
    }

    internal void RevealInteractionToken(string tokenId, string seat, bool publicly)
    {
        var token = StoryVisibility.RequireToken(board, tokenId, seat);
        if (token.FaceUp)
            return;
        if (!publicly)
        {
            if (seat == "p2")
                state.Tokens[tokenId] = state.Tokens[tokenId] with { FaceKnownToHeroes = true };
            return;
        }

        board.Tokens[board.Tokens.IndexOf(token)] = token with { FaceUp = true };
        flipped[tokenId] = seat;
    }

    internal const string DoorPushKind = "story.doorPush";
    private sealed record DoorPushChoice(PlacementFrame[] Frames, ChoiceContinuation Signals, string[] Selected);

    private List<(FigureView Figure, MovementReach Move)>? PlanDoorPush(MapDef map, IEnumerable<string> edges,
        string? timing, List<string> selected)
    {
        var index = 0;
        return DoorClosure.Plan(room, board, map, edges, (figure, options) =>
        {
            if (batch is null || placementFrames.Count == 0)
                throw new OperationError("请先移开横跨门的棋子");
            if (index < selected.Count)
                return selected[index++];
            if (options.Length == 1)
            {
                selected.Add(options[0].Id);
                index++;
                return options[0].Id;
            }
            var data = new DoorPushChoice([.. placementFrames], SaveChoiceSignals(timing), [.. selected]);
            // 对方只为自己的棋子选格，后续中立棋子仍由原操作方决定。
            var owner = figure.Owner is "p1" or "p2" ? figure.Owner : batch.Seat;
            batch.Ask(owner, DoorPushKind, $"{GroupDisplay.InSentence(room, board, figure, owner)}要移到最近的哪个空格？", options,
                DoorPushKind, JsonSerializer.SerializeToElement(data, Database.Json), resumeSeat: batch.Seat,
                source: ChoiceSource.Mission(room));
            return null;
        });
    }

    public void ResumeDoorPush(string option, JsonElement data)
    {
        var pending = data.Deserialize<DoorPushChoice>(Database.Json)!;
        RestoreChoiceSignals(pending.Signals);
        placementFrames.AddRange(pending.Frames);
        var frame = placementFrames[^1];
        var actions = frame.EventId is { } id ? script.Events.Single(item => item.Id == id).Actions : script.Setup?.Actions;
        var action = actions![frame.NextAction - 1];
        List<string> selected = [.. pending.Selected, option];
        var entry = action.Type == "door.restore" ? RestoreDoors(action, frame.Timing, selected)
            : SetDoor(action.DoorId!, action.State!, frame.Timing, selected);
        if (entry is not null)
        {
            RecordAction(frame, entry);
            CheckResult(frame.Timing);
        }
        ResumeActionFrames(pending.Signals.Timing);
    }

    private void PushFromDoors(List<(FigureView Figure, MovementReach Move)> moves)
    {
        foreach (var (figure, move) in moves)
            FigureConditionHooks.MoveAlongPath(batch!, figure, [.. move.Path], true, false,
                (end, report) => batch!.Log("door.push", $"{GroupDisplay.InSentence(room, board, figure)}{FigureConditionHooks.ArrivalText(batch!, true, end)}",
                    FigureDamage.Audience(board, figure.Id), report));
    }

    private StoryLog? SetDoor(string id, string target, string? timing, List<string>? selected = null)
    {
        var door = Doors.FirstOrDefault(item => item.Id == id) ?? throw new OperationError("找不到门");
        var edges = board.Map.Edges;
        var wasOpen = DoorOpen(door, board);
        var replaced = DoorObjects.Replaced(board, door);
        if (target == "closed" && !replaced && wasOpen)
        {
            var map = board.Map with
            {
                Edges = edges.Select(edge => door.EdgeIds.Contains(edge.Id) ? edge with { Open = false } : edge).ToArray()
            };
            var moves = PlanDoorPush(map, door.EdgeIds, timing, selected ?? []);
            if (moves is null)
                return null;
            board.Map = map;
            PushFromDoors(moves);
        }
        else if (target == "removed")
        {
            if (!replaced)
                DoorObjects.Remove(board, door);
        }
        else
        {
            for (var i = 0; i < edges.Length; i++)
            {
                if (!replaced && door.EdgeIds.Contains(edges[i].Id))
                    edges[i] = edges[i] with { Open = target == "open" };
            }
            if (!wasOpen && DoorOpen(door, board))
                Opened(door.Id);
        }

        var verb = target switch { "open" => "打开", "closed" => "关闭", _ => "拆除" };
        return new("door.set", $"{verb}{DoorLabel.ForLog(room, board, door)}",
            Changes: !replaced && target == "removed" ? [new("door.destroy", DoorId: door.Id)]
                : !replaced && !wasOpen && target == "open" ? [new("door.open", DoorId: door.Id)] : null);
    }

    private StoryLog? RestoreDoors(StoryAction action, string? timing, List<string>? selected = null)
    {
        var stage = CurrentStage;
        var groups = Doors;
        var groupedEdges = groups.SelectMany(door => door.EdgeIds).ToHashSet();
        var hiddenEdges = StoryMapReveal.HiddenEdges(stage, state.RevealedRegions);
        var templateEdges = stage.Map.Edges.Where(edge => edge.Kind == "door" && !hiddenEdges.Contains(edge.Id))
            .ToDictionary(edge => edge.Id);
        var doors = groups.Concat(templateEdges.Keys.Where(id => !groupedEdges.Contains(id))
            .Select(id => new StoryDoor(id, [id])));
        var targets = doors.Where(door => action.DoorId is null || door.Id == action.DoorId).ToArray();
        if (action.DoorId is not null && targets.Length == 0)
            throw new OperationError("当前地图找不到要恢复的门");

        var restoredEdges = targets.SelectMany(door => door.EdgeIds).ToHashSet();
        // 恢复门时先推演最终地图，等待选格期间不拆门、不退库存。
        var placedDoors = state.PlacedDoors.Values.Where(door => door.EdgeIds.Any(restoredEdges.Contains)).ToArray();
        var edges = board.Map.Edges.ToDictionary(edge => edge.Id);
        foreach (var placed in placedDoors)
            foreach (var edge in placed.EdgeIds)
                edges.Remove(edge);
        var kept = board.DoorObjects.Keys.ToHashSet();
        var closing = new List<string>();
        var opening = new List<string>();
        foreach (var door in targets)
        {
            var present = door.EdgeIds.All(edges.ContainsKey);
            var wasOpen = present && DoorOpen(door, board);
            if (!present)
                kept.Remove(door.Id);
            foreach (var id in door.EdgeIds)
            {
                var edge = present ? edges[id] : templateEdges[id];
                edges[id] = action.State is { } state ? edge with { Open = state == "open" } : edge;
            }
            // 补回地图初值属于布置。已有门改为开启时照常触发开门事件。
            if (present && !wasOpen && action.State == "open")
                opening.Add(door.Id);
            if ((!present || wasOpen) && door.EdgeIds.Any(id => !edges[id].Open))
                closing.AddRange(door.EdgeIds);
        }

        var map = board.Map with { Edges = edges.Values.ToArray() };
        var moves = PlanDoorPush(map, closing, timing, selected ?? []);
        if (moves is null)
            return null;
        foreach (var placed in placedDoors)
        {
            DoorObjects.Remove(board, placed);
            ChangeDoorReserve(script.DoorPlacement!.ReserveTrackerId, 1);
        }
        board.Map = map;
        foreach (var id in opening)
            Opened(id);
        DoorObjects.Initialize(board, [.. groups, .. state.PlacedDoors.Values], kept);
        PushFromDoors(moves);
        var label = action.DoorId is null ? "地图上的门" : DoorLabel.ForLog(room, board, targets[0]);
        return new("door.restore", $"恢复{label}");
    }

    private StoryLog SetMapEdge(string id, string target)
    {
        var stage = CurrentStage;
        var edge = stage.Map.Edges.FirstOrDefault(edge => edge.Id == id && edge.Kind != "door");
        if (edge is null || StoryMapReveal.HiddenEdges(stage, state.RevealedRegions).Contains(id))
            throw new OperationError("当前地图找不到要调整的地图边");
        var edges = board.Map.Edges;
        if (target == "removed")
            board.Map = board.Map with { Edges = edges.Where(current => current.Id != id).ToArray() };
        else if (!edges.Any(current => current.Id == id))
            board.Map = board.Map with { Edges = [.. edges, edge] };

        var verb = target == "removed" ? "拆除" : "恢复";
        return new("map.edge.set", $"{verb}地图边 {id}");
    }

    private long Amount(JsonElement value) => MissionValues.Amount(value, id => Tracker(id).Value);

    private long FigureCount(StoryFigureCount count)
    {
        if (FigureStateMatcher(count.Where) is not { } match)
            return 0;
        var figures = board.Figures.Where(figure => SelectsFigure(count.Where.Selector!, figure) && match(figure));
        if (count.WeightBy is null)
            return figures.Count();
        if (count.WeightBy == "figureCost")
            return figures.Sum(figure => (long)(EffectRuntime.FigureCost(room, board, figure) ?? 0));

        return figures.Sum(figure => state.HeroGroups.Contains(figure.GroupId)
            ? (long)(board.Groups.Find(group => group.Id == figure.GroupId)?.ActivationTokens ?? 1)
            : 1L);
    }

    private long CardCount(StoryCardCount count)
    {
        var definitions = room.Package.Cards.Where(definition =>
                (count.Decks is null || count.Decks.Contains(definition.Deck))
                && (count.CardDefIds is null || count.CardDefIds.Contains(definition.Id))
                && (count.Side is null || count.Side == definition.Side))
            .Select(definition => definition.Id).ToHashSet();
        var zones = count.ZoneId is { } zoneId
            ? board.Zones.Where(zone => zone.Id == zoneId)
            : board.Zones;
        var cards = zones.Where(zone => !zone.Disabled).SelectMany(zone => zone.Cards)
            .LongCount(card => !card.Disabled && card.DefId is { } id && definitions.Contains(id));
        return checked(cards * count.Multiplier);
    }

    private TrackerView Tracker(string id) => board.Trackers.Find(tracker => tracker.Id == id) is { } tracker
        ? tracker with { Value = EffectRuntime.TrackerValue(board, id) }
        : throw new OperationError("找不到剧本计数器");

    private StoryLog SetTracker(string id, long amount, bool adjust, string? timing = null)
    {
        var tracker = board.Trackers.Find(item => item.Id == id)
            ?? throw new OperationError("找不到剧本计数器");
        if (adjust && ResourceIncrease.CanRespond(batch, tracker, amount, "mission"))
        {
            var pending = new ActionContinuation([.. placementFrames], SaveChoiceSignals(timing));
            state.TrackerAdjustmentPending = true;
            ResourceIncrease.Begin(batch!, tracker, amount, "mission", TrackerAdjustmentContinuation,
                JsonSerializer.SerializeToElement(pending, Storage.Database.Json));
            // 同批次直接续跑时也要从保存的信号恢复，避免重复记录开门和翻面。
            ClearSignals();
            return new("tracker.adjust", $"剧情待结算，原定 {amount} 点威胁。", tracker.Audience);
        }
        var updated = ModePreset.SetTracker(room, board, board.Trackers.IndexOf(tracker), adjust ? tracker.Value + amount : amount);
        LogChange[]? changes = LogChange.TrackerBalance(room, tracker, updated, "剧情调整") is { } change ? [change] : null;
        if (adjust && tracker.Id == ModePreset.Threat && amount > 0)
            return new("tracker.adjust", ModePreset.ThreatChange(board, tracker.Value, updated.Value, "剧情调整，") + "。", tracker.Audience, Changes: changes);
        var instruction = adjust ? $"计划调整 {amount:+0;-0;0}" : $"计划设为 {amount}";
        return new(adjust ? "tracker.adjust" : "tracker.set",
            $"剧情调整 {tracker.Name}，{instruction}，{tracker.Value} → {updated.Value}。", tracker.Audience, Changes: changes);
    }

    private StoryLog EvacuateFigures(StoryAction action)
    {
        var cells = PositionCells(action.RegionId, action.Refs, action.Within ?? 0);
        var selector = action.Selector!;
        var figures = board.Figures.Where(figure => IsDeployed(figure) && SelectsFigure(selector, figure)
            && (selector.Match == "entered"
                ? EnteredPosition(figure, candidate => IsAtPosition(candidate, cells))
                : IsAtPosition(figure, cells))).ToArray();
        if (action.MovementCost is { } movementCost)
        {
            int Points(FigureView figure) => board.Activation?.FigureId == figure.Id
                ? board.ActionState.MovementPoints : board.StoredMovementPoints.GetValueOrDefault(figure.Id);
            if (figures.Any(figure => Points(figure) < movementCost))
                throw new OperationError("移动点不足，不能撤离");
            foreach (var figure in figures)
            {
                var remaining = Points(figure) - movementCost;
                if (board.Activation?.FigureId == figure.Id)
                    board.ActionState = board.ActionState with { MovementPoints = remaining };
                else if (remaining == 0)
                    board.StoredMovementPoints.Remove(figure.Id);
                else
                    board.StoredMovementPoints[figure.Id] = remaining;
            }
        }
        foreach (var figure in figures)
        {
            state.EvacuatedFigures.Add(figure.Id);
            board.Figures[board.Figures.IndexOf(figure)] = figure with { X = null, Y = null, EvacuatedRound = board.Round };

            // 撤离棋子带走所携标记，按任务交付记账。
            var carried = board.Tokens.Where(token => board.Interaction.Carriers.GetValueOrDefault(token.Id) == figure.Id);
            foreach (var token in carried.ToArray())
                RemoveStoryToken(token, "claimed", figure.Owner);
        }
        foreach (var groupId in figures.Select(figure => figure.GroupId).Distinct())
        {
            if (GroupAttachments.OffMap(board, groupId))
                GroupAttachments.ReturnSupply(board, groupId, batch);
        }
        var labels = string.Join("、", figures.Select(figure => GroupDisplay.InSentence(room, board, figure)));
        var audience = figures.Any(figure => !StoryVisibility.CanSeeFigure(board, figure.Id, null)) ? "p1" : null;
        return new(action.Type, figures.Length == 0 ? "没有棋子撤离" : $"撤离 {labels}", audience);
    }

    private StoryLog BlockTrackerIncrease(string id, bool active)
    {
        var tracker = Tracker(id);
        if (active)
            state.TrackersWithIncreaseBlocked.Add(id);
        else
            state.TrackersWithIncreaseBlocked.Remove(id);
        return new("tracker.blockIncrease", $"{tracker.Name}{(active ? "暂停增长" : "恢复增长")}", tracker.Audience);
    }

    private IEnumerable<FigureView> ExistingGroupFigures(StoryAction action)
    {
        var group = board.Groups.Find(item => item.Id == state.Groups.GetValueOrDefault(action.GroupRef!));
        if (group is null)
            return [];
        // 编号始终对应原组顺序，不能在筛选击败棋子后重新编号。
        var ids = action.Index is { } index ? [group.FigureIds[index - 1]] : group.FigureIds;
        return ids.Select(id => board.Figures.Find(figure => figure.Id == id)).OfType<FigureView>();
    }

    private StoryLog? RecoverFigures(StoryAction action)
    {
        var figures = ExistingGroupFigures(action).Where(IsDeployed).ToArray();
        if (figures.Length == 0)
            return null;
        foreach (var figure in figures)
            FigureDamage.RecoverFromStory(board, figure);
        var hidden = figures.Any(figure => !StoryVisibility.CanSeeFigure(board, figure.Id, "p2"));
        return new(action.Type, $"清除 {figures.Length} 枚棋子的伤害并解除失能", hidden ? "p1" : null);
    }

    private StoryLog AdjustFigures(StoryAction action, string? audience)
    {
        if (action.ByActor)
        {
            var actorId = tokenCheck?.FigureId ?? interactingFigureId;
            var actor = board.Figures.Find(figure => figure.Id == actorId && IsDeployed(figure));
            return actor is null
                ? new(action.Type, "当前没有发起互动的在场棋子", "p1")
                : AdjustFigure(action, actor, audience);
        }

        if (action.Selector is { } selector && action.GroupRef is null)
        {
            var figures = board.Figures.Where(figure => IsDeployed(figure) && SelectsFigure(selector, figure)).ToArray();
            var visibility = figures.Any(figure => !StoryVisibility.CanSeeFigure(board, figure.Id, "p2"))
                ? "p1" : audience;
            var changes = figures.Select(figure => AdjustFigure(action, figure, audience)).ToList();
            return Combine(changes, visibility);
        }

        var group = board.Groups.Find(group => group.Id == state.Groups.GetValueOrDefault(action.GroupRef!));
        if (group is null)
            return new(action.Type, "部署组当前不在桌上", "p1");

        var ids = action.Index is { } index ? [group.FigureIds[index - 1]] : group.FigureIds;
        var changesByFigure = new List<StoryLog>();
        foreach (var id in ids)
            if (board.Figures.Find(figure => figure.Id == id) is { Defeated: false, IsWithdrawn: false } figure)
                changesByFigure.Add(AdjustFigure(action with { DamageDice = null }, figure, audience));
        return Combine(changesByFigure,
            state.UnrevealedReserveGroups.ContainsKey(group.Id) ? "p1" : null);

        StoryLog Combine(List<StoryLog> entries, string? visibility) =>
            new(action.Type, entries.Count == 0 ? "没有符合条件的棋子" : string.Join("；", entries.Select(e => e.Text)),
                visibility, Changes: entries.SelectMany(e => e.Changes ?? []).ToArray());
    }

    private StoryLog? GrantRegionMovement(StoryAction action)
    {
        var points = checked((int)Amount(action.MovementPoints));
        if (points == 0)
            return null;

        var cells = PositionCells(action.RegionId, null, 0);
        var geometry = TableGeometry.For(board, room.Package);
        bool InRange(FigureView figure) => action.MinDistance is { } minimum
            ? IsDeployed(figure) && DistanceToRegion(geometry, figure, cells) >= minimum
            : IsAtPosition(figure, cells);
        FigureView[] Candidates(FigureSelector? selector) => selector is null ? [] : board.Figures
            .Where(figure => IsDeployed(figure) && SelectsFigure(selector, figure)).ToArray();
        bool Adjacent(FigureView figure, FigureView other) => other.Id != figure.Id
            && geometry.IsAdjacent(MeasureTarget.ForFigure(figure.Id), MeasureTarget.ForFigure(other.Id));
        var required = Candidates(action.RequireAdjacent);
        var figures = board.Figures.Where(figure => SelectsFigure(action.Selector!, figure)
            && InRange(figure) && ActionEngine.CanGainMovementPoints(board, figure)
            && (action.RequireAdjacent is null || required.Any(other => Adjacent(figure, other)))).ToArray();
        if (figures.Length == 0)
            return null;
        var nearby = Candidates(action.ReduceByAdjacent);
        // 插入移动和事件提示共用同一批额度，前一枚移动不会改变后一枚的额度。
        var grants = figures.Select(figure => (Figure: figure,
            Points: Math.Max(0, points - nearby.Count(other => Adjacent(figure, other))))).ToArray();
        foreach (var (figure, granted) in grants)
        {
            if (granted == 0)
                continue;
            if (board.Activation?.FigureId == figure.Id && action.ChooseSeat is null)
                AddActiveMovementPoints(granted);
            else
                batch!.InsertAction(new(figure.Id, "move", granted, null,
                    ChooseSeat: action.ChooseSeat, CountSpaces: action.CountSpaces));
        }

        string Describe(int granted)
        {
            var budget = action.CountSpaces ? $"可移动至多 {granted} 格" : $"获得 {granted} 点移动点";
            if (granted == points)
                return budget;
            var side = action.ReduceByAdjacent?.Seat switch { "p1" => "指挥官方", "p2" => "英雄方", _ => "" };
            return $"{budget}（因相邻的{side}棋子扣减 {points - granted} {(action.CountSpaces ? "格" : "点")}）";
        }

        if (grants.All(item => item.Points == grants[0].Points))
            return new(action.Type, $"符合条件的 {grants.Length} 枚棋子{(grants.Length > 1 ? "各" : "")}{Describe(grants[0].Points)}");
        return new(action.Type, string.Join("；", grants.Select(item =>
            $"{GroupDisplay.InSentence(room, board, item.Figure)}{Describe(item.Points)}")));
    }

    private void AddActiveMovementPoints(int points) =>
        board.ActionState = board.ActionState with
        {
            MovementPoints = checked(board.ActionState.MovementPoints + points)
        };

    private int AddMovementPoints(FigureView figure, JsonElement value)
    {
        var points = checked((int)Amount(value));
        if (points == 0 || points > 0 && !ActionEngine.CanGainMovementPoints(board, figure))
            return 0;
        if (board.Activation?.FigureId == figure.Id)
            AddActiveMovementPoints(points);
        else if (figure.X is not null && figure.Y is not null)
        {
            board.StoredMovementPoints[figure.Id] = checked(board.StoredMovementPoints.GetValueOrDefault(figure.Id) + points);
        }
        else
            return 0;
        return points;
    }

    private StoryLog SetActivated(string reference, bool active)
    {
        var index = board.Groups.FindIndex(group => group.Id == state.Groups.GetValueOrDefault(reference));
        if (index < 0)
            return new("group.setActivated", "部署组当前不在桌上", "p1");
        var group = board.Groups[index];
        // 剧本设置的是整组状态，桌面操作则每次只增减一个标记。
        var updated = BoardActions.UpdateActivations(board, index, group.ActivationTokens, active ? group.ActivationTokens : 0);
        return new("group.setActivated", updated.ActivationCount(board),
            state.UnrevealedReserveGroups.ContainsKey(group.Id) ? "p1" : null);
    }

    private StoryLog SetObjective(Objective objective)
    {
        state.Objectives.RemoveAll(item => item.Id == objective.Id);
        state.Objectives.Add(objective);
        return new("objective.set", "更新任务目标", objective.Audience ?? objective.Seat);
    }

    private StoryLog RemoveObjective(string id)
    {
        var objective = state.Objectives.Find(item => item.Id == id);
        if (objective is null)
            return new("objective.remove", "目标当前未启用", "p1");
        state.Objectives.Remove(objective);
        return new("objective.remove", "移除任务目标", objective.Audience ?? objective.Seat);
    }

    private StoryLog FollowEvent(string id, string type, string? timing)
    {
        var item = script.Events.Single(item => item.Id == id);
        if (type == "event.skip")
        {
            if (!state.LastTriggered.ContainsKey(id))
                state.Skipped.Add(id);
            return new(type, "跳过后续剧情", "p1");
        }
        if (CanRun(item, timing: timing))
        {
            if (item.Mode == "manual")
                state.Queued.Add(id);
            else
                RunEvent(item, timing: timing);
        }
        return new(type, "检查后续剧情", "p1");
    }
}

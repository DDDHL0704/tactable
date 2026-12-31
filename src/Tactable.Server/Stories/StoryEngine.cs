using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Campaigns;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    private readonly RoomState room;
    private readonly BoardState board;
    private readonly long seq;
    internal long Sequence => seq;
    private readonly Func<Campaign?>? loadCampaign;
    private readonly Lazy<Campaign?>? activeCampaign;
    private readonly MissionScript script;
    private readonly MapDef initialMap;
    private readonly StoryState state;

    public StoryEngine(RoomState room, BoardState board, long seq, Func<Campaign?>? loadCampaign = null)
    {
        this.room = room;
        this.board = board;
        this.seq = seq;
        this.loadCampaign = loadCampaign;
        activeCampaign = loadCampaign is null ? null : new(loadCampaign);
        state = board.Story!;
        var scenario = room.Package.Scenarios.Single(item => item.Id == room.ScenarioId);
        script = scenario.Script!;
        initialMap = room.Package.Maps.Single(map => map.Id == scenario.MapId);
    }

    // 同一局可能换阶段，基础地图不变。
    private StoryMapStage CurrentStage => script.FindMapStage(state.MapStageId, initialMap)!;
    private StoryRegion[] Regions => StoryDeploymentCells.ResolveRegions(CurrentStage, board);
    private StoryDoor[] Doors => StoryMapReveal.VisibleDoors(CurrentStage, state);
    private readonly List<StoryLog> logs = [];
    private readonly HashSet<string> opened = [];
    private readonly Dictionary<string, string?> flipped = [];
    private RuleBatchContext? batch;
    private IReadOnlyList<FigureView>? previousFigures;
    private string? interacted;
    internal string? TokenInteractionId { get; set; }
    private sealed record TokenStep(string Ref, Cell From, Cell To);
    private readonly List<TokenStep> tokenSteps = [];
    private string? interactionSeat;
    private string? interactingFigureId;
    private string? pickedUp;
    private string? interactedDoorId;
    private sealed record TokenCheckSignal(string TokenId, string FigureId, string Seat, bool Passed);
    private TokenCheckSignal? tokenCheck;
    private MoveActionGrant? moveGrant;
    private StorySignal? storySignal;
    private int signalEventStart;
    private string? InteractingGroupId => board.Figures.Find(figure => figure.Id == interactingFigureId)?.GroupId;

    public IReadOnlyList<StoryLog> Logs => logs;
    public void RecordLog(StoryLog entry) => logs.Add(batch?.CaptureLog(entry) ?? entry);
    public bool IsEnded => state.ResultId is not null;
    internal bool IgnoreOpenDeploymentRosterExclusions
    {
        get => state.IgnoreOpenDeploymentRosterExclusions;
        set => state.IgnoreOpenDeploymentRosterExclusions = value;
    }
    internal HashSet<string> OpenDeploymentIgnoredTags => state.OpenDeploymentIgnoredTags;
    internal HashSet<string> OpenDeploymentIgnoredFactions => state.OpenDeploymentIgnoredFactions;

    private bool waitingForInsertedActions;
    private bool StoryActionsPaused => state.TrackerAdjustmentPending || batch?.IsPaused == true || waitingForInsertedActions;
    public bool RestRecoversDamage => script.RestDamageRecoveryThroughRound is not { } lastRound || board.Round <= lastRound;

    public void BindBatch(RuleBatchContext context) => batch = context;

    public bool AllowsHook(string timing) => !IsEnded || timing is RuleTiming.MissionEnd or RuleTiming.CampaignSettle;

    public void RunAfterAction(MoveActionGrant? grant)
    {
        moveGrant = grant;
        RunStoryTiming(RuleTiming.AfterAction);
        moveGrant = null;
    }

    internal void RunSignal(StorySignal signal)
    {
        if (IsEnded)
            return;

        storySignal = signal;
        signalEventStart = state.Events.Count;
        RunStoryTiming(StoryBatch.SignalTiming);
    }

    public void RunStoryTiming(string timing)
    {
        // 旧存档可能停在阶段开始的剧情待选。续跑该时点时也要登记阶段转换。
        if (timing == RuleTiming.RoundStatus && !IsEnded && board.Phase == BoardState.ActivationPhase)
            state.StatusStartPending = true;
        Check(timing);
    }

    // 棋子、标记和地图是触发信号的来源。集合可变，保存本钩子之前的引用列表。
    public BoardState? CaptureHookState() => IsEnded ? null : board with
    {
        Figures = [.. board.Figures],
        Tokens = [.. board.Tokens]
    };

    public bool AfterHook(BoardState previous, string? timing, bool canRunEvents)
    {
        if (!IsEnded)
        {
            if (!previous.Figures.SequenceEqual(board.Figures) || !previous.Tokens.SequenceEqual(board.Tokens)
                || previous.Map != board.Map)
                CaptureChanges(previous, batch!.Seat);

            if (!state.OpeningRulesPending && !state.TrackerAdjustmentPending && !CheckResult(timing) && canRunEvents)
                Check();
        }

        return IsEnded;
    }

    public bool CheckState(bool canRunEvents)
    {
        if (IsEnded || state.OpeningRulesPending || state.TrackerAdjustmentPending)
            return false;

        if (canRunEvents)
            Check();
        else
            CheckResult(null);
        return IsEnded;
    }

    public bool AfterRules()
    {
        // 部署可分多次提交。关闭窗口后再发首轮开始钩子或进入下一轮。
        if (state.DeploymentWindowOpen)
            return false;

        if (state.OpeningRulesPending)
        {
            if (state.OpeningAllyDeploymentPending && !IsEnded)
            {
                state.OpeningAllyDeploymentPending = false;
                logs.Add(OpenDeploymentWindow(null, null, null, null, allowInactiveRegion: false,
                    allowReinforcement: false, exhaustGroups: false, strictRegion: false,
                    optionalDeployment: script.OpeningAlly?.ForBook(state.StorybookId)?.SplitCost == true));
                return false;
            }

            state.OpeningRulesPending = false;
            Check();
            if (state.DeploymentWindowOpen)
                state.OpeningRulesPending = true;
            else if (!IsEnded)
                batch!.Enqueue(RuleTiming.RoundStart, $"round-start:{board.Round}");
            return !state.DeploymentWindowOpen;
        }

        if (IsEnded)
        {
            if (state.Resolution is null)
                state.Resolution = Resolve(state.ResultId!);
            if (batch is not null)
                CampaignRewards.ContinueChoices(batch, state.Resolution, state.UsesRewardChoices);
            return false;
        }

        if (state.StatusStartPending)
        {
            // 剧情动作排入的效果及其待选也属于阶段开始，先结算完再增加威胁。
            state.StatusStartPending = false;
            batch!.Log(RuleTiming.RoundStatus, ModePreset.StartStatus(batch));
            return true;
        }

        if (!state.AdvanceAfterRoundEnd)
            return false;

        // 临时生命到期可能触发击败替代。保留推进标记，等旧轮的待选和击败事件结清。
        if (EffectRuntime.ExpireRoundHealth(batch!))
            return true;

        state.AdvanceAfterRoundEnd = false;
        // 轮末效果可能让英雄退出任务。等全部结算后，再由英雄方把标记交给另一名英雄。
        var candidates = ModePreset.ExtraActivationCandidates(board);
        if (candidates.Length > 1)
        {
            batch!.Ask("p2", "effect", "下一轮哪名英雄多拿1枚激活标记？",
                candidates.Select(group => new ChoiceOptionView(group.Id, GroupDisplay.Group(board, group))).ToArray(),
                ExtraActivationChoice, resumeSeat: batch.Seat);
            return false;
        }
        AdvanceRound(null);
        return true;
    }

    internal const string ExtraActivationChoice = "round.extraActivation";

    internal void AdvanceRound(string? nextHeroGroupId)
    {
        batch!.Log("round.statusDone", ModePreset.AdvanceCampaignRound(board, nextHeroGroupId), kind: "round.start");
        ClearSignals();
        batch.Enqueue(RuleTiming.RoundStart, $"round-start:{board.Round}");
    }

    // 规则参考手册第 4～5 页。只限制玩家自选组，剧本给的初始组、预留组和额外部署走各自的动作。
    internal static HashSet<string> EarnedDeploymentUnits(Campaign campaign)
    {
        var flow = campaign.Story!;
        var earned = flow.EarnedVillains.Select(item => item.UnitDefId).ToHashSet();
        var cards = campaign.OwnedCards.Where(card => card.Seat == "p1").Select(card => card.CardDefId).ToHashSet();
        foreach (var unit in flow.Package.Units)
            if (unit.Unique && unit.CardId is { } id && cards.Contains(id))
                earned.Add(unit.Id);
        return earned;
    }

    internal static HashSet<string> UnearnedUniqueUnits(Campaign campaign)
    {
        var earned = EarnedDeploymentUnits(campaign);
        return campaign.Story!.Package.Units.Where(unit => unit.Unique && unit.Side is null or "p1"
            && unit.Mode is null or "campaign" && !earned.Contains(unit.Id)).Select(unit => unit.Id).ToHashSet();
    }

    public static RoomState Initialize(RoomState room, Campaign campaign, RuleHooks hooks)
    {
        var flow = campaign.Story!;
        room.Board.Effects.Choices.RemoveAll(choice => choice.PersistForTask || choice.PersistForRound);
        var board = room.Board with
        {
            Story = new(flow.StorybookId, room.MissionId!, campaign.Tasks.Count(task => task.Status == "settled") + 1)
            {
                UnearnedUniqueUnits = UnearnedUniqueUnits(campaign)
            }
        };
        room = room with { Board = board };
        if (!campaign.Tasks.Any(task => task.Status == "settled"))
            board.Story!.Opening = flow.Book.Opening?.Text;
        CampaignCards.Initialize(board, campaign);
        var engine = new StoryEngine(room, board, 0, () => campaign);
        var batch = new RuleBatch(RoomState.NewId());
        var rules = new RuleBatchContext(room, board, "p1", engine, hooks, batch);
        foreach (var zone in board.Zones.Where(zone => zone.Kind == "play" && zone.Owner == "p2"))
            foreach (var card in zone.Cards.Where(card => card.Supply == true))
                rules.Log("supply.restore", $"{zone.Name} 带入补给牌「{CampaignSupply.Name(room, card)}」。");
        board.Story!.OpeningRulesPending = true;
        engine.Setup(campaign);
        var missionId = room.MissionId!;
        var agendaId = flow.AgendaCardForMission(missionId);
        var agenda = campaign.OwnedCards.FirstOrDefault(card => card.Id == agendaId);
        // 议程和普通开场效果共用一个窗口，首轮等开场待选完成后再开始。
        var values = agenda is null ? EffectRuntime.Fields(("mission.id", missionId))
            : EffectRuntime.Fields(("mission.id", missionId), ("agenda.ownedCardId", agenda.Id),
                ("agenda.cardDefId", agenda.CardDefId));
        batch.PendingMissionStart = new(RuleTiming.MissionStart, $"mission-start:{missionId}",
            JsonSerializer.SerializeToElement(new EffectWindow(Seat: "p1", Values: values), Database.Json));
        if (engine.script.Setup?.OpenGroupCount > 0)
            rules.StartOpeningGroups(batch.PendingMissionStart);
        else
            engine.BeginBeforeHeroes(rules);
        ActionEngine.Drain(rules, () => batch.Choice is not null, "mission.start");
        room = room with { PendingBatch = batch.Choice is null ? null : batch };
        var entries = engine.Logs.ToArray();
        // 开场没有玩家操作摘要，把开场收支附在已有的可见记录里。
        if (rules.TakeBalances() is { } balances)
        {
            foreach (var group in balances.GroupBy(change => change.Audience))
            {
                var index = Array.FindLastIndex(entries, entry => entry.Audience == group.Key || entry.Audience is null or "all");
                if (index >= 0)
                    entries[index] = entries[index] with { Changes = [.. entries[index].Changes ?? [], .. group] };
            }
        }
        var log = entries.TakeLast(200).Select(entry => new LogEntry(0, room.UpdatedAt, null, entry.Text, false)
        {
            Audience = entry.Audience,
            CommanderText = entry.CommanderText,
            CommanderSummary = entry.CommanderSummary,
            Summary = entry.Summary,
            ResultOrder = entry.ResultOrder,
            Kind = entry.Kind,
            RollId = entry.RollId,
            BatchId = batch.Id,
            Order = entry.Order,
            Changes = entry.Changes,
            Movement = entry.Movement
        }).ToList();
        RuleBatchContext.CompleteReveals(log, batch.Id, rules.RevealResults);
        return room with { Log = log, InitialStoryLogs = entries };
    }

    private void BeginOpeningSetup(RuleBatchContext rules)
    {
        if (script.Setup is not { BeforeHeroPlacementCount: > 0 } setup)
        {
            BeginOpeningHeroes(rules);
            return;
        }

        // 部署窗口可能跨多个操作批次。先把开局触发器存进房间，窗口关完再交还。
        state.OpeningActionsStarted = setup.BeforeHeroPlacementCount;
        rules.DeferMissionStart();
        RunActions(new(null, 0, null, false));
    }

    internal void BeginOpeningHeroes(RuleBatchContext rules, string[]? deploying = null)
    {
        var remainingHeroes = OpeningHeroPlacement.PlaceFixed(rules, script.Setup?.FixedHeroPlacements,
            deploying ?? rules.DeployingHeroes());
        if (OpeningHeroPlacement.Begin(rules, remainingHeroes))
            return;
        PlaceOpeningHeroesFallback(remainingHeroes);
        RunOpeningSetupActions();
    }

    private void Setup(Campaign campaign)
    {
        var story = campaign.Story!;
        var scenario = room.Package.Scenarios.Single(item => item.Id == room.ScenarioId);
        foreach (var (reference, stats) in script.CarrierStats ?? [])
            state.CarrierStats.Add(reference, stats);
        board.Map = StoryMapReveal.Apply(CurrentStage, state.RevealedRegions);
        DoorObjects.Initialize(board, Doors);
        board.Tokens.Clear();
        foreach (var token in scenario.Tokens)
            PlaceToken(token.Ref, token.DefId, token.X, token.Y, token.FaceUp ?? true, token.Audience, token.Attackable, token.Name, token.NameZh, token.PublicKind);
        RoomState.LinkAttackTargets(scenario.Tokens, board.Tokens);
        state.Objectives.AddRange(script.Objectives);
        foreach (var region in CurrentStage.Regions ?? [])
        {
            if (region.Deployment?.Active == true)
                state.ActiveRegions.Add(region.Id);
        }

        if (script.Setup is { } setup)
        {
            var defaultRound = setup.Round ?? board.Round;
            board.Round = setup.RoundByHeroCount?.GetValueOrDefault(story.Heroes.Length, defaultRound) ?? defaultRound;
            if (setup.RoundCardCount is { } count)
            {
                // 保留下一轮可用的编号。开房事务会回滚超出范围的布置。
                var round = board.Round + CardCount(count);
                if (round >= int.MaxValue)
                    throw new OperationError("开局轮次超出范围");
                board.Round = (int)round;
            }
            foreach (var tracker in setup.Trackers ?? [])
            {
                board.Trackers.RemoveAll(item => item.Id == tracker.Id);
                var entry = new TrackerView(tracker.Id, ContentName.Display(tracker.Name, tracker.NameZh), tracker.Owner, tracker.Value)
                    { Hidden = tracker.Hidden };
                board.Trackers.Add(ModePreset.WithTrackerValue(entry, entry.Value));
            }
            foreach (var group in setup.Groups.Where(group => !group.Reserve))
                RecordLog(Deploy(group.Ref)!);
        }

        var level = story.Forced.FirstOrDefault()?.ThreatLevel ?? story.Step?.ThreatLevel;
        if (level is { } threatLevel)
            SetTracker("threat-level", threatLevel, false);
        var modifiers = (from owned in campaign.OwnedCards
                         join card in room.Package.Cards on owned.CardDefId equals card.Id
                         where owned.HeroId is not null && card.Preparation?.HeroMods is not null
                         select (owned.HeroId, Mods: OpeningHeroMods(owned.Id, card))).ToLookup(item => item.HeroId, item => item.Mods);
        var rotating = false;
        foreach (var hero in story.Heroes)
        {
            var mods = modifiers[hero.Id];
            var name = ContentName.Display(hero.Name, hero.NameZh);
            var group = BoardActions.AddGroup(board, room.Package.Units.Single(unit => unit.Id == hero.UnitDefId), "p2",
                name, mods.Sum(mod => mod.Health ?? 0), mods.Any(mod => mod.Activation == "extra") ? 2 : 1);
            rotating |= mods.Any(mod => mod.Activation == "rotatingExtra");
            state.HeroGroups.Add(group.Id);
            if (story.Book.Preparation?.Supply is not null)
                board.Groups[^1] = group with { HeroId = hero.Id };
            state.HeroIdsByGroup.Add(group.Id, hero.Id);
        }

        CampaignCards.RestoreHeroMarkers(board, campaign);
        if (rotating)
        {
            var index = board.Groups.FindIndex(group => state.HeroGroups.Contains(group.Id) && group.ActivationTokens == 1);
            if (index >= 0)
            {
                var group = board.Groups[index];
                board.Groups[index] = group.WithActivations(2, 0);
                state.RotatingExtraGroupId = group.Id;
            }
        }

    }

    // 旧房间若已经在摆英雄，尚未执行过前段，仍从第一个动作补跑。
    internal void RunOpeningSetupActions() => RunActions(new(null, state.OpeningActionsStarted, null, false));

    private void PlaceOpeningHeroesFallback(string[] remainingHeroes)
    {
        var scenario = room.Package.Scenarios.Single(item => item.Id == room.ScenarioId);
        var points = Regions.Where(region => region.Deployment?.Seat == "p2" && state.ActiveRegions.Contains(region.Id)).ToArray();
        var cells = points.SelectMany(region => region.Cells).ToArray();
        if (cells.Length == 0)
            cells = scenario.Zones.Where(zone => zone.Seat == "p2").SelectMany(zone => zone.Cells).ToArray();
        // 无入口的剧本可以在开场动作里自选空格。只略过已安排选位的英雄，其他人仍要报告缺位。
        var placements = script.Setup?.Actions?.Where(action => action.Type == "hero.place").ToArray() ?? [];
        foreach (var groupId in remainingHeroes)
        {
            var group = board.Groups.Single(item => item.Id == groupId);
            if (cells.Length == 0 && placements.Any(action =>
                    (action.UnitDefId is null || action.UnitDefId == group.UnitDefId)
                    && (action.HeroId is null || action.HeroId == state.HeroIdsByGroup.GetValueOrDefault(groupId))))
                continue;
            RecordLog(PlaceGroup(group, cells, points.Length == 1 ? points[0] : null)!);
        }
    }

    internal void RemoveTaskHealth(RuleBatchContext context, CardView card)
    {
        if (card.OwnedCardId is not { } ownedId || card.HeroId is not { } heroId
            || room.Package.Cards.FirstOrDefault(def => def.Id == card.DefId) is not { Preparation.HeroMods.Health: not null } definition
            || OpeningHeroMods(ownedId, definition).Health is not { } bonus || bonus == 0)
            return;

        // 只收回开场写进基础生命的部分，其他牌和限时修正仍在。
        foreach (var before in board.Figures.Where(f => state.HeroIdsByGroup.GetValueOrDefault(f.GroupId) == heroId).ToArray())
        {
            var health = checked(FigureRules.CurrentHealth(before, ActionEngine.Unit(room, before)) - bonus);
            board.Figures[board.Figures.IndexOf(before)] = before with { Health = health };
            EffectRuntime.RefreshHealth(room, board, before.Id);
            FigureDamage.RecheckHealthLoss(context, before);
        }
    }

    private HeroMods OpeningHeroMods(string ownedId, CardDef card)
    {
        var legacy = card.Preparation!.HeroMods!;
        if (!board.Zones.Any(zone => zone.Kind == "play" && zone.Cards.Any(instance => instance.OwnedCardId == ownedId)))
            return legacy;

        var opening = (room.Package.Effects ?? []).Where(effect => effect.Source.Kind == "card"
            && effect.Source.Ref == card.Id && effect.Timing.Contains(RuleTiming.MissionStart)
            && effect.Fallback != "manual" && effect.Mode != "activated").SelectMany(effect => effect.Operations).ToArray();
        // 同一张牌可以逐项迁移。已经由结构化开场效果管理的加成不再写入基础属性。
        return legacy with
        {
            Health = opening.Any(operation => operation.Type == "modifyStat"
                && EffectRuntime.Text(operation.Arguments!.GetValueOrDefault("stat")) == "health")
                ? null : legacy.Health,
            Activation = opening.Any(operation => operation.Type == "extraActivation"
                && EffectRuntime.Text(operation.Arguments!.GetValueOrDefault("action")) == "grant")
                ? null : legacy.Activation
        };
    }

    public static StoryEventDef[] Pending(RoomState room) => new StoryEngine(room, room.Board, room.Seq).Pending().ToArray();

    public bool ReadyHeroCards(string groupId)
    {
        if (!state.HeroGroups.Contains(groupId))
            return false;

        var heroId = state.HeroIdsByGroup.GetValueOrDefault(groupId);
        if (heroId is null && loadCampaign?.Invoke()?.Story is { } story)
        {
            // 旧快照依开局英雄名单顺序保存英雄组 ID。
            var index = Array.IndexOf(state.HeroGroups.ToArray(), groupId);
            heroId = story.Heroes.ElementAtOrDefault(index)?.Id;
        }

        var zone = board.Zones.Find(zone => zone.Id == $"p2-hero-{heroId}");
        return zone is not null && ModePreset.ReadyCards(zone);
    }

    public string StartStatus()
    {
        ClearSignals();
        if (batch is not null)
        {
            batch.Enqueue(RuleTiming.RoundStatus, $"round:{board.Round}");
            return $"第 {board.Round} 回合进入状态阶段";
        }

        Check(RuleTiming.RoundStatus);
        return IsEnded ? $"结束第 {board.Round} 回合" : ModePreset.StartStatus(room, board);
    }

    public string FinishStatus()
    {
        if (batch is not null)
        {
            state.AdvanceAfterRoundEnd = true;
            batch.Enqueue(RuleTiming.RoundEnd, $"round-end:{board.Round}");
            return "部署和增援完成";
        }

        Check(RuleTiming.RoundEnd);
        if (IsEnded)
            return "部署和增援完成";

        var text = ModePreset.AdvanceCampaignRound(board);
        ClearSignals();
        Check(RuleTiming.RoundStart);
        return text;
    }

    private void ClearSignals()
    {
        opened.Clear();
        firstOpenCounts.Clear();
        flipped.Clear();
        previousFigures = null;
        interacted = null;
        TokenInteractionId = null;
        tokenSteps.Clear();
        interactionSeat = null;
        interactingFigureId = null;
        pickedUp = null;
        interactedDoorId = null;
        tokenCheck = null;
        moveGrant = null;
        storySignal = null;
        signalEventStart = 0;
    }

    public void AfterOperation(BoardState previous, string? seat, string? tokenId = null, string? reason = null,
        string? destroyedDoor = null, RegionMovement? movement = null)
    {
        CaptureChanges(previous, seat, tokenId, reason, destroyedDoor);
        RevealAdjacentRegions(movement);
        CheckOutsideBatch();
    }

    internal void RevealAdjacentRegions(RegionMovement? movement)
    {
        if (movement is null || movement.MapId != board.Map.Id
            || board.Figures.Find(figure => figure.Id == movement.FigureId) is not { Owner: "p2" } mover)
            return;

        var stage = CurrentStage;
        var regions = (stage.Regions ?? []).Where(region => !StoryMapReveal.IsVisible(region, state)).ToArray();
        if (regions.Length == 0)
            return;

        // 相邻判定用完整地形，已在桌面出现的边沿用当前开关和拆除状态。
        var hiddenEdges = StoryMapReveal.HiddenEdges(stage, state.RevealedRegions);
        var edges = board.Map.Edges.ToDictionary(edge => edge.Id);
        foreach (var edge in stage.Map.Edges.Where(edge => hiddenEdges.Contains(edge.Id)))
            edges.TryAdd(edge.Id, edge);
        var geometry = TableGeometry.For(board with { Map = stage.Map with { Edges = [.. edges.Values] } }, room.Package);
        for (var index = 0; index < movement.Steps.Length; index++)
        {
            var step = movement.Steps[index];
            var footprint = movement.Footprints?[index];
            for (var x = step.X; x < step.X + (footprint?.W ?? mover.W); x++)
            for (var y = step.Y; y < step.Y + (footprint?.H ?? mover.H); y++)
            {
                var from = MeasureTarget.At(new(x, y));
                foreach (var region in regions)
                {
                    if (state.RevealedRegions.Contains(region.Id)
                        || !region.Cells.Any(cell => geometry.IsAdjacent(from, MeasureTarget.At(new(cell[0], cell[1])))))
                        continue;
                    if (RevealRegion(region.Id) is { } entry)
                        logs.Add(entry);
                }
            }
        }
    }

    private void CaptureChanges(BoardState previous, string? seat, string? tokenId = null, string? reason = null, string? destroyedDoor = null)
    {
        previousFigures = previous.Figures;
        state.DeployedFigures.UnionWith(previous.Figures.Where(IsDeployed).Select(figure => figure.Id));
        if (destroyedDoor is not null)
            Opened(destroyedDoor);
        foreach (var edge in board.Map.Edges.Where(edge => edge.Kind == "door" && edge.Open
            && !Doors.Any(door => door.EdgeIds.Contains(edge.Id))))
        {
            if (previous.Map.Edges.Any(old => old.Id == edge.Id && !old.Open))
                Opened(edge.Id);
        }
        // 自动布置放不下时，指挥官可以手动部署。首个棋子进场后整组公开。
        foreach (var figure in board.Figures.Where(IsDeployed))
            state.UnrevealedReserveGroups.Remove(figure.GroupId);
        foreach (var door in Doors)
        {
            if (DoorOpen(door, board) && !DoorOpen(door, previous))
                Opened(door.Id);
        }
        foreach (var token in previous.Tokens)
        {
            var current = board.Tokens.Find(item => item.Id == token.Id);
            if (current is null)
                RecordRemoval(token.Id, token.Id == tokenId ? reason ?? "removed" : "removed", seat,
                    previous.Interaction.Carriers.ContainsKey(token.Id) ? null : token);
            else if (current.FaceUp != token.FaceUp)
            {
                flipped[token.Id] = seat;
                if (!current.FaceUp && state.Tokens.TryGetValue(token.Id, out var metadata))
                    state.Tokens[token.Id] = metadata with { FaceKnownToHeroes = false };
            }
        }
    }

    public string Interact(string tokenId, string figureId, string seat, bool pickup = false)
    {
        var token = StoryVisibility.RequireToken(board, tokenId, seat);
        var figure = board.Figures.Find(item => item.Id == figureId && item.Owner == seat)
            ?? throw new OperationError("找不到本座位的棋子");
        interacted = tokenId;
        interactionSeat = seat;
        interactingFigureId = figure.Id;
        if (pickup)
            pickedUp = tokenId;
        var label = token.FaceUp ? token.Label : "暗面标记";
        CheckOutsideBatch();
        return pickup ? $"{GroupDisplay.InSentence(room, board, figure)}拾取 {label}" : $"{GroupDisplay.InSentence(room, board, figure)}与 {label} 互动";
    }

    public void RecordTokenCheck(string tokenId, string figureId, string seat, bool passed)
    {
        tokenCheck = new(tokenId, figureId, seat, passed);
        // 成功时沿用互动动作的剧情检查。失败时没有后续互动动作。
        if (!passed)
            CheckOutsideBatch();
    }

    public void RecordDoorInteraction(string doorId, FigureView actor, string seat)
    {
        interactedDoorId = doorId;
        interactionSeat = seat;
        interactingFigureId = actor.Id;
    }

    public void InteractWithFigure(string targetId, FigureView actor, string seat)
    {
        interacted = targetId;
        interactionSeat = seat;
        interactingFigureId = actor.Id;
        CheckOutsideBatch();
    }

    public CardView ClaimSupplyCrate(string tokenId, string figureId, string seat, bool discardCrate,
        string? selectedCardId = null)
    {
        if (seat != "p2")
            throw new OperationError("仅英雄方可领取物资箱");
        if (!board.Zones.Any(zone => zone.Id == CampaignSupply.ZoneId))
            throw new OperationError("此任务未配置补给牌堆");
        var token = StoryVisibility.RequireToken(board, tokenId, seat);
        if (!CampaignSupply.IsCrate(room.Package, token))
            throw new OperationError("请选择物资箱");
        var figure = board.Figures.Find(item => item.Id == figureId && item.Owner == seat && IsDeployed(item));
        var group = board.Groups.Find(item => item.Id == figure?.GroupId);
        if (group?.HeroId is not { } heroId)
            throw new OperationError("请选择在场的英雄");

        var card = CampaignSupply.Draw(room, board, heroId, selectedCardId);
        board.Tokens.Remove(token);
        board.Interaction.Carriers.Remove(tokenId);
        if (!discardCrate)
        {
            board.ClaimedSupplyCrates++;
            board.SupplyCratesByHero[heroId] = board.SupplyCratesByHero.GetValueOrDefault(heroId) + 1;
        }
        interacted = tokenId;
        interactionSeat = seat;
        interactingFigureId = figure!.Id;
        AfterOperation(room.Board, seat, tokenId, discardCrate ? "removed" : "claimed");
        return card;
    }

    public string ToggleDoor(string id, string seat)
    {
        var door = Doors.FirstOrDefault(item => item.Id == id && DoorExists(item, board))
            ?? throw new OperationError("找不到门");
        var open = DoorOpen(door, board);
        if (!open)
            DoorObjects.RequireManualOpening(room, board, door, seat);
        var entry = SetDoor(id, open ? "closed" : "open", null)!;
        CheckOutsideBatch();
        return entry.Text;
    }

    public IEnumerable<StoryEventDef> Pending() => script.Events.Where(item =>
        state.ResultId is null && item.Mode == "manual" && CanRun(item) && !IsChoiceOption(item.Id)
        && (state.Queued.Contains(item.Id) || ManualConditionMet(item)));

    private bool ManualConditionMet(StoryEventDef item) =>
        state.PendingRounds.ContainsKey(item.Id) || Matches(item.When, null, manual: true);

    internal StoryEventDef[] RevealableEvents() => IsEnded ? [] : script.Events.Where(item =>
        item.EarlyReveal is not null && !state.LastTriggered.ContainsKey(item.Id)
        && !state.Skipped.Contains(item.Id) && !state.EarlyRevealedEvents.ContainsKey(item.Id)).ToArray();

    internal void RevealEvent(string id)
    {
        // 公开说明需独立记录，事件自身的依赖和次数仍由主动触发记录决定。
        state.EarlyRevealedEvents.Add(id, seq);
    }

    public void Trigger(string id, JsonElement mapMoves)
    {
        var item = Pending().FirstOrDefault(item => item.Id == id && ManualConditionMet(item)) ?? throw new OperationError("没有可触发的事件");
        if (mapMoves.ValueKind != JsonValueKind.Undefined && item.Actions is not [{ Type: "map.switch" }, ..])
            throw new OperationError("只有换图事件可指定落点");
        RunEvent(item, mapMoves, reason: "手动触发");
        CheckOutsideBatch();
    }

    public void End(string id)
    {
        var result = script.Results.FirstOrDefault(result => result.Id == id) ?? throw new OperationError("找不到任务结果");
        var entry = EndMission(result, manual: true);
        logs.Add(entry);
    }

    private void CheckOutsideBatch()
    {
        if (batch is null)
            Check();
    }

    private void Check(string? timing = null)
    {
        // 轮末和下一轮开始可能在同一批内。仅保存独立的回合时点，棋盘条件仍在提交时复核。
        if (!IsEnded && timing is RuleTiming.RoundStart or RuleTiming.RoundStatus or RuleTiming.RoundEnd)
        {
            foreach (var item in script.Events)
                if (item.Mode == "manual" && item.When.Type is "round" or "timing"
                    && Matches(item.When, timing) && CanRun(item) && !IsChoiceOption(item.Id))
                    state.PendingRounds[item.Id] = board.Round;
        }

        bool MatchesEvent(StoryEventDef item)
        {
            enteredStep = null;
            return Matches(item.When, timing);
        }

        while (!IsEnded && !StoryActionsPaused && !CheckResult(timing))
        {
            var match = script.Events.FirstOrDefault(item => item.Mode != "manual" && CanRun(item, timing: timing)
                && (item.Choice is null || batch is not null)
                && MatchesEvent(item) && (!Matches(item.When, null, includeSignals: false) || !state.Matched.Contains(item.Id)));
            if (match is null)
                break;

            // 保留已有的持续匹配，让同批新满足的其他事件也能依次触发。
            var step = enteredStep;
            state.Matched.IntersectWith(PersistentMatches());
            RunEvent(match, timing: timing, offerChoice: true, pathIndex: step);
        }

        if (!StoryActionsPaused)
            state.Matched = PersistentMatches();
    }

    private bool CheckResult(string? timing)
    {
        state.DeployedFigures.UnionWith(board.Figures.Where(IsDeployed).Select(figure => figure.Id));
        if (!state.OpeningRulesPending && state.ResultId is null && script.Results.FirstOrDefault(result =>
                result.Mode != "manual" && Matches(result.When, timing)) is { } result)
        {
            state.ResultReason = PublicReason(result.When, timing);
            state.ResultReasonText = ReasonText(result, timing);
            logs.Add(EndMission(result));
        }
        return state.ResultId is not null;
    }

    // 逐枚落位会推进步骤号，前一枚落位前触发的事件仍属于这一批。
    private bool TriggeredThisBatch(string id, string? timing = null) =>
        state.Events.Skip(timing == StoryBatch.SignalTiming ? signalEventStart : 0)
            .Any(entry => entry.Seq >= (batch?.StoryStartSeq ?? seq) && entry.Id == id);

    private HashSet<string> PersistentMatches() => script.Events
        .Where(item => Matches(item.When, null, includeSignals: false)).Select(item => item.Id).ToHashSet();

    private bool CanRun(StoryEventDef item, string defaultRepeat = "once", string? timing = null)
    {
        var repeat = item.Repeat ?? defaultRepeat;
        // 同批可以结算多次攻击。每个信号可重复触发依赖该信号的剧情，
        // 门、标记物等同批已经处理的条件仍按整个批次去重。
        var eventTiming = timing == StoryBatch.SignalTiming && !Matches(item.When, null) ? timing : null;
        return !TriggeredThisBatch(item.Id, eventTiming) && !state.Skipped.Contains(item.Id)
            && (!state.LastTriggered.TryGetValue(item.Id, out var round) || repeat == "eachMatch"
                || repeat == "perRound" && round != board.Round);
    }

    private void RunEvent(StoryEventDef item, JsonElement mapMoves = default, string? timing = null,
        bool offerChoice = false, string? followUpChoiceId = null, string? reason = null, string? choiceSeat = null, int? pathIndex = null)
    {
        state.Queued.Remove(item.Id);
        // 延后确认仍归入触发轮，避免吞掉下一轮的同名提醒。
        state.LastTriggered[item.Id] = state.PendingRounds.Remove(item.Id, out var dueRound) ? dueRound : board.Round;
        var details = new List<StoryLog>();
        state.Events.Add(new(item.Id, seq, details));
        // 英雄方还看不到内容的事件，标题先只记给指挥官方。
        if (EventTitle(item, timing, reason, choiceSeat) is { } title)
            logs.Add(StoryVisibility.CanSeeEvent(item, details, "p2") ? title
                : title with { Audience = StoryVisibility.Intersect(item.Audience, "p1") });
        RunActions(new(item.Id, 0, timing, offerChoice, followUpChoiceId,
            mapMoves.ValueKind == JsonValueKind.Undefined ? null : mapMoves, state.Events.Count, reason, choiceSeat, pathIndex));
    }

    private StoryLog? EventTitle(StoryEventDef item, string? timing, string? reason, string? choiceSeat)
    {
        var name = ContentName.Display(item.Name, item.NameZh);
        // 后台步骤照常留在事件历史里，不能用内部编号充当公开标题。
        if (string.IsNullOrWhiteSpace(name) || name.Trim() == item.Id)
            return null;
        // 公开时可能已换人操作，选择方以原待选的席位为准。
        if (choiceSeat is not null)
            return new("event", $"{room.Seats[choiceSeat].Label}选择了「{name}」。", item.Audience);
        reason ??= DescribeEventTrigger(item.When, timing);
        return new("event", $"{reason}，触发剧情「{name}」。", item.Audience, Kind: "story.trigger");
    }

    private string DescribeEventTrigger(StoryCondition condition, string? timing) => timing switch
    {
        RuleTiming.RoundStart => $"第 {board.Round} 回合开始",
        RuleTiming.RoundStatus => $"第 {board.Round} 回合进入状态阶段",
        RuleTiming.RoundEnd => $"第 {board.Round} 回合结束",
        _ => condition.Type switch
        {
            "door" => "门的状态满足条件",
            "figure" => "棋子满足条件",
            "token" => "标记物满足条件",
            "tracker" => "计数器满足条件",
            "objectDamage" => "物件伤害满足条件",
            "figureDamage" => "棋子伤害满足条件",
            _ => "满足剧情条件"
        }
    };

    private void RunActions(PlacementFrame frame)
    {
        var item = frame.EventId is { } id ? script.Events.Single(item => item.Id == id) : null;
        var actions = item is null ? script.Setup?.Actions ?? [] : item.Actions ?? [];
        // 待选按原数组下标续跑，嵌套事件不受开局分段影响。
        var end = item is null && state.StartAfterHeroPlacement is not null ? state.OpeningActionsStarted : actions.Length;
        placementFrames.Add(frame);
        try
        {
            for (var i = frame.NextAction; i < end && !IsEnded && !StoryActionsPaused; i++)
            {
                var action = WithDeploymentPlacement(actions[i], frame);
                placementFrames[^1] = frame with { NextAction = i + 1 };
                var entry = action switch
                {
                    { Type: "deploy.openWindow", NearestToClaimedTokenRefs: not null } =>
                        OpenNearestWindow(action, frame.Timing),
                    { Placement: not null } => StartPlacement(action, item?.Audience, frame.Timing),
                    { Type: "ally.reserve" } => ChooseReservedAlly(action, frame.Timing),
                    { Type: "token.claim" or "token.moveEach" } => ChooseGroundToken(action, frame, []),
                    { Type: "token.consume", ChooseSeat: not null } => StartCarrierChoice(action, frame.Timing),
                    { Type: "hero.assignRole" } => AssignHeroRole(action, frame.Timing),
                    { Type: "figure.adjust", ChooseSeat: not null } => StartFigureAdjustmentChoice(action, item?.Audience, frame.Timing),
                    _ => Apply(action, frame.MapMoves ?? default, frame.Timing, item)
                };
                if (entry is not null)
                    RecordAction(frame, entry);
                if (!StoryActionsPaused)
                    CheckResult(frame.Timing);
            }
            if (!IsEnded && !StoryActionsPaused && item is not null)
            {
                if (batch is not null)
                {
                    // 同一批次可以多次购买同一选项。事件序号随动作帧保存，续跑时不变。
                    var key = $"mission-event:{item.Id}:{frame.EventNumber}";
                    EffectRuntime.Enqueue(batch, RuleTiming.MissionEvent, key,
                        new(Seat: StoryVisibility.SeatOf(item.Audience) ?? interactionSeat ?? batch.Seat,
                            Values: EffectRuntime.Fields(("mission.id", state.MissionId),
                                ("mission.eventId", item.Id), ("mission.eventAudience", item.Audience),
                                ("mission.interactingFigure", interactingFigureId))),
                        parentTiming: frame.Timing == StoryBatch.SignalTiming ? storySignal?.ParentTiming : frame.Timing);
                }
                if (frame.OfferChoice && item.Choice is { } choice)
                    OfferStoryChoice(item, choice, frame.Timing);
                if (frame.FollowUpChoiceId is { } parentId)
                {
                    var parent = script.Events.Single(candidate => candidate.Id == parentId);
                    OfferStoryChoice(parent, parent.Choice!, frame.Timing, extra: true);
                }
            }
        }
        finally
        {
            placementFrames.RemoveAt(placementFrames.Count - 1);
            if (placementFrames.Count == 0)
                waitingForInsertedActions = false;
        }
    }

    public CampaignResolution Resolve(string resultId) => Resolve(script.Results.Single(result => result.Id == resultId));

    private IEnumerable<Reward> EligibleRewards(Reward[]? rewards) =>
        (rewards ?? []).Where(reward => reward.When is null || Matches(reward.When, timing: null));

    private CampaignResolution Resolve(StoryResultDef result) =>
        CampaignResolution.Build(ActiveCampaign(), board, result, EligibleRewards,
            state.UsesRewardChoices, batch?.SavedAgendaEffectCount ?? room.Board.AgendaEffects.Count);

    internal long PendingScriptInfluence()
    {
        // 任务结束钩子早于奖励预览。只算本关已满足条件的剧本奖励，效果奖励由调用方另计。
        if (state.ResultId is not { } id)
            return 0;
        var campaign = ActiveCampaign();
        var flow = campaign.Story!;
        var result = script.Results.Single(item => item.Id == id);
        var route = CampaignResolution.ActiveStep(flow)?.ByResult?.GetValueOrDefault(id);
        return CampaignResolution.ScriptRewards(campaign, script, result, route, EligibleRewards)
            .Select(item => item.Reward)
            .Where(reward => reward is { Seat: "p1", Kind: "value", Resource: "influence" })
            .Sum(reward => (long)(reward.Amount ?? 0) * CampaignRewards.Scale(reward, flow.Heroes.Length, board).Multiplier);
    }

    public Campaign ActiveCampaign() => activeCampaign?.Value ?? throw new OperationError("找不到任务存档");

    internal Campaign? TryActiveCampaign() => activeCampaign?.Value;

    private StoryLog EndMission(StoryResultDef result, bool manual = false)
    {
        state.ResultId = result.Id;
        state.UsesRewardChoices = batch is not null && !manual;
        state.StatusStartPending = false;
        board.PreparingStatusDeployment = false;
        state.PendingRoundEndGroups = null;
        state.AdvanceAfterRoundEnd = false;
        state.DeploymentWindowOpen = false;
        state.DeploymentWindow = null;
        state.QueuedDeploymentWindows = null;
        // 先固定结果，让队列跳过普通钩子。预填要等任务清理完成后计算。
        if (batch is null)
            state.Resolution = Resolve(result);
        else
            EffectRuntime.Enqueue(batch, RuleTiming.MissionEnd, $"mission-end:{state.MissionId}",
                new(Values: EffectRuntime.Fields(("mission.id", state.MissionId), ("mission.resultId", result.Id),
                    ("mission.winner", result.Winner))));
        var winner = result.Winner is null ? "共同结局" : $"{room.Seats[result.Winner].Label}获胜";
        return new("mission.end", $"任务结束，{winner}");
    }
}

using System.Text.Json;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal sealed partial class RuleBatchContext
{
    private readonly RuleHooks hooks;
    private readonly RuleBatch batch;

    public RuleBatchContext(RoomState room, BoardState board, string seat, StoryEngine? story, RuleHooks hooks,
        RuleBatch batch, long? seq = null, bool preview = false)
    {
        Room = room;
        Board = board;
        SavedAgendaEffectCount = room.Board.AgendaEffects.Count;
        Seat = seat;
        Story = story;
        Sequence = seq ?? room.Seq;
        IsPreview = preview;
        this.hooks = hooks;
        this.batch = batch;
        // 旧存档只保留了整批记录，不能反推出上次玩家回答的位置。
        batch.HookCountStart ??= batch.Scheduled.Count;
        if (story is not null)
        {
            batch.StoryStartSeq ??= story.Sequence;
            story.BindBatch(this);
        }
    }
    // 只用来拦住互相触发的死循环。回合末几个单位各走几格，“进入一格”的效果正常就会触发二十多次。
    internal const int MaxPerEffectAndTiming = 64;
    internal int SavedAgendaEffectCount { get; }
    internal bool ActivationInterrupted { get; set; }
    private const int MaxHooksPerBatch = 256;
    private readonly List<StoryLog> logs = [];
    private readonly HashSet<string> recordedTokenRemovals = [];
    private bool draining;

    internal RegionMovement? RegionMovement
    {
        get => batch.RegionMovement;
        set => batch.RegionMovement = value;
    }

    internal int OpeningDeploymentBalance
    {
        get => batch.OpeningDeploymentBalance;
        set => batch.OpeningDeploymentBalance = value;
    }

    internal RuleBatch PendingRules => batch;
    internal List<EffectOutput> EffectOutputs => batch.EffectOutputs;
    internal List<EffectMark> SharedAttackMarks => batch.SharedAttackMarks ??= [];
    internal List<PendingGroupAttachment> PendingGroupAttachments => batch.PendingGroupAttachments;
    internal Dictionary<string, int> TransferredAttachmentCosts => batch.TransferredAttachmentCosts;
    internal Dictionary<string, long> DefeatPointReductions => batch.DefeatPointReductions;
    internal HashSet<string> HalfVictoryPointGroups => batch.HalfVictoryPointGroups;
    internal HashSet<string> DoubleVictoryPointGroups => batch.DoubleVictoryPointGroups;
    internal HashSet<string> PendingDefeats => batch.PendingDefeats;
    internal Dictionary<string, InstanceMarkerView[]> DefeatedMarkers => batch.DefeatedMarkers;
    internal HashSet<string> ScoredGroups => batch.ScoredGroups;
    internal Dictionary<string, int> DefeatSteps => batch.DefeatSteps;
    internal int DamageStep => batch.DamageStep;
    private int? areaDamageStep;

    internal void RunDamageStep(int? sharedStep, Action execute)
    {
        // 只给本次操作共用步号。响应和后续爆炸继续使用递增序号。
        var previous = areaDamageStep;
        areaDamageStep = sharedStep;
        batch.DamageStep++;
        try { execute(); }
        finally { areaDamageStep = previous; }
    }

    internal void RecordLethalDamage(string id) => batch.DefeatSteps[id] = areaDamageStep ?? batch.DamageStep;
    internal void RequestScoreCheck() => batch.ScorePending = true;

    internal void SettleScore()
    {
        if (Room.Mode != "skirmish" || !Board.SkirmishSetupCompleted || Board.SkirmishResult is not null)
            return;
        var before = Room.BatchStart(batch.Id) ?? Room.Board;
        SkirmishScoring.Update(this, before);
        batch.ScorePending = false;
    }

    internal bool HasInterruptedAttack => batch.SuspendedAttacks is { Length: > 0 };

    // 插入攻击有独立的掷骰编号。限次按仍在等待的最外层攻击计算。
    private string AttackChainRoot(string attackId) =>
        batch.SuspendedAttacks?.Select(frame => frame.RootAttackId ?? frame.OuterAttack?.Id)
            .FirstOrDefault(id => id is not null) ?? attackId;

    internal bool UsedInAttackChain(string attackId, string effectId) =>
        batch.AttackChainUses?.Contains(new(AttackChainRoot(attackId), effectId)) == true;

    internal void RecordAttackChainUse(string attackId, string effectId) =>
        (batch.AttackChainUses ??= []).Add(new(AttackChainRoot(attackId), effectId));

    internal void InterruptWithAttack(TurnView attacker, EffectContinuation effect, string? storeAs)
    {
        // 攻击后窗口已经清空 Board.Attack，仍要保存所属攻击连锁。
        var sourceAttackId = effect.Window.AttackId ?? Board.Attack?.Id;
        var outer = CurrentTurn();
        RecordTurn(outer?.FigureId == attacker.FigureId ? "additional" : "insert", outer, attacker);
        // 内层攻击及其后置窗口先跑完。外层队列和效果进度随待选一起存档。
        batch.SuspendedAttacks = [.. batch.SuspendedAttacks ?? [],
            new(Board.Attack, Seat, batch.Queue.ToArray(), [.. batch.PendingDefeats],
                new(JsonSerializer.SerializeToElement(effect, Storage.Database.Json), storeAs),
                sourceAttackId is null ? null : AttackChainRoot(sourceAttackId)) { Actor = attacker }];
        batch.Queue = [];
        Seat = attacker.Seat;
    }

    internal void RecordInterruptedAttackResult(Dictionary<string, JsonElement> result, string? audience)
    {
        if (batch.SuspendedAttacks is { Length: > 0 } stack)
        {
            var frame = stack[^1];
            batch.SuspendedAttacks = [.. stack[..^1], frame with
                { Continuation = frame.Continuation with { Result = result, ResultAudience = audience } }];
        }
    }

    // 外层击败队列也在等子攻击。内层只等待自己排入的击败。
    internal bool ShouldWaitForDefeat(string id) => batch.PendingDefeats.Contains(id)
        && (batch.SuspendedAttacks is not { Length: > 0 } stack || !stack[^1].OuterPendingDefeats.Contains(id));

    internal void RemoveAttackHooks(string attackId) => batch.Queue.RemoveAll(hook =>
        hook.Trigger.Key == attackId || EffectRuntime.Text(EffectRuntime.Field(hook.Trigger.Data, "attackId")) == attackId);

    internal bool IsRollInProgress(string id) => Board.Attack?.Id == id || HasRollContinuation(batch.Queue, id)
        || batch.SuspendedAttacks?.Any(frame => frame.OuterAttack?.Id == id || HasRollContinuation(frame.Queue, id)) == true;

    private static bool HasRollContinuation(IEnumerable<QueuedRuleHook> queue, string id) =>
        queue.Any(hook => hook.Trigger.Key == id && hook.EffectId is
            EffectExecution.RollContinuationId or EffectExecution.TestBeforeRollContinuationId
            or EffectExecution.TestRollContinuationId or EffectExecution.TestResolveContinuationId);

    public long Sequence { get; }
    internal long StoryStartSeq => batch.StoryStartSeq ?? Sequence;
    internal CheckPreviewRun? PreviewCheck { get; set; }
    internal PreviewRun? PreviewAttack { get; set; }
    internal bool IsPreview { get; }
    // 只在部署试算中记录费用窗口的最终报价，不进存档。
    internal long? PreviewDeploymentCost { get; set; }
    public bool IsPaused => batch.Choice is not null;
    internal bool IsDraining => draining;
    internal bool RoundEndPending
    {
        get => batch.RoundEndPending;
        set => batch.RoundEndPending = value;
    }

    internal PendingGroupActivation? PendingRoundStartGroupActivation
    {
        get => batch.PendingRoundStartGroupActivation;
        set => batch.PendingRoundStartGroupActivation = value;
    }

    public RoomState Room { get; private set; }
    public BoardState Board { get; }
    public string Seat { get; private set; }
    // 规则参考手册第 9、14 页。任务的裁决方与提交操作的座位可以不同。
    internal string MissionChooser => Room.Mode == "skirmish" ? Board.Initiative : "p1";

    // 抽到任务的同一批次里还会触发新任务的效果，来源要跟着换。
    internal void SelectScenario(string id)
    {
        Board.SkirmishScenarioId = id;
        Room = Room with { ScenarioId = id };
    }

    public StoryEngine? Story { get; }
    public IReadOnlyList<StoryLog> Logs => logs;
    internal HashSet<string> SettlementRewardRemovals { get; } = new(StringComparer.Ordinal);

    public bool DeferStatusDeployment(StatusDeploymentOrder order)
    {
        if (batch.Queue.Count == 0)
            return false;
        batch.PendingDeployment = order;
        return true;
    }

    public void InsertAction(InsertedAction action, bool next = false)
    {
        if (batch.InsertedActions.Count >= MaxHooksPerBatch)
            throw new OperationError("插入行动次数超过上限");
        batch.InsertedActions.Insert(next ? 0 : batch.InsertedActions.Count, action);
    }

    // 移动前就排好的行动和后续效果都等整段移动结束，只有本格新引出的响应可以插队。
    internal FollowingWork? SuspendFollowingWork()
    {
        if (batch.InsertedActions.Count == 0 && batch.AfterInsertedActions is null)
            return null;
        var work = new FollowingWork([.. batch.InsertedActions], batch.AfterInsertedActions?.ToArray());
        batch.InsertedActions.Clear();
        batch.AfterInsertedActions = null;
        return work;
    }

    internal void RestoreFollowingWork(FollowingWork? work)
    {
        if (work is null)
            return;
        batch.InsertedActions.AddRange(work.Actions);
        if (work.Effects is not null)
            (batch.AfterInsertedActions ??= []).AddRange(work.Effects);
    }

    internal bool HasPendingInsertedActions => batch.InsertedActions.Count > 0 || batch.InsertedAttack;

    internal void DeferAfterInsertedActions(string handler, JsonElement data)
    {
        var waiting = batch.AfterInsertedActions ??= [];
        if (waiting.Count >= MaxHooksPerBatch)
            throw new OperationError("插入行动续跑次数超过上限");
        waiting.Add(new(handler, new(handler, handler, data, Seat), Continuation: true));
    }

    public void DeferAfterAction(string triggerKey, JsonElement data, bool insertedAttack = false)
    {
        batch.DeferredAfterAction = new(RuleTiming.AfterAction, triggerKey, data);
        batch.InsertedAttack = insertedAttack;
    }

    internal void CancelInsertedAttack()
    {
        if (batch.InsertedAttack)
        {
            batch.DeferredAfterAction = null;
            batch.InsertedAttack = false;
        }
    }

    public void MarkTokenRemovalRecorded(string tokenId) => recordedTokenRemovals.Add(tokenId);

    // 领取等操作已经记录了明确原因，通用差异检查不能再记为普通移除。
    public BoardState BeforeUnrecordedChanges(BoardState previous) => recordedTokenRemovals.Count == 0
        ? previous
        : previous with { Tokens = previous.Tokens.Where(token => !recordedTokenRemovals.Contains(token.Id)).ToList() };

    public bool Enqueue(string timing, string triggerKey, JsonElement? data = null, string? continuation = null,
        string? parentTiming = null)
    {
        var trigger = new RuleTrigger(timing, triggerKey, data?.Clone(), Seat, parentTiming);
        var start = AppendedHookIndex;
        var next = EnqueueHooks(trigger, start);
        if (next == start)
            return false;
        if (continuation is not null)
            batch.Queue.Insert(next, new(continuation, trigger, Continuation: true));
        return true;
    }

    internal bool HasExtraAttackHooks => hooks.HasExtraAttackHooks;

    internal bool HasHooks(RuleTrigger trigger) => hooks.Effects(this, trigger).Any();

    internal void EnqueueNext(string timing, string triggerKey, JsonElement data, string continuation)
    {
        var trigger = new RuleTrigger(timing, triggerKey, data.Clone(), Seat);
        var next = EnqueueHooks(trigger, 0);
        batch.Queue.Insert(next, new(continuation, trigger, Continuation: true));
    }

    internal bool EnqueueResponseNext(string timing, string key, JsonElement data, string? continuation)
    {
        var trigger = new RuleTrigger(timing, key, data, Seat);
        var next = EnqueueHooks(trigger, 0);
        if (next == 0)
            return false;
        if (continuation is not null)
            batch.Queue.Insert(next, new(continuation, trigger, Continuation: true));
        return true;
    }

    internal void EnqueueMovementStep(string key, EffectWindow window,
        HashSet<(string Timing, string Effect)>? regionPush)
    {
        var data = JsonSerializer.SerializeToElement(window, Storage.Database.Json);
        EnqueueHooks(new(RuleTiming.FigureLeaveSpace, key + ":leave", data, Seat), AppendedHookIndex, regionPush: regionPush);
        EnqueueHooks(new(RuleTiming.FigureEnterSpace, key + ":enter", data, Seat), AppendedHookIndex, regionPush: regionPush);
    }

    internal void EnqueueMovementEnd(EffectWindow end, EffectWindow passing)
    {
        // 原进出格已结算。只补从经过变成终点后才满足条件的效果。
        var data = JsonSerializer.SerializeToElement(end, Storage.Database.Json);
        foreach (var timing in new[] { RuleTiming.FigureLeaveSpace, RuleTiming.FigureEnterSpace })
        {
            var trigger = new RuleTrigger(timing, $"movement:end:{RoomState.NewId()}", data, Seat);
            var added = EffectRuntime.Discover(this, trigger)
                .Where(source => source.Definition.Conditions is { } conditions
                    && new EffectExecution(this, new(source, trigger, end)).Matches(conditions)
                    && !new EffectExecution(this, new(source, trigger, passing)).Matches(conditions))
                .Select(source => source.Id).ToHashSet();
            if (added.Count > 0)
                EnqueueHooks(trigger, AppendedHookIndex, onlyEffects: added);
        }
    }

    internal void ApplyAccuracyRequirements(RuleTrigger trigger)
    {
        // 先执行无代价、无需选择的距离限制。沿用原触发键，完整窗口不会重复执行。
        foreach (var effect in EffectRuntime.Discover(this, trigger).Where(e => e.Definition is
            { Mode: "triggered", Cost: null, Choices: null or [], Fallback: not "manual",
              Operations: [{ Type: "requireAttackAccuracy" }] }).DistinctBy(e => e.Id))
        {
            Schedule(trigger, effect.Id);
            EffectRuntime.Run(this, new(effect.Id, trigger));
        }
    }

    internal void StartOpeningGroups(RuleTrigger start)
    {
        // 只提前结算影响选组资格的效果。沿用开场触发键，正式开场时整批去重。
        foreach (var effect in EffectRuntime.Discover(this, start).Where(item =>
            item.Definition.Operations.Any(op => op.Type == "setOpenDeploymentEligibility")).DistinctBy(item => item.Id))
        {
            Schedule(start, effect.Id);
            batch.Queue.Add(new(effect.Id, start, OrderBy: effect.Definition.OrderBy));
        }
        batch.Queue.Add(new(StoryEngine.OpenGroupsKind, start, Continuation: true));
    }

    private void Schedule(RuleTrigger trigger, string effectId, bool samePushPath = false)
    {
        // 清场的路线在进队前已确定。每格仍独立去重、结算，同一路线同一效果和时点只占一次防循环额度。
        var recent = batch.Scheduled.Skip(batch.HookCountStart.GetValueOrDefault()).Where(item => !item.SamePushPath);
        if (!samePushPath && (recent.Count() >= MaxHooksPerBatch ||
            recent.Count(item => item.EffectId == effectId && item.Timing == trigger.Timing) >= MaxPerEffectAndTiming))
            throw new OperationError("规则效果触发次数超过上限");

        batch.Scheduled.Add(new(trigger.Timing, effectId, trigger.Key, samePushPath));
    }

    private int EnqueueHooks(RuleTrigger trigger, int next, RuleHookScope? filter = null,
        HashSet<(string Timing, string Effect)>? regionPush = null, HashSet<string>? onlyEffects = null)
    {
        var missionNext = trigger.ParentTiming is null ? next : HookInsertionIndex(trigger.ParentTiming);
        foreach (var (effectId, scope, orderBy) in hooks.Effects(this, trigger))
        {
            if (filter is not null && scope != filter || onlyEffects is not null && !onlyEffects.Contains(effectId))
                continue;
            if (batch.Scheduled.Any(item => item.EffectId == effectId && item.Timing == trigger.Timing && item.TriggerKey == trigger.Key))
                continue;
            Schedule(trigger, effectId, regionPush?.Add((trigger.Timing, effectId)) == false);
            if (trigger.ParentTiming is not null && scope == RuleHookScope.Mission)
            {
                batch.Queue.Insert(missionNext++, new(effectId, trigger, OrderBy: orderBy));
                next++;
            }
            else
                batch.Queue.Insert(next++, new(effectId, trigger with { ParentTiming = null }, OrderBy: orderBy));
        }
        return next;
    }

    internal void EnqueueContinuationNext(string handler, JsonElement? data) =>
        batch.Queue.Insert(0, new(handler, new(handler, handler, data, Seat), Continuation: true));

    internal int AppendedHookIndex
    {
        get
        {
            // 响应可能引出其他响应。全部结算后再继续伤害或弃掉打出的指令牌。
            // 规则参考手册第 9 页。轮末任务连锁（含击败和续步）先于剩下的轮末能力。
            var continuation = batch.Queue.FindIndex(hook =>
                // 花电引出的部署、部署响应再引出的选择，都要在本项收尾前结清，否则会提前公开下一笔。
                hook.EffectId is BoardActions.AfterSurgeSpend or BoardActions.AfterSurgeResolve
                || Board.Story?.AdvanceAfterRoundEnd == true && hook.Trigger.Timing == RuleTiming.RoundEnd && !hook.Continuation
                || hook.Continuation &&
                hook.EffectId is EffectRuntime.DamageContinuationId or CommandPlay.Discard or CommandPlay.Next
                    or SkirmishHazards.Damage or SkirmishHazards.Reposition);
            return continuation >= 0 ? continuation : batch.Queue.Count;
        }
    }

    internal bool HasExitInterrupt(int start) =>
        batch.Queue.Skip(start).Any(h => h.Continuation && h.EffectId == FigureConditionHooks.ResumePath);

    internal void ContinueAfterAppendedHooks(int start, string handler, JsonElement data)
    {
        var count = PrioritizeAppendedHooks(start);
        batch.Queue.Insert(count, new(handler, new(handler, handler, data, Seat), Continuation: true));
    }

    internal int PrioritizeAppendedHooks(int start)
    {
        // 当前操作的响应先于原时点剩下的效果及攻击收尾。
        var appended = batch.Queue.GetRange(start, AppendedHookIndex - start);
        batch.Queue.RemoveRange(start, appended.Count);
        batch.Queue.InsertRange(0, appended);
        return appended.Count;
    }

    private int HookInsertionIndex(string? parentTiming)
    {
        var end = AppendedHookIndex;
        if (parentTiming is null)
            return end;

        // 本时点的剧情效果按入队顺序执行，再处理该时点其余效果。
        // 伤害续跑是上限，当前响应要在续跑前结算。
        var next = batch.Queue.FindIndex(0, end, hook => hook.Trigger.Timing == parentTiming);
        return next < 0 ? end : next;
    }

    internal void EnqueueContinuation(string handler, JsonElement data, string? parentTiming = null) =>
        batch.Queue.Insert(HookInsertionIndex(parentTiming),
            new(handler, new(handler, handler, data, Seat), Continuation: true));

    public void Ask(string seat, string kind, string prompt, ChoiceOptionView[] options,
        string handlerId, JsonElement? data = null, PlacementChoiceView? placement = null, string? resumeSeat = null,
        string? rollId = null, string? movingTokenId = null, ChoiceSource? source = null, string? figureId = null,
        bool hideOptionCount = false, string? purpose = null, OpenGroupSelection? openGroups = null, bool deploymentCell = false,
        CombinedChoiceView? combined = null)
    {
        if (batch.Choice is not null)
            throw new OperationError("当前批次已有待选");
        if (seat is not ("p1" or "p2") || options.Length == 0 ||
            options.Select(option => option.Id).Distinct(StringComparer.Ordinal).Count() != options.Length)
            throw new OperationError("规则待选的座位或选项无效");
        ActivationInterrupted = true;
        hooks.ChoiceHandler(handlerId);
        if (placement is not null)
            prompt = $"{prompt}（{placement.FigureLabel}，第 {placement.Index}/{placement.Total} 枚）";
        batch.Choice = new(IsPreview ? "preview" : RoomState.NewId(), seat, kind, prompt, [.. options], handlerId, data?.Clone())
            {
            Combined = combined,
            OpenGroups = openGroups,
            DeploymentCell = deploymentCell,
            Purpose = purpose,
            HideOptionCount = hideOptionCount,
            Placement = placement,
            MovingTokenId = movingTokenId,
            FigureId = figureId,
            ResumeSeat = resumeSeat ?? (HasInterruptedAttack ? Seat : null),
            RollId = rollId ?? Board.Attack?.Id,
            Source = source
        };
    }

    internal MovementView? OperationMovement { get; private set; }
    internal int? OperationOrder { get; private set; }

    internal void RecordMovement(MovementView movement, int? order = null)
    {
        OperationMovement = movement;
        OperationOrder = order ?? NextOrder();
    }

    // 用支付当时的点数。后续响应或自动结束激活会改变余额。
    internal string? MovementSummary { get; set; }
    internal ReportPrompt? Prompt { get; set; }
    internal string? ActivationProgress { get; set; }

    // 部署可以直接返回操作文本，也可以在选完落点后单列明细。只关联本次返回的文本实例。
    private (string Text, string Summary)? placement;

    internal void ReportPlacement(string text, string summary) => placement = (text, summary);

    internal string? PlacementSummary(string text) =>
        placement is { } paid && ReferenceEquals(paid.Text, text) ? paid.Summary : null;

    public void Log(string type, string text, string? audience = null, MovementView? movement = null,
        string? kind = null, string? rollId = null, LogChange[]? changes = null, int? order = null,
        string? summary = null, int? resultOrder = null)
    {
        if (kind == "attack.result" && summary is not null && batch.SuspendedAttacks is { Length: > 0 } stack
            && stack[^1].Continuation.Effect.TryGetProperty("resultOrder", out var key) && key.ValueKind == JsonValueKind.Number)
            resultOrder = key.GetInt32();
        var entry = new StoryLog(type, text, audience, movement, kind, rollId, changes, order, summary ?? PlacementSummary(text), resultOrder);
        if (type == "figure.move")
            entry = DescribeMovement(entry);
        // 房间入口会合并两种日志。剧本房间统一使用一份列表，保留实际执行顺序。
        if (Story is { } story)
            story.RecordLog(entry);
        else
            logs.Add(CaptureLog(entry));
    }

    internal void ResumeAs(string? seat) => Seat = seat ?? Seat;

    public void Resolve(string optionId, string? targetId = null)
    {
        var choice = batch.Choice!;
        batch.Choice = null;
        // 玩家回答打断了自动连锁。只重置防循环计数，去重仍查整批。
        batch.HookCountStart = batch.Scheduled.Count;
        // 另一方只代为作出响应，后续规则仍按原行动方执行。
        Seat = choice.ResumeSeat ?? Seat;
        var previous = Story?.CaptureHookState();
        if (targetId is null)
            hooks.ChoiceHandler(choice.HandlerId)(this, optionId, choice.Data);
        else if (choice.HandlerId == InsertedAction.HandlerId
            && choice.Options.Any(o => o.Id == optionId && o.TargetIds is not null))
            InsertedAction.Resolve(this, optionId, choice.Data, targetId);
        else
            throw new OperationError("这个选项不能指定目标");
        SyncCarriedTokens();
        if (previous is not null && Story!.AfterHook(BeforeUnrecordedChanges(previous), timing: null, canRunEvents: batch.Choice is null))
            batch.Choice = null;
    }

    private void SyncCarriedTokens()
    {
        BoardActions.FollowObjectiveTokens(Board);
        SkirmishCarry.RefreshHealth(this);
        SkirmishTrackers.SyncControl(this);
    }

    // 伤害响应可以暂停、再引出新的击败。每次取下一项前，先结清本次伤害和击败替代。
    private void PrioritizeDefeat()
    {
        if (batch.PendingDefeats.Count == 0)
            return;
        var queue = batch.Queue;
        var end = queue.FindIndex(h => h.Continuation && h.EffectId == FigureDamage.DefeatContinuation);
        if (end < 0 || queue[end].DefeatPrioritized)
            return;
        // 只在首次取队时提前。后续插在它前面的移动、伤害及续跑都属于正在结算的响应。
        queue[end] = queue[end] with { DefeatPrioritized = true };
        var start = end;
        while (start > 0 && queue[start - 1].Trigger.Timing is
            RuleTiming.FigureBeforeDefeat or RuleTiming.FigureBeforeWound or RuleTiming.FigureDamageSuffered)
            start--;
        if (start == 0)
            return;
        var responses = queue.GetRange(start, end - start + 1);
        queue.RemoveRange(start, responses.Count);
        queue.InsertRange(0, responses);
    }

    private bool WinnerDecided()
    {
        // 击败前的插入攻击已结清，外层受伤者还没离场。先判这次攻击是否已结束对局。
        if (batch.ScorePending && Board.Attack is null && batch.Queue.Count == 0
            && batch.SuspendedAttacks is { Length: > 0 } stack && stack[^1].OuterPendingDefeats.Length > 0)
        {
            SettleScore();
            return Board.SkirmishResult is not null;
        }
        // 一次操作内可多次暂停。先处理掉落、击败分替代和攻击收尾，再让下一项读分数。
        if (!batch.ScorePending || Board.Attack is not null || HasInterruptedAttack
            || batch.Queue.Any(h => h.Continuation && h.EffectId == CommandPlay.Discard)
            || batch.PendingDefeats.Count != 0 || HasPendingInsertedActions || batch.AfterInsertedActions is { Count: > 0 })
            return false;
        var index = batch.Queue.FindIndex(h => h.Trigger.Timing == RuleTiming.FigureDefeated);
        if (index >= 0)
        {
            if (index > 0)
            {
                var count = batch.Queue.Skip(index).TakeWhile(h => h.Trigger.Timing == RuleTiming.FigureDefeated).Count();
                var responses = batch.Queue.GetRange(index, count);
                batch.Queue.RemoveRange(index, count);
                batch.Queue.InsertRange(0, responses);
            }
            return false;
        }
        SettleScore();
        return Board.SkirmishResult is not null;
    }

    public void Drain()
    {
        if (draining)
            return;
        draining = true;
        try
        {
            BoardActions.ReleaseActivationWaits(Board);
            SyncCarriedTokens();
            // 先处理操作本身造成的结果，包括操作同时提出的普通待选。
            if (Story?.CheckState(canRunEvents: batch.Choice is null) == true)
                batch.Choice = null;
            do
            {
                while (batch.Choice is null)
                {
                    PrioritizeDefeat();
                    if (WinnerDecided())
                        return;
                    if (batch.Queue.Count == 0)
                        break;
                    var hook = batch.Queue[0];
                    // 已经开始的基础操作仍须完成，任务结局只跳过普通效果。
                    if (!hook.Continuation && Story?.AllowsHook(hook.Trigger.Timing) == false)
                    {
                        batch.Queue.RemoveAt(0);
                        // 结局已确定。把此前已排队的击败记账补入任务结算。
                        if (hook.Trigger.Timing == RuleTiming.FigureDefeated
                            && hook.EffectId.StartsWith(EffectRuntime.IdPrefix, StringComparison.Ordinal))
                            EffectRuntime.Run(this, hook, onlyRecordDefeat: true);
                        continue;
                    }

                    // 剧本可以在队列续跑时换轮，进入新轮前先清掉旧轮修正。
                    if (hook.Trigger.Timing == RuleTiming.RoundStart)
                        EffectRuntime.Expire(Room, Board);
                    if (hook.OrderBy is not null ? AskEffectOrder(hook) : AskCommandOffers())
                        break;
                    batch.Queue.RemoveAt(0);
                    var previous = Story?.CaptureHookState();
                    hooks.Run(this, hook);
                    if (PreviewAttack?.Result is not null || PreviewCheck?.Finished == true)
                        return;
                    BoardActions.ReleaseActivationWaits(Board);
                    SyncCarriedTokens();
                    if (previous is not null && Story!.AfterHook(BeforeUnrecordedChanges(previous), hook.Trigger.Timing, canRunEvents: batch.Choice is null))
                        batch.Choice = null;
                }
            }
            while (batch.Choice is null && (BoardActions.CompleteAttack(this) || ResumeInterruptedAttack()
                || ContinueMovement() || CompleteStatusDeployment() || ContinueInsertedActions()
                || ContinueAfterInsertedActions() || CompleteGeneralAction() || StartMission()
                || ContinueRoundStartActivation() || Story?.AfterRules() == true || EnqueueAfterAction() || ContinueRoundWindow()));
            Board.TrimRollHistory(this);
        }
        finally
        {
            draining = false;
        }
    }

    private bool ResumeInterruptedAttack()
    {
        if (batch.SuspendedAttacks is not { Length: > 0 } stack || Board.Attack is not null && Story?.IsEnded != true)
            return false;
        var frame = stack[^1];
        batch.SuspendedAttacks = stack.Length == 1 ? null : stack[..^1];
        batch.Queue = [.. frame.Queue];
        ReturnTurn(frame.Actor is { } attackTurn ? attackTurn with { ActionsLeft = 0 } : null);
        Seat = frame.OuterSeat;
        Board.Attack = Story?.IsEnded == true && frame.OuterAttack?.Completion is null ? null : frame.OuterAttack;
        if (Story?.IsEnded != true)
        {
            if (Board.Attack is { Completion: null, Position: not null } attack
                && !batch.Queue.Any(hook => hook.EffectId == BoardActions.RevalidateAttackContinuation
                    && hook.Trigger.Key == attack.Id))
                batch.Queue.Insert(0, new(BoardActions.RevalidateAttackContinuation,
                    new(BoardActions.RevalidateAttackContinuation, attack.Id, null), Continuation: true));
            batch.Queue.Insert(0, new(EffectRuntime.AttackContinuationId,
                new(EffectRuntime.AttackContinuationId, EffectRuntime.AttackContinuationId,
                    JsonSerializer.SerializeToElement(frame.Continuation, Storage.Database.Json), Seat), Continuation: true));
        }
        return true;
    }

    internal bool StartOpeningReservations()
    {
        var start = batch.PendingMissionStart!;
        var queued = false;
        foreach (var effect in EffectRuntime.Discover(this, start).Where(item =>
            item.Definition is { Mode: "script", Source.Kind: "scenario" or "mission", Operations.Length: > 0 }
            && item.Definition.Operations.All(op => op.Type is "selectOpenDeploymentGroups"
                or "reserveDeploymentGroups" or "reserveDeploymentBatches")).DistinctBy(item => item.Id))
        {
            Schedule(start, effect.Id);
            batch.Queue.Add(new(effect.Id, start, OrderBy: effect.Definition.OrderBy));
            queued = true;
        }
        if (queued)
            batch.Queue.Add(new(StoryEngine.OpeningMarkers, start, Continuation: true));
        return queued;
    }

    internal string[] DeployingHeroes()
    {
        // 规则参考手册第 18 页。只提前确定谁要摆位，开场效果仍在原窗口执行。
        var start = batch.PendingMissionStart!;
        var story = Board.Story!;
        var window = EffectRuntime.ReadWindow(this, start);
        var returns = EffectRuntime.Discover(this, start).SelectMany(source =>
            new EffectExecution(this, new(source, start, window)).OpeningReturns(story));
        return [.. story.HeroGroups.Except(returns)];
    }

    internal void DeferMissionStart()
    {
        var start = batch.PendingMissionStart!;
        // 部署后换批次也要记得已处理的开场效果，否则会再选一次组。
        Board.Story!.StartAfterHeroPlacement = new(start,
            [.. batch.Scheduled.Where(h => h.Timing == start.Timing && h.TriggerKey == start.Key)], DeployingHeroes());
        batch.PendingMissionStart = null;
    }

    private bool StartMission()
    {
        if (Board.Story is { StartAfterHeroPlacement: { } pending } opening)
        {
            if (opening.DeploymentWindowOpen)
                return false;
            opening.StartAfterHeroPlacement = null;
            batch.PendingMissionStart = pending.Start;
            batch.Scheduled.AddRange(pending.Scheduled.Except(batch.Scheduled).ToArray());
            Story!.BeginOpeningHeroes(this, pending.DeployingHeroes);
            return true;
        }

        if (batch.PendingMissionStart is not { } start)
            return false;

        if (start.Timing == RuleTiming.MissionOpenDeployment)
        {
            batch.PendingMissionStart = null;
            Enqueue(start.Timing, start.Key, start.Data);
            return true;
        }

        if (!batch.OpeningAllyOffered && Story?.IsEnded == false)
        {
            batch.OpeningAllyOffered = true;
            if (OpeningAllies.Offer(this, Story.TryActiveCampaign()))
                return true;
        }

        if (Story?.IsEnded == false && OpeningAllies.OfferExtra(this, Story.TryActiveCampaign(), batch.OfferedAllyRewards))
            return true;

        // 开场效果和它们的待选都跑完后，再询问额外开放组。
        batch.PendingMissionStart = start with { Timing = RuleTiming.MissionOpenDeployment, Key = start.Key + ":open-deployment" };
        Enqueue(start.Timing, start.Key, start.Data);
        return true;
    }

    private bool CompleteStatusDeployment()
    {
        if (batch.PendingDeployment is not { } order)
            return false;

        batch.PendingDeployment = null;
        if (Story?.IsEnded == true)
            return false;

        var previous = Story?.CaptureHookState();
        BoardActions.FinishStatusDeployment(this, order);
        if (previous is not null)
            Story!.AfterHook(previous, timing: null, canRunEvents: true);
        return true;
    }

    internal void BeginGeneralAction(FigureView figure, InsertedAction order)
    {
        // 特殊行动可能排入自己的攻击或后续效果。先结清它们，再恢复外层队列。
        var previous = order.OpenAction(Board, figure);
        var actor = TurnView.Of(Board.Activation, Board.ActionState, order.PublicSource);
        previous = previous with { Acting = actor };
        Board.ActionState = Board.ActionState with { SuspendedActivation = previous };
        RecordTurn(order.ActionKind == "additional" ? "additional" : "insert",
            TurnView.Of(previous.Activation, previous.ActionState), actor);
        batch.GeneralAction = new(previous, batch.GeneralAction,
            [.. batch.InsertedActions], batch.AfterInsertedActions?.ToArray(), batch.Movement);
        batch.Movement = null;
        batch.InsertedActions.Clear();
        batch.AfterInsertedActions = null;
    }

    private bool CompleteGeneralAction()
    {
        if (Board.Attack is not null || batch.GeneralAction is not { } action)
            return false;
        if (EnqueueAfterAction())
            return true;

        // 恢复会覆盖内层余额。旧档缺接手记录时不补交还。
        var ending = action.PreviousActivation.Acting is { } actor
            ? TurnView.Of(Board.Activation, Board.ActionState, actor.SourceLabel) : null;
        InsertedAction.RestoreAction(Board, action.PreviousActivation, Story?.IsEnded == true);
        ReturnTurn(ending);
        batch.GeneralAction = action.Parent;
        batch.Movement = action.OuterMovement;
        batch.InsertedActions.AddRange(action.FollowingActions);
        batch.AfterInsertedActions = action.FollowingEffects?.ToList();
        EffectRuntime.Expire(Room, Board);
        return true;
    }

    private bool ContinueInsertedActions()
    {
        if (Board.Attack is not null)
            return false;
        FinishInsertedTurn();
        if (Story?.IsEnded == true)
        {
            batch.InsertedActions.Clear();
            return false;
        }

        // 跑完上一行动的后置钩子，再发下一个插入行动或恢复轮次。
        if ((batch.InsertedAttack || batch.InsertedActions.Count > 0) && EnqueueAfterAction())
            return true;
        if (batch.InsertedActions.Count == 0)
            return false;

        var action = batch.InsertedActions[0];
        batch.InsertedActions.RemoveAt(0);
        action.Offer(this);
        return true;
    }

    private bool ContinueRoundStartActivation()
    {
        if (Board.RoundStartActivation is not { } continuation || Board.Story?.DeploymentWindowOpen == true)
            return false;

        // 等组末钩子和插入行动跑完后恢复来源效果。任务提前结束时也要结清来源。
        var status = Story?.IsEnded == true ? "missionEnded" : continuation.Stage switch
        {
            RoundStartActivationStage.Completed => "completed",
            RoundStartActivationStage.Skipped => "skipped",
            RoundStartActivationStage.Active when Board.Activation is null && Board.ActionState.SuspendedActivation is null => "skipped",
            _ => null
        };
        if (status is null)
            return false;
        if (EnqueueAfterAction())
            return true;

        Board.RoundStartActivation = null;
        EffectExecution.StoreGroupActivationResult(continuation.Effect, continuation.StoreAs, continuation.GroupId, status);
        EnqueueContinuationNext(EffectExecution.RoundStartActivationContinuationId,
            JsonSerializer.SerializeToElement(continuation.Effect, Storage.Database.Json));
        return true;
    }

    private bool ContinueAfterInsertedActions()
    {
        if (Board.Attack is not null || batch.AfterInsertedActions is not { Count: > 0 } waiting)
            return false;
        if (EnqueueAfterAction())
            return true;

        // 每次续跑后重新检查队列，后续步骤也可以排入新的插入行动。
        batch.Queue.Add(waiting[0]);
        waiting.RemoveAt(0);
        if (waiting.Count == 0)
            batch.AfterInsertedActions = null;
        return true;
    }

    private bool EnqueueAfterAction()
    {
        // 攻击状态在结算完成时清空。攻击和互动的后置钩子及待选都结束后，再跑行动后钩子。
        if (Board.Attack is not null || batch.DeferredAfterAction is not { } action)
            return false;
        batch.DeferredAfterAction = null;
        batch.InsertedAttack = false;
        Enqueue(action.Timing, action.Key, action.Data);
        return true;
    }
}

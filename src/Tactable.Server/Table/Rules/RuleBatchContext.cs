using System.Text.Json;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal sealed class RuleBatchContext
{
    private readonly RuleHooks hooks;
    private readonly RuleBatch batch;

    public RuleBatchContext(RoomState room, BoardState board, string seat, StoryEngine? story, RuleHooks hooks,
        RuleBatch batch, long? seq = null, bool preview = false)
    {
        Room = room;
        Board = board;
        Seat = seat;
        Story = story;
        Sequence = seq ?? room.Seq;
        IsPreview = preview;
        this.hooks = hooks;
        this.batch = batch;
        story?.BindBatch(this);
    }
    internal const int MaxPerEffectAndTiming = 16;
    private const int MaxHooksPerBatch = 256;
    private readonly List<StoryLog> logs = [];
    private readonly HashSet<string> recordedTokenRemovals = [];

    internal RegionMovement? RegionMovement
    {
        get => batch.RegionMovement;
        set => batch.RegionMovement = value;
    }

    internal List<EffectOutput> EffectOutputs => batch.EffectOutputs;
    internal HashSet<string> PendingDefeats => batch.PendingDefeats;

    public long Sequence { get; }
    internal bool IsPreview { get; }
    public bool IsPaused => batch.Choice is not null;
    internal bool RoundEndPending
    {
        get => batch.RoundEndPending;
        set => batch.RoundEndPending = value;
    }

    public RoomState Room { get; }
    public BoardState Board { get; }
    public string Seat { get; private set; }
    public StoryEngine? Story { get; }
    public IReadOnlyList<StoryLog> Logs => logs;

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

    public void DeferAfterAction(string triggerKey, JsonElement data, bool insertedAttack = false)
    {
        batch.DeferredAfterAction = new(RuleTiming.AfterAction, triggerKey, data);
        batch.InsertedAttack = insertedAttack;
    }

    public void MarkTokenRemovalRecorded(string tokenId) => recordedTokenRemovals.Add(tokenId);

    // 领取等操作已经记录了明确原因，通用差异检查不能再记为普通移除。
    public BoardState BeforeUnrecordedChanges(BoardState previous) => recordedTokenRemovals.Count == 0
        ? previous
        : previous with { Tokens = previous.Tokens.Where(token => !recordedTokenRemovals.Contains(token.Id)).ToList() };

    public bool Enqueue(string timing, string triggerKey, JsonElement? data = null, string? continuation = null)
    {
        var trigger = new RuleTrigger(timing, triggerKey, data?.Clone(), Seat);
        var queuedBefore = batch.Queue.Count;
        foreach (var effectId in hooks.Effects(this, trigger))
        {
            if (batch.Scheduled.Any(item => item.EffectId == effectId && item.Timing == timing && item.TriggerKey == triggerKey))
                continue;
            if (batch.Scheduled.Count >= MaxHooksPerBatch ||
                batch.Scheduled.Count(item => item.EffectId == effectId && item.Timing == timing) >= MaxPerEffectAndTiming)
                throw new OperationError("规则效果触发次数超过上限");

            batch.Scheduled.Add(new(timing, effectId, triggerKey));
            batch.Queue.Add(new(effectId, trigger));
        }

        if (batch.Queue.Count == queuedBefore)
            return false;
        if (continuation is not null)
            batch.Queue.Add(new(continuation, trigger, Continuation: true));
        return true;
    }

    internal void EnqueueContinuation(string handler, JsonElement data) =>
        batch.Queue.Add(new(handler, new(handler, handler, data, Seat), Continuation: true));

    public void Ask(string seat, string kind, string prompt, ChoiceOptionView[] options,
        string handlerId, JsonElement? data = null, PlacementChoiceView? placement = null, string? resumeSeat = null)
    {
        if (batch.Choice is not null)
            throw new OperationError("当前批次已有待选");
        if (seat is not ("p1" or "p2") || options.Length == 0 ||
            options.Select(option => option.Id).Distinct(StringComparer.Ordinal).Count() != options.Length)
            throw new OperationError("规则待选的座位或选项无效");
        hooks.ChoiceHandler(handlerId);
        if (placement is not null)
            prompt = $"{prompt}（{placement.FigureLabel}，第 {placement.Index}/{placement.Total} 枚）";
        batch.Choice = new(RoomState.NewId(), seat, kind, prompt, [.. options], handlerId, data?.Clone())
            { Placement = placement, ResumeSeat = resumeSeat };
    }

    public void Log(string type, string text, string? audience = null)
    {
        var entry = new StoryLog(type, text, audience);
        // 房间入口会合并两种日志。剧本房间统一使用一份列表，保留实际执行顺序。
        if (Story is { } story)
            story.RecordLog(entry);
        else
            logs.Add(entry);
    }

    public void Resolve(string optionId)
    {
        var choice = batch.Choice!;
        batch.Choice = null;
        // 另一方只代为作出响应，后续规则仍按原行动方执行。
        Seat = choice.ResumeSeat ?? Seat;
        var previous = Story?.CaptureHookState();
        hooks.ChoiceHandler(choice.HandlerId)(this, optionId, choice.Data);
        BoardActions.FollowObjectiveTokens(Board);
        if (previous is not null && Story!.AfterHook(BeforeUnrecordedChanges(previous), timing: null, canRunEvents: batch.Choice is null))
            batch.Choice = null;
    }

    public void Drain()
    {
        BoardActions.FollowObjectiveTokens(Board);
        // 先处理操作本身造成的结果，包括操作同时提出的普通待选。
        if (Story?.CheckState(canRunEvents: batch.Choice is null) == true)
            batch.Choice = null;
        do
        {
            while (batch.Choice is null && batch.Queue.Count > 0)
            {
                var hook = batch.Queue[0];
                batch.Queue.RemoveAt(0);
                // 已经开始的基础操作仍须完成，任务结局只跳过普通效果。
                if (!hook.Continuation && Story?.AllowsHook(hook.Trigger.Timing) == false)
                    continue;

                // 剧本可以在队列续跑时换轮，进入新轮前先清掉旧轮修正。
                if (hook.Trigger.Timing == RuleTiming.RoundStart)
                    EffectRuntime.Expire(Room, Board);
                var previous = Story?.CaptureHookState();
                hooks.Run(this, hook);
                BoardActions.FollowObjectiveTokens(Board);
                if (previous is not null && Story!.AfterHook(BeforeUnrecordedChanges(previous), hook.Trigger.Timing, canRunEvents: batch.Choice is null))
                    batch.Choice = null;
            }
        } while (batch.Choice is null && (BoardActions.CompleteAttack(this) || CompleteStatusDeployment() || ContinueInsertedActions()
            || StartMission() || Story?.AfterRules() == true || EnqueueAfterAction()));
    }

    private bool StartMission()
    {
        if (batch.PendingMissionStart is not { } start)
            return false;

        // 布置时的附属牌及其待选已经结算，这时才找开场效果的来源。
        batch.PendingMissionStart = null;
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

    private bool ContinueInsertedActions()
    {
        if (Board.Attack is not null || Story?.IsEnded == true)
            return false;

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

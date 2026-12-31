using System.Text.Json;
using System.Text.Json.Serialization;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal enum RuleHookScope { Mission, P1, P2, AfterSides }

internal sealed record RuleTrigger(string Timing, string Key, JsonElement? Data, string? Seat = null,
    string? ParentTiming = null);
internal sealed record QueuedRuleHook(string EffectId, RuleTrigger Trigger, bool Continuation = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? OrderBy = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    bool DefeatPrioritized = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    bool Chosen = false);

internal sealed class RuleHooks
{
    private sealed record Subscription(RuleHookScope Scope, int Order, string EffectId,
        Action<RuleBatchContext, RuleTrigger> Run);

    private readonly Dictionary<string, List<Subscription>> subscriptions = [];
    private readonly Dictionary<string, Action<RuleBatchContext, string, JsonElement?>> choices = [];

    private readonly Dictionary<string, Action<RuleBatchContext, RuleTrigger>> continuations = [];

    // 攻击主管线各有一个续跑钩子。额外处理器能观察花费或改变攻防结果，不能替玩家跳过。
    internal bool HasExtraAttackHooks =>
        subscriptions.GetValueOrDefault(RuleTiming.AttackSurgeSpend)?.Count > 1
        || subscriptions.GetValueOrDefault(RuleTiming.AttackSurgeResolve)?.Count > 1
        || subscriptions.GetValueOrDefault(RuleTiming.DefenseResolve)?.Count > 1
        || subscriptions.GetValueOrDefault(RuleTiming.AttackResolve)?.Count > 1
        || subscriptions.GetValueOrDefault(RuleTiming.AttackDamage)?.Count > 1
        || subscriptions.ContainsKey(RuleTiming.AttackSurgeAfter)
        || subscriptions.ContainsKey(RuleTiming.AttackAfter);

    public RuleHooks()
    {
        RegisterChoice(EffectRuntime.ChoiceHandlerId, EffectRuntime.Resume);
        RuleBatchContext.RegisterEffectOrder(this);
        RuleBatchContext.RegisterRoundOrder(this);
        RuleBatchContext.RegisterCommandOffers(this);
        RegisterContinuation(FigureConditionHooks.ResumePath, FigureConditionHooks.ResumeInterruptedPath);
        RegisterContinuation(EffectRuntime.AttackContinuationId, EffectRuntime.ResumeAfterAttack);
        RegisterContinuation(EffectRuntime.RerollContinuationId, EffectRuntime.ResumeAfterHooks);
        RegisterContinuation(EffectRuntime.MovementContinuationId, EffectRuntime.ResumeAfterHooks);
        RegisterContinuation(EffectRuntime.AbilityContinuationId, EffectRuntime.ResumeAfterHooks);
        RegisterContinuation(EffectRuntime.DamageContinuationId, EffectRuntime.ResumeAfterHooks);
        RegisterContinuation(EffectExecution.RoundStartActivationContinuationId, EffectRuntime.ResumeAfterHooks);
        RegisterContinuation(EffectExecution.InsertedActionsContinuationId, EffectRuntime.ResumeAfterHooks);
        RegisterContinuation(BoardActions.GuardObject, BoardActions.BeginObjectGuard);
        RegisterContinuation(EffectExecution.RollContinuationId, EffectExecution.FinishRoll);
        RegisterContinuation(EffectExecution.TestRollContinuationId, EffectExecution.ContinueTestRoll);
        RegisterContinuation(EffectExecution.TestBeforeRollContinuationId, EffectExecution.ContinueTestBeforeRoll);
        RegisterContinuation(EffectExecution.TestResolveContinuationId, EffectExecution.FinishTest);
        RegisterChoice("movement.resume", (rules, option, _) => rules.ResumeMovementAt(option));
        RegisterChoice("movement.placePath", FigureConditionHooks.PlaceInterruptedPath);
        RegisterChoice("movement.place", (rules, option, _) => rules.PlaceInterruptedMover(option));
        RegisterChoice(InsertedAction.HandlerId, InsertedAction.Resolve);
        CommandPlay.Register(this);
        BoardActions.RegisterStatusPlacement(this);
        RegisterChoice(Stories.StoryEngine.ExtraActivationChoice,
            (context, groupId, _) => context.Story!.AdvanceRound(groupId));
        RegisterContinuation(Stories.StoryEngine.OpenGroupsKind, (rules, _) => rules.Story!.OfferOpeningGroups(rules));
        RegisterChoice(Stories.StoryEngine.OpenGroupsKind, (rules, _, _) => rules.Story!.BeginBeforeHeroes(rules));
        RegisterContinuation(Stories.StoryEngine.OpeningMarkers, (rules, _) => rules.Story!.BeginOpeningMarkers(rules));
        Stories.OpeningAllies.Register(this);
        Stories.OpeningHeroPlacement.Register(this);
        SkirmishOpening.Register(this);
        SkirmishGroupDeployment.Register(this);
        RegisterContinuation(EffectExecution.CommandDrawContinuation, EffectRuntime.ResumeAfterHooks);
        RegisterContinuation(SkirmishCommandCards.AfterDraw, SkirmishCommandCards.FinishDraw);
        SkirmishAttachments.Register(this);
        SkirmishHazards.Register(this);
        SkirmishStrain.Register(this);
        continuations.Add(ModePreset.StatusContinuation, ModePreset.ContinueStatus);
        continuations.Add(ModePreset.AllyThreatContinuation, ModePreset.AfterRegularThreat);
        continuations.Add(ModePreset.StatusReadyContinuation, ModePreset.ReadyAfterStatusThreat);
        continuations.Add(CampaignSupply.FinishDraw, CampaignSupply.FinishDirectDraw);
        continuations.Add(ResourceIncrease.Continuation, ResourceIncrease.Complete);
        continuations.Add(EffectExecution.ResourceContinuation, EffectExecution.ContinueAfterResource);
        continuations.Add(FigureDamage.DefeatContinuation, FigureDamage.CompleteDefeat);
        continuations.Add(ActionEngine.CompleteFigureActivation, ActionEngine.FinishFigureActivation);
        continuations.Add(GroupAttachments.ReturnContinuation, GroupAttachments.ReturnAfterDefeat);
        continuations.Add(BoardActions.DamageDropContinuation, BoardActions.ResolveDamageDrop);
    }

    // 在服务启动时注册。效果和续跑 ID 会写入快照，重启时用同一 ID 找到处理器。
    public void Register(string timing, RuleHookScope scope, int order, string effectId,
        Action<RuleBatchContext, RuleTrigger> run)
    {
        if (!RuleTiming.IsKnown(timing))
            throw new ArgumentException("未知规则时点", nameof(timing));
        if (!subscriptions.TryGetValue(timing, out var items))
            subscriptions.Add(timing, items = []);
        if (items.Any(item => item.EffectId == effectId))
            throw new ArgumentException("同一时点的效果 ID 重复", nameof(effectId));
        items.Add(new(scope, order, effectId, run));
    }

    internal void RegisterContinuation(string id, Action<RuleBatchContext, RuleTrigger> run) =>
        continuations.Add(id, run);

    public void RegisterChoice(string handlerId, Action<RuleBatchContext, string, JsonElement?> resolve) =>
        choices.Add(handlerId, resolve);

    public IEnumerable<(string EffectId, RuleHookScope Scope, string? OrderBy)> Effects(RuleBatchContext context, RuleTrigger trigger)
    {
        var registered = (subscriptions.GetValueOrDefault(trigger.Timing) ?? [])
            .Select(item => (item.Scope, item.Order, item.EffectId, OrderBy: (string?)null));
        var attackWindow = trigger.Timing.StartsWith("attack.", StringComparison.Ordinal)
            || trigger.Timing == RuleTiming.DefenseResolve;
        var testWindow = trigger.Timing is RuleTiming.TestBeforeRoll or RuleTiming.TestRoll or RuleTiming.TestResolve;
        var diceWindow = trigger.Timing == RuleTiming.DiceRoll;
        // 攻击按攻击方优先，检定和掷骰沿用掷骰方。遭遇战其余时点跟随本轮先手。
        var p2First = context.Room.Mode == "skirmish" && context.Board.Initiative == "p2";
        if (attackWindow || testWindow || diceWindow)
        {
            var window = EffectRuntime.ReadWindow(context, trigger);
            // 强化窗口的座位是付款方。响应次序仍从本次攻击的攻击方开始。
            var attackingSeat = attackWindow ? EffectRuntime.Text(window.Values?.GetValueOrDefault("attack.seat") ?? default) : null;
            p2First = (attackingSeat ?? window.Seat) == "p2";
        }
        // 规则参考手册第 9 页。攻击中的双方重掷响应仍由攻击方优先。
        if (trigger.Timing == RuleTiming.DiceReroll && context.Board.Attack is { } attack
            && EffectRuntime.ReadWindow(context, trigger).AttackId == attack.Id)
            p2First = attack.Seat == "p2";
        var activationStart = trigger.Timing == RuleTiming.ActivationStart;
        if (testWindow && EffectExecution.IsEffectTest(trigger))
            registered = registered.Where(item => !BoardActions.IsInteractionTestHook(item.EffectId));
        return registered.Concat(EffectRuntime.Discover(context, trigger)
                .Concat(attackWindow || testWindow || diceWindow || RuleTiming.IsInteractionResponse(trigger.Timing)
                    || RuleTiming.IsResourceResponse(trigger.Timing) || trigger.Timing == RuleTiming.ConditionApplied
                    ? EffectRuntime.Discover(context, trigger, offerActivated: true)
                    .Where(effect => effect.Definition.Mode == "activated"
                        && effect.Definition.Cost?.Type != "surge"
                        && !EffectRuntime.OffersOnDeclaration(effect.Definition, trigger.Timing)) : [])
                .Concat(activationStart ? EffectRuntime.Discover(context, trigger, offerActivationChoices: true)
                    .Where(effect => effect.Definition.Mode == "activated") : [])
                .DistinctBy(item => item.Id)
                .Select(item => (item.Scope, item.Order, EffectId: item.Id, item.Definition.OrderBy)))
            .OrderBy(item => Priority(item.Scope, p2First))
            .ThenBy(item => item.Order)
            .ThenBy(item => item.EffectId, StringComparer.Ordinal).Select(item => (item.EffectId, item.Scope, item.OrderBy));
    }

    internal static RuleHookScope Priority(RuleHookScope scope, bool p2First) => p2First ? scope switch
    {
        RuleHookScope.P1 => RuleHookScope.P2,
        RuleHookScope.P2 => RuleHookScope.P1,
        _ => scope
    } : scope;

    public void Run(RuleBatchContext context, QueuedRuleHook hook)
    {
        if (hook.Continuation)
        {
            continuations[hook.EffectId](context, hook.Trigger);
            return;
        }
        if (hook.EffectId.StartsWith(EffectRuntime.IdPrefix, StringComparison.Ordinal))
        {
            EffectRuntime.Run(context, hook);
            return;
        }

        var subscription = subscriptions.GetValueOrDefault(hook.Trigger.Timing)
            ?.Find(item => item.EffectId == hook.EffectId) ?? throw new OperationError("找不到待执行的规则效果");
        subscription.Run(context, hook.Trigger);
    }

    public Action<RuleBatchContext, string, JsonElement?> ChoiceHandler(string handlerId) =>
        choices.GetValueOrDefault(handlerId) ?? throw new OperationError("找不到待选的规则处理器");
}

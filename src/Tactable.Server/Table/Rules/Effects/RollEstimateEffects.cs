using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules.Effects;

internal static partial class EffectRuntime
{
    // 只根据包的公开定义决定能否给上限，不能因为某席手里恰好有一张牌而改变提示。
    internal static bool CanBoundSurges(PackageDef package) =>
        !Before.Any(timing => EffectsAt(package, timing).Any(item => item.Effect.Operations.Any(op =>
            op.Type is not ("modifyRoll" or "pierce" or "reducePierce" or "lockAttackResults" or "convertRoll"
                or "rerollDie" or "choose" or "recordAttackFlag" or "markOnce")
            || op.Arguments?.ContainsKey("onSuccess") == true)))
        && !Later.Any(timing => EffectsAt(package, timing).Any(item => item.Effect.Operations.Any(op =>
            op.Type is not ("recover" or "addBlast" or "addCleave" or "applyCondition" or "recordAttackFlag"))));

    private static readonly string[] Before = [RuleTiming.AttackRoll, RuleTiming.AttackBeforeModifiers, RuleTiming.AttackBeforeSurges];
    private static readonly string[] Later = [RuleTiming.AttackSurgeSpend, RuleTiming.AttackSurgeResolve,
        RuleTiming.AttackSurgeAfter, RuleTiming.AttackResolve, RuleTiming.DefenseResolve, RuleTiming.AttackDamage];

    // 每个窗口只查一次实例。只估计已确定的数值，不调用宣告前预览对可选响应的筛选。
    internal static void EstimateEffects(RuleBatchContext rules, RuleBatch pending, string viewer, RuleTrigger trigger)
    {
        var scheduled = pending.Scheduled.Any(k => k.TriggerKey == trigger.Key && k.Timing == trigger.Timing);
        var hooks = pending.Queue.Where(h => h.Trigger.Key == trigger.Key && h.Trigger.Timing == trigger.Timing
            && !h.Continuation && h.EffectId.StartsWith(IdPrefix, StringComparison.Ordinal)).ToArray();
        if (scheduled && hooks.Length == 0)
            return;
        if (scheduled)
            trigger = hooks[0].Trigger;
        var sources = Discover(rules, trigger).Where(s => s.Definition is
            { Mode: not "activated", Cost: null, Fallback: not "manual", Source: { CommandResponse: null, SecretAgenda: false } }
            && (s.Seat == viewer || s.PublicRollValue(rules.Board))).DistinctBy(s => s.Id);
        // 已经入队的只跑剩余部分，未来窗口按掷骰方优先，和正式队列一致。
        var ordered = scheduled
            ? hooks.Join(sources, h => h.EffectId, s => s.Id, (h, s) => (Hook: h, Source: s))
            : sources.OrderBy(s => RuleHooks.Priority(s.Scope, trigger.Seat == "p2"))
                .ThenBy(s => s.Order).ThenBy(s => s.Id, StringComparer.Ordinal)
                .Select(s => (Hook: new QueuedRuleHook(s.Id, trigger), Source: s));
        foreach (var (hook, source) in ordered)
            if (Prepare(rules, hook, source: source) is { Awaiting: null } state)
                new EffectExecution(rules, state).EstimateModifiers();
    }
}

internal sealed partial class EffectExecution
{
    // 只读取确定执行的数值操作。不能试跑完整效果，后续可能会提问、掷骰、摸牌或花费次数。
    internal void EstimateModifiers()
    {
        while (state.Steps.Count > 0)
        {
            var type = Step.Operation.Type;
            if (type is "if" or "markOnce" or "forEachTarget" or "modifyRoll" or "pierce" or "reducePierce"
                or "lockAttackResults" or "convertRoll" or "requireAttackAccuracy" or "forceAttackMiss"
                || type == "readMarker" && Read<TargetSpec>("target") is { Kind: "attacker" })
            {
                if (!AttackResultChangeBlocked(type))
                    Operations[type](this);
            }
            else if (type is not ("addSurge" or "modifySurgeUses" or "addBlast" or "addCleave")
                && !(type == "exhaust" && ArgText("card") == "self"))
                return;
            CompleteStep();
        }
    }
}

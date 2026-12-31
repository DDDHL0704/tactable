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

    // 已入队的窗口只看尚未执行的部分。未来窗口按实战的响应次序查找来源。
    internal static void EstimateEffects(RuleBatchContext rules, RuleBatch pending, RuleTrigger trigger)
    {
        var hooks = pending.Scheduled.Any(k => k.TriggerKey == trigger.Key && k.Timing == trigger.Timing)
            ? pending.Queue.Where(h => h.Trigger.Key == trigger.Key && h.Trigger.Timing == trigger.Timing && !h.Continuation)
            : ProjectedHooks.Effects(rules, trigger).Select(e => new QueuedRuleHook(e.EffectId, trigger));
        foreach (var hook in hooks)
        {
            if (!hook.EffectId.StartsWith(IdPrefix, StringComparison.Ordinal) || Prepare(rules, hook) is not { } state)
                continue;
            var def = state.Source.Definition;
            if (state.Awaiting is not null || def.Mode == "activated" || def.Cost is not null
                || def.Source.CommandResponse is not null || def.Source.SecretAgenda || def.Fallback == "manual")
                continue;
            new EffectExecution(rules, state).EstimateModifiers();
        }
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

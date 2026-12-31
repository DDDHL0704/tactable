using System.Runtime.CompilerServices;
using System.Text.Json;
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

    // 命中和净伤害相同，后置效果仍可能读到不同的原始图标数或余额。
    // 按定义检查嵌套分支，不能通过手牌中恰好有没有这项来决定问不问。
    private static readonly ConditionalWeakTable<EffectDef, ResultDependency> ResultRefs = new();

    private sealed record ResultDependency(bool ReadsTotal);

    internal static bool MayChangeSurgeResult(RuleBatchContext rules, bool dodged, bool hasPierce, bool previewOrder = false)
    {
        var board = rules.Board;
        var room = rules.Room;
        var attacker = board.Figures.Find(f => f.Id == board.Attack!.AttackerId);
        var provider = attacker is null ? null : BoardActions.CompanionSurgeProvider(board, attacker);
        foreach (var timing in Later.Append(RuleTiming.AttackAfter))
        foreach (var (effect, _) in EffectsAt(room.Package, timing))
        {
            // 排单时已逐项检查所购能力。未购买的电能力不会响应本次付款。
            if (previewOrder && (effect.Cost?.Type == "surge"
                || effect.Source.SecretAgenda && board.Story is null
                || effect.Source.CommandResponse is not null && room.Mode != "skirmish"))
                continue;
            if (previewOrder && timing is RuleTiming.AttackResolve or RuleTiming.DefenseResolve
                && effect is { Mode: not "activated", Cost: null, Choices: null or [],
                    Source: { CommandResponse: null, SecretAgenda: false } }
                && effect.Operations.All(op => op.Type is "modifyRoll" or "pierce" or "reducePierce"
                    or "requireAttackAccuracy" or "forceAttackMiss"))
                continue; // 这些确定修正已由骰卡预计处理。
            if (previewOrder && timing == RuleTiming.AttackDamage)
            {
                // 伤害替代和付费响应可能改变实伤，即使效果没有读取余电。
                if (effect.Cost is null && effect.Choices is not { Length: > 0 }
                    && effect.Operations.All(op => op.Type is "recover" or "applyCondition"))
                    continue;
            }
            else if (timing is RuleTiming.AttackDamage or RuleTiming.AttackAfter)
            {
                if (!ResultRefs.GetValue(effect, static e => new(ReadsTotal(JsonSerializer.SerializeToElement(
                    new { e.Conditions, e.Operations, e.Choices, e.Target })))).ReadsTotal)
                    continue;
            }
            else if (timing is RuleTiming.AttackResolve or RuleTiming.DefenseResolve)
            {
                // 主目标实伤不变时，单纯追加顺劈不改变判断。大防御下增减穿透也不能变成命中。
                if (effect.Operations.All(op => op.Type is "addCleave" or "addBlast"
                    || dodged && op.Type is "pierce" or "requireAttackAccuracy"
                    || (dodged || !hasPierce) && op.Type is "reducePierce" or "finishAgenda" or "suppressAttackKeyword"))
                    continue;
            }

            // 只用公开来源排除本局不可能出现的能力。暗牌、手牌响应和未知来源一律按可能生效处理。
            var source = effect.Source;
            if (source.Kind switch
            {
                "scenario" => source.Ref == room.ScenarioId,
                "mission" => source.Ref == (board.Story?.MissionId ?? room.MissionId),
                // 待命区不参与攻击。花电的单位来源限攻击者和提供能力的同伴。
                "unit" when effect.Cost?.Type == "surge" => attacker?.UnitDefId == source.Ref || provider?.UnitDefId == source.Ref,
                "unit" => board.Figures.Any(f => InPlay(f) && f.UnitDefId == source.Ref),
                "condition" => board.Figures.Any(f => InPlay(f) && f.Conditions.Contains(source.Ref)),
                "card" => source.SecretAgenda || source.CommandResponse is not null || source.GroupAttachment == "available"
                    || board.Zones.Any(z => z.Kind == "play" && (z.Visibility != "all"
                        || z.Cards.Any(c => c.SecretOwner is null && (!c.FaceUp || c.DefId == source.Ref)))),
                _ => true
            })
                return true;
        }
        return false;

        static bool ReadsTotal(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.Object => value.EnumerateObject().Any(p => ReadsTotal(p.Value)),
            JsonValueKind.Array => value.EnumerateArray().Any(ReadsTotal),
            JsonValueKind.String => value.GetString() is "attack.damage" or "attack.accuracy"
                or "attack.netSurge" or "attack.surgeCost",
            _ => false
        };
    }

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

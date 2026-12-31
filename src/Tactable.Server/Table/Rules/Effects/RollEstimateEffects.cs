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

    private sealed record ResultDependency(bool ReadsTotal, bool Spending, bool Blast, bool DamagedFigures,
        bool ChangesBoard);

    private static ResultDependency Dependencies(EffectDef effect) => ResultRefs.GetValue(effect, static e =>
    {
        var fields = new HashSet<string>();
        var operations = new HashSet<string>();
        Collect(JsonSerializer.SerializeToElement(new { e.Conditions, e.Operations, e.Choices, e.Target }));
        var spending = fields.Contains("attack.netSurge") || fields.Contains("attack.surgeCost");
        return new(spending || fields.Contains("attack.damage") || fields.Contains("attack.accuracy"), spending,
            fields.Contains("attack.blast") || operations.Contains("reduceBlast"), fields.Contains("attack.damagedFigures"),
            operations.Overlaps(["move", "insertAction", "extraAttack", "damage", "strain", "deploy"])
                || e.Cost is { Damage: not null } or { Strain: not null });

        void Collect(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Object)
                foreach (var property in value.EnumerateObject())
                {
                    // 区分实际操作和同名字段值，例如把伤害转成疲劳的替代并不提前扣疲劳。
                    if (property.Name is "Type" or "type" && Text(property.Value) is { } type)
                        operations.Add(type);
                    Collect(property.Value);
                }
            else if (value.ValueKind == JsonValueKind.Array)
                foreach (var item in value.EnumerateArray())
                    Collect(item);
            else if (value.ValueKind == JsonValueKind.String)
                fields.Add(value.GetString()!);
        }
    });

    internal static bool MayChangeSurgeResult(RuleBatchContext rules, bool dodged, bool hasPierce)
    {
        var board = rules.Board;
        var room = rules.Room;
        var attacker = board.Figures.Find(f => f.Id == board.Attack!.AttackerId);
        var provider = attacker is null ? null : BoardActions.CompanionSurgeProvider(board, attacker);
        foreach (var timing in Later.Append(RuleTiming.AttackAfter))
        foreach (var (effect, _) in EffectsAt(room.Package, timing))
        {
            if (timing is RuleTiming.AttackDamage or RuleTiming.AttackAfter)
            {
                if (!Dependencies(effect).ReadsTotal)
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
    }

    // 只按公开定义和本席可见的来源排除不可能的响应。不能查对方实际持有哪些暗牌。
    private static bool MayRespond(RuleBatchContext rules, string timing, Func<EffectDef, bool>? relevant = null) =>
        EffectsAt(rules.Room.Package, timing).Any(item =>
        {
            var def = item.Effect;
            if (relevant is not null && !relevant(def))
                return false;
            var source = def.Source;
            return source.Kind switch
            {
                "unit" => rules.Board.Figures.Any(f => InPlay(f) && f.UnitDefId == source.Ref),
                "condition" => rules.Board.Figures.Any(f => InPlay(f) && f.Conditions.Contains(source.Ref)),
                "scenario" => source.Ref == rules.Room.ScenarioId,
                "mission" => source.Ref == (rules.Board.Story?.MissionId ?? rules.Room.MissionId),
                "card" => PrivateResponse(def) || source.CommandThisRound || source.ActivationGrant || source.RoundGrant
                    || rules.Board.Zones.Any(z => z.Kind == "play" && z.Cards.Any(c => c.DefId == source.Ref)),
                _ => true
            };
        });

    internal static bool MayRewardSpending(RuleBatchContext rules, bool blast) =>
        Later.Append(RuleTiming.AttackAfter).Any(t => MayRespond(rules, t, e => e.Cost?.Type != "surge"
            && (t is RuleTiming.AttackSurgeSpend or RuleTiming.AttackSurgeResolve or RuleTiming.AttackSurgeAfter
                || Dependencies(e).Spending
                // 先改站位或伤势可能使当前的空目标、满血判断失效。转伤单独按本次攻击检查。
                || t != RuleTiming.AttackAfter && Dependencies(e).ChangesBoard && !(blast && Dependencies(e).Blast))));

    // 后置效果既能读爆炸值，也能按受伤者触发。击败、翻面、掉落等连锁不做推演。
    internal static bool MayRewardBlast(RuleBatchContext rules, bool hitsAllies) =>
        MayRespond(rules, RuleTiming.AttackAfter, e => Dependencies(e).Blast || hitsAllies && Dependencies(e).DamagedFigures)
        || MayRespond(rules, RuleTiming.AttackSurgeAfter, e => Dependencies(e).Blast || hitsAllies && Dependencies(e).DamagedFigures)
        || MayRespond(rules, RuleTiming.AttackDamage, e => PrivateResponse(e) && Dependencies(e).Blast)
        || hitsAllies && (rules.Board.Story is not null || rules.Room.Package.Tokens.Any(t => t.DropOnDamage is not null)
            || MayRespond(rules, RuleTiming.FigureDamageSuffered)
            || MayRespond(rules, RuleTiming.FigureBeforeDefeat) || MayRespond(rules, RuleTiming.FigureBeforeWound)
            || MayRespond(rules, RuleTiming.FigureDefeated));

    internal static bool HasBlastConversion(RuleBatchContext rules) =>
        MayRespond(rules, RuleTiming.AttackDamage, e => Dependencies(e).Blast);

    internal static bool CanConvertBlast(RuleBatchContext rules, EffectWindow window)
    {
        var trigger = new RuleTrigger(RuleTiming.AttackDamage, rules.Board.Attack!.Id,
            JsonSerializer.SerializeToElement(window, Storage.Database.Json), rules.Seat);
        foreach (var source in Discover(rules, trigger, offerActivated: true))
        {
            if (!Dependencies(source.Definition).Blast
                || Prepare(rules, new(source.Id, trigger), source: source) is not { } state)
                continue;
            var execution = new EffectExecution(rules, state);
            if (execution.CanPayPreviewCosts() && execution.CanStart() && execution.HasRequiredCandidate(state))
                return true;
        }
        return false;
    }

    private static bool PrivateResponse(EffectDef e) => e.Source.SecretAgenda || e.Source.CommandResponse is not null
        || e.Source.GroupAttachment == "available";

    // 排单只看能改变本次预计的窗口。攻击结束后的奖励、追击等不再改变本次骰卡。
    internal static string? SurgeResponse(RuleBatchContext rules, EffectWindow window, AttackOutcome outcome,
        bool pierce, bool spending)
    {
        var board = rules.Board;
        var attack = board.Attack!;
        if (attack.SuppressAbilities)
            return null;
        // 查公开响应前就去掉手牌和暗牌。暗响应只按包定义和本次攻击的公开条件判断。
        var visible = board with
        {
            Zones = board.Zones.Select(z => z with
            {
                Cards = z.Cards.Where(c => z.Kind == "play" && c.FaceUp && c.SecretOwner is null
                    && (c.AttachedToGroupId is null || board.Groups.Any(g => g.Id == c.AttachedToGroupId))).ToList()
            }).ToList()
        };
        var preview = new RuleBatchContext(rules.Room with { Board = visible }, visible, attack.Seat, null,
            ProjectedHooks, rules.PendingRules.Copy(), preview: true);
        window.Values!["attack.netDamage"] = JsonSerializer.SerializeToElement(outcome.Damage);
        var data = JsonSerializer.SerializeToElement(window, Storage.Database.Json);
        var hidden = false;
        foreach (var timing in Later)
        {
            if (!spending && timing is RuleTiming.AttackSurgeSpend or RuleTiming.AttackSurgeResolve or RuleTiming.AttackSurgeAfter)
                continue;
            var trigger = new RuleTrigger(timing, attack.Id, data, attack.Seat);
            var candidates = EffectsAt(rules.Room.Package, timing).Select(item => item.Effect)
                .Where(e => e.Cost?.Type != "surge" && e.Operations.Any(Relevant)).ToArray();
            if (candidates.Length == 0)
                continue;
            foreach (var def in candidates.Where(PrivateResponse))
            {
                if (def.Source.SecretAgenda && board.Story is null
                    || def.Source.CommandResponse is not null && rules.Room.Mode != "skirmish")
                    continue;
                var values = ReadWindow(preview, trigger).Values!;
                if (CouldMatch(def.Conditions, values))
                    hidden = true;
            }
            foreach (var source in Discover(preview, trigger, offerActivated: true))
            {
                var def = source.Definition;
                if (PrivateResponse(def) || !candidates.Contains(def) || source.Hidden
                    || source.Seat == attack.Seat && source.Scope != RuleHookScope.Mission)
                    continue;
                if (timing is RuleTiming.AttackResolve or RuleTiming.DefenseResolve
                    && def is { Mode: not "activated", Cost: null, Choices: null or [] }
                    && def.Operations.All(op => op.Type is "modifyRoll" or "pierce" or "reducePierce"
                        or "requireAttackAccuracy" or "forceAttackMiss"))
                    continue; // 已经计入预计。
                if (Prepare(preview, new(source.Id, trigger), source: source) is not { } state)
                    continue;
                var execution = new EffectExecution(preview, state);
                if (execution.CanPayPreviewCosts() && execution.CanStart())
                    return "response";
            }
        }
        return hidden ? "hidden" : null;

        bool Relevant(EffectOp op) => op.Type switch
        {
            "reducePierce" => pierce && outcome.MissReason != AttackMissReason.Dodge,
            "replaceDamage" => outcome.Damage > 0,
            "reduceBlast" => outcome.Blast is not null,
            "addBlast" or "addCleave" or "recover" or "finishAgenda" or "exhaust" or "recordAttackFlag"
                or "markOnce" or "spendMarker" or "changeMarker" or "resource" or "readyCard" => false,
            _ => true
        };

        // 只排除能用公开常量确定为假的条件。涉及牌、费用或未决选择的条件一律保留可能。
        static bool CouldMatch(ConditionExpr? c, Dictionary<string, JsonElement> values) => c switch
        {
            { Type: "all", All: { } all } => all.All(item => CouldMatch(item, values)),
            { Type: "any", Any: { } any } => any.Any(item => CouldMatch(item, values)),
            { Type: "compare", Operator: { } comparison, Ref: "attack.attacker.owner" or "attack.targetKind"
                or "attack.weaponType" or "attack.hit" or "attack.seat" or "attack.netDamage", Value: { } expected }
                when expected.ValueKind is JsonValueKind.String or JsonValueKind.True or JsonValueKind.False or JsonValueKind.Number
                    && values.TryGetValue(c.Ref, out var actual) => EffectExecution.Compare(actual, comparison, expected),
            _ => true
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

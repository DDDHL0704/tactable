using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules;

[Flags]
internal enum ConditionRestriction { None = 0, Attack = 1, VoluntaryLeaveSpace = 2 }
internal enum ConditionRollRole { Attack, Defense, Test }
internal enum ConditionTiming { ActionResolved, ActivationEnded, AttackResolved, TestResolved }

internal sealed record ConditionModifier(ConditionRollRole Role)
{
    public int Surge { get; init; }
    public int Evade { get; init; }
    // 防御角色的精度修正作用于来袭攻击，调用方在汇总攻击结果时应用。
    public int Accuracy { get; init; }
    public string[] AddedDice { get; init; } = [];
}

internal sealed record ConditionTrigger(ConditionTiming Timing)
{
    internal int SufferStrain { get; init; }
    internal bool Remove { get; init; }
    internal bool OwnActivationOnly { get; init; }
    internal bool RequiresRollParticipation { get; init; }
    internal ConditionRollRole? RollRole { get; init; }
}

internal sealed record FigureConditionDefinition(string Id)
{
    internal ConditionRestriction Restrictions { get; init; }
    internal bool SpecialActionDiscard { get; init; }
    internal ConditionModifier[] Modifiers { get; init; } = [];
    internal ConditionTrigger[] Triggers { get; init; } = [];
}

// InstanceId 由服务器每次获得状态时分配并随批次保存，同名状态移除后再获得必须换新编号。
internal sealed record AppliedCondition(string Id, string InstanceId);
internal sealed record ConditionRollSnapshot(ConditionModifier Modifier, string[] ParticipatingInstanceIds);
internal sealed record ConditionEvent(ConditionTiming Timing)
{
    // 所有时点和掷骰角色均从状态持有者的角度传入，行动后事件只发给行动者。
    internal bool IsOwnActivation { get; init; }
    internal ConditionRollSnapshot? Roll { get; init; }
    internal string? SpecialActionDiscardInstanceId { get; init; }
}
internal sealed record ConditionEventResult(
    AppliedCondition[] Conditions, int SufferStrain, string[] RemovedInstanceIds, string? StrainConditionId);

internal static class ConditionEngine
{
    internal const string Stunned = "stunned";
    internal const string Bleeding = "bleeding";
    internal const string Weakened = "weakened";
    internal const string Focused = "focused";
    internal const string Hidden = "hidden";

    // 只归一规则识别，房间快照和状态移除仍然使用内容包里的原始 ID。
    internal static string CanonicalId(PackageDef package, string id)
    {
        if (KnownId(id) is { } known)
            return known;
        var definition = package.Conditions.FirstOrDefault(condition => condition.Id == id);
        return KnownId(definition?.NameZh) ?? KnownId(definition?.Name) ?? id;
    }

    private static string? KnownId(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "stun" or Stunned or "眩晕" => Stunned,
        "bleed" or Bleeding or "流血" => Bleeding,
        "weaken" or Weakened or "虚弱" => Weakened,
        "focus" or Focused or "专注" => Focused,
        Hidden or "隐匿" => Hidden,
        _ => null
    };

    internal static AppliedCondition[] Add(IReadOnlyList<AppliedCondition> conditions, AppliedCondition added) =>
        conditions.Any(condition => condition.Id == added.Id) ? conditions.ToArray() : [.. conditions, added];

    internal static bool CanAttack(
        IReadOnlyList<AppliedCondition> conditions, IReadOnlyDictionary<string, FigureConditionDefinition> definitions) =>
        !conditions.Any(condition => definitions[condition.Id].Restrictions.HasFlag(ConditionRestriction.Attack));

    internal static bool CanLeaveSpace(IReadOnlyList<AppliedCondition> conditions,
        IReadOnlyDictionary<string, FigureConditionDefinition> definitions, bool voluntary) =>
        !voluntary || !conditions.Any(condition =>
            definitions[condition.Id].Restrictions.HasFlag(ConditionRestriction.VoluntaryLeaveSpace));

    // 规则参考手册第 6、12、13 页。
    internal static ConditionRollSnapshot CaptureRoll(IReadOnlyList<AppliedCondition> conditions,
        IReadOnlyDictionary<string, FigureConditionDefinition> definitions, ConditionRollRole role)
    {
        var surge = 0;
        var evade = 0;
        var accuracy = 0;
        var dice = new List<string>();
        var participants = new List<string>();
        foreach (var condition in conditions)
        {
            var modifiers = definitions[condition.Id].Modifiers.Where(modifier => modifier.Role == role).ToArray();
            if (modifiers.Length == 0)
                continue;
            participants.Add(condition.InstanceId);
            foreach (var modifier in modifiers)
            {
                surge = checked(surge + modifier.Surge);
                evade = checked(evade + modifier.Evade);
                accuracy = checked(accuracy + modifier.Accuracy);
                dice.AddRange(modifier.AddedDice);
            }
        }
        return new(new(role) { Surge = surge, Evade = evade, Accuracy = accuracy, AddedDice = dice.ToArray() },
            participants.ToArray());
    }

    // 规则参考手册第 5、6 页。
    internal static ConditionModifier CaptureResultModifiers(IReadOnlyList<AppliedCondition> conditions,
        IReadOnlyDictionary<string, FigureConditionDefinition> definitions, ConditionRollRole role) =>
        CaptureRoll(conditions, definitions, role).Modifier with { AddedDice = [] };

    internal static ConditionEventResult ResolveEvent(IReadOnlyList<AppliedCondition> conditions,
        IReadOnlyDictionary<string, FigureConditionDefinition> definitions, ConditionEvent context)
    {
        ValidateEvent(conditions, definitions, context);
        var remaining = new List<AppliedCondition>();
        var removed = new List<string>();
        var strain = 0;
        string? strainConditionId = null;
        foreach (var condition in conditions)
        {
            if (condition.InstanceId == context.SpecialActionDiscardInstanceId)
            {
                // 先弃置再处理本次行动结束，解除行动不会承受该状态自己的疲劳。
                removed.Add(condition.InstanceId);
                continue;
            }

            var remove = false;
            foreach (var trigger in definitions[condition.Id].Triggers)
            {
                if (trigger.Timing != context.Timing
                    || trigger.OwnActivationOnly && !context.IsOwnActivation
                    || trigger.RollRole is { } role && context.Roll?.Modifier.Role != role
                    || trigger.RequiresRollParticipation
                        && context.Roll?.ParticipatingInstanceIds.Contains(condition.InstanceId) != true)
                    continue;
                // 只认实际触发的状态。多个不同来源合计时不能把整笔归给其中一个。
                if (trigger.SufferStrain > 0)
                {
                    if (strain == 0)
                        strainConditionId = condition.Id;
                    else if (strainConditionId != condition.Id)
                        strainConditionId = null;
                    strain = checked(strain + trigger.SufferStrain);
                }
                remove |= trigger.Remove;
            }
            if (remove)
                removed.Add(condition.InstanceId);
            else
                remaining.Add(condition);
        }
        return new(remaining.ToArray(), strain, removed.ToArray(), strainConditionId);
    }

    private static void ValidateEvent(IReadOnlyList<AppliedCondition> conditions,
        IReadOnlyDictionary<string, FigureConditionDefinition> definitions, ConditionEvent context)
    {
        if (context.Timing is ConditionTiming.AttackResolved or ConditionTiming.TestResolved)
        {
            if (context.Roll is null
                || context.Timing == ConditionTiming.TestResolved && context.Roll.Modifier.Role != ConditionRollRole.Test
                || context.Timing == ConditionTiming.AttackResolved && context.Roll.Modifier.Role == ConditionRollRole.Test)
                throw new ArgumentException("掷骰结算须带对应的掷骰快照", nameof(context));
        }
        if (context.SpecialActionDiscardInstanceId is not { } id)
            return;
        var discarded = conditions.SingleOrDefault(condition => condition.InstanceId == id);
        if (context.Timing != ConditionTiming.ActionResolved || !context.IsOwnActivation
            || discarded is null || !definitions[discarded.Id].SpecialActionDiscard)
            throw new InvalidOperationException("这个状态不能在此时用特殊行动弃置");
    }
}

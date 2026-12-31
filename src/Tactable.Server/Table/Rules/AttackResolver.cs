using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules;

internal sealed record AttackModifiers(
    int Damage = 0, int Surge = 0, int Accuracy = 0, int Block = 0, int Evade = 0, int Pierce = 0,
    int Dodge = 0, int Blast = 0);

internal sealed record SurgeAbility(string Id, int Cost, SurgeEffects Effects, int MaxUses = 1);

internal sealed record SurgeEffects(int Damage = 0, int Pierce = 0, int Accuracy = 0,
    AttackCondition? Condition = null, int RecoverDamage = 0, int RecoverStrain = 0, int Blast = 0, int Cleave = 0);

internal sealed record SurgeTally(int Total, int Evaded, int Spent)
{
    public int Remaining => Total - Evaded - Spent;
}

internal sealed record SurgeOption(SurgeAbility Ability, string? Reason)
{
    public bool CanSelect => Reason is null;
}

internal sealed record SurgeRejection(string AbilityId, string Reason);

internal enum AttackMissReason { Dodge, InsufficientAccuracy, InvalidTarget, ForcedMiss }
internal enum AttackConditionTarget { Defender, Attacker }
internal sealed record AttackCondition(string Id, AttackConditionTarget Target = AttackConditionTarget.Defender);

// 爆炸的目标数未提供时，接线层对目标格的所有合格相邻对象应用伤害。
internal sealed record AttackAreaDamage(int DamagePerTarget, int? TargetCount);

internal sealed record AttackOutcome(AttackMissReason? MissReason, int Accuracy, int Damage,
    IReadOnlyList<AttackCondition> Conditions, int RecoverDamage, int RecoverStrain,
    AttackAreaDamage? Blast, AttackAreaDamage? Cleave)
{
    public bool Hit => MissReason is null;
    public int? RequiredAccuracy { get; init; }
}

// 选择被拒绝时没有可应用的结果，选项仍可用于重新选择。
internal sealed record AttackResolution(AttackOutcome? Outcome, SurgeTally Surges,
    IReadOnlyList<SurgeOption> Options, SurgeRejection? Rejection, string SummaryZh);

internal static class AttackResolver
{
    internal static int NetDamage(int rawDamage, int block, int pierce) =>
        Math.Max(0, Math.Max(0, rawDamage) - Math.Max(0, block - Math.Max(0, pierce)));

    public static AttackResolution Resolve(IReadOnlyList<DieFace> attackFaces, IReadOnlyList<DieFace> defenseFaces,
        AttackModifiers modifiers, IReadOnlyList<SurgeAbility> abilities, IReadOnlyList<string> selectedAbilityIds,
        int distance, bool ranged, int? blastTargetCount = null, SurgeTally? closedSurges = null,
        int additionalCleave = 0, bool suppressCleave = false, bool forcedMiss = false, int minimumAccuracy = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(distance);
        if (blastTargetCount is { } count)
            ArgumentOutOfRangeException.ThrowIfNegative(count, nameof(blastTargetCount));

        // 参考手册第 5 页。先应用数值修正和抗电，再用剩下的电购买能力。
        var totalSurges = Math.Max(0, checked(attackFaces.Sum(face => face.Surge) + modifiers.Surge));
        var evade = Math.Max(0, checked(defenseFaces.Sum(face => face.Evade) + modifiers.Evade));
        var dodge = Math.Max(0, checked(defenseFaces.Sum(face => face.Dodge) + modifiers.Dodge));
        var surges = closedSurges ?? new SurgeTally(totalSurges, Math.Min(totalSurges, evade), 0);
        var byId = abilities.ToDictionary(ability => ability.Id, StringComparer.Ordinal);
        var uses = new Dictionary<string, int>(StringComparer.Ordinal);
        var purchased = new List<SurgeEffects>();
        foreach (var id in selectedAbilityIds)
        {
            if (!byId.TryGetValue(id, out var ability))
                return Reject(id, "没有这项电能力");
            var used = uses.GetValueOrDefault(id);
            if (UnavailableReason(ability, used, surges.Remaining) is { } reason)
                return Reject(id, reason);

            surges = surges with { Spent = surges.Spent + ability.Cost };
            uses[id] = used + 1;
            purchased.Add(ability.Effects);
        }

        var accuracy = checked(attackFaces.Sum(face => face.Accuracy) + modifiers.Accuracy
            + purchased.Sum(effect => effect.Accuracy));
        int? requiredAccuracy = ranged ? Math.Max(distance, minimumAccuracy)
            : minimumAccuracy > 0 ? minimumAccuracy : null;
        AttackMissReason? miss = forcedMiss ? AttackMissReason.ForcedMiss
            : dodge > 0 ? AttackMissReason.Dodge
            : accuracy < requiredAccuracy ? AttackMissReason.InsufficientAccuracy : null;

        // 规则参考手册第 21 页。
        var damage = 0;
        if (miss is null)
        {
            var rawDamage = checked(attackFaces.Sum(face => face.Damage) + modifiers.Damage
                + purchased.Sum(effect => effect.Damage));
            var pierce = Math.Max(0, checked(modifiers.Pierce + purchased.Sum(effect => effect.Pierce)));
            var block = Math.Max(0, checked(defenseFaces.Sum(face => face.Block) + modifiers.Block));
            damage = NetDamage(rawDamage, block, pierce);
        }

        // 参考手册第 6、7、8 页。攻击状态、爆炸和顺劈需要主目标至少受到 1 点伤害。
        var conditions = damage == 0 ? [] : purchased.Select(effect => effect.Condition).OfType<AttackCondition>()
            .Distinct().ToArray();
        var blast = damage == 0 ? 0 : checked(modifiers.Blast + purchased.Sum(effect => effect.Blast));
        var cleave = damage == 0 || suppressCleave ? 0
            : checked(purchased.Sum(effect => effect.Cleave) + additionalCleave);
        // 规则参考手册第 17、22 页。
        var outcome = new AttackOutcome(miss, accuracy, damage, conditions,
            purchased.Sum(effect => effect.RecoverDamage),
            purchased.Sum(effect => effect.RecoverStrain),
            blast > 0 ? new(blast, blastTargetCount) : null,
            cleave > 0 ? new(cleave, 1) : null) { RequiredAccuracy = requiredAccuracy };
        return new(outcome, surges, Options(uses, surges.Remaining), null, Describe(outcome, surges));

        SurgeOption[] Options(Dictionary<string, int> selected, int remaining) =>
            abilities.Select(ability => new SurgeOption(ability,
                UnavailableReason(ability, selected.GetValueOrDefault(ability.Id), remaining))).ToArray();

        AttackResolution Reject(string id, string reason)
        {
            // 一组选项一起确认。任何一项拒绝时，整组都可以重新选择。
            var unspent = surges with { Spent = 0 };
            return new(null, unspent, Options([], unspent.Remaining), new(id, reason), $"花电方式未确认，{reason}");
        }
    }

    private static string? UnavailableReason(SurgeAbility ability, int uses, int remaining)
    {
        if (uses >= ability.MaxUses)
            return "本次攻击已使用这项能力";
        if (ability.Cost <= 0)
            return "花电点数须大于零";
        return ability.Cost > remaining ? $"还差{ability.Cost - remaining}电" : null;
    }

    internal static string Describe(AttackOutcome outcome, SurgeTally surges)
    {
        var result = outcome.MissReason switch
        {
            AttackMissReason.InvalidTarget => "未命中（目标已不合法）",
            AttackMissReason.ForcedMiss => "未命中（效果使攻击失手）",
            AttackMissReason.Dodge => "未命中（大防御）",
            AttackMissReason.InsufficientAccuracy => $"未命中（掷出距离 {outcome.Accuracy}，需要 {outcome.RequiredAccuracy}）",
            _ => $"命中，造成 {outcome.Damage} 点伤害"
        };
        var details = new List<string>
        {
            result,
            $"电 {surges.Total}，抵消 {surges.Evaded}，使用 {surges.Spent}，剩余 {surges.Remaining}"
        };
        if (outcome.Conditions.Count > 0)
            details.Add($"附加 {outcome.Conditions.Count} 种状态");
        if (outcome.RecoverDamage > 0)
            details.Add($"攻击者恢复 {outcome.RecoverDamage} 点伤害");
        if (outcome.RecoverStrain > 0)
            details.Add($"攻击者恢复 {outcome.RecoverStrain} 点疲劳");
        if (outcome.Blast is { } blast)
        {
            var targets = blast.TargetCount is { } count ? $"{count} 个目标" : "所有合格的相邻目标";
            details.Add($"爆炸对{targets}各造成 {blast.DamagePerTarget} 点伤害");
        }
        if (outcome.Cleave is { } cleave)
            details.Add($"顺劈可对 1 个其他目标造成 {cleave.DamagePerTarget} 点伤害");
        return string.Join("。", details) + "。";
    }
}

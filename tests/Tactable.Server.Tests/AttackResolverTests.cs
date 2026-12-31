using Tactable.Server.Content;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class AttackResolverTests
{
    [Fact]
    public void AppliesModifiersAndEvadeBeforeCheckingSurgeOptions()
    {
        var abilities = new SurgeAbility[]
        {
            new("重击", 2, new(Damage: 2)),
            new("瞄准", 1, new(Accuracy: 1)),
            new("压制", 3, new(Damage: 3))
        };
        var result = AttackResolver.Resolve([Face(damage: 2, surge: 2), Face(damage: 1, surge: 2)],
            [Face(block: 2, evade: 2), Face(block: 1)], new(Damage: 1, Surge: -1, Block: 1, Evade: -1, Pierce: 1),
            abilities, [], 1, ranged: false);

        Assert.Equal(new SurgeTally(3, 1, 0), result.Surges);
        Assert.Equal(2, result.Surges.Remaining);
        Assert.Equal(1, Assert.IsType<AttackOutcome>(result.Outcome).Damage);
        Assert.True(result.Options[0].CanSelect);
        Assert.True(result.Options[1].CanSelect);
        Assert.Equal("还差1电", result.Options[2].Reason);
        Assert.Contains("电 3，抵消 1，使用 0，剩余 2", result.SummaryZh);
    }

    [Theory]
    [InlineData(0, 5, 4, 0, 0)]
    [InlineData(3, 5, -4, 3, 2)]
    [InlineData(3, 5, -6, 3, 3)]
    public void EvadeCanOnlyCancelExistingSurges(int rolled, int evade, int evadeMod, int total, int remaining)
    {
        var result = AttackResolver.Resolve([Face(surge: rolled)], [Face(evade: evade)], new(Evade: evadeMod),
            [], [], 1, ranged: false);
        Assert.Equal(new SurgeTally(total, total - remaining, 0), result.Surges);
        Assert.Equal(remaining, result.Surges.Remaining);
    }

    [Theory]
    [InlineData("重击", "本次攻击已使用这项能力")]
    [InlineData("压制", "还差1电")]
    [InlineData("未知能力", "没有这项电能力")]
    public void RejectsAnInvalidSelectionWithoutSpendingAnyOfTheBatch(string second, string reason)
    {
        SurgeAbility[] abilities = [new("重击", 1, new(Damage: 2)), new("压制", 2, new(Damage: 3))];
        var result = AttackResolver.Resolve([Face(damage: 2, surge: 2)], [], new(), abilities,
            ["重击", second], 1, ranged: false);

        Assert.Null(result.Outcome);
        Assert.Equal(new SurgeRejection(second, reason), result.Rejection);
        Assert.Equal(2, result.Surges.Remaining);
        Assert.All(result.Options, option => Assert.True(option.CanSelect));
        Assert.Contains(reason, result.SummaryZh);
    }

    [Fact]
    public void SelectedOptionsConsumeTheirCostAndCannotBeSelectedAgain()
    {
        SurgeAbility[] abilities = [new("重击", 2, new(Damage: 2)), new("压制", 2, new(Damage: 3))];
        var result = AttackResolver.Resolve([Face(damage: 1, surge: 3)], [], new(), abilities, ["重击"],
            1, ranged: false);

        Assert.Equal(1, result.Surges.Remaining);
        Assert.Equal(3, Assert.IsType<AttackOutcome>(result.Outcome).Damage);
        Assert.Equal("本次攻击已使用这项能力", result.Options[0].Reason);
        Assert.Equal("还差1电", result.Options[1].Reason);
    }

    [Fact]
    public void SurgeAbilityCanBePurchasedUpToItsConfiguredLimit()
    {
        SurgeAbility[] abilities = [new("重复能力", 1, new(Damage: 2), MaxUses: 2)];
        var result = AttackResolver.Resolve([Face(damage: 1, surge: 3)], [], new(), abilities,
            ["重复能力", "重复能力"], 1, ranged: false);

        Assert.Equal(new SurgeTally(3, 0, 2), result.Surges);
        Assert.Equal(5, Assert.IsType<AttackOutcome>(result.Outcome).Damage);
        Assert.Equal("本次攻击已使用这项能力", Assert.Single(result.Options).Reason);
    }

    [Fact]
    public void PierceOnlyCancelsBlockAndSurgeAccuracyCanReachTheExactDistance()
    {
        SurgeAbility[] abilities = [new("瞄准", 1, new(Damage: 1, Pierce: 4, Accuracy: 2))];
        var result = AttackResolver.Resolve([Face(damage: 2, surge: 1, accuracy: 2)], [Face(block: 2)],
            new(Accuracy: -1, Pierce: 1), abilities, ["瞄准"], 3, ranged: true);

        var outcome = Assert.IsType<AttackOutcome>(result.Outcome);
        Assert.True(outcome.Hit);
        Assert.Equal(3, outcome.Accuracy);
        Assert.Equal(3, outcome.Damage);
        Assert.Equal(0, result.Surges.Remaining);
    }

    [Theory]
    [InlineData(1, 1, false, "大防御")]
    [InlineData(1, 4, false, "大防御")]
    [InlineData(0, 4, false, "掷出距离 2，需要 4")]
    [InlineData(0, 1, true, "效果使攻击失手")]
    public void AResolvedMissStillAllowsRecoveryButNotDamageEffects(int dodge, int distance, bool forceMiss,
        string description)
    {
        var result = AttackResolver.Resolve([Face(damage: 2, surge: 1, accuracy: 1)], [Face(dodge: dodge)],
            new(), [WithSecondaryEffects], [WithSecondaryEffects.Id], distance, ranged: true, forcedMiss: forceMiss);

        var outcome = Assert.IsType<AttackOutcome>(result.Outcome);
        var reason = forceMiss ? AttackMissReason.ForcedMiss
            : dodge == 1 ? AttackMissReason.Dodge : AttackMissReason.InsufficientAccuracy;
        Assert.Equal(reason, outcome.MissReason);
        Assert.Equal(reason == AttackMissReason.InsufficientAccuracy ? "未命中，距离差2" : "未命中",
            BattleReport.Miss(outcome));
        Assert.False(outcome.Hit);
        Assert.Equal(0, outcome.Damage);
        Assert.Empty(outcome.Conditions);
        Assert.Null(outcome.Blast);
        Assert.Null(outcome.Cleave);
        Assert.Equal(2, outcome.RecoverDamage);
        Assert.Equal(1, outcome.RecoverStrain);
        Assert.Contains(description, result.SummaryZh);
    }

    [Fact]
    public void MeleeIgnoresAccuracyAndAHitForZeroStillAllowsRecovery()
    {
        var result = AttackResolver.Resolve([Face(surge: 1)], [Face(block: 7)],
            new(), [WithSecondaryEffects], [WithSecondaryEffects.Id], 2, ranged: false);

        var outcome = Assert.IsType<AttackOutcome>(result.Outcome);
        Assert.True(outcome.Hit);
        Assert.Equal(0, outcome.Damage);
        Assert.Empty(outcome.Conditions);
        Assert.Null(outcome.Blast);
        Assert.Null(outcome.Cleave);
        Assert.Equal(2, outcome.RecoverDamage);
        Assert.Equal(1, outcome.RecoverStrain);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(3)]
    public void AHitForDamageReturnsEffectsWithRolesAndTargetCounts(int? adjacentTargetCount)
    {
        SurgeAbility beneficial = new("振作", 1, new(Condition: new("戒备", AttackConditionTarget.Attacker)));
        SurgeAbility duplicate = new("追击", 1, new(Condition: new("受阻")));
        var result = AttackResolver.Resolve([Face(damage: 2, surge: 3)], [],
            new(), [WithSecondaryEffects, beneficial, duplicate], [WithSecondaryEffects.Id, beneficial.Id, duplicate.Id],
            1, ranged: false, blastTargetCount: adjacentTargetCount);

        var outcome = Assert.IsType<AttackOutcome>(result.Outcome);
        Assert.Equal(3, outcome.Damage);
        Assert.Equal([new("受阻"), new("戒备", AttackConditionTarget.Attacker)], outcome.Conditions);
        Assert.Equal(2, outcome.RecoverDamage);
        Assert.Equal(1, outcome.RecoverStrain);
        Assert.Equal(new AttackAreaDamage(2, adjacentTargetCount), outcome.Blast);
        Assert.Equal(new AttackAreaDamage(1, 1), outcome.Cleave);
        Assert.Contains("命中，造成 3 点伤害", result.SummaryZh);
        Assert.Contains("攻击者恢复 1 点疲劳", result.SummaryZh);
    }

    [Fact]
    public void AdditionalCleaveUsesTheSharedDamageAndSuppressionChecks()
    {
        SurgeAbility purchased = new("顺劈", 1, new(Cleave: 1));

        var blocked = AttackResolver.Resolve([Face(damage: 2, surge: 1)], [Face(block: 2)],
            new(), [purchased], [purchased.Id], 1, ranged: false, additionalCleave: 2);
        Assert.Null(Assert.IsType<AttackOutcome>(blocked.Outcome).Cleave);

        var suppressed = AttackResolver.Resolve([Face(damage: 2, surge: 1)], [],
            new(), [purchased], [purchased.Id], 1, ranged: false,
            additionalCleave: 2, suppressCleave: true);
        Assert.Null(Assert.IsType<AttackOutcome>(suppressed.Outcome).Cleave);

        var stacked = AttackResolver.Resolve([Face(damage: 2, surge: 1)], [],
            new(), [purchased], [purchased.Id], 1, ranged: false, additionalCleave: 2);
        Assert.Equal(new AttackAreaDamage(3, 1), Assert.IsType<AttackOutcome>(stacked.Outcome).Cleave);
    }

    private static readonly SurgeAbility WithSecondaryEffects = new("强力扫击", 1,
        new(Damage: 1, Accuracy: 1, Condition: new("受阻"), RecoverDamage: 2, RecoverStrain: 1, Blast: 2, Cleave: 1));

    private static DieFace Face(int damage = 0, int surge = 0, int accuracy = 0, int block = 0, int evade = 0,
        int dodge = 0) => new(damage, surge, accuracy, block, evade, dodge, null);
}

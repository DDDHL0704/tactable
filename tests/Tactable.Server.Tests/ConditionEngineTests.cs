using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class ConditionEngineTests
{
    private static readonly IReadOnlyDictionary<string, FigureConditionDefinition> Definitions =
        new Dictionary<string, FigureConditionDefinition>
        {
            ["restricted"] = new("restricted")
            {
                Restrictions = ConditionRestriction.Attack | ConditionRestriction.VoluntaryLeaveSpace,
                SpecialActionDiscard = true
            },
            ["action-tax"] = new("action-tax")
            {
                SpecialActionDiscard = true,
                Triggers = [new(ConditionTiming.ActionResolved) { SufferStrain = 1, OwnActivationOnly = true }]
            },
            ["unstable"] = new("unstable")
            {
                Modifiers =
                [
                    new(ConditionRollRole.Attack) { Surge = -1 },
                    new(ConditionRollRole.Defense) { Evade = -1 }
                ],
                Triggers = [new(ConditionTiming.ActivationEnded) { Remove = true, OwnActivationOnly = true }]
            },
            ["prepared"] = new("prepared")
            {
                Modifiers =
                [
                    new(ConditionRollRole.Attack) { AddedDice = ["bonus-die"] },
                    new(ConditionRollRole.Test) { AddedDice = ["bonus-die"] }
                ],
                Triggers =
                [
                    new(ConditionTiming.AttackResolved)
                    {
                        Remove = true, RequiresRollParticipation = true, RollRole = ConditionRollRole.Attack
                    },
                    new(ConditionTiming.TestResolved)
                    {
                        Remove = true, RequiresRollParticipation = true, RollRole = ConditionRollRole.Test
                    }
                ]
            },
            ["screened"] = new("screened")
            {
                Modifiers =
                [
                    new(ConditionRollRole.Defense) { Accuracy = -2 },
                    new(ConditionRollRole.Attack) { Surge = 1 }
                ],
                Triggers =
                [
                    new(ConditionTiming.AttackResolved) { Remove = true, RollRole = ConditionRollRole.Attack }
                ]
            }
        };

    [Fact]
    public void AddingConditionDoesNotStackOrChangeInput()
    {
        AppliedCondition[] original = [new("restricted", "first")];
        var duplicate = ConditionEngine.Add(original, new("restricted", "second"));
        Assert.Equal(original, duplicate);
        Assert.NotSame(original, duplicate);
        var added = ConditionEngine.Add(original, new("prepared", "third"));
        Assert.Equal(2, added.Length);
        Assert.Single(original);
        Assert.Equal("third", added[1].InstanceId);
    }

    [Fact]
    public void RestrictionsBlockAttacksAndVoluntaryMovementUntilSpecialDiscard()
    {
        AppliedCondition[] conditions = [new("restricted", "restriction")];
        Assert.False(ConditionEngine.CanAttack(conditions, Definitions));
        Assert.False(ConditionEngine.CanLeaveSpace(conditions, Definitions, voluntary: true));
        Assert.True(ConditionEngine.CanLeaveSpace(conditions, Definitions, voluntary: false));
        var result = ConditionEngine.ResolveEvent(conditions, Definitions, new(ConditionTiming.ActionResolved)
        {
            IsOwnActivation = true, SpecialActionDiscardInstanceId = "restriction"
        });
        Assert.Equal(["restriction"], result.RemovedInstanceIds);
        Assert.True(ConditionEngine.CanAttack(result.Conditions, Definitions));
        Assert.True(ConditionEngine.CanLeaveSpace(result.Conditions, Definitions, voluntary: true));
        Assert.Single(conditions);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void EachResolvedActionDuringOwnActivationSuffersStrain(bool ownActivation, int expectedStrain)
    {
        AppliedCondition[] conditions = [new("action-tax", "tax")];
        var context = new ConditionEvent(ConditionTiming.ActionResolved) { IsOwnActivation = ownActivation };
        var first = ConditionEngine.ResolveEvent(conditions, Definitions, context);
        var second = ConditionEngine.ResolveEvent(first.Conditions, Definitions, context);
        Assert.Equal(expectedStrain, first.SufferStrain);
        Assert.Equal(ownActivation ? "action-tax" : null, first.StrainConditionId);
        Assert.Equal(expectedStrain, second.SufferStrain);
        Assert.Equal(conditions, second.Conditions);
        Assert.Empty(second.RemovedInstanceIds);
        Assert.Equal(0, ConditionEngine.ResolveEvent(conditions, Definitions,
            new(ConditionTiming.ActivationEnded) { IsOwnActivation = true }).SufferStrain);
    }

    [Fact]
    public void DiscardActionExemptsOnlyTheDiscardedConditionsOwnStrain()
    {
        var definitions = new Dictionary<string, FigureConditionDefinition>(Definitions)
        {
            ["other-tax"] = new("other-tax")
            {
                Triggers = [new(ConditionTiming.ActionResolved) { SufferStrain = 2 }]
            }
        };
        AppliedCondition[] conditions = [new("action-tax", "tax"), new("other-tax", "other")];
        var result = ConditionEngine.ResolveEvent(conditions, definitions, new(ConditionTiming.ActionResolved)
        {
            IsOwnActivation = true, SpecialActionDiscardInstanceId = "tax"
        });
        Assert.Equal(2, result.SufferStrain);
        Assert.Equal("other-tax", result.StrainConditionId);
        var combined = ConditionEngine.ResolveEvent(conditions, definitions,
            new(ConditionTiming.ActionResolved) { IsOwnActivation = true });
        Assert.Equal(3, combined.SufferStrain);
        Assert.Null(combined.StrainConditionId);
        Assert.Equal("other", Assert.Single(result.Conditions).InstanceId);
        Assert.Equal(["tax"], result.RemovedInstanceIds);
        Assert.Equal(2, conditions.Length);
    }

    [Fact]
    public void RollModifiersCombineByRoleAndActivationEndRemovesOnlyOwnTimedConditions()
    {
        AppliedCondition[] conditions = [new("unstable", "unstable-1"), new("screened", "screened-1")];
        var attack = ConditionEngine.CaptureRoll(conditions, Definitions, ConditionRollRole.Attack);
        Assert.Equal(0, attack.Modifier.Surge);
        Assert.Equal(0, attack.Modifier.Evade);
        Assert.Equal(0, attack.Modifier.Accuracy);
        Assert.Equal(2, attack.ParticipatingInstanceIds.Length);
        var defense = ConditionEngine.CaptureRoll(conditions, Definitions, ConditionRollRole.Defense);
        Assert.Equal(-1, defense.Modifier.Evade);
        Assert.Equal(-2, defense.Modifier.Accuracy);
        var otherEnd = ConditionEngine.ResolveEvent(conditions, Definitions, new(ConditionTiming.ActivationEnded));
        Assert.Equal(conditions, otherEnd.Conditions);
        var ownEnd = ConditionEngine.ResolveEvent(conditions, Definitions,
            new(ConditionTiming.ActivationEnded) { IsOwnActivation = true });
        Assert.Equal("screened", Assert.Single(ownEnd.Conditions).Id);
        Assert.Equal(["unstable-1"], ownEnd.RemovedInstanceIds);
        Assert.Equal(-1, defense.Modifier.Evade);
        Assert.Equal(2, conditions.Length);
    }

    [Theory]
    [InlineData((int)ConditionRollRole.Attack, (int)ConditionTiming.AttackResolved)]
    [InlineData((int)ConditionRollRole.Test, (int)ConditionTiming.TestResolved)]
    public void PreparedAddsConfiguredDieAndIsConsumedOnlyAfterItsRoll(int roleValue, int timingValue)
    {
        var role = (ConditionRollRole)roleValue;
        var timing = (ConditionTiming)timingValue;
        AppliedCondition[] conditions = [new("prepared", "prepared-1")];
        var roll = ConditionEngine.CaptureRoll(conditions, Definitions, role);
        Assert.Equal(["bonus-die"], roll.Modifier.AddedDice);
        Assert.Single(conditions);
        var result = ConditionEngine.ResolveEvent(conditions, Definitions, new(timing) { Roll = roll });
        Assert.Empty(result.Conditions);
        Assert.Equal(["prepared-1"], result.RemovedInstanceIds);
    }

    [Fact]
    public void DefenseDoesNotConsumePreparedOrScreened()
    {
        AppliedCondition[] conditions = [new("prepared", "prepared-1"), new("screened", "screened-1")];
        var roll = ConditionEngine.CaptureRoll(conditions, Definitions, ConditionRollRole.Defense);
        Assert.Empty(roll.Modifier.AddedDice);
        Assert.Equal(-2, roll.Modifier.Accuracy);
        var result = ConditionEngine.ResolveEvent(conditions, Definitions,
            new(ConditionTiming.AttackResolved) { Roll = roll });
        Assert.Equal(conditions, result.Conditions);
        Assert.Empty(result.RemovedInstanceIds);
        Assert.NotSame(conditions, result.Conditions);
    }

    [Fact]
    public void RollSnapshotDoesNotConsumePreparedAcquiredOrRegrantedAfterRolling()
    {
        AppliedCondition[] original = [new("prepared", "old")];
        var roll = ConditionEngine.CaptureRoll(original, Definitions, ConditionRollRole.Attack);
        AppliedCondition[] regranted = [new("prepared", "new")];
        var context = new ConditionEvent(ConditionTiming.AttackResolved) { Roll = roll };
        Assert.Equal(regranted, ConditionEngine.ResolveEvent(regranted, Definitions, context).Conditions);
        var emptyRoll = ConditionEngine.CaptureRoll([], Definitions, ConditionRollRole.Attack);
        Assert.Empty(emptyRoll.Modifier.AddedDice);
        Assert.Equal(original, ConditionEngine.ResolveEvent(original, Definitions,
            context with { Roll = emptyRoll }).Conditions);
        Assert.Equal(["old"], roll.ParticipatingInstanceIds);
        Assert.Equal(["bonus-die"], roll.Modifier.AddedDice);
    }

    [Fact]
    public void ResultModifiersUseCurrentConditionsWithoutChangingTheRolledDice()
    {
        AppliedCondition[] atRoll = [new("prepared", "die-used"), new("unstable", "expired")];
        var roll = ConditionEngine.CaptureRoll(atRoll, Definitions, ConditionRollRole.Attack);
        AppliedCondition[] atModifiers = [new("prepared", "die-unused"), new("screened", "new-bonus")];
        var modifiers = ConditionEngine.CaptureResultModifiers(atModifiers, Definitions, ConditionRollRole.Attack);

        Assert.Equal(1, modifiers.Surge);
        Assert.Empty(modifiers.AddedDice);
        Assert.Equal(-1, roll.Modifier.Surge);
        Assert.Equal(["bonus-die"], roll.Modifier.AddedDice);
        var result = ConditionEngine.ResolveEvent(atModifiers, Definitions,
            new(ConditionTiming.AttackResolved) { Roll = roll });
        Assert.Equal("die-unused", Assert.Single(result.Conditions).InstanceId);
    }

    [Fact]
    public void ScreenedIsRemovedAfterOwnAttackEvenWhenAcquiredAfterRolling()
    {
        var roll = ConditionEngine.CaptureRoll([], Definitions, ConditionRollRole.Attack);
        AppliedCondition[] conditions = [new("screened", "screened-1")];
        var result = ConditionEngine.ResolveEvent(conditions, Definitions,
            new(ConditionTiming.AttackResolved) { Roll = roll });
        Assert.Empty(result.Conditions);
        Assert.Equal(["screened-1"], result.RemovedInstanceIds);
        Assert.Equal(0, roll.Modifier.Surge);
    }

    [Theory]
    [InlineData((int)ConditionTiming.AttackResolved, null)]
    [InlineData((int)ConditionTiming.TestResolved, null)]
    [InlineData((int)ConditionTiming.AttackResolved, (int)ConditionRollRole.Test)]
    [InlineData((int)ConditionTiming.TestResolved, (int)ConditionRollRole.Attack)]
    [InlineData((int)ConditionTiming.TestResolved, (int)ConditionRollRole.Defense)]
    public void ResolutionRejectsMissingOrMismatchedRoll(int timingValue, int? roleValue)
    {
        var roll = roleValue is { } value
            ? ConditionEngine.CaptureRoll([], Definitions, (ConditionRollRole)value) : null;
        Assert.Throws<ArgumentException>(() => ConditionEngine.ResolveEvent([], Definitions,
            new((ConditionTiming)timingValue) { Roll = roll }));
    }

    [Theory]
    [InlineData((int)ConditionTiming.ActionResolved, false, "restriction")]
    [InlineData((int)ConditionTiming.ActivationEnded, true, "restriction")]
    [InlineData((int)ConditionTiming.ActionResolved, true, "missing")]
    [InlineData((int)ConditionTiming.ActionResolved, true, "prepared-1")]
    public void SpecialDiscardRequiresOwnActionAndEligibleCondition(int timingValue, bool ownActivation, string id)
    {
        AppliedCondition[] conditions = [new("restricted", "restriction"), new("prepared", "prepared-1")];
        Assert.Throws<InvalidOperationException>(() => ConditionEngine.ResolveEvent(conditions, Definitions,
            new((ConditionTiming)timingValue) { IsOwnActivation = ownActivation, SpecialActionDiscardInstanceId = id }));
        Assert.Equal(2, conditions.Length);
    }
}

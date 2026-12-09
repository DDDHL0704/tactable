using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class FigureRulesTests
{
    [Fact]
    public void CurrentFaceOverridesOnlySpecifiedFieldsIncludingEmptyCollections()
    {
        var unit = Unit();
        Assert.Same(unit, FigureRules.CurrentFace(unit, false));
        Assert.Same(unit, FigureRules.CurrentFace(unit, true));
        var face = new WoundedUnitDef(6, 3, 2, new("melee", ["light-die"]), ["guard-die"],
            new() { ["skill"] = ["light-die"] }, [], "检查装备。", "负伤能力");
        unit = unit with { Wounded = face };
        var current = FigureRules.CurrentFace(unit, true);
        Assert.Equal(6, current.Health);
        Assert.Equal(3, current.Strain);
        Assert.Equal(2, current.Speed);
        Assert.Equal(face.Attack, current.Attack);
        Assert.Equal(face.Defense, current.Defense);
        Assert.Equal(face.Attributes, current.Attributes);
        Assert.Empty(current.Surges);
        Assert.Equal(face.TextZh, current.TextZh);
        Assert.Equal(face.Notes, current.Notes);
        Assert.Equal(8, unit.Health);
        Assert.Single(unit.Surges);

        var inherited = FigureRules.CurrentFace(unit with
        {
            Wounded = new(null, null, null, null, null, null, null, null, null)
        }, true);
        Assert.Equal(unit with { Wounded = inherited.Wounded }, inherited);
        var empty = FigureRules.CurrentFace(unit with
        {
            Wounded = face with { Defense = [], Attributes = [], TextZh = "", Notes = "" }
        }, true);
        Assert.Empty(empty.Defense);
        Assert.Empty(empty.Attributes!);
        Assert.Equal("", empty.TextZh);
        Assert.Equal("", empty.Notes);
    }

    [Fact]
    public void PaymentUsesCurrentFaceCapacityAndNeverConvertsToDamage()
    {
        var figure = Figure() with { Strain = 2 };
        var unit = Unit() with { Wounded = Wounded() };
        Assert.Equal(5, FigureRules.Endurance(figure, unit, true));
        var wounded = figure with { Flags = new() { ["wounded"] = true } };
        var endurance = FigureRules.Endurance(wounded, unit, true);
        Assert.Equal(3, endurance);
        var paid = FigureRules.ChangeStrain(wounded, endurance, StrainMode.Pay, 1);
        Assert.Equal(3, paid.Strain);
        Assert.Equal(0, paid.Damage);
        Assert.Throws<InvalidOperationException>(() => FigureRules.ChangeStrain(wounded, endurance, StrainMode.Pay, 2));
        Assert.Null(FigureRules.Endurance(figure, unit, false));
        Assert.Throws<InvalidOperationException>(() => FigureRules.ChangeStrain(figure, null, StrainMode.Pay, 1));
        Assert.Equal(2, figure.Strain);
    }

    [Theory]
    [InlineData(5, 2, 2, 4, 1)]
    [InlineData(5, 2, 5, 5, 3)]
    [InlineData(3, 5, 2, 3, 3)]
    [InlineData(null, 0, 3, 0, 4)]
    [InlineData(null, 2, 3, 2, 4)]
    public void SufferingConvertsOnlyExcessToDamage(int? endurance, int strain, int amount, int expectedStrain, int expectedDamage)
    {
        var figure = Figure() with { Strain = strain, Damage = 1 };
        var result = FigureRules.ChangeStrain(figure, endurance, StrainMode.Suffer, amount);
        Assert.Equal(expectedStrain, result.Strain);
        Assert.Equal(expectedDamage, result.Damage);
        Assert.Equal(strain, figure.Strain);
        Assert.Equal(1, figure.Damage);
    }

    [Theory]
    [InlineData(2, 3, 1, 1, 3)]
    [InlineData(2, 3, 4, 0, 1)]
    [InlineData(2, 3, 20, 0, 0)]
    [InlineData(0, 3, 0, 0, 3)]
    public void RecoveryRemovesStrainBeforeHealing(int strain, int damage, int amount, int expectedStrain, int expectedDamage)
    {
        var result = FigureRules.ChangeStrain(Figure() with { Strain = strain, Damage = damage }, 5, StrainMode.Recover, amount);
        Assert.Equal(expectedStrain, result.Strain);
        Assert.Equal(expectedDamage, result.Damage);
    }

    [Fact]
    public void RestUsesWoundedEnduranceAndAcceptsZeroEndurance()
    {
        var figure = Figure() with { Strain = 2, Damage = 4, Flags = new() { ["wounded"] = true } };
        var unit = Unit() with { Wounded = Wounded() };
        var result = FigureRules.Rest(figure, unit, true);
        Assert.Equal(0, result.Strain);
        Assert.Equal(3, result.Damage);
        var noStrain = figure with { Strain = 0 };
        Assert.Equal(noStrain, FigureRules.Rest(noStrain, unit with { Wounded = Wounded() with { Strain = 0 } }, true));
        Assert.Throws<InvalidOperationException>(() => FigureRules.Rest(figure, unit, false));
        Assert.Throws<InvalidOperationException>(() => FigureRules.ChangeStrain(figure, null, StrainMode.Recover, 1));
    }

    [Fact]
    public void ExistingExcessStrainDoesNotConsumeRecovery()
    {
        var figure = Figure() with { Strain = 5, Damage = 4, Flags = new() { ["wounded"] = true } };
        var unit = Unit() with { Wounded = Wounded() };
        var recovered = FigureRules.ChangeStrain(figure, 3, StrainMode.Recover, 4);
        var rested = FigureRules.Rest(figure, unit, true);

        Assert.Equal(0, recovered.Strain);
        Assert.Equal(3, recovered.Damage);
        Assert.Equal(0, rested.Strain);
        Assert.Equal(4, rested.Damage);
    }

    [Fact]
    public void InvalidStrainChangesFailWithoutChangingInput()
    {
        var figure = Figure();
        Assert.Throws<ArgumentOutOfRangeException>(() => FigureRules.ChangeStrain(figure, 5, StrainMode.Pay, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => FigureRules.ChangeStrain(figure, 5, (StrainMode)99, 1));
        Assert.Throws<InvalidOperationException>(() => FigureRules.ChangeStrain(
            figure with { Flags = new() { ["withdrawn"] = true } }, 5, StrainMode.Suffer, 1));
        Assert.Throws<OverflowException>(() => FigureRules.ChangeStrain(
            figure with { Damage = int.MaxValue }, null, StrainMode.Suffer, 1));
        Assert.Equal(0, figure.Damage);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void WoundingPreservesHealthBonusesAndEndsOnlyThisFiguresActivation(bool bonus, bool active)
    {
        var figure = Figure() with { Health = bonus ? 10 : null, Damage = 10, Strain = 5, Conditions = ["marker"] };
        var result = DamageEngine.ResolveDefeat(figure, Unit() with { Wounded = Wounded() }, true,
            active ? figure.Id : "other-figure");
        Assert.Equal(FigureDefeatKind.Wounded, result.Kind);
        Assert.Equal(active, result.EndActivation);
        Assert.False(result.DisableHero);
        Assert.True(result.Figure.IsWounded);
        Assert.Equal(bonus ? 8 : 6, result.Figure.Health);
        Assert.Equal(3, result.Figure.Strain);
        Assert.Equal(0, result.Figure.Damage);
        Assert.Equal(figure.Conditions, result.Figure.Conditions);
        Assert.Equal(figure.X, result.Figure.X);
        Assert.False(figure.IsWounded);
        Assert.NotSame(figure.Flags, result.Figure.Flags);
    }

    [Fact]
    public void WoundingWithoutOptionalFaceRetainsDefinitionDefaults()
    {
        var result = DamageEngine.ResolveDefeat(Figure() with { Damage = 8, Strain = 5 }, Unit(), true);
        Assert.Null(result.Figure.Health);
        Assert.Equal(8, FigureRules.CurrentHealth(result.Figure, Unit()));
        Assert.Equal(5, result.Figure.Strain);
        var noEndurance = Unit() with { Strain = null };
        Assert.Equal(5, DamageEngine.ResolveDefeat(Figure() with { Damage = 8, Strain = 5 }, noEndurance, true).Figure.Strain);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void DefeatAndWithdrawalRemoveFigureAndConditions(bool hero, bool active)
    {
        var figure = Figure() with
        {
            Damage = 8, Strain = 2, Conditions = ["marker"],
            Flags = new() { ["wounded"] = hero, ["custom"] = true }
        };
        var result = DamageEngine.ResolveDefeat(figure, Unit(), hero, active ? figure.Id : "other-figure");
        Assert.Equal(hero ? FigureDefeatKind.Withdrawn : FigureDefeatKind.Defeated, result.Kind);
        Assert.Equal(hero, result.DisableHero);
        Assert.Equal(active, result.EndActivation);
        Assert.True(result.Figure.Defeated);
        Assert.Equal(hero, result.Figure.IsWithdrawn);
        Assert.Null(result.Figure.X);
        Assert.Null(result.Figure.Y);
        Assert.Empty(result.Figure.Conditions);
        Assert.Equal(0, result.Figure.Damage);
        Assert.Equal(2, result.Figure.Strain);
        Assert.True(result.Figure.Flags["custom"]);
        Assert.False(DamageEngine.IsDefeatPending(result.Figure, Unit()));
        Assert.Single(figure.Conditions);
        Assert.False(figure.Defeated);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void EveryDefeatKeepsTheOriginalTokenDropLocation(bool hero, bool wounded)
    {
        var figure = Figure() with { W = 2, Damage = 8, Flags = new() { ["wounded"] = wounded } };
        var result = DamageEngine.ResolveDefeat(figure, Unit(), hero);

        Assert.Equal(new Cell(1, 2), result.TokenDropOrigin);
        Assert.Equal(2, result.Figure.W);
        Assert.Null(DamageEngine.ResolveDefeat(figure with { X = null, Y = null }, Unit(), hero).TokenDropOrigin);
    }

    [Fact]
    public void PendingDefeatUsesCurrentFaceAndExplicitHealthOverride()
    {
        var unit = Unit() with { Wounded = Wounded() };
        var figure = Figure() with { Damage = 6, Flags = new() { ["wounded"] = true } };
        Assert.True(DamageEngine.IsDefeatPending(figure, unit));
        Assert.False(DamageEngine.IsDefeatPending(figure with { Health = 7 }, unit));
        Assert.False(DamageEngine.IsDefeatPending(figure with { Health = 0 }, unit));
        Assert.False(DamageEngine.IsDefeatPending(figure with { Damage = 0 }, unit));
        Assert.False(DamageEngine.IsDefeatPending(figure with { Defeated = true }, unit));
        Assert.False(DamageEngine.IsDefeatPending(figure with { Flags = new() { ["withdrawn"] = true } }, unit));
        Assert.Throws<InvalidOperationException>(() => DamageEngine.ResolveDefeat(Figure(), unit, true));
        Assert.Throws<InvalidOperationException>(() => DamageEngine.ResolveDefeat(
            Figure() with { Damage = 8 }, unit with { Wounded = Wounded() with { Health = 0 } }, true));
    }

    private static UnitDef Unit() => new("scout", "侦察员", "p2", null, 1, new(1, 1), 8, 5, 4,
        ["armor-die"], new("ranged", ["aim-die"]), [new(1, 1, 0, null)], 3, "健康能力")
        { Attributes = new() { ["skill"] = ["aim-die"] }, TextZh = "观察周围。" };

    private static WoundedUnitDef Wounded() => new(6, 3, 2, null, null, null, null, null, null);

    private static FigureView Figure() => new("figure", "group", "p2", "scout", "侦察员", 1, 2, 1, 1,
        0, 0, [], [], false);
}

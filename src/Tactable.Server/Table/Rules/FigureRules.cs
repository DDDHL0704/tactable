using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules;

internal enum StrainMode { Pay, Suffer, Recover }

internal static class FigureRules
{
    // 负伤面只覆盖有填写的项，空数组也是显式覆盖。返回值中的定义集合只读使用。
    internal static UnitDef CurrentFace(UnitDef unit, bool wounded)
    {
        if (!wounded || unit.Wounded is not { } face)
            return unit;

        return unit with
        {
            Health = face.Health ?? unit.Health,
            Strain = face.Strain ?? unit.Strain,
            Speed = face.Speed ?? unit.Speed,
            Attack = face.Attack ?? unit.Attack,
            Defense = face.Defense ?? unit.Defense,
            Attributes = face.Attributes ?? unit.Attributes,
            Surges = face.Surges ?? unit.Surges,
            TextZh = face.TextZh ?? unit.TextZh,
            Notes = face.Notes ?? unit.Notes
        };
    }

    internal static int CurrentHealth(FigureView figure, UnitDef unit) =>
        figure.Health ?? CurrentFace(unit, figure.IsWounded).Health;

    internal static int? Endurance(FigureView figure, UnitDef unit, bool isHero) =>
        isHero ? CurrentFace(unit, figure.IsWounded).Strain : null;

    // null 表示非英雄，身份由战役上下文决定，不能仅凭单位卡有耐力就认作英雄。
    internal static FigureView ChangeStrain(FigureView figure, int? endurance, StrainMode mode, int amount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(amount);
        if (figure.IsWithdrawn)
            throw new InvalidOperationException("英雄已退出任务");

        switch (mode)
        {
            case StrainMode.Pay:
                if (endurance is null || amount > endurance.Value - figure.Strain)
                    throw new InvalidOperationException("无法支付疲劳，剩余耐力不足");
                return figure with { Strain = checked(figure.Strain + amount) };
            case StrainMode.Suffer:
                var accepted = Math.Min(amount, Math.Max(0, (endurance ?? 0) - figure.Strain));
                return figure with
                {
                    Strain = checked(figure.Strain + accepted),
                    Damage = checked(figure.Damage + (amount - accepted))
                };
            case StrainMode.Recover:
                if (endurance is null)
                    throw new InvalidOperationException("只有战役英雄可以恢复疲劳");
                var removed = Math.Min(figure.Strain, amount);
                return figure with
                {
                    Strain = figure.Strain - removed,
                    Damage = Math.Max(0, figure.Damage - (amount - removed))
                };
            default:
                throw new ArgumentOutOfRangeException(nameof(mode));
        }
    }

    // 行动额度、座位和当前激活由调用方检查，此处只计算休息恢复量。
    internal static FigureView Rest(FigureView figure, UnitDef unit, bool isHero)
    {
        var endurance = Endurance(figure, unit, isHero)
            ?? throw new InvalidOperationException("只有战役英雄可以休息");
        return ChangeStrain(figure, endurance, StrainMode.Recover, endurance);
    }
}

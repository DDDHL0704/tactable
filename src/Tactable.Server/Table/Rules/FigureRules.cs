using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules;

internal enum StrainMode { Pay, Suffer, Recover }

internal static class FigureRules
{
    internal static bool CanBeTargeted(BoardState board, FigureView figure) =>
        figure.Owner != "neutral"
        || board.Story?.GroupStats.GetValueOrDefault(figure.GroupId)?.AllowNeutralTargeting == true;

    internal static bool AllowsNeutralAttack(BoardState board, FigureView figure, string? attackerSeat) =>
        figure.Owner == "neutral" && attackerSeat is not null
        && board.Story?.GroupStats.GetValueOrDefault(figure.GroupId)?.NeutralAttackSeat == attackerSeat;

    internal static bool CanBeAttackTarget(BoardState board, FigureView figure, string? attackerSeat) =>
        CanBeTargeted(board, figure) || AllowsNeutralAttack(board, figure, attackerSeat);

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

    internal static bool CanTestAttribute(UnitDef face, string attribute) =>
        face.FixedAttributeSuccesses is not null || face.Attributes?.ContainsKey(attribute) == true;

    internal static int CurrentHealth(FigureView figure, UnitDef unit) =>
        figure.Health ?? CurrentFace(unit, figure.IsWounded).Health;

    internal static int? Endurance(FigureView figure, UnitDef unit, bool isHero) =>
        isHero ? CurrentFace(unit, figure.IsWounded).Strain : null;

    // null 表示非英雄，身份由战役上下文决定，不能仅凭单位卡有耐力就认作英雄。
    internal static FigureView ChangeStrain(FigureView figure, int? endurance, StrainMode mode, int amount,
        int? damageCapacity = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(amount);
        if (figure.IsWithdrawn)
            throw new InvalidOperationException("英雄已退出任务");

        // 规则参考手册第 23 页。
        var strain = endurance is { } limit ? Math.Min(figure.Strain, limit) : figure.Strain;
        switch (mode)
        {
            case StrainMode.Pay:
                if (endurance is null)
                    throw new InvalidOperationException("这枚棋子没有耐力，无法支付疲劳");
                if (amount > endurance.Value - strain)
                    throw new InvalidOperationException($"还差{amount - (endurance.Value - strain)}耐力");
                return figure with { Strain = checked(strain + amount) };
            case StrainMode.Suffer:
                var accepted = endurance is null ? 0 : Math.Min(amount, endurance.Value - strain);
                var damage = Math.Min(amount - accepted, damageCapacity ?? int.MaxValue);
                return figure with
                {
                    Strain = checked(strain + accepted),
                    Damage = checked(figure.Damage + damage)
                };
            case StrainMode.Recover:
                if (endurance is null)
                    throw new InvalidOperationException("只有战役英雄可以恢复疲劳");
                var removed = Math.Min(strain, amount);
                return figure with
                {
                    Strain = strain - removed,
                    Damage = Math.Max(0, figure.Damage - (amount - removed))
                };
            default:
                throw new ArgumentOutOfRangeException(nameof(mode));
        }
    }

    // 行动额度、座位和当前激活由调用方检查，此处只计算休息恢复量。
    internal static FigureView Rest(FigureView figure, int? endurance, bool recoverDamage = true)
    {
        var limit = endurance ?? throw new InvalidOperationException("只有战役英雄可以休息");
        var amount = recoverDamage ? limit : Math.Min(limit, figure.Strain);
        return ChangeStrain(figure, limit, StrainMode.Recover, amount);
    }
}

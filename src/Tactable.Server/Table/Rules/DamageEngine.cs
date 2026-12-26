using Tactable.Server.Content;
using Tactable.Geometry;

namespace Tactable.Server.Table.Rules;

internal enum FigureDefeatKind { Wounded, Withdrawn, Defeated }

internal sealed record FigureDefeatResult(
    FigureView Figure, FigureDefeatKind Kind, bool EndActivation, bool DisableHero)
{
    // 规则参考手册第 22 页。
    internal Cell? TokenDropOrigin { get; init; }
}

internal static class DamageEngine
{
    internal static bool IsDefeatPending(FigureView figure, UnitDef unit) =>
        figure.Damage > 0 && !figure.Defeated && !figure.IsWithdrawn
        && FigureRules.CurrentHealth(figure, unit) > 0
        && figure.Damage >= FigureRules.CurrentHealth(figure, unit);

    internal static FigureDefeatResult ResolveDefeat(
        FigureView figure, UnitDef unit, bool isHero, string? activeFigureId = null, int? woundedEndurance = null)
    {
        if (!IsDefeatPending(figure, unit))
            throw new InvalidOperationException("这个棋子没有待确认的击败");

        Cell? tokenDropOrigin = figure.X is { } x && figure.Y is { } y ? new Cell(x, y) : null;
        if (isHero && !figure.IsWounded)
        {
            // 棋子的生命覆盖值可能包含奖励加成，换面时保留同一份加成。
            var bonus = checked(FigureRules.CurrentHealth(figure, unit) - unit.Health);
            var face = FigureRules.CurrentFace(unit, true);
            var health = checked(face.Health + bonus);
            if (health <= 0)
                throw new InvalidOperationException("英雄生命上限必须大于零");

            var wounded = figure with
            {
                Damage = 0,
                Health = unit.Wounded?.Health is not null || figure.Health is not null ? health : null,
                // 规则参考手册第 23 页。只弃掉超过负伤后耐力的部分，补给和持续效果的加成由调用方算好传入。
                Strain = (woundedEndurance ?? face.Strain) is { } limit ? Math.Min(figure.Strain, limit) : figure.Strain,
                Flags = new Dictionary<string, bool>(figure.Flags) { ["wounded"] = true }
            };
            return new(wounded, FigureDefeatKind.Wounded, activeFigureId == figure.Id, false)
            {
                TokenDropOrigin = tokenDropOrigin
            };
        }

        // 沿用现有退出语义，保留疲劳供结算和撤销，清理地图位置、伤害和状态。
        var removed = RemoveFromMap(figure);
        if (isHero)
        {
            removed = removed with
            {
                Flags = new Dictionary<string, bool>(figure.Flags) { ["wounded"] = true, ["withdrawn"] = true }
            };
        }
        return new(removed, isHero ? FigureDefeatKind.Withdrawn : FigureDefeatKind.Defeated,
            activeFigureId == figure.Id, isHero)
        {
            TokenDropOrigin = tokenDropOrigin
        };
    }

    internal static FigureView RemoveFromMap(FigureView figure) =>
        figure with
        {
            X = null, Y = null, Damage = 0, Conditions = [], Defeated = true,
            Markers = null
        };
}

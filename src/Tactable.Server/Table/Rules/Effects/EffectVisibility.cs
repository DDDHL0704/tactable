using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Storage;

namespace Tactable.Server.Table.Rules.Effects;

internal static partial class EffectRuntime
{
    internal static bool CanFigureSee(RoomState room, BoardState board, FigureView observer, FigureView subject)
    {
        var geometry = TableGeometry.For(board, room.Package, observer);
        return ObserverSight(room, board, geometry, observer).CanSee(geometry,
                MeasureTarget.ForFigure(observer.Id), MeasureTarget.ForFigure(subject.Id))
            && !BlocksFigureSight(room, board, geometry, observer, subject);
    }

    internal static AttackSight ObserverSight(RoomState room, BoardState board, BoardGeometry geometry,
        FigureView observer, AttackSight sight = default)
    {
        if (board.ActionState.IgnoreAttackFigureBlockers && board.Activation?.FigureId == observer.Id)
            return sight with { IgnoreFigures = true };
        if (sight.IgnoreFigures || room.Package.Effects?.Any(effect => effect.Timing.Contains(RuleTiming.VisibilityCheck)
                && effect.Operations[0].Arguments?.ContainsKey("transparent") == true) != true)
            return sight;

        // 附属牌可覆盖整个组。对每枚来源棋子单独测距，只移除符合条件的遮挡。
        var rules = new RuleBatchContext(room, board, observer.Owner, null, ProjectedHooks,
            new("sight-blockers"), preview: true);
        var trigger = new RuleTrigger(RuleTiming.VisibilityCheck, observer.Id,
            JsonSerializer.SerializeToElement(new EffectWindow(observer.Owner), Database.Json), observer.Owner);
        var ignored = new HashSet<string>(sight.IgnoredFigureIds ?? [], StringComparer.Ordinal);
        foreach (var effect in Discover(rules, trigger))
        {
            if (effect.Definition.Operations[0].Arguments?.ContainsKey("transparent") != true
                || board.Figures.Find(item => item.Id == effect.FigureId) is not { } subject || subject.Id == observer.Id)
                continue;
            var window = VisibilityWindow(geometry, observer, subject);
            if (new EffectExecution(rules, new(effect, trigger, window)).Matches(effect.Definition.Conditions))
                ignored.Add(subject.Id);
        }
        return sight with { IgnoredFigureIds = [.. ignored] };
    }

    internal static bool BlocksFigureSight(RoomState room, BoardState board, BoardGeometry geometry,
        FigureView observer, FigureView subject)
    {
        if (room.Package.Effects?.Any(effect => effect.Timing.Contains(RuleTiming.VisibilityCheck)) != true)
            return false;

        var window = VisibilityWindow(geometry, observer, subject);
        var trigger = new RuleTrigger(RuleTiming.VisibilityCheck, subject.Id,
            JsonSerializer.SerializeToElement(window, Database.Json), subject.Owner);
        var rules = new RuleBatchContext(room, board, subject.Owner, null, ProjectedHooks,
            new("figure-sight"), preview: true);
        return Discover(rules, trigger).Any(effect => effect.FigureId == subject.Id
            && new EffectExecution(rules, new(effect, trigger, window)).Matches(effect.Definition.Conditions));
    }

    private static EffectWindow VisibilityWindow(BoardGeometry geometry, FigureView observer, FigureView subject)
    {
        // 视线规则只读取这对棋子及其距离，避免在求值时再次计算攻击视线。
        var values = Fields(
            ("visibility.observer", observer.Id), ("visibility.observer.owner", observer.Owner),
            ("visibility.subject", subject.Id), ("visibility.subject.owner", subject.Owner),
            ("visibility.distance", geometry.Distance(MeasureTarget.ForFigure(observer.Id), MeasureTarget.ForFigure(subject.Id))));
        return new EffectWindow(subject.Owner, subject.Id, Values: values);
    }
}

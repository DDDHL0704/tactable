using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Storage;

namespace Tactable.Server.Table.Rules.Effects;

internal static partial class EffectRuntime
{
    internal static bool CanFigureSee(RoomState room, BoardState board, FigureView observer, FigureView subject)
    {
        var geometry = TableGeometry.For(board, room.Package, observer);
        return geometry.HasSight(MeasureTarget.ForFigure(observer.Id), MeasureTarget.ForFigure(subject.Id),
                ignoreFigures: false)
            && !BlocksFigureSight(room, board, geometry, observer, subject);
    }

    internal static bool BlocksFigureSight(RoomState room, BoardState board, BoardGeometry geometry,
        FigureView observer, FigureView subject)
    {
        if (room.Package.Effects?.Any(effect => effect.Timing.Contains(RuleTiming.VisibilityCheck)) != true)
            return false;

        // 视线规则只读取这对棋子及其距离，避免在求值时再次计算攻击视线。
        var values = Fields(
            ("visibility.observer", observer.Id), ("visibility.observer.owner", observer.Owner),
            ("visibility.subject", subject.Id), ("visibility.subject.owner", subject.Owner),
            ("visibility.distance", geometry.Distance(MeasureTarget.ForFigure(observer.Id), MeasureTarget.ForFigure(subject.Id))));
        var window = new EffectWindow(subject.Owner, subject.Id, Values: values);
        var trigger = new RuleTrigger(RuleTiming.VisibilityCheck, subject.Id,
            JsonSerializer.SerializeToElement(window, Database.Json), subject.Owner);
        var rules = new RuleBatchContext(room, board, subject.Owner, null, ProjectedHooks,
            new("figure-sight"), preview: true);
        return Discover(rules, trigger).Any(effect => effect.FigureId == subject.Id
            && new EffectExecution(rules, new(effect, trigger, window)).Matches(effect.Definition.Conditions));
    }
}

using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;

namespace Tactable.Server.Table.Rules.Effects;

internal static partial class EffectRuntime
{
    internal const string StartingSightRef = "attack.targetSawAttackerAtActivationStart";

    internal static void CaptureStartingSight(RoomState room, BoardState board)
    {
        static bool UsesSight(ConditionExpr? condition) => condition is not null &&
            (condition.Ref == StartingSightRef || UsesSight(condition.Not)
                || condition.All?.Any(UsesSight) == true || condition.Any?.Any(UsesSight) == true);

        // 响应牌可能在移动后才抽到，不能按激活开始时的手牌预筛。
        if (room.Package.Effects?.Any(effect => UsesSight(effect.Conditions)
                && (effect.Source.Kind != "card" || effect.Source.CommandResponse is not null && room.Mode == "skirmish"
                    || board.Zones.Any(zone => zone.Kind == "play" && !zone.Disabled
                    && zone.Cards.Any(card => card.DefId == effect.Source.Ref && card.FaceUp && !card.Disabled)))) != true)
            return;

        // 插入攻击的攻击者可能不是激活者。按观察者保留当时能看到的棋子，不把后来部署算作被遮挡。
        var figures = board.Figures.Where(InPlay).ToArray();
        Dictionary<string, string[]> sight = [];
        foreach (var observer in figures)
        {
            var geometry = TableGeometry.For(board, room.Package, observer);

            sight[observer.Id] = figures.Where(subject => subject.Id != observer.Id
                && ObserverSight(room, board, geometry, observer, subject: subject).CanSee(geometry, MeasureTarget.ForFigure(observer.Id), MeasureTarget.ForFigure(subject.Id))
                && !BlocksFigureSight(room, board, geometry, observer, subject)).Select(subject => subject.Id).ToArray();
        }
        board.ActionState = board.ActionState with { StartingSight = sight };
    }

    internal static bool? StartingSight(BoardState board, string? observer, string attacker)
    {
        var state = board.ActionState;
        while (state.IsInsertedAction && state.SuspendedActivation is { } suspended)
            state = suspended.ActionState;
        return observer is not null && state.StartingSight is { } sight && sight.ContainsKey(attacker)
            && sight.TryGetValue(observer, out var subjects) ? subjects.Contains(attacker) : null;
    }

    internal static bool CanFigureSee(RoomState room, BoardState board, FigureView observer, FigureView subject)
    {
        var geometry = TableGeometry.For(board, room.Package, observer);
        return ObserverSight(room, board, geometry, observer, subject: subject).CanSee(geometry,
                MeasureTarget.ForFigure(observer.Id), MeasureTarget.ForFigure(subject.Id))
            && !BlocksFigureSight(room, board, geometry, observer, subject);
    }

    internal static AttackSight ObserverSight(RoomState room, BoardState board, BoardGeometry geometry,
        FigureView observer, AttackSight sight = default, FigureView? subject = null)
    {
        if (board.ActionState.IgnoreAttackFigureBlockers && board.Activation?.FigureId == observer.Id)
            return sight with { IgnoreFigures = true };
        if (sight.IgnoreFigures || room.Package.Effects?.Any(effect => effect.Timing.Contains(RuleTiming.VisibilityCheck)
                && (effect.Operations[0].Arguments?.ContainsKey("transparent") == true
                    || subject is not null && effect.Operations[0].Type == "ignoreFigureBlockers")) != true)
            return sight;

        // 附属牌可覆盖整个组。对每枚来源棋子单独测距，只移除符合条件的遮挡。
        var rules = new RuleBatchContext(room, board, observer.Owner, null, ProjectedHooks,
            new("sight-blockers"), preview: true);
        var trigger = new RuleTrigger(RuleTiming.VisibilityCheck, observer.Id,
            JsonSerializer.SerializeToElement(new EffectWindow(observer.Owner), Database.Json), observer.Owner);
        var ignored = new HashSet<string>(sight.IgnoredFigureIds ?? [], StringComparer.Ordinal);
        foreach (var effect in Discover(rules, trigger))
        {
            if (effect.Definition.Operations[0].Type == "ignoreFigureBlockers")
            {
                // 仅放宽观察者看向指定目标时的棋子遮挡，墙、门和目标自身的隐蔽照常处理。
                if (subject is not null && effect.Seat == observer.Owner
                    && new EffectExecution(rules, new(effect, trigger, VisibilityWindow(geometry, observer, subject)))
                        .Matches(effect.Definition.Conditions))
                    return sight with { IgnoreFigures = true };
                continue;
            }
            if (effect.Definition.Operations[0].Arguments?.ContainsKey("transparent") != true
                || board.Figures.Find(item => item.Id == effect.FigureId) is not { } blocker || blocker.Id == observer.Id)
                continue;
            var window = VisibilityWindow(geometry, observer, blocker);
            if (new EffectExecution(rules, new(effect, trigger, window)).Matches(effect.Definition.Conditions))
                ignored.Add(blocker.Id);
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
        return Discover(rules, trigger).Any(effect => effect.Definition.Operations[0].Type == "blockFigureSight" && effect.FigureId == subject.Id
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

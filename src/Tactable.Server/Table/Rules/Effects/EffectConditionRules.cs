using System.Text.Json;
using Tactable.Server.Storage;

namespace Tactable.Server.Table.Rules.Effects;

internal static partial class EffectRuntime
{
    internal static bool ConditionBlocked(RoomState room, BoardState board, FigureView figure, string conditionId, string category)
    {
        if (room.Package.Effects?.Any(effect => effect.Timing.Contains(RuleTiming.ConditionApplyCheck)) != true)
            return false;

        var window = new EffectWindow(figure.Owner, figure.Id, Values: Fields(
            ("condition.figure", figure.Id), ("condition.id", conditionId), ("condition.category", category)));
        var trigger = new RuleTrigger(RuleTiming.ConditionApplyCheck, figure.Id,
            JsonSerializer.SerializeToElement(window, Database.Json), figure.Owner);
        var rules = new RuleBatchContext(room, board, figure.Owner, null, ProjectedHooks,
            new("condition-apply-check"), preview: true);
        window = ReadWindow(rules, trigger);

        // 读取棋子当前面，免疫随翻面立即生效或失效。
        foreach (var source in Discover(rules, trigger).Where(source => source.FigureId == figure.Id))
        {
            var operation = source.Definition.Operations[0];
            if (Text(operation.Arguments?.GetValueOrDefault("category") ?? default) == category
                && new EffectExecution(rules, new(source, trigger, window)).Matches(source.Definition.Conditions))
                return true;
        }
        return false;
    }
}

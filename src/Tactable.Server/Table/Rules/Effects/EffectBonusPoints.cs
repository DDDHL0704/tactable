using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    // 不属于某条效果的只读计数，筛选和条件都站在 seat 一方看。
    internal static int Count(RuleBatchContext rules, string scenarioId, string seat, TargetSpec per, ConditionExpr? condition)
    {
        var trigger = new RuleTrigger(RuleTiming.EffectAfter, "bonus",
            JsonSerializer.SerializeToElement(new EffectWindow(seat), Database.Json), seat);
        var definition = new EffectDef(scenarioId, 1, new("scenario", scenarioId), "passive", [], []);
        var execution = new EffectExecution(rules, new(new(scenarioId, RuleHookScope.Mission, 0, definition, "任务", seat),
            trigger, EffectRuntime.ReadWindow(rules, trigger)));
        return execution.Matches(condition) ? execution.Candidates(per, limit: false).Length : 0;
    }
}

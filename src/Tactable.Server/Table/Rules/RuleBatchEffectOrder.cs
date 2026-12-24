using System.Globalization;
using System.Text.Json;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal sealed partial class RuleBatchContext
{
    private const string EffectOrder = "effect.order";

    internal static void RegisterEffectOrder(RuleHooks hooks) =>
        hooks.RegisterChoice(EffectOrder, (rules, option, data) =>
        {
            // 只交换本窗口内两个待执行位置，不移动内置钩子和续步。选中的这次不再询问。
            var index = data!.Value[int.Parse(option, CultureInfo.InvariantCulture)].GetInt32();
            var queue = rules.batch.Queue;
            var selected = queue[index];
            queue[index] = queue[0];
            queue[0] = selected with { OrderBy = null };
        });

    private bool AskEffectOrder(QueuedRuleHook first)
    {
        var interrupts = first.OrderBy == "activePlayer";
        var mission = first.OrderBy == "mission";
        var options = new List<ChoiceOptionView>();
        var positions = new List<int>();
        string? chooser = interrupts ? ActivePlayer() : mission ? MissionChooser : null;
        for (var i = 0; i < batch.Queue.Count; i++)
        {
            var hook = batch.Queue[i];
            if (hook.Continuation || hook.Trigger.Key != first.Trigger.Key || hook.Trigger.Timing != first.Trigger.Timing)
                break;
            if (hook.OrderBy != first.OrderBy)
                continue;
            var candidate = EffectRuntime.Prepare(this, hook);
            if (!interrupts && !mission && i == 0)
                chooser = candidate?.Source.Seat;
            if (chooser is null)
                return false;
            if (candidate is null || !Eligible(candidate, chooser))
            {
                if (i == 0)
                    return false;
                continue;
            }

            var source = candidate.Source;
            var label = source.PromptLabel;
            if (Board.Figures.Find(item => item.Id == source.FigureId) is { } figure)
                label = $"{GroupDisplay.Figure(Board, figure)} · {label}";
            options.Add(new(options.Count.ToString(CultureInfo.InvariantCulture), label)
                { Source = ChoiceSource.Of(this, source) });
            positions.Add(i);
        }
        if (options.Count < 2 || chooser is null)
            return false;

        Ask(chooser, "effect", interrupts ? "选择先结算的攻击中断" : "选择先结算的效果",
            [.. options], EffectOrder, JsonSerializer.SerializeToElement(positions), resumeSeat: Seat);
        return true;

        bool Eligible(EffectContinuation state, string seat)
        {
            var source = state.Source;
            if (!interrupts && !mission && source.Seat != seat)
                return false;
            // 跨座位排序只展示公开来源，避免从选项推知暗牌或未公开的响应。
            if (source.Seat != seat && (source.Hidden || source.Definition.Visibility == "owner"
                || EffectRuntime.EventAudience(state.Window) is not (null or "all")))
                return false;
            if (source.Definition.Visibility is "p1" or "p2" && source.Definition.Visibility != seat
                || source.FigureId is { } id && !StoryVisibility.CanSeeFigure(Board, id, seat))
                return false;
            var execution = new EffectExecution(this, state);
            return execution.CanStart() && execution.CanPayPreviewCosts();
        }
    }

    private string? ActivePlayer()
    {
        // 临时插入的行动不改变当前激活方。
        var activation = Board.Activation;
        for (var state = Board.ActionState; state.IsInsertedAction && state.SuspendedActivation is { } previous;
            state = previous.ActionState)
            activation = previous.Activation;
        return activation?.Seat;
    }
}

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
            var queue = rules.batch.Queue;
            if (option == EffectRuntime.Skip)
            {
                foreach (var position in data!.Value.EnumerateArray().Reverse())
                    queue.RemoveAt(position.GetInt32());
                return;
            }
            var index = data!.Value[int.Parse(option, CultureInfo.InvariantCulture)].GetInt32();
            var selected = queue[index];
            queue[index] = queue[0];
            queue[0] = selected with { OrderBy = null, Chosen = selected.OrderBy == "controller" };
        });

    private bool AskEffectOrder(QueuedRuleHook first)
    {
        var interrupts = first.OrderBy == "activePlayer";
        var mission = first.OrderBy == "mission";
        var options = new List<ChoiceOptionView>();
        var positions = new List<int>();
        var hideOptionCount = false;
        var optional = first.OrderBy == "controller";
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

            var option = OrderOption(candidate, options.Count, chooser);
            options.Add(candidate.Source.Seat == chooser ? BoardActions.WithAttackHint(this, candidate, option) : option);
            optional &= CanSkip(candidate);
            positions.Add(i);
        }
        if (options.Count < 2 || chooser is null)
            return false;

        if (optional)
            options.Add(new(EffectRuntime.Skip, "都不用"));
        Ask(chooser, "effect", interrupts ? "先处理哪项攻击中断？" : "先结算哪项效果？",
            [.. options], EffectOrder, JsonSerializer.SerializeToElement(positions), resumeSeat: Seat, hideOptionCount: hideOptionCount);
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
            return EligibleForOrder(state, ref hideOptionCount);
        }
    }

    private bool EligibleForOrder(EffectContinuation state, ref bool hideOptionCount)
    {
        var execution = new EffectExecution(this, state);
        if (!execution.CanStart() || !execution.CanPayPreviewCosts())
            return false;
        // 排序选项只有来源文字，不能靠 CardId 识别未公开的效果。
        hideOptionCount |= !execution.PublicSource;
        return true;
    }

    private ChoiceOptionView OrderOption(EffectContinuation state, int index, string chooser)
    {
        var source = state.Source;
        var label = source.PromptLabel;
        if (Board.Figures.Find(item => item.Id == source.FigureId) is { } figure)
            label = $"{GroupDisplay.InSentence(Room, Board, figure, chooser)} · {label}";
        // 点选会直接代答开头的确认。把后果放在提示之前，避免窄屏截掉。
        if (EffectRuntime.HasOptionalStart(state) && state.Steps.Any(step => DefeatsSelf(step.Operation)))
            label = $"立即自毁 · {label}";
        return new(index.ToString(CultureInfo.InvariantCulture), label) { Source = ChoiceSource.Of(this, source, chooser) };
    }

    private static bool DefeatsSelf(Content.EffectOp operation)
    {
        if (operation.Arguments is not { } args)
            return false;
        if (operation.Type == "defeat" && args.GetValueOrDefault("target") is { ValueKind: JsonValueKind.Object } target)
            return target.TryGetProperty("kind", out var kind) && kind.GetString() == "self";
        return operation.Type == "if" && args.GetValueOrDefault("then") is { ValueKind: JsonValueKind.Array } branch
            && branch.Deserialize<Content.EffectOp[]>(Storage.Database.Json)!.Any(DefeatsSelf);
    }

    private bool CanSkip(EffectContinuation state) => state.Awaiting == "$response"
        || state.Source.Definition is { Source.SecretAgenda: true, Mode: not "activated" } && !state.CostPaid
        || state.Source.Definition.Cost?.Optional == true || EffectRuntime.HasOptionalStart(state)
        || new EffectExecution(this, state).CanSkipCardReadiness();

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

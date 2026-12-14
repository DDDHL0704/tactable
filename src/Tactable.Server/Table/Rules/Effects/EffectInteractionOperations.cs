using System.Text.Json;
using Tactable.Server.Table;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private void Interact()
    {
        var figureId = ArgText("figure") is { } reference ? Reference(reference)
            : Source.FigureId ?? state.Window.FigureId;
        if (figureId is null)
            return;
        if (Target() is not { } target)
            return;
        var interactionTarget = target.Kind switch
        {
            "figure" or "token" or "door" => new AttackTarget(target.Kind, target.Id),
            _ => throw new OperationError("互动目标必须是棋子、标记物或门")
        };

        // 互动可能产生待选和 interact.after 响应。先移除当前步骤，完成后由同一批次续跑。
        CompleteStep();
        state.Changed = true;
        new BoardActions(rules.Room, Board, Seat, default, rules)
            .BeginEffectInteraction(figureId, interactionTarget, state);
        // 共享互动流程拥有后续效果步骤，当前执行器不能再移除下一步。
        waitingForHooks = true;
    }
}

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private string? InteractionFigure() => ArgText("figure") is { } reference ? Reference(reference)
        : Source.FigureId ?? state.Window.FigureId;

    internal bool HasRequiredInteractionCandidate() =>
        state.Steps.FirstOrDefault()?.Operation.Type != "chooseInteract"
        || InteractionFigure() is { } figureId
            && new BoardActions(rules.Room, Board, Seat, default, rules).HasEffectInteractionCandidate(figureId);

    private void ChooseInteract()
    {
        var figureId = InteractionFigure() ?? throw new OperationError("请选择本方在场的棋子");
        BeginInteractionStep();
        new BoardActions(rules.Room, Board, Seat, default, rules).ChooseEffectInteraction(figureId, state);
    }

    private void Interact()
    {
        if (InteractionFigure() is not { } figureId)
            return;
        if (Target() is not { } target)
            return;
        var interactionTarget = target.Kind switch
        {
            "figure" or "token" or "door" => new AttackTarget(target.Kind, target.Id),
            _ => throw new OperationError("互动目标必须是棋子、标记物或门")
        };

        BeginInteractionStep();
        new BoardActions(rules.Room, Board, Seat, default, rules)
            .BeginEffectInteraction(figureId, interactionTarget, state);
    }

    private void BeginInteractionStep()
    {
        // 互动待选和 interact.after 响应结束后，共享互动流程接着执行剩余步骤。
        CompleteStep();
        state.Changed = true;
        waitingForHooks = true;
    }
}

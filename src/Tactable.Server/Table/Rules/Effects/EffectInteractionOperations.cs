namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private string? InteractionFigure() => ArgText("figure") is { } reference ? Reference(reference)
        : Source.FigureId ?? state.Window.FigureId;

    internal bool HasRequiredInteractionCandidate() => state.Steps.FirstOrDefault()?.Operation.Type switch
    {
        "chooseInteract" => InteractionFigure() is { } figureId
            && new BoardActions(rules.Room, Board, Seat, default, rules).HasEffectInteractionCandidate(figureId),
        "chooseDoorAction" => InteractionFigure() is { } figureId
            && new BoardActions(rules.Room, Board, Seat, default, rules)
                .EffectDoorActions(figureId, AllowsDoorInteraction(), DoorDamage()).Any(),
        "closeDoor" => TargetCandidates(TargetSpecFor("target"), CanCloseDoor).Length > 0,
        _ => true
    };

    private bool AllowsDoorInteraction() => Step.Operation.Arguments?.GetValueOrDefault("interact").ValueKind
        != System.Text.Json.JsonValueKind.False;

    private int DoorDamage() => Number("damage", 0, fallback: 0);

    private void ChooseDoorAction()
    {
        if (InteractionFigure() is not { } figureId)
            return;
        var actions = new BoardActions(rules.Room, Board, Seat, default, rules);
        var damage = DoorDamage();
        var candidates = actions.EffectDoorActions(figureId, AllowsDoorInteraction(), damage).ToArray();
        var choice = Pick("door.action", candidates.Select(candidate => candidate.Option).ToArray(), "选择相邻门的操作");
        if (choice is null)
            return;

        var candidate = candidates.Single(candidate => candidate.Option.Id == choice);
        if (candidate.Interact)
        {
            BeginInteractionStep();
            actions.BeginEffectInteraction(figureId, candidate.Target, state);
        }
        else
            state.Changed |= actions.DamageEffectDoor(candidate.Target, damage, Audience) > 0;
    }

    private void ChooseInteract()
    {
        var figureId = InteractionFigure() ?? throw new OperationError("请选择本方在场的棋子");
        BeginInteractionStep();
        new BoardActions(rules.Room, Board, Seat, default, rules).ChooseEffectInteraction(figureId, state);
    }

    private void OpenAdjacentUnlockedDoor()
    {
        if (FigureTarget() is not { } figure)
            return;

        var doors = new BoardActions(rules.Room, Board, Seat, default, rules)
            .AdjacentClosedDoors(figure)
            .Where(door => Board.DoorObjects.GetValueOrDefault(door.Id)?.Locked != true
                && DoorObjects.OpeningBlockReason(Board, door, Seat) is null)
            .ToArray();
        var choice = Pick("door.open", doors.Select(door => new ChoiceOptionView(door.Id, DoorLabel.For(Board.Map, door)))
            .ToArray(), "选择要打开的相邻门");
        if (choice is null)
            return;

        var selected = doors.Single(door => door.Id == choice);
        DoorObjects.Open(Board, selected);
        rules.Log("door.open", $"打开{DoorLabel.For(Board.Map, selected)}", Audience);
        state.Changed = true;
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

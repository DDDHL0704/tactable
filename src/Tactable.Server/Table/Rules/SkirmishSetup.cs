namespace Tactable.Server.Table.Rules;

internal static class SkirmishSetup
{
    internal static bool CanComplete(RoomState room, BoardState board) =>
        room.Mode == "skirmish" && board.Round == 1 && board.Phase == BoardState.ActivationPhase
        && board.Activation is null && board.Attack is null && !board.SkirmishSetupCompleted
        && board.Effects.Activations.Count == 0;

    internal static bool Complete(RuleBatchContext rules)
    {
        rules.Board.SkirmishSetupCompleted = true;
        var start = rules.AppendedHookIndex;
        SkirmishControl.Setup(rules);
        SkirmishCommandCards.Draw(rules, opening: true);
        rules.Enqueue(RuleTiming.SkirmishSetupComplete, RuleTiming.SkirmishSetupComplete);
        CommandPlay.QueueWindow(rules, RuleTiming.RoundStart);
        return rules.AppendedHookIndex != start;
    }
}

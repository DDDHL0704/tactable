namespace Tactable.Server.Table.Rules;

internal static class SkirmishSetup
{
    internal static bool CanComplete(RoomState room, BoardState board) =>
        room.Mode == "skirmish" && board.Round == 1 && board.Phase == BoardState.ActivationPhase
        && board.Activation is null && board.Attack is null && !board.SkirmishSetupCompleted
        && board.Effects.Activations.Count == 0;

    internal static bool Complete(RuleBatchContext rules)
    {
        var start = rules.AppendedHookIndex;
        var first = rules.Board.Initiative;
        var second = first == "p1" ? "p2" : "p1";
        // 自由开场没有组军检查。开始待选前要确认另一方也有完整分配。
        SkirmishAttachments.Validate(rules, second, beforeDeployment: false);
        if (!SkirmishAttachments.Assign(rules, first) || !SkirmishAttachments.Assign(rules, second))
            return true;
        rules.Board.SkirmishSetupCompleted = true;
        SkirmishControl.Setup(rules);
        if (!SkirmishCommandCards.Draw(rules, opening: true))
            AfterDraw(rules);
        return rules.AppendedHookIndex != start;
    }

    internal static void AfterDraw(RuleBatchContext rules)
    {
        rules.Enqueue(RuleTiming.SkirmishSetupComplete, RuleTiming.SkirmishSetupComplete);
        CommandPlay.QueueWindow(rules, RuleTiming.RoundStart);
    }
}

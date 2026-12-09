namespace Tactable.Server.Table.Rules;

internal static class StatusConfirmation
{
    private const string HandlerId = "status.confirmFinish";
    private const string FinishOption = "finish";

    public static void Register(RuleHooks hooks) => hooks.RegisterChoice(HandlerId, (context, option, _) =>
    {
        if (option == FinishOption)
            context.Log("round.statusDone", Finish(context));
    });

    public static string Complete(RuleBatchContext context, bool askConfirmation)
    {
        if (context.Room.Mode != "campaign" || context.Board.Phase != BoardState.StatusPhase)
            throw new OperationError("当前没有部署和增援");
        if (context.Seat != "p1")
            throw new OperationError("仅指挥官方可以确认部署和增援完成");
        if (!askConfirmation)
            return Finish(context);

        context.Ask("p1", HandlerId, "完成本轮的部署和增援吗？",
            [new(FinishOption, "完成部署和增援"), new("continue", "继续部署和增援")], HandlerId);
        return "请求确认部署和增援";
    }

    private static string Finish(RuleBatchContext context) =>
        context.Story?.FinishStatus() ?? ModePreset.AdvanceCampaignRound(context.Board);
}

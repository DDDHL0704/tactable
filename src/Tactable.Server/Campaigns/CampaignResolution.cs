using Tactable.Server.Stories;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Campaigns;

internal sealed record CampaignResolution(
    string? StepId, string? NextStepId, ForcedMission[] Forced, string? Winner, string? CampaignWinner,
    StoryText? After, StoryText? Epilogue, RewardPreview RewardPreview)
{
    public static CampaignResolution Build(Campaign campaign, BoardState board, StoryResultDef result,
        Func<Reward[]?, IEnumerable<Reward>> eligible, bool rewardChoices)
    {
        var flow = campaign.Story!;
        var step = flow.Forced.Length == 0 && !flow.ActiveAgendaSide ? flow.Step : null;
        var route = step?.ByResult?.GetValueOrDefault(result.Id);
        // 强制任务只出队，主线的去向在触发它的任务结算时已经确定。
        var next = step is null ? flow.StepId : route is null ? step.Next : route.Next;
        var forced = ResolveForced(flow, board, route);
        var effectRoute = EffectRuntime.Route(board);
        var leavesTerminal = next is null && effectRoute?.Next is not null;
        next = effectRoute?.Next ?? next;
        var winner = leavesTerminal ? null : route?.CampaignWinner ?? flow.PendingWinner;
        var epilogue = leavesTerminal ? null : route?.Epilogue;
        var script = flow.Package.Scenarios.Single(scenario => scenario.Id ==
            flow.Book.Missions.Single(mission => mission.Id == flow.ActiveMissionId).ScenarioId).Script!;

        var opening = campaign.Tasks.Any(task => task.Status == "settled") ? null : flow.Book.Opening?.Rewards;
        var preview = CampaignRewards.Apply(campaign, eligible(opening).Concat(eligible(script.Rewards))
            .Concat(eligible(result.Rewards)).Concat(eligible(route?.Rewards)), board,
            mayDefer: rewardChoices && (next is not null || forced.Length > 0));
        return new(step?.Id, next, forced, result.Winner, winner, step?.After, epilogue, preview);
    }

    public CampaignResolution ApplyEffectRoute(CampaignStory flow, BoardState board, string? resultId)
    {
        if (EffectRuntime.Route(board) is not { } route || route.StorybookId != flow.StorybookId)
            return this;

        var original = StepId is not null && resultId is not null ? flow.Step?.ByResult?.GetValueOrDefault(resultId) : null;
        var leavesTerminal = NextStepId is null && route.Next is not null;
        return this with
        {
            NextStepId = route.Next ?? NextStepId,
            Forced = ResolveForced(flow, board, original),
            CampaignWinner = leavesTerminal ? null : CampaignWinner,
            Epilogue = leavesTerminal ? null : Epilogue
        };
    }

    private static ForcedMission[] ResolveForced(CampaignStory flow, BoardState board, StoryRoute? original)
    {
        var threatLevel = board.Trackers.Single(tracker => tracker.Id == "threat-level").Value;
        var remaining = flow.Forced.Length > 0 ? flow.Forced[1..]
            : (original?.Forced ?? []).Select(id => new ForcedMission(id, threatLevel)).ToArray();
        if (EffectRuntime.Route(board)?.Forced is not { } inserted)
            return remaining;

        // 从存档原队列重建，结算重算时也只插入一次。
        return inserted.Select(id => remaining.FirstOrDefault(task => task.MissionId == id)
                ?? new ForcedMission(id, threatLevel))
            .Concat(remaining).DistinctBy(task => task.MissionId).ToArray();
    }
}

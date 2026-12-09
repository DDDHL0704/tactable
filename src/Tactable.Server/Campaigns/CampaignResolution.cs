using Tactable.Server.Stories;
using Tactable.Server.Table;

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
        var threatLevel = board.Trackers.Single(tracker => tracker.Id == "threat-level").Value;
        var forced = step is null ? flow.Forced.Skip(1).ToArray()
            : (route?.Forced ?? []).Select(id => new ForcedMission(id, threatLevel)).ToArray();
        var winner = route?.CampaignWinner ?? flow.PendingWinner;
        var script = flow.Package.Scenarios.Single(scenario => scenario.Id ==
            flow.Book.Missions.Single(mission => mission.Id == flow.ActiveMissionId).ScenarioId).Script!;

        var opening = campaign.Tasks.Any(task => task.Status == "settled") ? null : flow.Book.Opening?.Rewards;
        var preview = CampaignRewards.Apply(campaign, eligible(opening).Concat(eligible(script.Rewards))
            .Concat(eligible(result.Rewards)).Concat(eligible(route?.Rewards)), board,
            mayDefer: rewardChoices && (next is not null || forced.Length > 0));
        return new(step?.Id, next, forced, result.Winner, winner, step?.After, route?.Epilogue, preview);
    }
}

using Tactable.Server.Stories;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Campaigns;

internal sealed record CampaignResolution(
    string? StepId, string? NextStepId, ForcedMission[] Forced, string? Winner, string? CampaignWinner,
    StoryText? After, StoryText? Epilogue, RewardPreview RewardPreview)
{
    // 将弃置实例与奖励预览一起保存，重连或确认结算时不重新匹配本次新发的牌。
    public Dictionary<string, string>? CollectedSupplies { get; init; }
    public string[] CompletedAgendaCardIds { get; init; } = [];

    internal static StoryStep? ActiveStep(CampaignStory flow) =>
        flow.Forced.Length == 0 && !flow.ActiveAgendaSide ? flow.Step : null;

    internal static IEnumerable<(Reward Reward, string Source)> ScriptRewards(Campaign campaign, MissionScript script,
        StoryResultDef result, StoryRoute? route, Func<Reward[]?, IEnumerable<Reward>> eligible)
    {
        var flow = campaign.Story!;
        var opening = campaign.Tasks.Any(task => task.Status == "settled") ? null : flow.Book.Opening?.Rewards;
        return eligible(opening).Select(reward => (reward, "战役开场"))
            .Concat(eligible(script.Rewards).Select(reward => (reward, "任务")))
            .Concat(eligible(result.Rewards).Select(reward => (reward, "任务结果")))
            .Concat(eligible(route?.Rewards).Select(reward => (reward, "战役路线")));
    }

    public static CampaignResolution Build(Campaign campaign, BoardState board, StoryResultDef result,
        Func<Reward[]?, IEnumerable<Reward>> eligible, bool rewardChoices, int savedAgendaEffectCount)
    {
        var flow = campaign.Story!;
        var step = ActiveStep(flow);
        var route = step?.ByResult?.GetValueOrDefault(result.Id);
        // 强制任务只出队，主线的去向在触发它的任务结算时已经确定。
        var next = step is null ? flow.StepId : route is null ? step.Next : route.Next;
        var forced = ResolveForced(campaign, board, route, savedAgendaEffectCount);
        var effectRoute = EffectRuntime.Route(board);
        var leavesTerminal = next is null && effectRoute?.Next is not null;
        next = effectRoute?.Next ?? next;
        var winner = leavesTerminal ? null : route?.CampaignWinner ?? flow.PendingWinner;
        var epilogue = leavesTerminal ? null : route?.Epilogue;
        var mission = flow.Book.Missions.Single(item => item.Id == flow.ActiveMissionId);
        var script = flow.Package.Scenarios.Single(scenario => scenario.Id == mission.ScenarioId).Script!;
        var agendas = mission.Kind == "side" ? OtherSideRewards(campaign, mission.Id).ToArray() : [];

        var rewards = ScriptRewards(campaign, script, result, route, eligible)
            .Concat((board.Story?.EffectRewards ?? []).Select(reward => (reward, "效果")))
            .Concat(agendas.Select(item => (item.Reward, "其他支线议程")));
        Dictionary<string, string>? collected = null;
        if (campaign.Preparation is { } prep && flow.Book.Preparation?.Supply?.Collection is { } collection)
        {
            // 冻结结算时仍在英雄区的实例。预览不改变存档，集齐后保留记录以免重新入堆或重复发奖。
            collected = new(prep.CollectedSupplies);
            foreach (var zone in board.Zones.Where(zone => zone.Kind == "play" && zone.Owner == "p2"))
                foreach (var card in zone.Cards)
                    if (card is { Supply: true, DefId: { } id, HeroId: { } hero }
                        && zone.Id == $"p2-hero-{hero}" && collection.CardIds.Contains(id))
                        collected[id] = hero;
            if (collection.CardIds.All(collected.ContainsKey) && !collection.CardIds.All(prep.CollectedSupplies.ContainsKey))
            {
                var reward = flow.Package.Cards.Single(item => item.Id == collection.RewardCardDefId);
                rewards = rewards.Append((new Reward("p2", "item", reward.Name, reward.NameZh,
                    1, null, null, null, reward.Id, null, null, null, null), "补给收集"));
            }
        }
        var preview = CampaignRewards.Apply(campaign, rewards, board,
            mayDefer: rewardChoices && (next is not null || forced.Length > 0));
        return new(step?.Id, next, forced, result.Winner, winner, step?.After, epilogue, preview)
        {
            CollectedSupplies = collected,
            CompletedAgendaCardIds = agendas.Select(item => item.CardId).Distinct().ToArray()
        };
    }

    private static IEnumerable<(string CardId, Reward Reward)> OtherSideRewards(Campaign campaign, string missionId)
    {
        var flow = campaign.Story!;
        foreach (var agenda in flow.AgendaSides.Where(item => item.MissionId != missionId))
        {
            var owned = campaign.OwnedCards.FirstOrDefault(card => card.Id == agenda.OwnedCardId);
            if (owned is null)
                continue;
            var preparation = flow.Package.Cards.Single(card => card.Id == owned.CardDefId).Preparation;
            if (preparation?.OtherSideMissionRewardCardDefId is { } rewardId)
            {
                var reward = flow.Package.Cards.Single(card => card.Id == rewardId);
                yield return (owned.Id, new Reward("p1", "item", reward.Name, reward.NameZh,
                    1, null, null, null, reward.Id, null, null, null, null));
                continue;
            }
            foreach (var unitId in preparation?.OtherSideMissionUnits ?? [])
            {
                var unit = flow.Package.Units.Single(item => item.Id == unitId);
                yield return (owned.Id, new Reward("p1", "earnedVillain", unit.Name, unit.NameZh,
                    null, null, null, null, null, null, null, null, null) { UnitDefId = unitId });
            }
        }
    }

    public CampaignResolution ApplyEffectRoute(Campaign campaign, BoardState board, string? resultId)
    {
        var flow = campaign.Story!;
        var original = StepId is not null && resultId is not null ? flow.Step?.ByResult?.GetValueOrDefault(resultId) : null;
        if (EffectRuntime.Route(board) is not { } route || route.StorybookId != flow.StorybookId)
        {
            // 老房间的结算预览可能已经保留了重复任务。
            if (Forced.Any(task => task.AgendaCardId is { } id && !Registered(campaign, id)))
                return this with { Forced = ResolveForced(campaign, board, original, board.AgendaEffects.Count) };
            var pending = Unplayed(Forced, campaign.Tasks, flow.ActiveMissionId);
            return pending.Length == Forced.Length ? this : this with { Forced = pending };
        }

        var leavesTerminal = NextStepId is null && route.Next is not null;
        return this with
        {
            NextStepId = route.Next ?? NextStepId,
            Forced = ResolveForced(campaign, board, original, board.AgendaEffects.Count),
            CampaignWinner = leavesTerminal ? null : CampaignWinner,
            Epilogue = leavesTerminal ? null : Epilogue
        };
    }

    private static bool Registered(Campaign campaign, string id) =>
        campaign.Preparation?.ResolvedAgendaCards.Contains(id) == true && campaign.OwnedCards.Any(card => card.Id == id);

    private static ForcedMission[] ResolveForced(Campaign campaign, BoardState board, StoryRoute? original,
        int savedAgendaEffectCount)
    {
        var flow = campaign.Story!;
        var history = campaign.Tasks;
        var threatLevel = EffectRuntime.TrackerValue(board, "threat-level");
        var remaining = flow.Forced.Length > 0 ? flow.Forced[1..]
            : (original?.Forced ?? []).Select(id => new ForcedMission(id, threatLevel)).ToArray();
        // 任务中取得的强制议程等本关结算后入队，让本关继续使用原来的战役路线。
        // 本批刚抽到的牌尚未写入存档。此前的抽牌历史可能已经被玩家手动修正。
        var drawn = board.AgendaEffects.Where((change, index) => change.Action == "draw"
                && (index >= savedAgendaEffectCount || Registered(campaign, change.Card.Id)))
            .Select(change => (change.Card,
                Agenda: flow.Package.Cards.Single(card => card.Id == change.Card.CardDefId).Preparation))
            .Where(draw => draw.Agenda is { AgendaKind: "forcedMission", MissionId: not null })
            .Select(draw => new ForcedMission(draw.Agenda!.MissionId!, threatLevel, draw.Card.Id))
            .DistinctBy(task => task.MissionId).ToArray();
        remaining = remaining.Select(task => task.AgendaCardId is null
                ? drawn.FirstOrDefault(draw => draw.MissionId == task.MissionId) ?? task : task)
            .Concat(drawn).ToArray();
        if (EffectRuntime.Route(board)?.Forced is not { } inserted)
            return Unplayed(remaining, history, flow.ActiveMissionId);

        // 从存档原队列重建，结算重算时也只插入一次。
        var queue = inserted.Select(id => remaining.FirstOrDefault(task => task.MissionId == id)
            ?? new ForcedMission(id, threatLevel)).Concat(remaining);
        return Unplayed(queue, history, flow.ActiveMissionId);
    }

    internal static ForcedMission[] Unplayed(IEnumerable<ForcedMission> queue, CampaignTask[] history, string? active = null) =>
        queue.Where(task => task.MissionId != active && !CampaignTask.IsSettled(history, task.MissionId))
            .DistinctBy(task => task.MissionId).ToArray();
}

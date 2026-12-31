using Tactable.Server.Table;
using System.Text.Json;
using Tactable.Server.Content;
using static Tactable.Server.Content.PackageValidation;

namespace Tactable.Server.Stories;

internal static class StoryValidation
{
    public static void Validate(PackageDef package, Dictionary<string, MapDef> maps)
    {
        var books = Ids(package.Storybooks, book => book.Id);
        var scenarios = package.Scenarios.Where(scenario => scenario.Script is not null).ToDictionary(scenario => scenario.Id);
        foreach (var book in package.Storybooks)
        {
            Require(book.Sides is { P1: not null, P2: not null } && ValidText(book.Intro)
                && ValidSide(book.Sides.P1) && ValidSide(book.Sides.P2) && book.Flow is not null
                && !string.IsNullOrWhiteSpace(book.Name), $"故事书 {book.Id} 缺少名称、简介、阵营或流程");
            Ids(book.Missions, mission => mission.Id);
            Require(book.Missions.All(mission => mission.ScenarioId is not null && scenarios.ContainsKey(mission.ScenarioId)
                && mission.Kind is "intro" or "story" or "side" or "forced" or "finale"),
                $"故事书 {book.Id} 有无效的任务或场景");
            var missions = book.Missions.ToDictionary(mission => mission.Id);
            var flow = book.Flow!;
            Require(book.Opening is null || ValidText(book.Opening.Text), $"故事书 {book.Id} 的开场正文无效");
            var steps = Ids(flow.Steps, step => step.Id);
            Require(steps.Contains(flow.Start), $"故事书 {book.Id} 找不到起始节点");
            foreach (var step in flow.Steps)
            {
                var sideChoice = step.Kind == "choice" && step.MissionIds is { Length: > 0 } candidates
                    && candidates.All(id => id is not null && missions.GetValueOrDefault(id)?.Kind == "side");
                var valid = step.Kind switch
                {
                    "mission" => step.MissionId is not null && missions.ContainsKey(step.MissionId),
                    "choice" => IsSeat(step.ChooseBy) && step.MissionIds is { Length: > 0 }
                        && step.MissionIds.Distinct().Count() == step.MissionIds.Length
                        && (sideChoice || step.MissionIds.All(id => id is not null
                            && missions.GetValueOrDefault(id)?.Kind is "story" or "finale")),
                    _ => false
                };
                Require(valid && (step.Next is null || steps.Contains(step.Next)) && step.ThreatLevel is null or >= 0,
                    $"故事书 {book.Id} 的流程节点 {step.Id} 无效");
                Require(step.SkipTo is null || sideChoice && steps.Contains(step.SkipTo),
                    $"故事书 {book.Id} 的流程节点 {step.Id} 的跳过目标无效");
                Require(step.SkipStory is null || step.SkipTo is not null && ValidText(step.SkipStory),
                    $"故事书 {book.Id} 的流程节点 {step.Id} 的跳过剧情无效");
                if (step.ReserveStepId is { } reserve)
                {
                    var target = flow.Steps.FirstOrDefault(candidate => candidate.Id == reserve);
                    // 跨一步只允许越过固定去向的支线，否则选中的任务可能永远到不了。
                    Require(book.Preparation is not null && step.Id != flow.Start && target is { Kind: "choice" }
                        && (reserve == step.Id && (!sideChoice || book.Preparation?.SideDeck is null)
                            || sideChoice && step.Next == reserve && step.SkipTo is null
                            && step.ByResult is not { Count: > 0 } && target.ReserveStepId is null
                            && target.MissionIds is { Length: > 0 } ids
                            && ids.All(id => id is not null && missions.GetValueOrDefault(id)?.Kind is "story" or "finale")),
                        $"故事书 {book.Id} 的流程节点 {step.Id} 关末选关目标无效");
                }
                var stepMissions = step.MissionIds ?? [step.MissionId!];
                foreach (var (resultId, route) in step.ByResult ?? [])
                {
                    Require(route is not null && (route.Next is null || steps.Contains(route.Next))
                        && (route.Forced is null || route.Forced.All(id => book.Missions.Any(
                            mission => mission.Id == id && mission.Kind == "forced")))
                        && (route.CampaignWinner is null || IsSeat(route.CampaignWinner))
                        && book.Missions.Where(mission => stepMissions.Contains(mission.Id)).Any(mission =>
                            scenarios[mission.ScenarioId].Script!.Results?.Any(result => result?.Id == resultId) == true),
                        $"故事书 {book.Id} 的结果路线 {resultId} 无效");
                }
            }
            CheckSkipCycles(book, flow);
        }

        var dice = package.Dice.Select(die => die.Id).ToHashSet();
        var units = package.Units.ToDictionary(unit => unit.Id);
        var tokens = package.Tokens.Select(token => token.Id).ToHashSet();
        var objectives = package.Tokens.Where(token => token.Kind == "objective").Select(token => token.Id).ToHashSet();
        var conditions = package.Conditions.Select(condition => condition.Id).ToHashSet();
        var cards = package.Cards.Select(card => card.Id).ToHashSet();
        foreach (var mission in package.Storybooks.SelectMany(book => book.Missions))
            Require(mission.CardDefId is null || cards.Contains(mission.CardDefId), $"任务 {mission.Id} 的任务牌不存在");
        foreach (var card in package.Cards)
        {
            Require(card.RewardCardDefId is null || cards.Contains(card.RewardCardDefId), $"牌 {card.Id} 的奖励牌不存在");
            Require(card.RewardUnitDefId is null || units.ContainsKey(card.RewardUnitDefId), $"牌 {card.Id} 的奖励单位不存在");
        }
        var validators = scenarios.ToDictionary(pair => pair.Key, pair =>
            new ScriptValidation(pair.Value, maps[pair.Value.MapId], units, tokens, objectives, conditions, cards, books, dice));
        foreach (var (id, validator) in validators)
        {
            validator.Validate();
            var scenario = scenarios[id];
            var script = scenario.Script!;
            var actions = (script.Setup?.Actions ?? []).Concat(script.Events.SelectMany(e => e.Actions ?? []));
            foreach (var goal in script.Objectives.Concat(actions.Select(a => a.Objective).OfType<Objective>()))
                foreach (var finish in goal.Finishes ?? [])
                    Require(StoryEngine.HasFinishPath(package, scenario, goal, finish),
                        $"场景 {id} 的目标 {goal.Id} 无法证明互动 {finish.InteractionId} 当场达成结局，请只保留目标关联");
        }
        foreach (var book in package.Storybooks)
        {
            PreparationValidation.Validate(book, package);
            var flow = book.Flow!;
            foreach (var step in flow.Steps)
            {
                var missions = step.Kind == "mission" ? [step.MissionId!] : step.MissionIds!;
                foreach (var mission in book.Missions.Where(item => missions.Contains(item.Id)))
                {
                    var validator = validators[mission.ScenarioId];
                    if (step.Id == flow.Start)
                        validator.ValidateRewards(book.Opening?.Rewards);
                    foreach (var (id, route) in step.ByResult ?? [])
                    {
                        if (scenarios[mission.ScenarioId].Script!.Results.Any(result => result.Id == id))
                            validator.ValidateRewards(route.Rewards);
                    }
                }
            }
        }
    }

    private static void CheckSkipCycles(Storybook book, StoryFlow flow)
    {
        var links = flow.Steps.Where(step => step.SkipTo is not null).ToDictionary(step => step.Id, step => step.SkipTo!);
        var checkedSteps = new HashSet<string>();
        foreach (var start in links.Keys)
        {
            var path = new HashSet<string>();
            var id = start;
            while (!checkedSteps.Contains(id) && links.TryGetValue(id, out var next))
            {
                Require(path.Add(id), $"故事书 {book.Id} 的流程节点 {id} 有循环跳过链接");
                id = next;
            }
            checkedSteps.UnionWith(path);
        }
    }

    internal static bool IsSeat(string? value) => value is "p1" or "p2";
    private static bool IsAudience(string? value) => value is null or "all" or "p1" or "p2";
    // 指挥官方主持剧本，默认看得到写给 p2 的事件。要连指挥官方也瞒住，写 only:p2。
    private static bool IsEventAudience(string? value) => IsAudience(value) || value is "only:p1" or "only:p2";
    private static bool ValidText(StoryText? value) => !string.IsNullOrWhiteSpace(value?.Text);
    private static bool ValidSide(StorySide side) => !string.IsNullOrWhiteSpace(side.Name)
        && (side.Color is null || side.Color.Length == 7 && side.Color[0] == '#' && side.Color.Skip(1).All(Uri.IsHexDigit));

    internal static bool ValidReason(string? reason) => reason is null or "removed" or "destroyed" or "disarmed" or "claimed";

    private sealed class ScriptValidation(ScenarioDef scenario, MapDef map, Dictionary<string, UnitDef> units,
        HashSet<string> tokenDefs, HashSet<string> objectiveDefs, HashSet<string> conditionDefs, HashSet<string> cards, HashSet<string> books, HashSet<string> dice)
    {
        private readonly MissionScript script = scenario.Script!;
        private readonly HashSet<string> tokenRefs = [];
        private readonly HashSet<string> objectives = [];
        private readonly HashSet<string> trackers = ["threat", "threat-level"];
        private readonly Dictionary<string, StoryMapStage> stages = [];
        private readonly HashSet<string> regions = [];
        private HashSet<string> events = [];
        private readonly HashSet<string> choiceEvents = [];
        private HashSet<string> results = [];
        private Dictionary<string, StoryGroup> groups = [];

        public void Validate()
        {
            Require(ValidText(script.Briefing), $"场景 {scenario.Id} 缺少任务简报");
            Require(script.RestDamageRecoveryThroughRound is null or >= 0,
                $"场景 {scenario.Id} 的休息治伤轮次须为非负整数");
            Require(script.HeroDamageRecoveryLimit is null
                || script.HeroDamageRecoveryLimit is { ThroughRound: >= 0, CardDefIds: { } healing }
                    && healing.All(cards.Contains),
                $"场景 {scenario.Id} 的英雄治伤限制轮次或卡牌编号无效");
            Require(script.PassActivationSeat is null || IsSeat(script.PassActivationSeat),
                $"场景 {scenario.Id} 的可让过座位无效");
            objectives.UnionWith(Ids(script.Objectives, objective => objective.Id));
            Require(script.Objectives.All(ValidObjective), $"场景 {scenario.Id} 有无效目标");
            events = Ids(script.Events, item => item.Id);
            Require(script.Tokens is null, $"场景 {scenario.Id} 的标记必须写在场景里");
            results = Ids(script.Results, item => item.Id);
            Require(script.RosterExclusions?.All(entry => IsSeat(entry.Key)
                && entry.Value is { Length: > 0 }
                && entry.Value.All(id => id is not null && units.ContainsKey(id))
                && entry.Value.Distinct().Count() == entry.Value.Length) != false,
                $"场景 {scenario.Id} 的阵容限制座位或单位无效");
            if (script.OpeningAlly is { } ally)
                Require((ally.StorybookId is null || Has(books, ally.StorybookId))
                    && (ally.SplitCostStorybookId is null || ally.SplitCost && ally.StorybookId is null
                        && Has(books, ally.SplitCostStorybookId))
                    && (ally.RequiredUnitDefIds is { } ids
                    ? !ally.Disabled && ValidNonEmptyIds(ids)
                        && ids.All(id => units.TryGetValue(id, out var unit) && unit is { Side: "p2", Mode: not "skirmish" })
                    : !ally.LoanIfUnowned && !ally.UnusedOnly && !(ally.Disabled && ally.SplitCost)),
                    $"场景 {scenario.Id} 的开场盟友规则无效");
            Require(script.OptionalDeploymentMinHeroDistance is null or > 0,
                $"场景 {scenario.Id} 的可选部署最小英雄距离必须为正整数");
            Require(script.OpenDeploymentExcludedTags is null || ValidTags(script.OpenDeploymentExcludedTags),
                $"场景 {scenario.Id} 的开放部署组标签限制无效");
            Require(script.OpenDeploymentExcludedFactions is null || ValidTags(script.OpenDeploymentExcludedFactions),
                $"场景 {scenario.Id} 的开放部署组阵营限制无效");
            ValidateChoices();

            var initial = script.FindMapStage(StoryMapStage.Initial, map)!;
            stages.Add(initial.Id, initial);
            foreach (var stage in script.MapStages ?? [])
            {
                Require(stage is { Map: not null } && !string.IsNullOrWhiteSpace(stage.Id)
                    && stage.Map.Id == stage.Id && stages.TryAdd(stage.Id, stage),
                    $"场景 {scenario.Id} 的 mapStages 阶段编号缺失、重复或与地图编号不同");
                ValidateMap(stage!.Map!, $"场景 {scenario.Id} 的阶段地图 {stage.Id}", dice);
            }
            foreach (var stage in stages.Values)
                ValidateStage(stage);

            var initialMap = StoryMapReveal.Apply(initial, new HashSet<string>());
            if (script.MapStages is { Length: > 0 } || initial.Regions?.Any(region => region.Hidden) == true)
                Require(scenario.Tokens.All(token => IsPlayableCell(initialMap, token.X, token.Y))
                    && scenario.Zones.All(zone => zone.Cells.All(cell => IsPlayableCell(initialMap, cell[0], cell[1]))),
                    $"场景 {scenario.Id} 的开局地图标记物或部署区坐标无效");

            if (script.Setup is { } setup)
            {
                Ids(setup.Groups, group => group.Ref);
                Require(setup.Round is null or > 0 && setup.OpenGroupCount is null or >= 0
                    && setup.Groups.All(group => IsGroupOwner(group.Seat) && group.UnitDefId is not null
                        && units.TryGetValue(group.UnitDefId, out var unit) && (string.IsNullOrEmpty(unit.Side) || unit.Side == group.Seat)
                        && (!group.SetAsideOnDefeat || group.Seat == "p1" && unit.Figures == 1 && unit.Mode != "skirmish")
                        && (!group.ActivateAtRoundEnd || group.Seat == "p1")
                        && (!group.RotateOnSetup || unit.Size.W != unit.Size.H)
                        && (group.Reserve ? stages.Values.Any(stage => ValidPlacement(stage, group.RegionId, group.Cells))
                            : ValidPlacement(initial with { Map = initialMap }, group.RegionId, group.Cells)
                                && (group.RegionId is null || initial.Regions?.Any(region => region.Id == group.RegionId && region.Hidden) != true))),
                    $"场景 {scenario.Id} 的开局设置或部署组无效");
                Require(setup.SharedOpenSlotLimits is not { } limits
                    || setup.OpenGroupCount is not null && limits.Count > 0 && limits.All(pair =>
                        pair.Value > 0 && units.TryGetValue(pair.Key, out var candidate)
                        && candidate is { Unique: false, Side: "p1", Mode: not "skirmish" }),
                    $"场景 {scenario.Id} 的开放组共享名额或份数无效");
                Require(setup.RoundCardCount is not { } roundCards || ValidCardCount(roundCards),
                    $"场景 {scenario.Id} 的开局轮次牌数无效");
                Require(setup.RoundByHeroCount is not { } rounds || rounds.All(entry =>
                    entry.Key is >= 2 and <= 4 && entry.Value is > 0 and < int.MaxValue),
                    $"场景 {scenario.Id} 的按英雄人数设置开局轮次无效");
                Require(setup.FixedHeroPlacements is not { } fixedHeroes || fixedHeroes.All(placement =>
                        placement is { UnitDefId: not null, Cell.Length: 2 }
                        && units.TryGetValue(placement.UnitDefId, out var unit) && unit is { Figures: 1, Side: null or "" or "p2" }
                        && IsPlayableCell(initialMap, placement.Cell[0], placement.Cell[1]))
                    && fixedHeroes.Select(placement => placement.UnitDefId).Distinct().Count() == fixedHeroes.Length
                    && fixedHeroes.Select(placement => (placement.Cell[0], placement.Cell[1])).Distinct().Count() == fixedHeroes.Length,
                    $"场景 {scenario.Id} 的英雄固定开局部署无效");
                if (setup.OpeningSplit is { } split)
                {
                    var points = (initial.Regions ?? []).Where(region => region is
                            { Deployment: { Seat: "p2", Active: true }, Hidden: false, Cells.Length: > 0 }
                            && split.RegionIds?.Contains(region.Id) == true)
                        .Select(region => (region.Cells[0][0], region.Cells[0][1])).Distinct();
                    Require(split.RegionIds is { Length: 2 } && points.Count() == 2
                        && script.ChooseOpeningHeroPlacement != false,
                        $"场景 {scenario.Id} 的开局均分需要两个不同的已启用英雄方部署点并允许选择部署");
                }
                groups = setup.Groups.ToDictionary(group => group.Ref);
                trackers.UnionWith(Ids(setup.Trackers ?? [], tracker => tracker.Id));
                Require(setup.Groups.All(group => group.Stats is not { } stats ||
                    (stats.PreventExitAdjacentTo is null || IsSeat(stats.PreventExitAdjacentTo))
                    && (stats.PreventMoveAndAttackUntilEventId is null || events.Contains(stats.PreventMoveAndAttackUntilEventId))
                    && (stats.NeutralAttackSeat is null || group.Seat == "neutral" && IsSeat(stats.NeutralAttackSeat)
                        && !stats.AllowNeutralTargeting && !stats.AllowNeutralDamage)
                    && (stats.Health.ValueKind == JsonValueKind.Undefined || ValidAmount(stats.Health))
                    && (stats.HealthBonus.ValueKind == JsonValueKind.Undefined || ValidAmount(stats.HealthBonus))
                    && (stats.SpeedBonus.ValueKind == JsonValueKind.Undefined || ValidAmount(stats.SpeedBonus))),
                    $"场景 {scenario.Id} 的部署组属性数值无效");
                // 剧本 ZIP 可以先导入，公开效果之后再单独上传。
                Require(setup.Groups.All(group => group.Stats?.SuppressedEffectIds is not { } effects || ValidTags(effects)),
                    $"场景 {scenario.Id} 的部署组停用效果编号无效");
                Require((setup.Trackers ?? []).All(tracker => tracker.Owner is null || IsSeat(tracker.Owner)),
                    $"场景 {scenario.Id} 的计数器座位无效");
                // 地形覆盖和通行例外按计数器的数值画在图上，藏起来双方就不知道地形变了。
                var hidden = (setup.Trackers ?? []).Where(tracker => tracker.Hidden).Select(tracker => tracker.Id).ToHashSet();
                Require(stages.Values.All(stage =>
                        (stage.Map.TerrainOverrides ?? []).Cast<TerrainScope>().Concat(stage.Map.Edges.SelectMany(edge => edge.PassThrough ?? []))
                            .All(rule => rule.TrackerId is null || !hidden.Contains(rule.TrackerId))),
                    $"场景 {scenario.Id} 的地形覆盖或通行例外引用了不给玩家看的计数器");
            }

            Require(script.RestCost is not { } rest || rest.Amount > 0 && Has(trackers, rest.TrackerId),
                $"场景 {scenario.Id} 的休息费用或计数器无效");

            Require(script.DoorPlacement is not { } door || door.EdgeCount > 0 && door.StrainCost > 0
                && door.Block >= 0 && ValidAmount(door.Health)
                && (door.Health.ValueKind != JsonValueKind.Number || door.Health.GetInt32() > 0)
                && (script.Setup?.Trackers ?? []).Any(tracker => tracker.Id == door.ReserveTrackerId)
                && script.Events.Any(item => item.Id == door.AfterEventId),
                $"场景 {scenario.Id} 的剧情放门配置无效");

            foreach (var token in scenario.Tokens)
            {
                Require(token.PublicKind is not { } kind || token.FaceUp == false && !string.IsNullOrWhiteSpace(kind)
                    && !kind.Any(c => char.IsDigit(c) || "红橙黄绿蓝紫白黑灰".Contains(c)),
                    $"场景 {scenario.Id} 的暗面公开种类不能含颜色或编号");
                Require(IsAudience(token.Audience), $"场景 {scenario.Id} 的标记物可见范围无效");
                if (token.Ref is not null)
                    AddTokenRef(token.Ref);
            }

            var actions = (script.Setup?.Actions ?? []).Concat(script.Events.SelectMany(item => item.Actions ?? [])).ToArray();
            foreach (var action in actions)
            {
                Require(action is not null, $"场景 {scenario.Id} 有空动作");
                if (action!.Type == "token.place" && (action.Ref is not null || action.Placement is null))
                    AddTokenRef(action.Ref);
                if (action.Type == "objective.set" && ValidObjective(action.Objective))
                    objectives.Add(action.Objective!.Id);
            }

            Require(script.CarrierStats?.All(entry => tokenRefs.Contains(entry.Key) && entry.Value is not null) != false,
                $"场景 {scenario.Id} 的携带属性修正引用了无效标记物");
            Require(script.MovementLinks?.All(link => link is { Seat: null or "p1" or "p2" } && link.FromRef != link.ToRef
                && Has(tokenRefs, link.FromRef) && Has(tokenRefs, link.ToRef)) != false,
                $"场景 {scenario.Id} 的跨区移动必须引用两个不同的标记物，阵营限 p1 或 p2");
            if (script.RangedAttackLinks is { } links)
                Require(links.All(link => link is { Accuracy: not null } && link.FromRegionId != link.ToRegionId
                        && link.AttackerRef != link.DefenderRef
                        && (link.AttackerRef is null || tokenRefs.Contains(link.AttackerRef))
                        && (link.DefenderRef is null || tokenRefs.Contains(link.DefenderRef))
                        && stages.Values.Any(stage => stage.Regions?.Any(region => region.Id == link.FromRegionId) == true
                            && stage.Regions.Any(region => region.Id == link.ToRegionId)))
                    && links.DistinctBy(link => (link.FromRegionId, link.ToRegionId)).Count() == links.Length,
                    $"场景 {scenario.Id} 的跨区远程攻击方向重复、缺少距离或区域和标记引用无效");
            Require(script.MobileDistanceEndpointRefs is null || ValidTokenRefs(script.MobileDistanceEndpointRefs),
                $"场景 {scenario.Id} 的计距端点引用了无效标记物");
            Require(script.ObjectSightEndpointRefs is null || ValidTokenRefs(script.ObjectSightEndpointRefs),
                $"场景 {scenario.Id} 的视线端点引用了无效标记物");
            ValidateInteractions();
            foreach (var goal in script.Objectives.Concat(actions.Where(a => a.Type == "objective.set")
                .Select(a => a.Objective).OfType<Objective>()))
            {
                Require(goal.PublicCounts is null || goal.PublicCounts.Length > 0
                    && goal.PublicCounts.All(c => ValidCondition(c) && StoryEngine.SupportsPublicCount(c)),
                    $"场景 {scenario.Id} 的目标 {goal.Id} 公开计数无效");
                var interactionIds = goal.InteractionIds;
                Require((interactionIds is null || ValidNonEmptyIds(interactionIds)
                            && interactionIds.All(id => script.Interactions?.Any(rule => rule.Id == id) == true))
                        && (goal.DoorIds is not { } doors || ValidNonEmptyIds(doors)
                            && doors.All(id => stages.Values.Any(stage => HasDoor(stage, id))))
                        && (goal.TokenRefs is not { } refs || ValidNonEmptyIds(refs) && ValidTokenRefs(refs))
                        && (goal.Finishes is not { } finishes || finishes.All(f => f is not null
                            && (interactionIds ?? [goal.Id]).Contains(f.InteractionId)
                            && script.Interactions?.Any(rule => rule.Id == f.InteractionId && rule.Check is null) == true
                            && (f.When is null || f.When.Type == "tracker" && ValidCondition(f.When)))
                            && finishes.DistinctBy(f => f.InteractionId).Count() == finishes.Length),
                    $"场景 {scenario.Id} 的目标 {goal.Id} 互动或完成条件无效");
            }
            ValidateActions(script.Setup?.Actions, [initial], "开局设置", setup: true);
            if (script.Setup is { BeforeHeroPlacementCount: var count } openingSetup)
                Require(count >= 0 && count <= (openingSetup.Actions?.Length ?? 0)
                    && !(openingSetup.Actions ?? []).Take(count).Any(action => action.Type == "hero.place"),
                    $"场景 {scenario.Id} 的 beforeHeroPlacementCount 超出开局动作范围或包含英雄摆位");
            foreach (var item in script.Events)
            {
                Require(ValidCondition(item.When) && IsEventAudience(item.Audience)
                    && item.Repeat is null or "once" or "perRound" or "eachMatch"
                    && item.Mode is null or "auto" or "manual" && (item.Mode != "manual" || ValidText(item.Hint)),
                    $"场景 {scenario.Id} 的事件 {item.Id} 无效或引用不存在");
                Require(item.EarlyReveal is null || ValidText(item.EarlyReveal),
                    $"场景 {scenario.Id} 的事件 {item.Id} 的 earlyReveal 需要可公开的正文");
                if (item.Actions is [ { Type: "map.switch" } transition, .. ])
                {
                    Require(transition.StageId is not null && stages.ContainsKey(transition.StageId),
                        $"场景 {scenario.Id} 的事件 {item.Id} 必须切换到已定义的地图阶段");
                    Require(ValidOffset(transition.Offset),
                        $"场景 {scenario.Id} 的事件 {item.Id} 的 map.switch.offset 必须是两个整数");
                    bool HasSourceRegion(string id) => stages.Values.Any(stage => stage.Id != transition.StageId
                        && stage.Regions?.Any(region => region.Id == id) == true);
                    Require(transition.OffsetRegionId is not { } regionId
                        || transition.Offset.ValueKind == JsonValueKind.Array && transition.Reset != true
                        && HasSourceRegion(regionId),
                        $"场景 {scenario.Id} 的事件 {item.Id} 的 map.switch.offsetRegionId 必须引用来源阶段的区域、填写 offset 且关闭 reset");
                    Require(transition.OffsetRotation is null
                        || transition.OffsetRotation is 90 or -90 && transition.OffsetRegionId is not null
                        && transition.DepartingRegionId is null,
                        $"场景 {scenario.Id} 的事件 {item.Id} 的 map.switch.offsetRotation 需要平移区域、角度为 90 或 -90 且不能设置离场区域");
                    Require(transition.StowTokensInRegionId is not { } stowRegionId
                        || transition.Reset != true && HasSourceRegion(stowRegionId),
                        $"场景 {scenario.Id} 的事件 {item.Id} 的 map.switch.stowTokensInRegionId 必须引用来源阶段的区域且关闭 reset");
                    Require(transition.TokenLandings?.All(pair => tokenRefs.Contains(pair.Key)
                        && pair.Value is [var x, var y]
                        && IsPlayableCell(stages[transition.StageId!].Map, x, y)) != false,
                        $"场景 {scenario.Id} 的事件 {item.Id} 的 map.switch.tokenLandings 必须引用已定义的标记物和目标地图的有效格");
                    Require(transition.DepartingRegionId is not { } departingRegionId
                        || transition.Reset != true && HasSourceRegion(departingRegionId),
                        $"场景 {scenario.Id} 的事件 {item.Id} 的 map.switch.departingRegionId 必须引用来源阶段的区域且关闭 reset");
                    Require(transition.DepartingLandingRegionId is not { } landingRegionId
                        || transition.DepartingRegionId is not null && transition.NearestLanding
                        && stages[transition.StageId!].Regions?.Any(region => region.Id == landingRegionId) == true,
                        $"场景 {scenario.Id} 的事件 {item.Id} 的 map.switch.departingLandingRegionId 必须引用目标阶段的区域并设置离场区域和最近落点");
                    Require(transition.FactionAdjustments?.All(pair => !string.IsNullOrWhiteSpace(pair.Key)
                            && pair.Value is not null && pair.Value.Damage >= 0 && pair.Value.Strain >= 0
                            && units.Values.Any(unit => unit.Faction == pair.Key)) != false
                        && (transition.FactionAdjustments is null || transition.DepartingRegionId is not null),
                        $"场景 {scenario.Id} 的事件 {item.Id} 的 map.switch 阵营调整必须引用来源区域和有效阵营");
                    Require(transition.OwnerAdjustments is null || transition.DepartingRegionId is not null
                        && transition.FactionAdjustments is null && transition.OwnerAdjustments.All(pair => IsSeat(pair.Key)
                            && pair.Value is not null && pair.Value.Damage >= 0 && pair.Value.Strain >= 0),
                        $"场景 {scenario.Id} 的事件 {item.Id} 的 map.switch 控制方调整必须引用来源区域和有效座位，不能同时按阵营调整");
                    ValidateActions(item.Actions[1..], [stages[transition.StageId!]], $"事件 {item.Id}");
                }
                else
                    ValidateActions(item.Actions, stages.Values, $"事件 {item.Id}");
            }
            foreach (var result in script.Results)
            {
                Require(ValidCondition(result.When) && result.Mode is null or "auto" or "manual"
                    && (result.Winner is null || IsSeat(result.Winner)) && ValidText(result.Story),
                    $"场景 {scenario.Id} 的结果 {result.Id} 无效或引用不存在");
                ValidateRewards(result.Rewards);
            }
            ValidateRewards(script.Rewards);
            CheckEventCycles();
        }

        private void ValidateInteractions()
        {
            var interactions = script.Interactions ?? [];
            Ids(interactions, item => item.Id);
            foreach (var item in interactions)
            {
                bool ValidDoor(string id) => stages.Values.Any(stage => HasDoor(stage, id)
                    && (item.ActorRegionId is null || stage.Regions?.Any(region =>
                        region.Id == item.ActorRegionId && region.Cells.Length > 0) == true));
                var validTarget = item.Target switch
                {
                    { Kind: "door", DefId: null, Ref: null, Figure: null, Refs: { } doors }
                        => ValidNonEmptyIds(doors) && doors.All(ValidDoor),
                    { Refs: not null } => false,
                    { Kind: "door", DefId: null, Ref: { } doorRef } => ValidDoor(doorRef),
                    { Kind: "region", DefId: null, Figure: null, Ref: { } regionId } => regions.Contains(regionId),
                    { Kind: "token", DefId: null } target => Has(tokenRefs, target.Ref),
                    { Kind: "token", Ref: null, DefId: { } defId } => tokenDefs.Contains(defId),
                    { Kind: "figure", DefId: null, Ref: { } reference, Figure: null } => ValidGroup(reference, null),
                    { Kind: "figure", DefId: null, Ref: null, Figure: { } figure }
                        => ValidInteractionFigure(figure) && HasInteractionFigureSelector(figure),
                    _ => false
                };
                // 大型固定目标可以用一个标记记状态，另列可操作的站位。
                var tokenRegion = item.Target is { Kind: "token", Ref: not null }
                    && !item.RequireSameSpace && !item.RequireAdjacent && item.ActorRegionId is { } region && regions.Contains(region);
                Require(!item.PublicWhileHidden || item.Target is { Kind: "token", Ref: not null }
                    && !string.IsNullOrWhiteSpace(item.Label),
                    $"场景 {scenario.Id} 的公开互动必须按标记引用指定，并单写公开名称，不能含正面或结果文字");
                Require(validTarget && (item.Target.Kind == "door"
                        || !item.KeepDoorClosed && (item.ActorRegionId is null || tokenRegion))
                    && (item.Label is null || !string.IsNullOrWhiteSpace(item.Label))
                    && (!item.RequireAdjacent || item.Target.Kind == "token" && !item.RequireSameSpace)
                    && (!item.RequireSameSpace || item.Target.Kind == "token")
                    && (!item.CarriedByActor && item.CarryLimit is null
                        || item.Target is { Kind: "token", DefId: { } id } && objectiveDefs.Contains(id)
                            && (item.CarriedByActor
                                ? !item.RequireAdjacent && !item.RequireSameSpace && item.CarryLimit is null
                                : item.CarryLimit > 0))
                    && item.MovementPointCost is null or >= 0 && ValidInteractionFigure(item.Actor)
                    && (!item.FirstFreePerActivation || item.MovementPointCost is null
                        && !item.OncePerActivation && item.Check?.OncePerActivation != true)
                    && (item.Actors is null || item.Actor is null && item.Actors.Length > 0
                        && item.Actors.All(actor => actor is not null && ValidInteractionFigure(actor)))
                    && (item.When is null || ValidCondition(item.When) && IsBoardCondition(item.When))
                    && (item.NoAdjacent is null || ValidInteractionFigure(item.NoAdjacent))
                    && (item.NoNearby is null || item.NoNearby is { Distance: >= 0, Figure: not null } nearby
                        && ValidInteractionFigure(nearby.Figure))
                    && (item.Check is not { SharedProgress: true }
                        || item.Target is { Kind: "token", DefId: not null }
                            && item.Check is { OncePerTarget: false, RetainSuccesses: not false })
                    && (item.Check is null || ValidInteractionCheck(item.Check, item.Target.Kind)),
                    $"场景 {scenario.Id} 的互动 {item.Id} 无效或引用不存在");
            }
        }

        private static bool IsBoardCondition(StoryCondition condition) => condition.Type switch
        {
            "all" or "any" => condition.Conditions!.All(IsBoardCondition),
            "not" => IsBoardCondition(condition.Condition!),
            "round" or "timing" or "moveAction" or "storySignal" or "manual" => false,
            "figure" => condition.ByActor != true && condition.State is not ("entered" or "interacted"),
            "door" => condition.State is not ("opened" or "interacted"),
            "token" => condition.State is "present" or "faceUp" or "controlled" or "inside"
                || condition.State == "carried" && condition.ByActor != true,
            "event" => condition.Timing != "now",
            _ => true
        };

        private bool ValidInteractionCheck(StoryInteractionCheck check, string kind)
        {
            var token = kind == "token";
            if (check.Reveal is not (null or "before" or "beforePublic" or "passed") || check.Reveal is not null && !token
                || check.Penalty is { } penalty && (penalty.Distance < 0 || penalty.Successes <= 0
                    || penalty.Figure is null || !ValidInteractionFigure(penalty.Figure))
                || check.TargetAdjacentModifiers is { } modifiers && (!token || modifiers.Length == 0
                    || modifiers.Any(item => item is not { Figure: not null, Delta: not 0 }
                        || !ValidInteractionFigure(item.Figure)))
                || check.ThreatResponse is { } response && (response.Cost <= 0 || response.Penalty <= 0)
                || check.StrainBonus is { } bonus && (bonus.Cost <= 0 || bonus.Successes <= 0)
                || check.DamagePerSuccess is { } damage && (kind != "figure" || damage <= 0)
                || check.StrainReroll is <= 0
                || check.StrainRerollLimit is { } limit && (limit <= 0 || check.StrainReroll is null))
                return false;
            return check.ByTokenDef is { } options
                ? token && !check.CombineAttributes && check.Attributes is null
                    && check.RequiredSuccesses is null or 0 && options.Count > 0
                    && check.RequiredSuccessesDelta.ValueKind == JsonValueKind.Undefined
                    && options.All(item => tokenDefs.Contains(item.Key) && item.Value is { RequiredSuccesses: > 0 } test
                        && !string.IsNullOrWhiteSpace(test.Attribute))
                : check is { RequiredSuccesses: >= 0, Attributes: { Length: > 0 } attributes }
                    && (check.RequiredSuccessesDelta.ValueKind == JsonValueKind.Undefined || ValidAmount(check.RequiredSuccessesDelta))
                    && attributes.All(attribute => !string.IsNullOrWhiteSpace(attribute))
                    && attributes.Distinct().Count() == attributes.Length;
        }

        private bool ValidInteractionFigure(StoryInteractionFigure? figure) => figure is null
            || (figure.Seat is null || IsSeat(figure.Seat))
                && (figure.GroupRef is null || ValidGroup(figure.GroupRef, null))
                && (figure.ReservationIds is null || ValidNonEmptyIds(figure.ReservationIds))
                && (figure.UnitDefId is null || units.ContainsKey(figure.UnitDefId))
                && (figure.Carries is null || ValidTokenRefs(figure.Carries))
                && (figure.CarriesNoneOf is null || ValidTokenRefs(figure.CarriesNoneOf))
                && (figure.MarkerCount is null || ValidInteractionMarkerCount(figure.MarkerCount))
                && (figure.Tags is null || ValidTags(figure.Tags))
                && (figure.TagsAny is null || ValidTags(figure.TagsAny));

        private static bool HasInteractionFigureSelector(StoryInteractionFigure figure) =>
            figure.Seat is not null || figure.GroupRef is not null || figure.ReservationIds is not null
            || figure.UnitDefId is not null || figure.Hero is not null || figure.Wounded is not null
            || figure.Incapacitated is not null || figure.Small is not null
            || figure.Carries is not null || figure.CarriesNoneOf is not null || figure.MarkerCount is not null
            || figure.Tags is not null || figure.TagsAny is not null;

        private static bool ValidInteractionMarkerCount(StoryInteractionMarkerCount count) =>
            !string.IsNullOrWhiteSpace(count.MarkerId)
            && (count.Min is not null || count.Max is not null)
            && (count.Min ?? 0) >= 0 && (count.Min ?? 0) <= (count.Max ?? int.MaxValue);

        private static bool ValidTags(string[] tags) => tags.Length > 0
            && tags.All(tag => !string.IsNullOrWhiteSpace(tag)) && tags.Distinct().Count() == tags.Length;

        public void ValidateRewards(Reward[]? rewards) =>
            Require((rewards ?? []).All(reward => reward is not null && IsSeat(reward.Seat)
                && !string.IsNullOrWhiteSpace(reward.Name)
                && reward.Kind is "value" or "item" or "note" or "agendaDraw" or "earnedVillain"
                && (reward.Kind is "note" or "earnedVillain" || reward.Amount is not null)
                && (reward.OptionalAgendaDraw is null || reward.Kind == "agendaDraw")
                && (reward.Kind != "agendaDraw" || reward.Seat == "p1" && reward.Amount > 0
                    && reward.Unit is null or "fixed" && reward.CardDefId is null)
                && (reward.Kind != "earnedVillain" || reward.Seat == "p1"
                    && reward.UnitDefId is not null && units.TryGetValue(reward.UnitDefId, out var earned)
                    && earned.Side == "p1" && earned.Mode is null or "campaign"
                    && reward.Amount is null or 1 && reward.Unit is null or "fixed"
                    && reward.TrackerId is null && reward.Step is null && reward.CardDefId is null
                    && reward.Group is null && reward.Resource is null && reward.HeroId is null
                    && reward.HeroUnitDefId is null && reward.ChooseHero is null && reward.MayDefer is null
                    && reward.Text is null && reward.TextZh is null)
                && (reward.UnitDefId is null || reward.Kind == "earnedVillain")
                && (reward.CardDefId is null || cards.Contains(reward.CardDefId))
                && (reward.ChooseCardDefIds is null || reward.Kind == "item" && reward.CardDefId is null
                    && reward.Amount is null or 1 && reward.Unit is null or "fixed"
                    && reward.HeroId is null && reward.HeroUnitDefId is null && reward.ChooseHero is null
                    && reward.MayDefer is null && reward.ChooseCardDefIds.Length > 1
                    && reward.ChooseCardDefIds.Distinct().Count() == reward.ChooseCardDefIds.Length
                    && reward.ChooseCardDefIds.All(id => id is not null && cards.Contains(id)))
                && (reward.Resource is null || reward.Kind == "value" && (reward.Resource, reward.Seat) is
                    ("xp", _) or ("credits", "p2") or ("influence", "p1"))
                && (reward.HeroUnitDefId is null || units.ContainsKey(reward.HeroUnitDefId)
                    && reward.Seat == "p2" && (reward.CardDefId is not null || reward.Resource == "xp"))
                && (reward.HeroId is null || reward.HeroUnitDefId is null)
                && (reward.HeroId is null && reward.HeroUnitDefId is null && reward.ChooseHero != true || reward.Seat == "p2"
                    && (reward.CardDefId is not null || reward.Resource == "xp")
                    && reward.Unit != "eachHero" && (reward.HeroId is null && reward.HeroUnitDefId is null || reward.ChooseHero != true))
                && (reward.MayDefer != true || reward.CardDefId is not null || reward.Resource is not null)
                && (reward.Resource != "xp" || reward.Seat != "p2"
                    || reward.HeroId is not null || reward.HeroUnitDefId is not null || reward.ChooseHero == true || reward.Unit == "eachHero")
                && reward.Unit is null or "fixed" or "perHero" or "eachHero" or "perTrackerStep"
                && (reward.Unit != "perTrackerStep" || reward.Step > 0 && reward.TrackerId is not null && trackers.Contains(reward.TrackerId))
                && (reward.When is null || ValidCondition(reward.When))), $"场景 {scenario.Id} 的奖励无效");

        private void AddTokenRef(string? id) =>
            Require(!string.IsNullOrWhiteSpace(id) && tokenRefs.Add(id), $"场景 {scenario.Id} 的标记物 ref 缺失或重复");

        private void ValidateStage(StoryMapStage stage)
        {
            regions.UnionWith(Ids(stage.Regions ?? [], region => region.Id));
            Ids(stage.Doors ?? [], door => door.Id);
            var edges = stage.Map.Edges.Where(edge => edge.Kind == "door").ToDictionary(edge => edge.Id);
            var usedEdges = new HashSet<string>();
            Require((stage.Doors ?? []).All(door => door.EdgeIds is { Length: > 0 }
                && door.EdgeIds.All(id => edges.ContainsKey(id) && usedEdges.Add(id))
                && AttackableOptions.Valid(door.Attackable, dice)
                && (door.Attackable.ValueKind != JsonValueKind.Undefined
                    || door.EdgeIds.All(id => AttackableOptions.Same(edges[door.EdgeIds[0]].Attackable, edges[id].Attackable)))
                && (door.Locked is not null || door.EdgeIds.Select(id => edges[id].Locked == true).Distinct().Count() == 1)
                && (door.OpenSeats?.All(IsSeat) ?? door.EdgeIds.All(id =>
                    DoorObjects.SameOpeningSeats(edges[door.EdgeIds[0]].OpenSeats, edges[id].OpenSeats)))
                && (!edges.ContainsKey(door.Id) || door.EdgeIds.Contains(door.Id))),
                $"场景 {scenario.Id} 的地图阶段 {stage.Id} 门边、攻击初值或开门座位无效");
            Require((stage.Regions ?? []).All(region => (ValidCells(stage.Map, region.Cells)
                    || region.Cells is { Length: 0 } && (region.TokenDefId is not null
                        || region.DeploymentUnitDefIds is not null && region.Deployment is null))
                && (region.Deployment is null || IsSeat(region.Deployment.Seat))
                && (!region.PreventMovementExit || region.TokenDefId is null)
                && (region.ConfinedUnitDefIds is null || region.TokenDefId is null
                    && region.ConfinedUnitDefIds is { Length: > 0 } confined
                    && confined.All(id => id is not null && units.ContainsKey(id)))
                && (region.SpeedBonusBySeat is null || region.TokenDefId is null
                    && region.SpeedBonusBySeat is { Count: > 0 } bonuses && bonuses.Keys.All(IsSeat))
                && (region.VoluntaryMovementDirections is null || region.TokenDefId is null
                    && region.VoluntaryMovementDirections is { Count: > 0 } directionsBySeat
                    && directionsBySeat.All(entry => IsSeat(entry.Key) && entry.Value is { Length: > 0 }
                        && entry.Value.All(direction => direction is [>= -1 and <= 1, >= -1 and <= 1]
                            && direction is not [0, 0])))
                && (region.TokenDefId is null || region.Deployment is not null && tokenDefs.Contains(region.TokenDefId))
                && (!region.DeploymentExemptMobile || region.DeploymentUnitDefIds is not null)
                && (region.DeploymentUnitDefIds is null || region.TokenDefId is null
                    && region.DeploymentUnitDefIds is { Length: > 0 } unitIds
                    && unitIds.All(id => id is not null && units.ContainsKey(id))
                    && unitIds.Distinct().Count() == unitIds.Length)),
                $"场景 {scenario.Id} 的地图阶段 {stage.Id} 区域坐标或座位无效");
            var hidden = (stage.Regions ?? []).Where(region => region.Hidden).ToArray();
            Require((stage.Regions ?? []).All(region => region.MapImageIndices is null || region.Hidden)
                && hidden.All(region => region.Cells.Length > 0 && region.TokenDefId is null)
                && StoryMapReveal.HiddenCells(hidden).Count == hidden.Sum(region => region.Cells.Length)
                && hidden.SelectMany(region => region.MapImageIndices ?? []).All(index => index >= 0 && index < stage.Map.Images.Length),
                $"场景 {scenario.Id} 的地图阶段 {stage.Id} 隐藏区域格子重叠或贴图引用无效");
        }

        private void ValidateActions(StoryAction[]? actions, IEnumerable<StoryMapStage> allowedStages, string label, bool setup = false)
        {
            foreach (var action in actions ?? [])
                Require((action.Placement is null || action.Type is "deploy" or "ally.deploy" or "deploy.defeated" or "deploy.reserved" or "hero.place"
                        or "figure.place" or "token.place" or "token.move")
                    && (action.Placement?.IgnoreTerrain != true || action.Type == "token.move")
                    && (action.Placement?.PushSpaces is null || action.Type == "token.move")
                    && (action.DamageDice is null || action is { Type: "figure.adjust", Damage: null }
                        && (action.ByActor || action.ChooseSeat is not null)
                        && action.DamageDice.Length is > 0 and <= 100 && action.DamageDice.All(dice.Contains))
                    && (!action.IncludeOpeningAlly || !setup && action is
                        { Type: "hero.place", OffMapOnly: true, HeroId: null, UnitDefId: null, Damage: null })
                    && (setup || action.Type != "ally.reserve")
                    && (!setup || action.Type != "hero.assignRole")
                    && ValidAction(action, allowedStages), $"场景 {scenario.Id} 的{label}动作 {action.Type} 无效或引用不存在");
        }

        private static bool ValidCells(MapDef map, int[][]? cells) => cells is { Length: > 0 }
            && cells.All(cell => cell is { Length: 2 } && IsPlayableCell(map, cell[0], cell[1]));

        private static bool ValidPlacement(StoryMapStage stage, string? regionId, int[][]? cells) =>
            (regionId is null || stage.Regions?.Any(region => region.Id == regionId) == true)
            && (cells is null || ValidCells(stage.Map, cells));

        private bool ValidDeploy(StoryAction action, IEnumerable<StoryMapStage> allowedStages)
        {
            if (action.GroupRef is null || !groups.TryGetValue(action.GroupRef, out var group))
                return false;
            var cells = action.Cells ?? (action.RegionId is null ? group.Cells : null);
            var regionId = action.RegionId ?? (action.Cells is null ? group.RegionId : null);
            return action.Placement is { } placement
                ? !placement.AllowOccupied && placement.Seat == group.Seat && action.RegionId is null && action.Cells is null
                    && ValidDynamicPlacement(placement, allowedStages, deploy: true,
                        deploymentSize: action.Type == "deploy" ? units[group.UnitDefId].Figures : null)
                : allowedStages.Any(stage => ValidPlacement(stage, regionId, cells));
        }

        private bool ValidDynamicPlacement(StoryPlacementDef placement, IEnumerable<StoryMapStage> allowedStages,
            bool deploy = false, bool placeToken = false, int? deploymentSize = null, bool placeFigures = false,
            bool reserved = false)
        {
            if (!IsSeat(placement.Seat)
                || placement.StrictRegion && placement.RegionId is null
                || placement.VisibleFromSeat is not null && !IsSeat(placement.VisibleFromSeat)
                || (placement.Origin is not null) != (placement.Within.HasValue || placement.Nearest)
                || placement.Within < 0
                || (placement.Origin?.Kind == "deploymentRegions") != (placement.Origin?.RegionIds is not null)
                || placement.Origin is { Cells: not null, Kind: not ("figureCells" or "splitCells") }
                || placement.Origin is { NearestToOpenedDoor: true, Kind: not "deploymentRegions" }
                || placement.Origin is { PerGroup: true } origin && (!reserved || origin.Kind != "deploymentRegions")
                || placement.MinDistance is { } min && (placement.Within is not { } max || min < 0 || min > max))
                return false;

            return allowedStages.Any(stage =>
                (placement.RegionId is null || stage.Regions?.Any(region => region.Id == placement.RegionId
                    && (placement.ActiveDeployment != true || region.Deployment?.Seat == placement.Seat)) == true)
                && (placement.Origin switch
                {
                    null => true,
                    { Kind: "cell", Ref: null, Cell: [var x, var y] } => IsPlayableCell(stage.Map, x, y),
                    { Kind: "figureCells", Ref: null, Cell: null, Cells: { } cells } =>
                        placement.Nearest && cells.Length == deploymentSize && ValidCells(stage.Map, cells),
                    { Kind: "splitCells", Ref: null, Cell: null, Cells: { Length: > 1 } cells } =>
                        placeFigures && placement.Nearest && ValidCells(stage.Map, cells),
                    { Kind: "activeDeployment", Ref: null, Cell: null } =>
                        deploy && placement.Nearest || placeToken && placement.Within.HasValue && !placement.Nearest,
                    { Kind: "region", Ref: { } regionId, Cell: null } =>
                        deploy && placement.Nearest && placement.RegionId is null && placement.ActiveDeployment != true
                        && stage.Regions?.Any(region => region.Id == regionId && region.Cells.Length > 0) == true,
                    { Kind: "deploymentRegions", Ref: null, Cell: null, RegionIds: { Length: > 0 } regionIds } =>
                        deploy && placement.Nearest && ValidNonEmptyIds(regionIds)
                        && regionIds.All(id => stage.Regions?.Any(region => region.Id == id
                            && region.Deployment?.Seat == placement.Seat && region.Cells.Length > 0) == true),
                    { Kind: "token", Cell: null } source => Has(tokenRefs, source.Ref),
                    { Kind: "door", Ref: { } id, Cell: null } => HasDoor(stage, id),
                    { Kind: "openedDoor", Cell: null } source => source.Ref is null || HasDoor(stage, source.Ref),
                    { Kind: "defeatedGroup", Cell: null } source => source.Ref is not null && groups.ContainsKey(source.Ref),
                    _ => false
                }));
        }

        private static bool ValidNonEmptyIds(string[] ids) => ids.Length > 0
            && ids.All(id => !string.IsNullOrWhiteSpace(id)) && ids.Distinct().Count() == ids.Length;

        private static bool ValidObjective(Objective? objective) => objective is not null && IsSeat(objective.Seat)
            && (objective.ProgressKinds is null || objective.ProgressKinds.All(kind =>
                kind is "removed" or "wounded" or "tracker" or "checked" or "retainedSuccesses" or "inside" or "nearby"))
            && IsAudience(objective.Audience) && !string.IsNullOrWhiteSpace(objective.Id) && !string.IsNullOrWhiteSpace(objective.Text);

        private bool ValidCondition(StoryCondition? condition) => (condition?.InteractionId is null
            || condition is { Type: "token", State: "interacted" }
                && script.Interactions?.Any(item => item.Id == condition.InteractionId && item.Target.Kind == "token") == true)
            && condition?.Type switch
        {
            "all" or "any" => condition.Conditions is { Length: > 0 } && condition.Conditions.All(ValidCondition),
            "not" => ValidCondition(condition.Condition),
            "round" => condition.Timing is "start" or "end" or "statusStart"
                && (condition.RoundOffset is null
                    ? condition.EventId is null && (condition.Rounds is null || condition.Rounds.All(round => round > 0))
                    : condition.RoundOffset >= 0 && condition.Rounds is null && Has(events, condition.EventId)),
            "timing" => StoryBatch.IsStoryTiming(condition.Timing),
            "moveAction" => condition.Seat is null || IsSeat(condition.Seat),
            "storySignal" => !string.IsNullOrWhiteSpace(condition.Id),
            "door" => (condition.DoorId is null || stages.Values.Any(stage => HasDoor(stage, condition.DoorId)))
                && condition.State is "opened" or "interacted" or "open" or "closed" or "removed"
                && condition.Count is null or > 0 && (condition.State != "interacted" || condition.Count is null),
            "token" => (condition.Refs is { Length: > 0 } && condition.Refs.All(tokenRefs.Contains)
                    || condition.Refs is null && condition.DefId is not null
                        && condition.State is "present" or "faceUp" or "interacted" or "inside")
                && ValidReason(condition.Reason) && (condition.Seat is null || IsSeat(condition.Seat)) && condition.MinCount is null or > 0
                && (condition.Passed is null || condition.State == "checked")
                && (condition.AdjacentToRefs is null || condition.State == "adjacent")
                && (condition.DefId is null || tokenDefs.Contains(condition.DefId)
                    && (condition.State is "interacted" or "flipped" or "faceUp" or "present"
                        || condition.State == "inside" && condition.Refs is null))
                && (condition.State switch
                {
                    "inside" or "entered" => Has(regions, condition.RegionId) && condition.Seat is null
                        && condition.Reason is null && condition.Selector is null
                        && condition.Nearby is null && condition.ByActor is null && condition.Within is null,
                    "adjacent" => ValidTokenRefs(condition.AdjacentToRefs) && condition.Seat is null
                        && condition.Reason is null && condition.Selector is null && condition.GroupRef is null
                        && condition.Nearby is null && condition.ByActor is null && condition.RegionId is null
                        && condition.Within is null && condition.Op is null && condition.Value.ValueKind == JsonValueKind.Undefined,
                    "controlled" => IsSeat(condition.Seat) && condition.DefId is null
                        && condition.Reason is null && condition.GroupRef is null && condition.Selector is null
                        && condition.Nearby is null && condition.ByActor is null && condition.RegionId is null
                        && condition.Within is null && condition.Op is null && condition.Value.ValueKind == JsonValueKind.Undefined,
                    "carried" => ValidCarrierSelector(condition.Selector)
                        && (condition.RegionId is null || Has(regions, condition.RegionId))
                        && (condition.Nearby is null || condition.Nearby is { Distance: >= 0, Figure: not null } nearby
                            && ValidInteractionFigure(nearby.Figure)),
                    "checked" => ValidCarrierSelector(condition.Selector) && condition.MinCount is null or 1
                        && condition.Reason is null && condition.Nearby is null && condition.ByActor is null
                        && condition.RegionId is null && condition.Within is null,
                    "pickedUp" => ValidCarrierSelector(condition.Selector)
                        && condition.RegionId is null && condition.Nearby is null && condition.ByActor is null,
                    "interacted" => condition.Nearby is null || condition.Nearby is { Distance: >= 0, Figure: not null } interactionNearby
                        && ValidInteractionFigure(interactionNearby.Figure),
                    "attached" => ValidGroup(condition.GroupRef, null),
                    "flipped" or "removed" or "present" or "faceUp" => true,
                    _ => false
                }),
            "occupied" => condition.Within is null && ValidPosition(condition.RegionId, condition.Refs, null),
            "figure" => ValidSelector(condition.Selector)
                && (condition.ByActor != true || condition.State == "inside" && condition.Op is null
                    && condition.Selector!.Match != "all")
                && (condition.Op is null || condition.Op is "eq" or "gte" or "lte" && condition.Number is >= 0
                    && condition.Selector!.Match is null)
                && (condition.State switch
            {
                "entered" or "inside" => ValidPosition(condition.RegionId, condition.Refs, condition.Within),
                "adjacent" => condition.Within is null && ValidPosition(condition.RegionId, condition.Refs, null),
                "lineOfSight" => ValidTokenRefs(condition.Refs)
                    && condition.RegionId is null && condition.Within is null,
                "deployed" or "defeated" or "setAside" or "wounded" or "withdrawn" or "evacuated" => true,
                "heroCardsReleased" => condition.Selector?.Heroes == true,
                "interacted" => condition.Selector?.Match != "all" && (condition.Seat is null || IsSeat(condition.Seat)),
                _ => false
            }),
            "compareFigureCounts" => condition.Op is "eq" or "gt" or "gte" or "lt" or "lte"
                && condition.Value.ValueKind == JsonValueKind.Undefined
                && condition.Left is { } left && ValidFigureCount(left)
                && condition.Right is { } right && ValidFigureCount(right),
            "tracker" => Has(trackers, condition.Id) && condition.Op is "eq" or "gte" or "lte" && condition.Number is not null,
            "figureDamage" => ValidSelector(condition.Selector)
                && condition.Op is "eq" or "gte" or "lte" && condition.Number is >= 0,
            "retainedSuccesses" => condition.Target is { Kind: "token", Ref: { } reference }
                && ValidObjectTarget(condition.Target, stages.Values)
                && condition.Op is "eq" or "gte" or "lte" && condition.Number is >= 0
                && script.Interactions?.Any(item => item.Id == condition.Id && item.Target.Kind == "token"
                    && (item.Target.Ref == reference || item.Target.Refs?.Contains(reference) == true)
                    && item.Check is { SharedProgress: false, OncePerTarget: false, DamagePerSuccess: null,
                        RetainSuccesses: not false }) == true,
            "objectDamage" => ValidObjectTarget(condition.Target, stages.Values)
                && (condition.Number is >= 0 && condition.Op is "eq" or "gte" or "lte"
                    || condition.UsesHealth && condition.Op == "gte"),
            "event" => Has(events, condition.EventId) && condition.Timing is null or "ever" or "thisRound" or "now",
            "result" => Has(results, condition.ResultId),
            "storybook" => Has(books, condition.StorybookId),
            "offsetClear" => condition.EventId is not null && script.Events.Any(item => item.Id == condition.EventId
                && item.Actions is [{ Type: "map.switch", OffsetRegionId: not null, NearestLanding: false,
                    DepartingRegionId: null }, ..]),
            "mapStage" => condition.StageId is not null && stages.ContainsKey(condition.StageId),
            "region" => condition.State == "revealed" && condition.RegionId is { } regionId
                && stages.Values.Any(stage => stage.Regions?.Any(region => region.Id == regionId && region.Hidden) == true),
            "manual" => true,
            _ => false
        };

        private bool ValidPosition(string? regionId, string[]? refs, int? within) =>
            within is null or >= 0 && (refs is null ? Has(regions, regionId) : regionId is null && ValidTokenRefs(refs));

        private bool ValidTokenRefs(string[]? refs) => refs is { Length: > 0 } && refs.All(tokenRefs.Contains);

        private bool ValidCarrierSelector(FigureSelector? selector) =>
            selector is null || selector.Match != "all" && ValidSelector(selector);

        private bool ValidSelector(FigureSelector? selector)
        {
            if (selector is null || selector.Match is not (null or "any" or "all")
                || selector.ClaimedRef is not null && !tokenRefs.Contains(selector.ClaimedRef)
                || selector.CarryingRef is not null && !tokenRefs.Contains(selector.CarryingRef))
                return false;
            if (selector.HeroRole is { } role)
                return selector.GroupRef is null && selector.UnitDefId is null && selector.Index is null
                    && selector.Seat is null && selector.Heroes != false
                    && script.Events.Any(e => e.Actions?.Any(a => a.Type == "hero.assignRole" && a.Id == role) == true);
            if (selector.GroupRef is not null)
                return selector.UnitDefId is null && selector.Heroes != true && ValidGroup(selector.GroupRef, selector.Index);
            if (selector.UnitDefId is not null)
                return selector.Heroes != true && units.ContainsKey(selector.UnitDefId) && (selector.Seat is null || IsSeat(selector.Seat));
            return selector.Heroes == true || selector.Index is null
                && (IsSeat(selector.Seat) || selector.CarryingRef is not null || selector.ClaimedRef is not null && selector.Seat is null);
        }

        private static bool IsGroupOwner(string? owner) => IsSeat(owner) || owner == "neutral";

        private bool ValidSingleFigureGroup(string? reference) => reference is not null
            && groups.TryGetValue(reference, out var group) && units[group.UnitDefId].Figures == 1;

        private bool ValidGroup(string? groupRef, int? index) => groupRef is not null && groups.TryGetValue(groupRef, out var group)
            && (index is null || index > 0 && index <= units[group.UnitDefId].Figures);

        private bool ValidAction(StoryAction action, IEnumerable<StoryMapStage> allowedStages) => action.Type switch
        {
            "ally.reserve" => !string.IsNullOrWhiteSpace(action.ReservationId)
                && script.Setup?.Actions?.Count(a => a.Type == "ally.reserve" && a.ReservationId == action.ReservationId) == 1
                && action.UnitDefIds is { } ids && ValidNonEmptyIds(ids)
                && ids.All(id => units.TryGetValue(id, out var u) && u is { Side: "p1", Mode: not "skirmish", Unique: true, Figures: 1 }),
            "ally.deploy" => action.ReservationId is not null && script.Setup?.Actions?.Any(a =>
                    a.Type == "ally.reserve" && a.ReservationId == action.ReservationId) == true
                && action.Placement is { Seat: "p2", AllowOccupied: false } allyPlacement
                && action.Cells is null && action.RegionId is null
                && ValidDynamicPlacement(allyPlacement, allowedStages, deploy: true),
            "deploy" => ValidDeploy(action, allowedStages),
            "deploy.defeated" => action.Index is not null && ValidGroup(action.GroupRef, action.Index)
                && action.Placement is not null && ValidDeploy(action, allowedStages),
            "figure.recover" => ValidGroup(action.GroupRef, action.Index),
            "deploy.addOpen" => action.GroupRef is { } reference
                && groups.GetValueOrDefault(reference) is { Seat: "p1", Reserve: true },
            "deploy.reserved" => !string.IsNullOrWhiteSpace(action.ReservationId)
                && action.Cells is null && (action.Placement is { } placement
                    ? action.RegionId is null && placement is { Seat: "p1", AllowOccupied: false }
                        && ValidDynamicPlacement(placement, allowedStages, deploy: true, reserved: true)
                    : allowedStages.Any(stage => stage.Regions?.Any(region => region.Id == action.RegionId) == true)),
            "deploy.openWindow" => action.MaxGroups is null or > 0
                && (action.WindowCosts is not { } costs
                    || (costs.Deploy is not null || costs.Reinforce is not null || costs.UnusedThreat is not null)
                    && costs.Deploy is not < 0
                    && (costs.Reinforce is null || action.AllowReinforcement && costs.Reinforce >= 0)
                    && (costs.UnusedThreat is null || costs.UnusedThreat > 0 && action.MaxGroups is not null))
                && (action.NearestToClaimedTokenRefs is null && action.RegionIds is null
                    || ValidTokenRefs(action.NearestToClaimedTokenRefs) && action.RegionId is null
                        && action.RegionIds is { Length: > 0 } points && points.All(id =>
                            allowedStages.Any(stage => stage.Regions?.Any(region => region.Id == id
                                && region.Deployment?.Seat == "p1" && region.Cells.Length > 0) == true)))
                && (!(action.AllowInactiveRegion || action.StrictRegion) || action.RegionId is not null)
                && (action.UnitDefIds is null || action.UnitDefIds is { Length: > 0 } && action.UnitDefIds.All(units.ContainsKey))
                && (action.ExcludeUnitDefIds ?? []).All(units.ContainsKey)
                && (action.RegionId is null || allowedStages.Any(stage => stage.Regions?.Any(region =>
                    region.Id == action.RegionId && region.Deployment?.Seat == "p1") == true)),
            "status.setRules" => action.IncreaseThreat is not null || action.OptionalDeployment is not null,
            "region.reveal" => action.RegionId is { } regionId
                && allowedStages.Any(stage => stage.Regions?.Any(region => region.Id == regionId && region.Hidden) == true),
            "figure.test" => ValidFigureTestSelector(action)
                && action.Test is { RequiredSuccesses: > 0 } test && !string.IsNullOrWhiteSpace(test.Attribute)
                && (test.OnSuccessEventId is not null || test.OnFailureEventId is not null)
                && ValidFollowEvent(test.OnSuccessEventId) && ValidFollowEvent(test.OnFailureEventId),
            "figure.testTargets" => ValidFigureTestTargets(action),
            "waitForInsertedActions" => true,
            "figure.replace" => action.DefId is { } tokenDefinition
                ? Has(tokenDefs, tokenDefinition) && Has(tokenRefs, action.Ref)
                    && (action.GroupRef is null || action.SourceGroupRef is null)
                    && (action.SourceGroupRef is null || ValidSingleFigureGroup(action.SourceGroupRef))
                    && (action.Audience is null || IsAudience(action.Audience))
                : ValidSingleFigureGroup(action.GroupRef) && action.GroupRef != action.SourceGroupRef
                    && (action.SourceTokenRef is null
                        ? action.SourceGroupRef is null || ValidSingleFigureGroup(action.SourceGroupRef)
                        : Has(tokenRefs, action.SourceTokenRef) && action.SourceGroupRef is null)
                    && (action.Owner is null || IsGroupOwner(action.Owner)),
            "group.setOwner" => ValidGroup(action.GroupRef, null) && IsGroupOwner(action.Owner),
            // 棋子留在原地，人数和底座必须一致。
            "group.changeUnit" => ValidGroup(action.GroupRef, null) && action.UnitDefId is { } changed
                && units.TryGetValue(changed, out var replacement) && units[groups[action.GroupRef!].UnitDefId] is var original
                && replacement.Id != original.Id && replacement.Figures == original.Figures && replacement.Size == original.Size,
            "figure.evacuate" => action.Selector is { Match: null or "entered" } exitSelector
                && ValidSelector(exitSelector with { Match = null })
                && (action.MovementCost is null or > 0)
                && ValidPosition(action.RegionId, action.Refs, action.Within),
            "region.setActive" => action.Active is not null
                && allowedStages.Any(stage => stage.Regions?.Any(region => region.Id == action.RegionId) == true),
            "token.place" => Has(tokenDefs, action.DefId) && IsAudience(action.Audience)
                && AttackableOptions.Valid(action.Attackable, dice)
                && (action.Placement is { } placement
                    ? action.X is null && action.Y is null && StoryVisibility.Allows(action.Audience, placement.Seat)
                        && ValidDynamicPlacement(placement, allowedStages, placeToken: true)
                    : action.X is { } x && action.Y is { } y && allowedStages.Any(stage => IsPlayableCell(stage.Map, x, y))),
            "token.move" => Has(tokenRefs, action.Ref)
                && action.X is null && action.Y is null && action.Placement is { } movePlacement
                && (movePlacement.PushSpaces is null || movePlacement is { PushSpaces: >= 0, IgnoreTerrain: false })
                && ValidDynamicPlacement(movePlacement, allowedStages),
            "hero.assignRole" => !string.IsNullOrWhiteSpace(action.Id) && !string.IsNullOrWhiteSpace(action.RoleLabel)
                && (action.ChooseSeat is null || IsSeat(action.ChooseSeat)),
            "hero.place" => action.Placement is { Seat: "p2", AllowOccupied: false } heroPlacement
                && (action.UnitDefId is null || units.ContainsKey(action.UnitDefId))
                && (action.HeroId is null || !string.IsNullOrWhiteSpace(action.HeroId))
                && action.Damage is null or >= 0
                && ValidDynamicPlacement(heroPlacement, allowedStages),
            "figure.place" => action.Placement is { AllowOccupied: false } figurePlacement
                && (action.Selector is null || ValidSelector(action.Selector) && action.Selector.Match is null)
                && (!action.OffMapOnly || action.Selector is { OnMap: false })
                && ValidDynamicPlacement(figurePlacement, allowedStages, placeFigures: true),
            "object.set" => ValidObjectTarget(action.Target, allowedStages) && AttackableOptions.Valid(action.Attackable, dice)
                && (action.Locked is null || action.Target!.Kind == "door")
                && (action.HealthDelta.ValueKind == JsonValueKind.Undefined
                    || action.Attackable.ValueKind != JsonValueKind.Null && ValidAmount(action.HealthDelta))
                && (action.Locked is not null || action.Attackable.ValueKind != JsonValueKind.Undefined
                    || action.HealthDelta.ValueKind != JsonValueKind.Undefined),
            "token.assign" => action.Refs is { } refs && ValidTokenRefs(refs) && refs.Distinct().Count() == refs.Length
                && action.DefIds is { } definitions && definitions.Length == refs.Length
                && definitions.All(def => Has(tokenDefs, def)),
            "token.reveal" => action.Ref is null || Has(tokenRefs, action.Ref),
            "token.remove" => (action.Ref is null || Has(tokenRefs, action.Ref)) && ValidReason(action.Reason),
            "token.flip" => Has(tokenRefs, action.Ref) && ValidReason(action.Reason),
            "token.carry" => IsAudience(action.Audience) && IsAudience(action.DropAudience)
                && (action.ByActor
                    ? Has(tokenRefs, action.Ref) && action.Refs is null && action.GroupRef is null && action.Index is null
                    : action.Refs is null ? Has(tokenRefs, action.Ref) && ValidGroup(action.GroupRef, action.Index)
                    : action.Ref is null && ValidTokenRefs(action.Refs)
                        && (action.GroupRef is null ? action.Index is null : ValidGroup(action.GroupRef, action.Index))),
            "token.claim" or "token.moveEach" => IsSeat(action.ChooseSeat)
                && (action.Type == "token.claim" ? action.Spaces is null : action.Spaces is > 0)
                && action.TokenOptions is { Length: > 0 } options
                && options.All(o => o is not null && Has(tokenRefs, o.Ref)
                    && (o.When is null || ValidCondition(o.When) && IsBoardCondition(o.When)))
                && options.Select(o => o.Ref).Distinct().Count() == options.Length,
            "token.dropOn" => Has(tokenRefs, action.Ref) && ValidTokenRefs(action.Refs)
                && !action.Refs!.Contains(action.Ref!) && action.ChooseSeat is null && action.Selector is null,
            "token.consume" => ValidTokenRefs(action.Refs)
                && ValidCarrierSelector(action.Selector) && ValidReason(action.Reason)
                && (action.ChooseSeat is null || IsSeat(action.ChooseSeat)) && action.Damage is null or >= 0,
            "token.attachToGroup" => ValidTokenRefs(action.Refs) && ValidGroup(action.GroupRef, null),
            "token.settleGroup" => ValidGroup(action.GroupRef, action.Index)
                && (action.Index is not null || ValidSingleFigureGroup(action.GroupRef))
                && ValidTokenRefs(action.Refs) && ValidReason(action.Reason) && action.Damage is >= 0
                && (long)action.Damage.Value * action.Refs!.Length <= int.MaxValue,
            "door.set" => action.State is "open" or "closed" or "removed"
                && allowedStages.Any(stage => stage.Doors?.Any(door => door.Id == action.DoorId) == true),
            "door.restore" => action.State is null or "open" or "closed"
                && (action.DoorId is null || allowedStages.Any(stage => HasDoor(stage, action.DoorId))),
            "map.edge.set" => action.State is "present" or "removed"
                && allowedStages.Any(stage => stage.Map.Edges.Any(edge => edge.Id == action.EdgeId && edge.Kind != "door")),
            "tracker.set" => Has(trackers, action.Id) && ValidAmount(action.Value),
            "tracker.adjust" => Has(trackers, action.Id)
                && (action.FigureCount is { } count
                    ? action.Delta.ValueKind == JsonValueKind.Undefined && action.CardCount is null
                        && ValidFigureCount(count)
                    : action.CardCount is { } cards
                        ? action.Delta.ValueKind == JsonValueKind.Undefined && ValidCardCount(cards)
                        : ValidAmount(action.Delta)),
            "tracker.blockIncrease" => Has(trackers, action.Id) && action.Active is not null,
            "figure.grantMovement" => ValidSelector(action.Selector) && action.Selector!.Match is null
                && action.MinDistance is null or > 0
                && Has(regions, action.RegionId) && action.MovementPoints.ValueKind != JsonValueKind.Undefined
                && ValidMovementPoints(action.MovementPoints)
                && (action.ChooseSeat is null || IsSeat(action.ChooseSeat))
                && (!action.CountSpaces || action.ChooseSeat is not null)
                && (action.RequireAdjacent is null || action.RequireAdjacent.Match is null
                    && ValidSelector(action.RequireAdjacent))
                && (action.ReduceByAdjacent is null || action.ReduceByAdjacent.Match is null
                    && ValidSelector(action.ReduceByAdjacent)),
            "moveAction.reducePoints" => action.Value.ValueKind == JsonValueKind.Number
                && action.Value.TryGetInt32(out var reduction) && reduction > 0,
            "figure.adjust" => action.ByActor ? ValidActorAdjustment(action) : action.ChooseSeat is not null
                ? IsSeat(action.ChooseSeat) && action.Selector is { Match: null or "all" }
                    && ValidSelector(action.Selector) && action.GroupRef is null && action.Index is null
                    && action.Damage is null or >= 0 && action.Strain is null or >= 0
                    && ValidMovementPoints(action.MovementPoints)
                    && (action.ConditionsAdd ?? []).All(conditionDefs.Contains)
                    && (action.ConditionsRemove ?? []).All(conditionDefs.Contains)
                : (action.GroupRef is null
                    ? action.Index is null && action.Selector is { Match: null } && ValidSelector(action.Selector)
                    : ValidGroup(action.GroupRef, action.Index))
                && ValidMovementPoints(action.MovementPoints)
                && (action.ConditionsAdd ?? []).All(conditionDefs.Contains) && (action.ConditionsRemove ?? []).All(conditionDefs.Contains),
            "heroCards.hold" => (action.Decks is { Length: > 0 } || action.CardDefIds is { Length: > 0 })
                && (action.Decks is null || action.Decks.All(deck => !string.IsNullOrWhiteSpace(deck)))
                && (action.CardDefIds is null || action.CardDefIds.All(cards.Contains)),
            "heroCards.release" => true,
            "group.setActivated" => ValidGroup(action.GroupRef, null) && action.Activated is not null,
            "objective.set" => ValidObjective(action.Objective),
            "objective.remove" => Has(objectives, action.ObjectiveId),
            "event.run" => action.EventId is not null && ValidFollowEvent(action.EventId),
            "event.skip" => Has(events, action.EventId),
            "mission.end" => Has(results, action.ResultId),
            _ => false
        };

        private bool ValidActorAdjustment(StoryAction action) => action.GroupRef is null && action.Index is null
            && action.ChooseSeat is null && action.Selector is null
            && ValidMovementPoints(action.MovementPoints)
            && (action.ConditionsAdd ?? []).All(conditionDefs.Contains)
            && (action.ConditionsRemove ?? []).All(conditionDefs.Contains);

        private bool ValidFigureTestSelector(StoryAction action) => action.Selector is { } selector
            && selector.Match is null or "entered"
            && ValidSelector(selector with { Match = null })
            && (selector.Match == "entered"
                ? ValidPosition(action.RegionId, action.Refs, action.Within)
                : action.RegionId is null && action.Refs is null && action.Within is null);

        private bool ValidFigureTestTargets(StoryAction action) => action.Selector is { Match: null } selector
            && ValidSelector(selector)
            && action.TargetWithin is >= 0
            && (action.TargetTrackers is { Length: > 0 } targetTrackers
                ? action.TargetDefIds is null && action.MinimumTargetCount is null
                    && targetTrackers.All(target => Has(tokenRefs, target.TokenRef) && Has(trackers, target.TrackerId)
                        && target.MinimumValue > 0 && target.SuccessDelta != 0)
                    && targetTrackers.Select(target => target.TokenRef).Distinct(StringComparer.Ordinal).Count() == targetTrackers.Length
                : action.TargetDefIds is { Length: > 0 } definitions
                    && definitions.All(tokenDefs.Contains) && action.MinimumTargetCount is > 0)
            && action.Test is { RequiredSuccesses: > 0, OnSuccessEventId: null, OnFailureEventId: null } test
            && !string.IsNullOrWhiteSpace(test.Attribute)
            && action.RegionId is null && action.Refs is null && action.Within is null;

        private bool ValidFollowEvent(string? id) => id is null || events.Contains(id) && !choiceEvents.Contains(id);

        private bool ValidObjectTarget(StoryObjectTarget? target, IEnumerable<StoryMapStage> allowedStages) => target switch
        {
            { Kind: "token", DoorId: null } => Has(tokenRefs, target.Ref),
            { Kind: "door", Ref: null, DoorId: { } id } => allowedStages.Any(stage => HasDoor(stage, id)),
            _ => false
        };

        private static bool HasDoor(StoryMapStage stage, string id) =>
            stage.Doors?.Any(door => door.Id == id) == true
            || stage.Doors?.Any(door => door.EdgeIds.Contains(id)) != true
                && stage.Map.Edges.Any(edge => edge.Id == id && edge.Kind == "door");

        private static bool ValidOffset(JsonElement offset) => offset.ValueKind == JsonValueKind.Undefined
            || offset.ValueKind == JsonValueKind.Array && offset.GetArrayLength() == 2
            && offset.EnumerateArray().All(value => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _));

        private bool ValidFigureCount(StoryFigureCount count) =>
            count.WeightBy is null or "heroActivationTokens" or "figureCost"
            && count.Where is { Type: "figure", Op: null, Value.ValueKind: JsonValueKind.Undefined, Selector.Match: null } where
            && ValidCondition(where) && IsBoardCondition(where);

        private bool ValidCardCount(StoryCardCount count) =>
            (count.Decks is { Length: > 0 } || count.CardDefIds is { Length: > 0 })
            && (count.Decks is null || count.Decks.All(deck => !string.IsNullOrWhiteSpace(deck)))
            && (count.CardDefIds is null || count.CardDefIds.All(cards.Contains))
            && (count.ZoneId is null || ValidCardZone(count.ZoneId))
            && (count.Side is null or "p1" or "p2") && count.Multiplier > 0;

        private static bool ValidCardZone(string zoneId) => zoneId is
            "p1-deck" or "p1-hand" or "p1-discard" or "p1-play"
            or "p2-deck" or "p2-hand" or "p2-discard" or "p2-play"
            || zoneId.StartsWith("p2-hero-", StringComparison.Ordinal) && zoneId.Length > 8;

        private bool ValidAmount(JsonElement amount) => amount.ValueKind switch
        {
            JsonValueKind.Number => amount.TryGetInt32(out _),
            JsonValueKind.Object => amount.TryGetProperty("trackerId", out var id) && id.ValueKind == JsonValueKind.String
                && Has(trackers, id.GetString()) && amount.TryGetProperty("multiplier", out var multiplier)
                && multiplier.ValueKind == JsonValueKind.Number && multiplier.TryGetInt32(out _),
            _ => false
        };

        private bool ValidMovementPoints(JsonElement value) => value.ValueKind == JsonValueKind.Undefined
            || value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var points) && points >= 0
            || value.ValueKind == JsonValueKind.Object && value.TryGetProperty("trackerId", out var id)
                && id.ValueKind == JsonValueKind.String && Has(trackers, id.GetString())
                && value.TryGetProperty("multiplier", out var multiplier)
                && multiplier.ValueKind == JsonValueKind.Number && multiplier.TryGetInt32(out var factor) && factor >= 0;

        private static bool Has(HashSet<string> ids, string? id) => id is not null && ids.Contains(id);

        private void ValidateChoices()
        {
            var definitions = script.Events.ToDictionary(item => item.Id);
            var options = new HashSet<string>();
            foreach (var item in script.Events)
            {
                if (item.Choice is not { } choice)
                    continue;

                Require(item.Mode != "manual" && IsSeat(choice.Seat) && choice.Options is { Length: > 0 }
                    && choice.Options.Distinct().Count() == choice.Options.Length
                    && (choice.ExtraThreatCost is null || choice.ExtraThreatCost > 0 && choice.Options.Length > 1)
                    && (choice.RepeatResourceId is null || choice.Options.Length > 0
                        && script.Setup?.Trackers?.Any(tracker => tracker.Id == choice.RepeatResourceId
                            && tracker.Owner == choice.Seat) == true
                        && choice.Options.All(id => definitions.TryGetValue(id, out var option)
                            && option.ResourceCost is > 0))
                    && choice.Options.All(id => id is not null && id != StoryEngine.SkipChoiceOption
                        && definitions.TryGetValue(id, out var option)
                        && option.Mode == "manual" && option.Actions is not [{ Type: "map.switch" }, ..]),
                    $"场景 {scenario.Id} 的事件 {item.Id} 的待选须指定座位和有效的手动事件，且不能要求换图落点");
                choiceEvents.Add(item.Id);
                options.UnionWith(choice.Options!);
            }
            if (script.Setup?.BeforeHeroPlacementEventId is { } opening)
            {
                // 选项返回后进入开局设置，前置动作本身不能再发起待选。
                static bool MarkerEvent(StoryEventDef item) =>
                    item.When is { Type: "manual" } && item.Repeat is null or "once"
                    && item.ThreatCost is null && item.ResourceCost is null
                    && (item.Actions ?? []).All(action => action is { Type: "token.assign" }
                        or { Type: "token.place", Placement: null } or { Type: "token.carry", GroupRef: not null });
                Require(definitions.TryGetValue(opening, out var first) && first.Mode != "manual" && MarkerEvent(first)
                    && (first.Choice is null || first.Choice is { ExtraThreatCost: null, RepeatResourceId: null } choice
                        && choice.Options.All(key => MarkerEvent(definitions[key]))),
                    $"场景 {scenario.Id} 的 setup.beforeHeroPlacementEventId 须引用只放置、分配或携带标记的一次性开局事件");
                choiceEvents.Add(opening);
            }
            choiceEvents.UnionWith(options);
            foreach (var item in script.Events.Where(item => item.MaxUses.HasValue))
                Require(item.MaxUses > 0 && options.Contains(item.Id),
                    $"场景 {scenario.Id} 的事件 {item.Id} 的 maxUses 只能用于待选项，且必须是正整数");
            foreach (var item in script.Events.Where(item => item.ThreatCost.HasValue))
                Require(item.ThreatCost > 0 && options.Contains(item.Id),
                    $"场景 {scenario.Id} 的事件 {item.Id} 的 threatCost 只能用于待选项，且必须是正整数");
            foreach (var item in script.Events.Where(item => item.ResourceCost.HasValue))
                Require(item.ResourceCost > 0 && options.Contains(item.Id)
                    && script.Events.Any(parent => parent.Choice?.RepeatResourceId is not null
                        && parent.Choice.Options.Contains(item.Id)),
                    $"场景 {scenario.Id} 的事件 {item.Id} 的 resourceCost 只能用于循环待选项，且必须是正整数");
        }

        private void CheckEventCycles()
        {
            var calls = script.Events.ToDictionary(item => item.Id, item =>
                (item.Actions ?? []).SelectMany(action => action.Type switch
                {
                    "event.run" => new[] { action.EventId },
                    "figure.test" => [action.Test!.OnSuccessEventId, action.Test.OnFailureEventId],
                    _ => []
                }).OfType<string>().ToArray());
            var stack = new HashSet<string>();
            var done = new HashSet<string>();
            void Visit(string id)
            {
                if (done.Contains(id))
                    return;
                Require(stack.Add(id), $"场景 {scenario.Id} 的事件显式调用成环");
                foreach (var next in calls[id])
                    Visit(next);
                stack.Remove(id);
                done.Add(id);
            }

            foreach (var id in calls.Keys)
                Visit(id);
        }
    }
}

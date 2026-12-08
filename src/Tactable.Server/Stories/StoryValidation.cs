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
            var missions = Ids(book.Missions, mission => mission.Id);
            Require(book.Missions.All(mission => mission.ScenarioId is not null && scenarios.ContainsKey(mission.ScenarioId)
                && mission.Kind is "intro" or "story" or "side" or "forced" or "finale"),
                $"故事书 {book.Id} 有无效的任务或场景");
            var flow = book.Flow!;
            Require(book.Opening is null || ValidText(book.Opening.Text), $"故事书 {book.Id} 的开场正文无效");
            var steps = Ids(flow.Steps, step => step.Id);
            Require(steps.Contains(flow.Start), $"故事书 {book.Id} 找不到起始节点");
            foreach (var step in flow.Steps)
            {
                var valid = step.Kind switch
                {
                    "mission" => step.MissionId is not null && missions.Contains(step.MissionId),
                    "choice" => IsSeat(step.ChooseBy) && step.MissionIds is { Length: > 0 }
                        && step.MissionIds.Distinct().Count() == step.MissionIds.Length
                        && step.MissionIds.All(id => book.Missions.Any(mission => mission.Id == id && mission.Kind == "side")),
                    _ => false
                };
                Require(valid && (step.Next is null || steps.Contains(step.Next)) && step.ThreatLevel is null or >= 0,
                    $"故事书 {book.Id} 的流程节点 {step.Id} 无效");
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
        }

        var units = package.Units.ToDictionary(unit => unit.Id);
        var tokens = package.Tokens.Select(token => token.Id).ToHashSet();
        var conditions = package.Conditions.Select(condition => condition.Id).ToHashSet();
        var cards = package.Cards.Select(card => card.Id).ToHashSet();
        var validators = scenarios.ToDictionary(pair => pair.Key, pair =>
            new ScriptValidation(pair.Value, maps[pair.Value.MapId], units, tokens, conditions, cards, books));
        foreach (var validator in validators.Values)
            validator.Validate();
        foreach (var book in package.Storybooks)
        {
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

    internal static bool IsSeat(string? value) => value is "p1" or "p2";
    private static bool IsAudience(string? value) => value is null or "all" or "p1" or "p2";
    private static bool ValidText(StoryText? value) => !string.IsNullOrWhiteSpace(value?.Text);
    private static bool ValidSide(StorySide side) => !string.IsNullOrWhiteSpace(side.Name)
        && (side.Color is null || side.Color.Length == 7 && side.Color[0] == '#' && side.Color.Skip(1).All(Uri.IsHexDigit));

    internal static bool ValidReason(string? reason) => reason is null or "removed" or "destroyed" or "disarmed" or "claimed";

    private sealed class ScriptValidation(ScenarioDef scenario, MapDef map, Dictionary<string, UnitDef> units,
        HashSet<string> tokenDefs, HashSet<string> conditionDefs, HashSet<string> cards, HashSet<string> books)
    {
        private readonly MissionScript script = scenario.Script!;
        private readonly HashSet<string> tokenRefs = [];
        private readonly HashSet<string> objectives = [];
        private readonly HashSet<string> trackers = ["threat", "threat-level"];
        private HashSet<string> regions = [];
        private HashSet<string> doors = [];
        private HashSet<string> events = [];
        private HashSet<string> results = [];
        private Dictionary<string, StoryGroup> groups = [];

        public void Validate()
        {
            Require(ValidText(script.Briefing), $"场景 {scenario.Id} 缺少任务简报");
            objectives.UnionWith(Ids(script.Objectives, objective => objective.Id));
            Require(script.Objectives.All(ValidObjective), $"场景 {scenario.Id} 有无效目标");
            regions = Ids(script.Regions ?? [], region => region.Id);
            doors = Ids(script.Doors ?? [], door => door.Id);
            events = Ids(script.Events, item => item.Id);
            results = Ids(script.Results, item => item.Id);

            var edges = map.Edges.Where(edge => edge.Kind == "door").Select(edge => edge.Id).ToHashSet();
            var usedEdges = new HashSet<string>();
            Require((script.Doors ?? []).All(door => door.EdgeIds is { Length: > 0 }
                && door.EdgeIds.All(id => edges.Contains(id) && usedEdges.Add(id))), $"场景 {scenario.Id} 的门边缺失或重复");
            Require((script.Regions ?? []).All(region => ValidCells(region.Cells)
                && (region.Deployment is null || IsSeat(region.Deployment.Seat))), $"场景 {scenario.Id} 的区域坐标或座位无效");

            if (script.Setup is { } setup)
            {
                Ids(setup.Groups, group => group.Ref);
                Require(setup.Round is null or > 0 && setup.OpenGroupCount is null or >= 0
                    && setup.Groups.All(group => IsSeat(group.Seat) && group.UnitDefId is not null
                        && units.TryGetValue(group.UnitDefId, out var unit) && (string.IsNullOrEmpty(unit.Side) || unit.Side == group.Seat)
                        && (group.RegionId is null || regions.Contains(group.RegionId))
                        && (group.Cells is null || ValidCells(group.Cells))),
                    $"场景 {scenario.Id} 的开局设置或部署组无效");
                groups = setup.Groups.ToDictionary(group => group.Ref);
                trackers.UnionWith(Ids(setup.Trackers ?? [], tracker => tracker.Id));
                Require((setup.Trackers ?? []).All(tracker => tracker.Owner is null || IsSeat(tracker.Owner)),
                    $"场景 {scenario.Id} 的计数器座位无效");
            }

            foreach (var token in scenario.Tokens)
            {
                Require(IsAudience(token.Audience), $"场景 {scenario.Id} 的标记物可见范围无效");
                if (token.Ref is not null)
                    AddTokenRef(token.Ref);
            }

            var actions = (script.Setup?.Actions ?? []).Concat(script.Events.SelectMany(item => item.Actions ?? [])).ToArray();
            foreach (var action in actions)
            {
                Require(action is not null, $"场景 {scenario.Id} 有空动作");
                if (action!.Type == "token.place")
                    AddTokenRef(action.Ref);
                if (action.Type == "objective.set" && ValidObjective(action.Objective))
                    objectives.Add(action.Objective!.Id);
            }

            foreach (var action in actions)
                Require(ValidAction(action), $"场景 {scenario.Id} 的动作 {action.Type} 无效或引用不存在");
            foreach (var item in script.Events)
            {
                Require(ValidCondition(item.When) && IsAudience(item.Audience)
                    && item.Repeat is null or "once" or "perRound" or "eachMatch"
                    && item.Mode is null or "auto" or "manual" && (item.Mode != "manual" || ValidText(item.Hint)),
                    $"场景 {scenario.Id} 的事件 {item.Id} 无效或引用不存在");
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

        public void ValidateRewards(Reward[]? rewards) =>
            Require((rewards ?? []).All(reward => reward is not null && IsSeat(reward.Seat)
                && !string.IsNullOrWhiteSpace(reward.Name)
                && reward.Kind is "value" or "item" or "note"
                && (reward.Kind == "note" || reward.Amount is not null)
                && (reward.CardDefId is null || cards.Contains(reward.CardDefId))
                && reward.Unit is null or "fixed" or "perHero" or "eachHero" or "perTrackerStep"
                && (reward.Unit != "perTrackerStep" || reward.Step > 0 && reward.TrackerId is not null && trackers.Contains(reward.TrackerId))
                && (reward.When is null || ValidCondition(reward.When))), $"场景 {scenario.Id} 的奖励无效");

        private void AddTokenRef(string? id) =>
            Require(!string.IsNullOrWhiteSpace(id) && tokenRefs.Add(id), $"场景 {scenario.Id} 的标记物 ref 缺失或重复");

        private bool ValidCells(int[][]? cells) => cells is { Length: > 0 }
            && cells.All(cell => cell is { Length: 2 } && IsCell(cell[0], cell[1]));

        private bool IsCell(int x, int y) => InMap(map, x, y) && map.Terrain[y][x] != '_';

        private static bool ValidObjective(Objective? objective) => objective is not null && IsSeat(objective.Seat)
            && IsAudience(objective.Audience) && !string.IsNullOrWhiteSpace(objective.Id) && !string.IsNullOrWhiteSpace(objective.Text);

        private bool ValidCondition(StoryCondition? condition) => condition?.Type switch
        {
            "all" or "any" => condition.Conditions is { Length: > 0 } && condition.Conditions.All(ValidCondition),
            "not" => ValidCondition(condition.Condition),
            "round" => condition.Timing is "start" or "end" or "statusStart"
                && (condition.Rounds is null || condition.Rounds.All(round => round > 0)),
            "door" => (condition.DoorId is null || doors.Contains(condition.DoorId))
                && condition.State is "opened" or "open" or "closed" or "removed" && condition.Count is null or > 0,
            "token" => condition.Refs is { Length: > 0 } && condition.Refs.All(tokenRefs.Contains)
                && condition.State is "interacted" or "flipped" or "removed" or "present" or "faceUp"
                && ValidReason(condition.Reason) && (condition.Seat is null || IsSeat(condition.Seat)) && condition.MinCount is null or > 0,
            "figure" => ValidSelector(condition.Selector) && (condition.State switch
            {
                "entered" or "inside" => Has(regions, condition.RegionId),
                "deployed" or "defeated" or "wounded" or "withdrawn" => true,
                _ => false
            }),
            "tracker" => Has(trackers, condition.Id) && condition.Op is "eq" or "gte" or "lte" && condition.Value is not null,
            "event" => Has(events, condition.EventId) && condition.Timing is null or "ever" or "thisRound" or "now",
            "result" => Has(results, condition.ResultId),
            "storybook" => Has(books, condition.StorybookId),
            "manual" => true,
            _ => false
        };

        private bool ValidSelector(FigureSelector? selector)
        {
            if (selector is null || selector.Match is not (null or "any" or "all"))
                return false;
            if (selector.GroupRef is not null)
                return selector.UnitDefId is null && selector.Heroes != true && ValidGroup(selector.GroupRef, selector.Index);
            if (selector.UnitDefId is not null)
                return selector.Heroes != true && units.ContainsKey(selector.UnitDefId) && (selector.Seat is null || IsSeat(selector.Seat));
            return selector.Heroes == true;
        }

        private bool ValidGroup(string? groupRef, int? index) => groupRef is not null && groups.TryGetValue(groupRef, out var group)
            && (index is null || index > 0 && index <= units[group.UnitDefId].Figures);

        private bool ValidAction(StoryAction action) => action.Type switch
        {
            "deploy" => ValidGroup(action.GroupRef, null) && (action.RegionId is null || regions.Contains(action.RegionId))
                && (action.Cells is null || ValidCells(action.Cells)),
            "region.setActive" => Has(regions, action.RegionId) && action.Active is not null,
            "token.place" => Has(tokenDefs, action.DefId) && action.X is { } x && action.Y is { } y && IsCell(x, y)
                && IsAudience(action.Audience),
            "token.remove" or "token.flip" => Has(tokenRefs, action.Ref) && ValidReason(action.Reason),
            "door.set" => Has(doors, action.DoorId) && action.State is "open" or "closed" or "removed",
            "tracker.set" => Has(trackers, action.Id) && ValidAmount(action.Value),
            "tracker.adjust" => Has(trackers, action.Id) && ValidAmount(action.Delta),
            "figure.adjust" => ValidGroup(action.GroupRef, action.Index)
                && (action.ConditionsAdd ?? []).All(conditionDefs.Contains) && (action.ConditionsRemove ?? []).All(conditionDefs.Contains),
            "group.setActivated" => ValidGroup(action.GroupRef, null) && action.Activated is not null,
            "objective.set" => ValidObjective(action.Objective),
            "objective.remove" => Has(objectives, action.ObjectiveId),
            "event.run" or "event.skip" => Has(events, action.EventId),
            "mission.end" => Has(results, action.ResultId),
            _ => false
        };

        private bool ValidAmount(JsonElement amount) => amount.ValueKind switch
        {
            JsonValueKind.Number => amount.TryGetInt32(out _),
            JsonValueKind.Object => amount.TryGetProperty("trackerId", out var id) && id.ValueKind == JsonValueKind.String
                && Has(trackers, id.GetString()) && amount.TryGetProperty("multiplier", out var multiplier)
                && multiplier.ValueKind == JsonValueKind.Number && multiplier.TryGetInt32(out _),
            _ => false
        };

        private static bool Has(HashSet<string> ids, string? id) => id is not null && ids.Contains(id);

        private void CheckEventCycles()
        {
            var calls = script.Events.ToDictionary(item => item.Id, item =>
                (item.Actions ?? []).Where(action => action.Type == "event.run").Select(action => action.EventId!).ToArray());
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

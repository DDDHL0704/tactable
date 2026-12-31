using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    private sealed record FinishPath(StoryEventDef Trigger, StoryResultDef Result, StoryAction? Exit, StoryAction? Adjust);

    internal static bool HasFinishPath(PackageDef package, ScenarioDef scenario, Objective goal, ObjectiveFinish finish) =>
        scenario.Script?.Interactions?.FirstOrDefault(r => r.Id == finish.InteractionId) is { } rule
        && FindFinish(package, scenario, goal, rule, finish) is not null;

    // 导入和旧房间共用同一条证明链。只认这个目标的互动产生的公开信号，
    // 以及由该事件、棋子撤离或公开计数增加直接达成的自动结局。
    private static FinishPath? FindFinish(PackageDef package, ScenarioDef scene, Objective goal,
        StoryInteraction rule, ObjectiveFinish finish)
    {
        if (finish.Damage is not null || rule.Check is not null || rule.Actor?.Seat is { } side && side != goal.Seat)
            return null;
        var script = scene.Script!;
        foreach (var entry in script.Events)
        {
            if (entry.Mode == "manual" || entry.Choice is not null || !StoryVisibility.Allows(entry.Audience, null)
                || !TriggeredByRule(package, scene, goal, rule, entry.When))
                continue;
            var actions = entry.Actions ?? [];
            var exit = actions.FirstOrDefault(a => a.Type == "figure.evacuate");
            var adjust = actions.LastOrDefault(a => a.Type == "tracker.adjust");
            if (actions.Any(a => !StoryVisibility.Allows(a.Audience, null))
                || actions.Length != (exit is null ? 0 : 1) + (adjust is null ? 0 : 1)
                || exit is not null && (actions[0] != exit || exit.MovementCost is not null
                    || exit.Selector is not { Match: null } selector
                    || selector.GroupRef is not null && selector.GroupRef != rule.Actor?.GroupRef
                    || selector.Seat is not null && selector.Seat != goal.Seat
                    || selector.Heroes == true && rule.Actor?.Hero != true
                    || selector.CarryingRef is { } item && rule.Actor?.Carries?.Contains(item) != true)
                || (finish.When is null) != (adjust is null))
                continue;

            bool Proves(StoryCondition c) => c switch
            {
                { Type: "all", Conditions: { } parts } => parts.All(Proves),
                { Type: "event", Timing: null or "ever" } => c.EventId == entry.Id,
                { Type: "figure", State: "evacuated", Op: null, Selector: { } who } when exit is not null =>
                    !who.OnMap && who == (exit.Selector! with { CarryingRef = null }),
                { Type: "tracker", Op: "gte" or "eq", Number: { } target } when adjust is
                    { FigureCount: null, CardCount: null, Delta.ValueKind: JsonValueKind.Number }
                    && adjust.Delta.TryGetInt32(out var delta) && delta > 0
                    && finish.When is { Type: "tracker", Op: "eq", Number: { } before }
                    => c.Id != ModePreset.Threat && c.Id == adjust.Id && c.Id == finish.When.Id && (long)before + delta == target
                        && script.Setup?.Trackers?.Any(t => t.Id == c.Id && !t.Hidden && t.Owner is null) == true,
                _ => false
            };
            foreach (var result in script.Results.Where(r => r.Mode != "manual" && r.Winner == goal.Seat))
                if (Alternatives(result.When).Any(c => Proves(c)
                    && (adjust is null || c.Type == "tracker" || c.Conditions?.Any(p => p.Type == "tracker") == true)))
                    return new(entry, result, exit, adjust);
        }
        return null;
    }

    private static bool TriggeredByRule(PackageDef package, ScenarioDef scene, Objective goal,
        StoryInteraction rule, StoryCondition when)
    {
        // 区域互动仅写战报。必须有本场景无费用、无选择的效果发出对应信号。
        if (when is { Type: "storySignal", Id: { } signal })
            return rule.Target.Kind == "region" && package.Effects?.Any(e => e is
                { Mode: "script", Source.Kind: "scenario", Timing: [RuleTiming.InteractAfter],
                    Cost: null, Target: null, Choices: null, Limits: null, Fallback: not "manual", Visibility: null or "all",
                    Conditions: { Type: "compare", Ref: "interact.ruleId", Operator: "eq", Value: { ValueKind: JsonValueKind.String } value },
                    Operations: [{ Type: "emitStorySignal", Arguments: { } args }] }
                && e.Source.Ref == scene.Id && value.GetString() == rule.Id
                && args.GetValueOrDefault("id") is { ValueKind: JsonValueKind.String } id && id.GetString() == signal
                && args.GetValueOrDefault("figure") is { ValueKind: JsonValueKind.String } figure
                && figure.GetString() == "interact.figure") == true;

        var parts = when.Type == "all" ? when.Conditions! : [when];
        if (parts.Where(c => c.State == "interacted").ToArray() is not [var trigger]
            || trigger.Type != rule.Target.Kind || trigger.Seat is not null && trigger.Seat != goal.Seat
            || trigger.InteractionId is not null && trigger.InteractionId != rule.Id || trigger.Nearby is not null
            || trigger.MinCount is > 1 || !parts.All(c => c == trigger || c.Type == "mapStage"
                || c.Type == "event" && scene.Script!.Events.Any(e => e.Id == c.EventId && StoryVisibility.Allows(e.Audience, null))
                || c is { Type: "token", State: "carried", ByActor: true, Refs: [var item] }
                    && rule.Actor?.Carries?.Contains(item) == true))
            return false;
        return trigger switch
        {
            { Type: "figure", Selector.GroupRef: { } group } => rule.Target.Ref == group,
            { Type: "token", Refs: { } refs } => rule.Target.Ref is { } key ? refs.Contains(key)
                : rule.Target.DefId is { } def && (scene.Tokens.Any(t => t.DefId == def && refs.Contains(t.Ref))
                    || scene.Script!.Setup?.Actions?.Any(a => a.Type == "token.place" && a.DefId == def && refs.Contains(a.Ref)) == true),
            _ => false
        };
    }

    private bool ProvesFinish(Objective goal, FigureView actor, StoryInteraction rule, ObjectiveFinish finish)
    {
        var scenario = room.Package.Scenarios.Single(s => s.Id == room.ScenarioId);
        if (state.OpeningRulesPending || state.TrackerAdjustmentPending || state.ResultId is not null
            || FindFinish(room.Package, scenario, goal, rule, finish) is not { } path)
            return false;
        var entry = path.Trigger;
        if (entry.When.Type == "storySignal")
        {
            storySignal = new(entry.When.Id!, actor.Id);
            signalEventStart = state.Events.Count;
        }
        var timing = storySignal is null ? null : StoryBatch.SignalTiming;
        if (script.Events.FirstOrDefault(e => e.Mode != "manual" && CanRun(e, timing: timing)
                && Matches(e.When, timing) && (!Matches(e.When, null, includeSignals: false) || !state.Matched.Contains(e.Id))) != entry)
            return false;

        // 只补本次确实会发生的变化。复用真实的位置、选择器和结局判法，不执行剧情或改写存档。
        var next = state with { LastTriggered = new(state.LastTriggered) { [entry.Id] = board.Round } };
        if (path.Exit is { } exit)
        {
            var cells = PositionCells(exit.RegionId, exit.Refs, exit.Within ?? 0);
            if (!IsDeployed(actor) || !SelectsFigure(exit.Selector!, actor) || !IsAtPosition(actor, cells))
                return false;
            next = next with { EvacuatedFigures = [.. state.EvacuatedFigures, actor.Id] };
        }
        var projected = board with { Story = next };
        if (path.Exit is not null)
            projected = projected with { Figures = board.Figures.Select(f => f.Id == actor.Id
                ? f with { X = null, Y = null, EvacuatedRound = board.Round } : f).ToList() };
        if (path.Adjust is { } adjust)
        {
            var index = board.Trackers.FindIndex(t => t.Id == adjust.Id && StoryVisibility.CanSeeTracker(room, t, null));
            if (index < 0 || state.TrackersWithIncreaseBlocked.Contains(adjust.Id!)
                || !Matches(finish.When!, null, includeSignals: false))
                return false;
            var tracker = board.Trackers[index];
            var value = (long)tracker.Value + adjust.Delta.GetInt32();
            if (value > int.MaxValue)
                return false;
            projected = projected with { Trackers = [.. board.Trackers] };
            projected.Trackers[index] = ModePreset.WithTrackerValue(tracker, value);
        }
        var after = new StoryEngine(room, projected, seq);
        return !script.Results.Any(r => r.Mode != "manual" && Matches(r.When, timing))
            && script.Results.FirstOrDefault(r => r.Mode != "manual" && after.Matches(r.When, timing)) == path.Result;
    }
}

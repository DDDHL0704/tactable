using Tactable.Server.Table;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    internal (int? Limit, ObjectiveProgress[]? Progress) VisibleGoals(
        string? seat, Objective[] objectives, StoryEventView[] events,
        Dictionary<string, List<ObjectiveCount>>? counts = null)
    {
        var progress = new List<ObjectiveProgress>();
        var shownTrackers = new HashSet<(string Objective, string Tracker, int Total)>();
        var limits = new List<int>();
        bool Announced(string id) => seat == "p1" || events.Any(e => e.Id == id && e.Text is not null);

        foreach (var result in script.Results.Where(r => r.Mode != "manual"))
            Visit(result, result.When);

        int? limit = limits.Count == 0 ? null : limits.Min();
        return (limit, progress.Count == 0 ? null : [.. progress]);

        void Visit(StoryResultDef result, StoryCondition condition, bool standalone = true, bool shared = true)
        {
            if (condition.Type is "all" or "any")
            {
                // 事件切换结局分支。其他并列条件分别展示，不要求先完成其中一项。
                var children = condition.Conditions!;
                if (condition.Type == "all" && children.Any(c => !BranchOpen(c)))
                    return;
                if (counts is not null && condition.Type == "all" && !children.All(SharedBranch))
                    shared = false;
                foreach (var child in children)
                    Visit(result, child, standalone && condition.Type == "any", shared);
                return;
            }

            // 只取轮末截止点。多轮可提前取胜的窗口和状态阶段检查不是回合上限。
            var deadline = standalone && condition.Type == "event"
                ? script.Events.FirstOrDefault(e => e.Id == condition.EventId && e.Mode != "manual"
                    && StoryVisibility.Allows(e.Audience, seat))?.When
                : condition;
            if (deadline is { Type: "round", Timing: "end" })
            {
                if (deadline.Rounds is [var round])
                    limits.Add(round);
                if (deadline is { RoundOffset: { } offset, EventId: { } id }
                    && state.LastTriggered.TryGetValue(id, out var at) && Announced(id))
                    limits.Add(at + offset);
            }

            // 同一目标会在剧情推进时换文案。只读这一版目标明确公开的计数种类。
            var kind = condition.Type is "token" or "figure" ? condition.State : condition.Type;
            if (kind is null || result.Winner is null)
                return;
            var matches = objectives.Where(o => o.Seat == result.Winner && o.ProgressKinds?.Contains(kind) == true).ToArray();
            // 旧进度按席位过滤。新字段只在双方公开的目标之间配对，私有的同类目标也不能影响有无。
            if (counts is not null && shared && matches.Where(o => o.Audience == "all").ToArray() is [var goal]
                && goal.PublicCounts is null && CountFor(condition, goal, result) is { } count
                && !counts[goal.Id].Any(existing => SameCount(existing, count)))
                counts[goal.Id].Add(count);
            if (matches is not [var objective])
                return;
            if (ProgressFor(condition, objective, result, seat) is not { } item)
                return;
            // 不同结局可能共用同一道门槛，同名计数器仍按各自的编号区分。
            if (condition is { Type: "tracker", Id: { } tracker }
                && !shownTrackers.Add((objective.Id, tracker, item.Total)))
                return;
            progress.Add(item);
        }

        // 多条结局可以共用同一份负伤名单。数组是每次新建的，不能只比较引用。
        static bool SameCount(ObjectiveCount a, ObjectiveCount b) =>
            a == b || a.Kind == "wounded" && b.Kind == "wounded";

        // 计数不能从嵌套分支泄露下一幕，也不能用主持席提前看到的标题作公开依据。
        bool SharedBranch(StoryCondition c) => c.Type switch
        {
            "all" or "any" => c.Conditions!.All(SharedBranch),
            "not" => c.Condition!.Type != "event" && SharedBranch(c.Condition),
            "event" => script.Events.Any(e => e.Id == c.EventId && StoryVisibility.Allows(e.Audience, null))
                && events.Any(e => e.Id == c.EventId && e.OnlySeat is null && e.Text is not null)
                && Matches(c, null, includeSignals: false),
            "mapStage" => Matches(c, null, includeSignals: false),
            _ => true
        };

        bool BranchOpen(StoryCondition c)
        {
            if (c is { Type: "event", EventId: { } id })
                return Announced(id) && Matches(c, null, includeSignals: false);
            if (c is { Type: "not", Condition.Type: "event" })
                return Matches(c, null, includeSignals: false);
            if (c.Type == "mapStage")
                return Matches(c, null, includeSignals: false);
            return true;
        }
    }

    // 只有单独就能结束任务的条件才是独立败因。不能把组合条件里的负伤人数当成败因。
    private static IEnumerable<StoryCondition> Alternatives(StoryCondition condition) =>
        condition.Type == "any" ? condition.Conditions!.SelectMany(Alternatives) : [condition];

    internal bool HasWoundedEnding(Objective[] visible) =>
        visible.Any(o => o.Seat == "p1" && o.ProgressKinds?.Contains("wounded") == true)
        && script.Results.Any(r => r.Winner == "p1" && r.Mode != "manual"
            && Alternatives(r.When).Any(c => c is { Type: "figure", State: "wounded" } && AllHeroes(c)));

    private FigureView? DefeatTarget(StoryCondition c)
    {
        if (c is not { Type: "figure", State: "defeated", Selector: { GroupRef: not null } selector }
            || board.Figures.Where(f => SelectsFigure(selector, f)).ToArray() is not [var figure]
            || !StoryVisibility.CanSeeGroup(board, figure.GroupId, null)
            || !StoryVisibility.CanSeeFigure(board, figure.Id, null) || !IsDeployed(figure) && !figure.Defeated)
            return null;
        return figure;
    }

    internal FigureView? ProtectedFigure()
    {
        if (!state.Objectives.Any(o => o.Seat == "p1" && StoryVisibility.Allows(o.Audience ?? o.Seat, null)))
            return null;
        var targets = script.Results.Where(r => r.Mode != "manual" && r.Winner == "p1")
            .SelectMany(r => Alternatives(r.When)).Select(DefeatTarget).OfType<FigureView>()
            .Where(f => f.Owner == "p2").DistinctBy(f => f.Id);
        return targets.ToArray() is [var target] ? target : null;
    }

    private string? ReasonText(StoryResultDef result, string? timing)
    {
        if (state.ResultReason == "roundLimit")
        {
            var text = $"第 {board.Round} 轮结束";
            var visible = state.Objectives.Where(o => StoryVisibility.Allows(o.Audience ?? o.Seat, null)).ToArray();
            // 轮末可能同时满足多个结局，胜方不能证明另一方的目标没有完成。
            if (result.Winner == "p1" && visible.Where(o => o.Seat == "p2").ToArray() is [var goal]
                && VisibleGoals(null, visible, StoryVisibility.VisibleEvents(state, script.Events.ToDictionary(e => e.Id), null))
                    .Progress?.Where(p => p.ObjectiveId == goal.Id).ToArray() is [var progress]
                && progress.Done < progress.Total)
                text += $"，英雄方未完成目标：{goal.TextZh ?? goal.Text}";
            return text;
        }
        if (state.ResultReason != "objective")
            return null;
        var defeated = Alternatives(result.When).Where(c => Matches(c, timing))
            .Select(DefeatTarget).OfType<FigureView>().ToArray();
        if (defeated is [var figure])
            return $"{GroupDisplay.InSentence(room, board, figure)}被击败";

        // 事件可能已改写目标。只用判胜时双方都能看到的唯一一条。
        return state.Objectives.Where(o => o.Seat == result.Winner && StoryVisibility.Allows(o.Audience ?? o.Seat, null))
            .ToArray() is [var goalNow] ? $"达成目标：{goalNow.TextZh ?? goalNow.Text}" : null;
    }

    // 只归纳实际命中的公开条件。私有分支即使没有命中也不靠有无原因来区分。
    private string? PublicReason(StoryCondition condition, string? timing)
    {
        switch (condition)
        {
            case { Type: "any" or "all", Conditions: { } children }:
                var reasons = new HashSet<string>();
                // 展平并列分支，未命中的公开条件可以跳过，非公开条件仍会阻止归因。
                foreach (var child in condition.Type == "any" ? Alternatives(condition) : children)
                {
                    if (PublicReason(child, timing) is not { } reason)
                        return null;
                    if (condition.Type == "all" || Matches(child, timing))
                        reasons.Add(reason);
                }
                return reasons.Count == 1 ? reasons.Single() : null;
            case { Type: "round", Timing: "end", Rounds: [_] }:
                return "roundLimit";
            case { Type: "round", Timing: "end", RoundOffset: not null, EventId: { } id }
                when PublicEvent(id):
                return "roundLimit";
            case { Type: "event", EventId: { } eventId } when script.Events.Any(e =>
                e.Id == eventId && e.Mode != "manual" && StoryVisibility.Allows(e.Audience, null)
                && e.When is { Type: "round", Timing: "end", Rounds: [var round] }
                && round == board.Round && state.LastTriggered.GetValueOrDefault(eventId) == round):
                return "roundLimit";
            case { Type: "figure", State: "withdrawn", Op: null } when AllHeroes(condition)
                && state.HeroGroups.IsSubsetOf(board.Figures.Where(f => f.IsWithdrawn).Select(f => f.GroupId)):
            case { Type: "figure", State: "wounded" } when AllHeroes(condition):
                return "heroesWounded";
            case { Type: "figure", State: "defeated" } when DefeatTarget(condition) != null:
            case { Type: "event", EventId: { } triggered } when PublicEvent(triggered)
                && state.Events.Any(entry => entry.Id == triggered):
            case { Type: "tracker", Id: { } key } when board.Trackers.Find(t => t.Id == key) is { } tracker
                && StoryVisibility.CanSeeTracker(room, tracker, null):
            case { Type: "token", Refs: { Length: > 0 } refs } when refs.All(r => VisibleToken(r, null)):
            case { Type: "retainedSuccesses", Target.Ref: { } target } when VisibleToken(target, null):
                return "objective";
            default:
                return null;
        }

        bool PublicEvent(string id) => script.Events.Any(e => e.Id == id && e.Story is not null
            && StoryVisibility.Allows(e.Audience, null));
    }

    private static bool AllHeroSelector(StoryCondition condition) =>
        condition.Selector == new FigureSelector(null, null, null, null, true, "all");

    private bool AllHeroes(StoryCondition condition) => state.HeroGroups.Count > 0 && condition.ByActor != true
        && AllHeroSelector(condition);

    private ObjectiveProgress? ProgressFor(StoryCondition condition, Objective objective, StoryResultDef result, string? seat)
    {
        ObjectiveProgress Item(StoryText label, int done, int total) => new(objective.Id, objective.Seat, label, done, total);
        var goal = new StoryText(objective.Text, objective.TextZh);
        switch (condition)
        {
            case { Type: "figure", State: "wounded", Selector: { Heroes: true, Match: "all" } selector }
                when AllHeroes(condition):
                var wounded = FigureStateMatcher(condition)!;
                var done = board.Figures.Where(f => SelectsFigure(selector, f) && state.HeroGroups.Contains(f.GroupId) && wounded(f))
                    .Select(f => f.GroupId).Distinct().Count();
                return Item(new("英雄负伤", "英雄负伤"), done, state.HeroGroups.Count);

            case { Type: "token", State: "removed", Refs: { } refs }:
                if (!refs.All(r => VisibleToken(r, seat)))
                    return null;
                return Item(goal, refs.Distinct().Count(key => Removed(condition, key)), condition.MinCount ?? 1)
                    with { TokenIds = GoalTokens(refs, seat) };

            case { Type: "tracker", Id: { } id, Op: "gte" or "eq", Number: > 0 }:
                // 私有计数器即使主持席能看到，也不列作公开进度。
                var tracker = board.Trackers.Find(t => t.Id == id);
                if (tracker is null || !StoryVisibility.CanSeeTracker(room, tracker, null))
                    return null;
                return Item(new(tracker.Name, tracker.Name), EffectRuntime.TrackerValue(board, id), condition.Number.Value)
                    with { TrackerId = id };

            case { Type: "retainedSuccesses", Target.Ref: { } reference, Op: "gte" or "eq", Number: > 0 }
                when VisibleToken(reference, seat) && ObjectToken(reference) is { } token:
                return Item(goal, RetainedSuccesses(condition, token.Id), condition.Number.Value);

            // 单次检定是瞬时信号，只有它独立决定结局时才能从已存的结果还原。
            case { Type: "token", State: "checked", Passed: true, Refs: [var target] }
                when result.When == condition && VisibleToken(target, seat):
                return Item(goal, state.ResultId == result.Id ? 1 : 0, 1);
            default:
                return null;
        }
    }

    private string[]? GoalTokens(string[] refs, string? seat)
    {
        // 看得到背面不代表知道它属于哪个目标。整组都能辨认才给位置，顺序沿用桌面。
        var remaining = refs.Where(r => !state.RemovedTokens.ContainsKey(r)).ToHashSet();
        var ids = new List<string>();
        foreach (var token in board.Tokens)
        {
            if (state.Tokens.GetValueOrDefault(token.Id)?.Ref is not { } key || !remaining.Contains(key))
                continue;
            if (!StoryVisibility.CanSeeTokenFace(state, token, seat))
                return null;
            if (StoryDeploymentCells.OnGround(board, token))
                ids.Add(token.Id);
            remaining.Remove(key);
        }
        return remaining.Count == 0 ? [.. ids] : null;
    }

    private bool VisibleToken(string reference, string? seat)
    {
        if (state.Tokens.Any(pair => pair.Value.Ref == reference && !StoryVisibility.CanSeeToken(state, pair.Key, seat)))
            return false;
        var placement = room.Package.Scenarios.Single(s => s.Id == room.ScenarioId).Tokens.FirstOrDefault(t => t.Ref == reference);
        return placement is not null ? StoryVisibility.Allows(placement.Audience, seat)
            : state.Tokens.Values.Any(t => t.Ref == reference);
    }
}

using Tactable.Geometry;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    // 复用真正可选的逐项候选。只看 TargetIds 会把同一物件上的另一个动作也当成目标。
    private InteractionCandidate[] selectableInteractions = [];

    internal (ObjectiveInteractionView[]? Hints, Dictionary<string, int>? Distances)
        ProjectObjectives(ActionOptionView[] available)
    {
        var story = board.Story!;
        if (room.Package.Scenarios.FirstOrDefault(s => s.Id == room.ScenarioId)?.Script is null)
            return default;
        var current = ActionEngine.CurrentFigure(board);
        if (current is not null && !StoryVisibility.CanSeeFigure(board, current.Id, seat))
            return default;

        var geometry = TableGeometry.For(board, room.Package);
        var distances = new Dictionary<string, int>();
        var hints = new List<ObjectiveInteractionView>();
        var engine = new StoryEngine(room, board, room.Seq);
        var goals = story.Objectives.Where(g => g.Audience == "all"
            || g.Seat == "p2" && seat == g.Seat && StoryVisibility.Allows(g.Audience ?? g.Seat, seat)).ToArray();
        var button = Array.FindIndex(available, a => a.Type == "interact");
        var observer = current is not null && current.Owner != seat && button >= 0
            ? new BoardActions(room, board, current.Owner, default) : null;
        var targets = InteractionTargets();
        foreach (var target in targets)
        {
            var token = target.Kind == "token" ? RequireInteractionToken(target.Id) : null;
            var reference = token is null ? target.Id : MissionInteractions.TokenRef(board, target.Id);
            var applicable = target.Kind == "figure"
                ? MissionInteractions.ForFigure(room, board, board.Figures.Single(f => f.Id == target.Id))
                : MissionInteractions.For(room, board, target.Kind, reference, target.Id);
            var definitions = applicable.ToArray();
            var open = token is null || token.FaceUp;
            if (current is not null && token is not null && open)
            {
                var footprint = definitions.FirstOrDefault(r => r.ActorRegionId is not null
                    && goals.Any(g => engine.IsObjectiveRule(g, r)));
                if (ObjectiveDistance(geometry, current, target, token, footprint) is { } steps)
                    distances[token.Id] = steps;
            }
            if (target.Kind == "door" && (DoorObjects.Find(board, DoorObjects.Groups(room, board), target.Id)
                is not { } door || DoorObjects.IsOpen(board, door)))
                continue;
            foreach (var goal in goals)
            {
                var ordinary = definitions.Length == 0 && open && (target.Kind == "door"
                    ? goal.DoorIds?.Contains(target.Id) == true
                    : token is not null && reference is not null && goal.TokenRefs?.Contains(reference) == true);
                if (ordinary)
                    Add(goal, null);
                foreach (var rule in definitions)
                    if ((open || rule.PublicWhileHidden) && engine.IsObjectiveRule(goal, rule))
                        Add(goal, rule);
            }

            void Add(Objective goal, StoryInteraction? rule)
            {
                var actor = current?.Owner == goal.Seat ? current : null;
                // 有指定行动者时，结束激活后仍保留该棋子与目标的距离和缺口。
                if (rule?.Actor?.GroupRef is { } group && story.Groups.TryGetValue(group, out var groupId)
                    && board.Figures.Where(f => f.GroupId == groupId && MissionInteractions.IsOnBoard(f)
                        && StoryVisibility.CanSeeFigure(board, f.Id, seat)).ToArray() is [var required])
                    actor = required;
                if (actor is null || actor.Owner != goal.Seat || !MissionInteractions.IsOnBoard(actor)
                    || target.Kind == "figure" && target.Id == actor.Id)
                    return;
                var acting = actor.Id == current?.Id && button >= 0;
                var options = selectableInteractions.Where(c => c.Target == target).ToArray();
                // 非行动席只看双方都明知的公开机会，不发送对方手牌、私有代价或完整候选。
                if (acting && observer is not null && open && goal.Audience == "all"
                    && rule is null or { Check: null, When: null or { Type: "figure", State: "inside", Selector.Seat: not null } }
                    && (token is null || StoryVisibility.CanSeeToken(story, token.Id, null))
                    && EffectRuntime.InteractionBlocked(room, board, actor) is null)
                    options = observer.InteractionOptions(geometry, actor, target, strict: false)
                        .Where(c => observer.InteractionCostReason(actor, c) is null).ToArray();
                var selected = acting ? options.FirstOrDefault(c => c.Rule.MissionInteractionId == rule?.Id) : null;
                var enabled = selected is not null && (observer is not null || available[button].Enabled);
                if (!enabled && rule is not null && !ActorMatches(actor, rule))
                    return;
                if (token is not null && board.Interaction.Carriers.TryGetValue(token.Id, out var carrier)
                    && (carrier != actor.Id || rule?.CarriedByActor != true))
                    return;
                var distance = current?.Id == actor.Id && token is not null && distances.TryGetValue(token.Id, out var d)
                    ? d : ObjectiveDistance(geometry, actor, target, token, rule);
                var label = selected is not null && open && observer is null ? InteractionChoiceLabel(selected)
                    : rule?.Label ?? (token is not null && open ? TokenLabel(token) : goal.TextZh ?? goal.Text);
                var wins = enabled && open && rule?.Check is null && selected!.Rule.Check is null && options.Length == 1
                    && (observer ?? this).InteractionCostReason(actor, selected!) is null
                    // 和真正提交时用同一个响应窗口。只收起胜利提示，不泄露谁能响应或用哪张牌。
                    && !(observer ?? this).CanRespondBeforeInteraction(actor, selected!)
                    && StoryEngine.FinishesObjective(room, board, goal, actor, target, rule);
                var missing = enabled ? [] : Shortfalls(engine, geometry, actor, target, rule, distance, acting, open);
                hints.Add(new(goal.Id, goal.Seat, actor.Id, target, label, distance, enabled, missing, wins));
            }
        }

        if (button >= 0 && observer is null && hints.Any(h => h.Enabled))
        {
            var winning = hints.Where(h => h.Wins).Select(h => h.Target.Id).Distinct().ToArray();
            available[button] = available[button] with
            {
                Objective = true,
                ObjectiveTargetIds = hints.Where(h => h.Enabled).Select(h => h.Target.Id).Distinct().ToArray(),
                Wins = winning.Length > 0,
                WinningTargetIds = winning.Length == 0 ? null : winning
            };
        }
        return (hints.Count == 0 ? null : [.. hints], distances.Count == 0 ? null : distances);
    }

    private bool ActorMatches(FigureView actor, StoryInteraction rule) => rule.Actors is { } actors
        ? actors.Any(a => MissionInteractions.Matches(board, room.Package, actor, a))
        : MissionInteractions.Matches(board, room.Package, actor, rule.Actor);

    private ObjectiveShortfall[] Shortfalls(StoryEngine engine, BoardGeometry geometry, FigureView actor, AttackTarget target,
        StoryInteraction? rule, int? distance, bool acting, bool open)
    {
        var reasons = new List<ObjectiveShortfall>();
        if (!acting)
            reasons.Add(new(board.Activation?.FigureId == actor.Id ? "waiting"
                : board.Groups.Any(g => g.Id == actor.GroupId && g.Activated) ? "activationSpent" : "activate"));
        else if (open && rule?.MovementPointCost is { } cost)
        {
            var points = board.ActionState.MovementPoints;
            if (points < cost && !rule.FirstFreePerActivation)
                reasons.Add(new("movement", cost - points, points, cost));
        }
        else if (board.Activation?.ActionsLeft == 0)
            reasons.Add(new("action", 1, 0, 1));
        if (open && engine.CountShortfall(rule?.When) is { } count)
            reasons.Add(count);
        if (open && (rule?.NoAdjacent ?? rule?.NoNearby?.Figure) is { Seat: { } side } filter
            && filter.ReservationIds is null && filter.GroupRef is null && filter.MarkerCount is null)
        {
            IReadOnlyList<Cell> cells = target.Kind switch
            {
                "figure" => OccupiedCells(board, board.Figures.Single(f => f.Id == target.Id)),
                "token" when board.Tokens.Find(t => t.Id == target.Id) is { } t => [new Cell(t.X, t.Y)],
                _ => []
            };
            var radius = rule!.NoAdjacent is null ? rule.NoNearby!.Distance : 1;
            var blocking = board.Figures.Count(f => MissionInteractions.IsOnBoard(f)
                && StoryVisibility.CanSeeFigure(board, f.Id, null)
                && MissionInteractions.Matches(board, room.Package, f, filter)
                && cells.Any(cell => rule.NoAdjacent is null
                    ? geometry.IsWithin(MeasureTarget.At(cell), MeasureTarget.ForFigure(f.Id), radius)
                    : geometry.IsAdjacent(MeasureTarget.At(cell), MeasureTarget.ForFigure(f.Id))));
            if (blocking > 0)
                reasons.Add(new(rule.NoAdjacent is null ? "nearby" : "adjacentEnemy", blocking, blocking, radius, Seat: side));
        }
        var range = rule?.RequireSameSpace == true ? 0
            : target.Kind is "figure" or "region" || rule?.RequireAdjacent == true || actor.Owner != seat ? 1
            : CampaignSupply.Bonuses(room, board, actor).Select(item => item.ObjectRange).DefaultIfEmpty(1).Max();
        if (distance is null)
            reasons.Add(new("unreachable"));
        else if (distance > range)
            reasons.Add(new("distance", distance - range, distance, range));
        else if (rule?.RequireAdjacent == true && distance == 0)
            reasons.Add(new("adjacent"));
        return reasons.Count == 0 ? [new("blocked")] : [.. reasons];
    }

    private int? ObjectiveDistance(BoardGeometry geometry, FigureView actor, AttackTarget target,
        TokenView? token, StoryInteraction? rule)
    {
        var origin = MeasureTarget.ForFigure(actor.Id);
        int? Nearest(IEnumerable<Cell> cells) => cells.Select(c => geometry.Distance(origin, MeasureTarget.At(c))).Min();
        if (token is not null)
        {
            if (board.Interaction.Carriers.GetValueOrDefault(token.Id) == actor.Id)
                return 0;
            var distance = ObjectDistance(geometry, actor, token);
            // 旧包把多格物件写成一枚图标和一圈可互动格。只认包围图标的完整矩形外圈，
            // 避免把远程开关等任意许可区当成物件占地。
            if (rule?.ActorRegionId is { } id && MissionInteractions.Region(room, board, id) is { } region
                && RegionCells(region) is { Length: > 0 } cells)
            {
                int left = cells.Min(c => c.X), right = cells.Max(c => c.X);
                int top = cells.Min(c => c.Y), bottom = cells.Max(c => c.Y);
                if (left < token.X && token.X < right && top < token.Y && token.Y < bottom
                    && cells.Distinct().Count() == 2 * (right - left + bottom - top)
                    && cells.All(c => c.X == left || c.X == right || c.Y == top || c.Y == bottom))
                    return (from x in Enumerable.Range(left + 1, right - left - 1)
                            from y in Enumerable.Range(top + 1, bottom - top - 1)
                            select geometry.Distance(origin, TableGeometry.TokenEndpoint(room, board, token with { X = x, Y = y })))
                        .Min() ?? distance;
            }
            return distance;
        }
        return target.Kind switch
        {
            "figure" => geometry.Distance(origin, MeasureTarget.ForFigure(target.Id)),
            "door" => Nearest(DoorObjects.Cells(board, DoorObjects.Find(board, DoorObjects.Groups(room, board), target.Id)!)) + 1,
            "region" when MissionInteractions.Region(room, board, target.Id) is { } area => Nearest(RegionCells(area)),
            _ => null
        };
    }

    private int? ObjectDistance(BoardGeometry geometry, FigureView actor, TokenView token)
    {
        var main = board.Tokens.Find(t => t.Id == token.AttackTargetId && t.FaceUp
            && StoryVisibility.CanSeeToken(board.Story!, t.Id, seat)) ?? token;
        return AttackParts(main).Select(part => geometry.Distance(MeasureTarget.ForFigure(actor.Id),
            TableGeometry.TokenEndpoint(room, board, part))).Min();
    }
}

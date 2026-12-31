using Tactable.Server.Table;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    // 目标编号会在剧情推进后复用。只有不换文案的同名互动，或明确设置了
    // 当前这版目标、且已经公开的胜利前置事件，才能代替作者写的关联。
    internal bool IsObjectiveRule(Objective goal, StoryInteraction rule)
    {
        if (goal.InteractionIds is { } ids)
            return ids.Contains(rule.Id);
        if (rule.Id == goal.Id && script.Setup?.Actions?.Any(a => a.Objective?.Id == goal.Id) != true
            && !script.Events.Any(e =>
            e.Actions?.Any(a => a.Objective?.Id == goal.Id) == true))
            return true;
        return rule.Target is { Kind: "token", Ref: { } reference }
            && script.Results.Any(result => result.Id == goal.Id && result.Winner == goal.Seat
                && result.Mode != "manual" && result.When is { Type: "all", Conditions: { } parts }
                && parts.Any(c => c is { Type: "event", EventId: { } id } && PublishedGoal(id, goal))
                && parts.Any(c => c is { Type: "token", State: "interacted", Refs: [var token] }
                    && token == reference && (c.Seat is null || c.Seat == goal.Seat)
                    && (c.InteractionId == rule.Id || c.InteractionId is null
                        && script.Interactions!.Count(r => r.Target.Kind == "token" && r.Target.Ref == token) == 1)));
    }

    private bool PublishedGoal(string id, Objective goal) => state.LastTriggered.ContainsKey(id)
        && script.Events.Any(e => e.Id == id && StoryVisibility.Allows(e.Audience, null)
            && e.Actions?.Any(a => a.Type == "objective.set" && a.Objective is { } current
                && current.Id == goal.Id && current.Seat == goal.Seat
                && current.Text == goal.Text && current.TextZh == goal.TextZh) == true);

    // 只在新的读取实例上提供本次互动信号。既不执行事件，也不试跑隐藏分支。
    internal static bool FinishesObjective(RoomState room, BoardState board, Objective goal,
        FigureView actor, AttackTarget target, StoryInteraction? rule)
    {
        var read = new StoryEngine(room, board, room.Seq)
        {
            interacted = target.Kind is "token" or "figure" ? target.Id : null,
            interactionSeat = goal.Seat,
            interactingFigureId = actor.Id,
            TokenInteractionId = rule?.Id
        };
        if (rule is not null && goal.Finishes?.FirstOrDefault(f => f.InteractionId == rule.Id) is { } finish)
            return read.script.Results.Any(r => r.Mode != "manual" && r.Winner == goal.Seat)
                && (finish.Damage is null || read.DestroysTarget(target, finish.Damage.Value))
                && (finish.When is null || board.Trackers.Any(t => t.Id == finish.When.Id
                    && StoryVisibility.CanSeeTracker(room, t, null)) && read.Matches(finish.When, null, includeSignals: false));

        // 只认正向、当场命中的互动。其他胜因、未来事件、手动裁决都不能点亮胜利。
        bool Direct(StoryCondition c) => c is { Type: "token" or "figure", State: "interacted", Nearby: null }
            && c.Type == target.Kind && read.Matches(c, null);
        bool Satisfied(StoryCondition c) => Direct(c) || c switch
        {
            { Type: "event", EventId: { } id } => read.PublishedGoal(id, goal) && read.Matches(c, null),
            { Type: "door", State: "open" or "closed" } => read.Matches(c, null),
            _ => false
        };
        if (target.Kind == "token" && read.TokenChangeWins(goal, target.Id))
            return true;
        return read.script.Results.Where(r => r.Mode != "manual" && r.Winner == goal.Seat)
            .SelectMany(r => Alternatives(r.When)).Any(c => Direct(c)
                || c is { Type: "all", Conditions: { } parts } && parts.Any(Direct) && parts.All(Satisfied));
    }

    // 已公开的单步翻面、销毁或领取可以从移除条件推出。只在副本里补本枚的记录，
    // 不改变桌面，也不把“任意一枚”误报成“最后一枚”。
    private bool TokenChangeWins(Objective goal, string tokenId)
    {
        if (MissionInteractions.TokenRef(board, tokenId) is not { } reference)
            return false;
        var change = script.Events.FirstOrDefault(e => e.Mode != "manual" && e.Choice is null
            && StoryVisibility.Allows(e.Audience, null) && !state.LastTriggered.ContainsKey(e.Id)
            && e.When is { Type: "token", State: "interacted", Nearby: null } && Matches(e.When, null)
            && e.Actions is [{ Type: "token.remove" or "token.flip", Ref: var id }] && id == reference);
        if (change is null)
            return false;
        var action = change.Actions![0];
        var next = action.Type == "token.flip"
            ? board with { Tokens = board.Tokens.Select(t => t.Id == tokenId ? t with { FaceUp = false } : t).ToList() }
            : board with { Story = state with
                {
                    RemovedTokens = new(state.RemovedTokens) { [reference] = new(action.Reason!, goal.Seat) }
                } };
        var after = new StoryEngine(room, next, seq);
        bool PublicChange(StoryCondition c) => c switch
        {
            { Type: "all" } => c.Conditions!.All(PublicChange),
            { Type: "not", Condition: { Type: "token", State: "faceUp", Refs: { } faces, DefId: null } }
                => faces.All(r => VisibleToken(r, null)),
            { Type: "token", State: "removed", Refs: { } refs } => refs.All(r => r == reference || VisibleToken(r, null)),
            _ => false
        };
        return script.Results.Where(r => r.Mode != "manual" && r.Winner == goal.Seat)
            .SelectMany(r => Alternatives(r.When)).Any(c => PublicChange(c)
                && !Matches(c, null, includeSignals: false) && after.Matches(c, null, includeSignals: false));
    }

    private bool DestroysTarget(AttackTarget target, int damage)
    {
        if (target.Kind != "token" || board.Tokens.Find(t => t.Id == target.Id) is not { } part)
            return false;
        var main = part.AttackTargetId is null ? part : board.Tokens.Find(t => t.Id == part.AttackTargetId);
        if (main is not { FaceUp: true, Health: { } health } || !StoryVisibility.CanSeeToken(state, main.Id, null))
            return false;
        var left = health - (main.Damage ?? 0);
        return left > 0 && left <= damage;
    }

    internal ObjectiveShortfall? CountShortfall(StoryCondition? condition)
    {
        if (condition is not { Type: "figure", State: "inside", RegionId: { } id, Op: "lte",
                Number: { } limit, Selector.Seat: { } side }
            || condition.Selector != new FigureSelector(null, null, null, side, null, null)
            || Regions.FirstOrDefault(r => r.Id == id) is not { } region
            || FigureStateMatcher(condition) is not { } inside)
            return null;
        // 沿用任务自己的占区判定，大体型跨多格仍只算一枚。绝不报出隐藏单位数。
        var figures = board.Figures.Where(f => SelectsFigure(condition.Selector, f) && inside(f)).ToArray();
        return figures.Length > limit && figures.All(f => StoryVisibility.CanSeeFigure(board, f.Id, null))
            ? new("count", figures.Length - limit, figures.Length, limit, id, region.NameZh ?? region.Name, side)
            : null;
    }
}

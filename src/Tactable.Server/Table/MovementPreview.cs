using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed record RouteStep(int X, int Y, bool Rotate, long Cost, int DifficultExtra, int EnemyExtra,
    RouteEvent[] Events, bool Skipped = false);
internal sealed record RouteEvent(Cell At, string Kind, string? SourceId = null, string? SourceLabel = null,
    int? Amount = null, bool Possible = false, string? TargetId = null, string? Outcome = null, int? Count = null)
{
    internal bool Applied { get; init; }
}

internal static class MovementPreview
{
    private static readonly RuleHooks Hooks = new();

    // 先裁剪，再寻路。只用本席看得见的底座、公开标记和明牌，不查询手牌响应。
    internal static BoardState VisibleBoard(BoardState b, string seat) => b with
    {
        Figures = b.Figures.Where(f => StoryVisibility.CanSeeFigure(b, f.Id, seat)).ToList(),
        Groups = b.Groups.Where(g => StoryVisibility.CanSeeGroup(b, g.Id, seat)).ToList(),
        Tokens = b.Tokens.Where(t => t.FaceUp && (b.Story is null || StoryVisibility.CanSeeToken(b.Story, t.Id, seat))).ToList(),
        Zones = b.Zones.Where(z => z.Kind == "play").Select(z => z with
        {
            Cards = z.Cards.Where(c => c.FaceUp && c.SecretOwner is null
                && (c.AttachedToGroupId is null || StoryVisibility.CanSeeGroup(b, c.AttachedToGroupId, null))).ToList()
        }).ToList()
    };

    internal static RuleBatchContext Context(RoomState room, string seat)
    {
        var story = room.Board.Story is not null && room.Package.Scenarios.Any(s => s.Id == room.ScenarioId && s.Script is not null)
            ? new StoryEngine(room, room.Board, room.Seq) : null;
        return new(room, room.Board, seat, story, Hooks, new("route"), preview: true);
    }

    // 两个查询共用同一次逐步试走。只改副本的棋子和行动记录，不发信号、不执行待选、不写战报。
    // 返回值只表示可以继续复核出手。未确定的反应仍要显示在路线里。
    internal static bool Walk(RuleBatchContext rules, FigureView actor, MovementFootprint[] route,
        MovementEngine engine, int[]? costs = null, bool spaces = false, RouteStep[]? steps = null)
    {
        var board = rules.Board;
        var index = board.Figures.IndexOf(actor);
        var previous = MovementFootprint.Of(actor);
        var legal = previous;
        var stopped = false;
        // 终点推离先于整段入格结算。只数公开的重叠棋子，不替双方选格或推算推离前的伤害。
        var push = ActionEngine.IsMassive(rules.Room, actor)
            ? BoardActions.Overlapping(board, actor, route[^1].Cells().ToHashSet())
                .Count(f => ActionEngine.CanBePushed(rules.Room, board, f)) : 0;
        var certain = push == 0;
        var seen = new HashSet<string>();
        var leave = EffectRuntime.HasRouteRules(rules, RuleTiming.FigureLeaveSpace);
        var enter = EffectRuntime.HasRouteRules(rules, RuleTiming.FigureEnterSpace);
        for (var i = 0; i < route.Length; i++)
        {
            var next = route[i];
            var rotate = previous.W != next.W;
            if (stopped)
            {
                if (steps is null)
                    return false;
                steps[i] = new(next.Cell.X, next.Cell.Y, rotate, 0, 0, 0, [], Skipped: true);
                previous = next;
                continue;
            }
            var last = i == route.Length - 1;
            var entry = spaces ? new MovementCost(1, 0, 0) : engine.Entry(previous, next);
            var cost = costs is null ? entry.Cost : costs[i];
            var events = new List<RouteEvent>();
            if (last && push > 0)
                events.Add(new(next.Cell, "push", Count: push));

            if (costs is not null)
            {
                if (cost > board.ActionState.MovementPoints)
                    return false;
                board.ActionState = board.ActionState with { MovementPoints = board.ActionState.MovementPoints - costs[i] };
            }
            var from = previous.Cells();
            var to = next.Cells();
            var left = from.Except(to).ToArray();
            if (board.Activation?.FigureId == actor.Id && !board.ActionState.LeftStartingSpace
                && left.Any(c => board.ActionState.StartingSpaces.Contains($"cell:{c.X}:{c.Y}")))
                board.ActionState = board.ActionState with { LeftStartingSpace = true };
            actor = actor with { X = next.Cell.X, Y = next.Cell.Y, W = next.W, H = next.H };
            board.Figures[index] = actor;
            if (leave || enter)
            {
                var values = FigureConditionHooks.StepValues(rules, actor, previous, next, "voluntary");
                values["movement.lastStep"] = JsonSerializer.SerializeToElement(last);
                var window = new EffectWindow(actor.Owner, actor.Id, Values: values);
                if (leave)
                    EffectRuntime.RouteEvents(rules, window, RuleTiming.FigureLeaveSpace, left, seen, events);
                if (enter)
                    EffectRuntime.RouteEvents(rules, window, RuleTiming.FigureEnterSpace, to.Except(from).ToArray(), seen, events);
            }
            rules.Story?.RouteEvents(actor, previous, next, seen, events);
            // 一旦要问人，只画原路和可能事件，不能沿其中一种选择继续扣血或截断。
            var canEnd = engine.CanEnd(to);
            var resolved = new List<RouteEvent>();
            foreach (var e in events)
            {
                // 在过路格受阻还要选改道或放置。不能替玩家退到上一个空格。
                if (e.Possible || e.Kind == "reaction" && !e.Applied || e.Kind == "stop" && !canEnd)
                    certain = false;
                if (!certain || e.Kind != "damage" || e.Amount is not { } amount)
                {
                    resolved.Add(certain ? e : e with { Possible = true, Amount = null });
                    continue;
                }
                var actual = FigureDamage.SufferedDamage(board, actor, rules.Room.Package, amount);
                if (actual == 0)
                    continue;
                actor = board.Figures[index] = actor with { Damage = actor.Damage + actual };
                if (!FigureDamage.CanConfirmDefeat(rules.Room, board, actor))
                {
                    resolved.Add(e with { Amount = actual });
                    continue;
                }

                var hero = FigureDamage.IsHero(rules.Room, board, actor);
                var timing = hero && !actor.IsWounded ? RuleTiming.FigureBeforeWound : RuleTiming.FigureBeforeDefeat;
                var window = new EffectWindow(actor.Owner, actor.Id, Values: EffectRuntime.Fields(
                    ("defeat.fromDamage", true), ("defeat.source", e.SourceId)));
                certain = !EffectRuntime.RouteResponses(rules, timing, window).Any();
                var result = DamageEngine.ResolveDefeat(actor, ActionEngine.Unit(rules.Room, actor), hero, board.Activation?.FigureId);
                resolved.Add(e with { Amount = actual, Outcome = result.Kind.ToString().ToLowerInvariant(), Possible = !certain });
                if (certain)
                {
                    actor = board.Figures[index] = result.Figure;
                    // 规则参考手册第 10 页。被号令的英雄首次负伤时，别人的激活仍在继续。
                    if (result.Kind == FigureDefeatKind.Wounded && !result.EndActivation)
                        continue;
                    resolved.Add(new(next.Cell, "stop", e.SourceId, e.SourceLabel));
                    break;
                }
            }
            if (engine.MustStop(next) && !resolved.Any(e => e.Kind == "stop" && !e.Possible))
                resolved.Add(new(next.Cell, "stop", Possible: !certain));
            if (canEnd)
                legal = next;
            for (var j = 0; j < resolved.Count; j++)
                if (resolved[j] is { Kind: "stop", Possible: false } stop)
                {
                    // 负伤翻面结束激活时仍退回可停格，退场只标出事地点。
                    resolved[j] = stop with { At = StatusDeployment.IsOnMap(actor) ? legal.Cell : next.Cell };
                    stopped = true;
                }
            if (steps is not null)
                steps[i] = new(next.Cell.X, next.Cell.Y, rotate, cost, entry.DifficultExtra, entry.EnemyExtra, [.. resolved]);
            else if (!certain || stopped)
                return false;
            previous = next;
        }
        return certain && !stopped;
    }
}

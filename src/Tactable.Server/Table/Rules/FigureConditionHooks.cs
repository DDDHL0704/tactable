using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Geometry;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal static class FigureConditionHooks
{
    private sealed record FigureTimingData(string? FigureId, string GroupId, string Seat, bool PartOfPaidAction = false);

    internal static void Register(RuleHooks hooks)
    {
        hooks.Register(RuleTiming.AfterAction, RuleHookScope.Mission, 0, "conditions.afterAction",
            (context, trigger) => ResolveTiming(context, trigger, ConditionTiming.ActionResolved));
        hooks.Register(RuleTiming.ActivationEnd, RuleHookScope.Mission, 0, "conditions.activationEnd",
            (context, trigger) => ResolveTiming(context, trigger, ConditionTiming.ActivationEnded));
    }

    internal static bool PreventsSpecialActions(PackageDef package, FigureView? figure) =>
        figure is { Conditions.Length: > 0 } && package.Conditions.Any(c => c.PreventSpecialActions && figure.Conditions.Contains(c.Id));

    internal static bool PreventsSurgeAbilities(PackageDef package, FigureView? figure) =>
        figure is { Conditions.Length: > 0 } && package.Conditions.Any(c => c.PreventSurgeAbilities && figure.Conditions.Contains(c.Id));

    // 跳过常规激活的组仍可获赠行动。单独检查任务限制，事件内给的行动立即可用。
    private static bool WaitingForEvent(BoardState board, FigureView figure) =>
        board.Story is { } story
        && story.GroupStats.GetValueOrDefault(figure.GroupId)?.PreventMoveAndAttackUntilEventId is { } id
        && !story.Events.Any(reveal => reveal.Id == id);

    internal static string? AttackBlocked(PackageDef package, BoardState board, FigureView figure) =>
        WaitingForEvent(board, figure) ? "任务规定该组暂时不能攻击" :
        ConditionEngine.CanAttack(ForQuery(figure), Definitions(package, figure)) ? null : "眩晕时不能攻击，先解除眩晕";

    internal static string? MoveBlocked(PackageDef package, BoardState board, FigureView figure, bool voluntary) =>
        voluntary && WaitingForEvent(board, figure) ? "任务规定该组暂时不能移动" :
        ConditionEngine.CanLeaveSpace(ForQuery(figure), Definitions(package, figure), voluntary)
            ? null : "眩晕不能主动离格";

    internal static bool Retained(BoardState board, PackageDef package, FigureView figure, string id) =>
        board.Zones.Any(zone => !zone.Disabled && zone.Kind == "play" && zone.Cards.Any(card =>
            card.AttachedToGroupId == figure.GroupId && !card.Disabled && card.FaceUp
            && !board.Interaction.ExhaustedCardIds.Contains(card.Id)
            && package.Cards.Any(def => def.Id == card.DefId && def.RetainAttachedConditionId == id)));

    internal static string[] Discardable(BoardState board, PackageDef package, FigureView figure)
    {
        var definitions = Definitions(package, figure);
        return figure.Conditions.Where(id => definitions[id].SpecialActionDiscard
            && !Retained(board, package, figure, id)).ToArray();
    }

    internal static ConditionRollSnapshot CaptureRoll(RuleBatchContext context, string figureId, ConditionRollRole role,
        string? focusDieId = null)
    {
        var figure = FigureDamage.RequireFigure(context.Board, figureId);
        return ConditionEngine.CaptureRoll(FigureDamage.Conditions(context.Board, figure),
            Definitions(context.Room.Package, figure, focusDieId), role);
    }

    internal static ConditionModifier ResultModifiers(RuleBatchContext context, string figureId, ConditionRollRole role)
    {
        var figure = FigureDamage.RequireFigure(context.Board, figureId);
        return ConditionEngine.CaptureResultModifiers(FigureDamage.Conditions(context.Board, figure),
            Definitions(context.Room.Package, figure), role);
    }

    internal static void ResolveRoll(RuleBatchContext context, string figureId, ConditionRollSnapshot roll,
        string? audience = null)
    {
        if (context.Board.Figures.Find(item => item.Id == figureId) is not { Defeated: false, IsWithdrawn: false } figure)
            return;
        var timing = roll.Modifier.Role == ConditionRollRole.Test ? ConditionTiming.TestResolved : ConditionTiming.AttackResolved;
        Resolve(context, figure, new(timing) { Roll = roll }, audience);
    }

    internal static void NotifyConditionChange(RuleBatchContext? context, FigureView figure, string conditionId, bool applied,
        string? applierId = null, string? attackId = null)
    {
        if (context is null)
            return;
        BoardActions.NoteAttackChange(context.Board, figure.Id, steps => steps with
        {
            Conditions = [.. steps.Conditions, new(figure.Id, conditionId, applied ? "gained" : "removed")]
        }, attackId);
        var timing = applied ? RuleTiming.ConditionApplied : RuleTiming.ConditionDiscarded;
        var key = $"condition:{context.Sequence}:{figure.Id}:{conditionId}:{(applied ? "applied" : "discarded")}";
        var values = EffectRuntime.Fields(("condition.figure", figure.Id), ("condition.id", conditionId));
        if (applied && context.Board.Figures.Find(f => f.Id == applierId) is { } applier)
        {
            // 同一批里可能先移除再获得同名状态。响应只针对当次新增的实例。
            var instance = FigureDamage.Conditions(context.Board, figure).Single(c => c.Id == conditionId).InstanceId;
            key += ":" + instance;
            values["condition.instance"] = JsonSerializer.SerializeToElement(instance);
            values["condition.applier"] = JsonSerializer.SerializeToElement(applier.Id);
            values["condition.applier.owner"] = JsonSerializer.SerializeToElement(applier.Owner);
            values["effect.audience"] = JsonSerializer.SerializeToElement(StoryVisibility.Intersect(
                FigureDamage.Audience(context.Board, figure.Id), FigureDamage.Audience(context.Board, applier.Id)));
        }
        EffectRuntime.Enqueue(context, timing, key, new(figure.Owner, figure.Id, Values: values));
    }

    internal static void NotifyConditionChanges(RuleBatchContext? context, FigureView figure,
        IEnumerable<string> previous, IEnumerable<string> current, string? applierId = null)
    {
        var before = previous.ToHashSet(StringComparer.Ordinal);
        var after = current.ToHashSet(StringComparer.Ordinal);
        foreach (var id in after.Except(before))
            NotifyConditionChange(context, figure, id, applied: true, applierId);
        foreach (var id in before.Except(after))
            NotifyConditionChange(context, figure, id, applied: false);
    }

    // 是否逐步处理巨型移动只看公开的规则配置，不能由对手的手牌决定路径或日志。
    internal static bool StepwisePush(RuleBatchContext rules, FigureView figure) =>
        rules.Room.Mode == "skirmish" && rules.Board.SkirmishSetupCompleted && ActionEngine.IsMassive(rules.Room, figure)
        && rules.Room.Package.Effects?.Any(e => e.Timing.Contains(RuleTiming.FigureBeforeLeaveSpace)) == true;

    private static bool HasExitResponses(RuleBatchContext rules) =>
        rules.Room.Mode == "skirmish" && rules.Board.SkirmishSetupCompleted
        && rules.Room.Package.Effects?.Any(e => e.Timing.Contains(RuleTiming.FigureBeforeLeaveSpace)
            && rules.Board.Zones.Any(z => z.Kind == "hand" && z.Cards.Any(c => c.DefId == e.Source.Ref))) == true;

    internal static bool InterruptExit(RuleBatchContext rules, FigureView figure, MovementFootprint next, string mode = "voluntary")
    {
        if (!HasExitResponses(rules))
            return false;
        var window = new EffectWindow(figure.Owner, figure.Id,
            Values: StepValues(rules, figure, MovementFootprint.Of(figure), next, mode));
        return rules.Enqueue(RuleTiming.FigureBeforeLeaveSpace, $"exit:{RoomState.NewId()}",
            JsonSerializer.SerializeToElement(window, Database.Json));
    }

    internal const string ResumePath = "movement.resumePath";
    private sealed record RemainingPath(string FigureId, MovementFootprint From, Cell[] Steps, bool Push,
        InsertedAction? Order, bool MobileTransit = false, Cell[]? Walked = null, MovementView? Report = null, string? Audience = null,
        bool ExitChecked = true, FollowingWork? Following = null, int? Budget = null, MovementCost? Spent = null)
    {
        internal MovementView? WalkedReport(RoomState room)
        {
            if (Spent is not { } paid || Report is null)
                return Report?.Walked(room, Steps.Length);
            var length = Report.Path.Length - Steps.Length;
            return length <= 1 ? null : Report with { Path = Report.Path[..length], Cost = paid.Cost,
                DifficultExtra = paid.DifficultExtra, EnemyExtra = paid.EnemyExtra };
        }
    }

    internal static MovementView? PendingRoute(RoomState room, RuleBatch batch, string? seat)
    {
        var board = room.Board;
        // 离格响应可嵌在普通移动中。先找内层的续走，不能把待选里的目的地当成已走的格子。
        var hooks = batch.Queue.Concat(batch.AfterInsertedActions ?? [])
            .Concat((batch.SuspendedAttacks ?? []).SelectMany(attack => attack.Queue));
        if (BoardActions.PendingOverlap(batch.Choice!, hooks) is { Report: { } overlap, Remaining: var count })
            return Visible(overlap.Walked(room, count), null);
        var resume = hooks.FirstOrDefault(hook => hook.Continuation && hook.EffectId == ResumePath);
        if (resume?.Trigger.Data?.Deserialize<RemainingPath>(Database.Json) is { } path)
            return Visible(path.WalkedReport(room), path.Audience);

        return batch.Movement is { NextStep: > 0 } move && move.MapId == board.Map.Id
            ? Visible(move.Report(), move.Audience) : null;

        MovementView? Visible(MovementView? route, string? audience)
        {
            // 起步时的受众和此刻的可见范围都要满足。中途被移走的棋子不再沿旧路线演。
            if (route is null || !StoryVisibility.Allows(audience, seat)
                || !StoryVisibility.CanSeeFigure(board, route.FigureId, seat)
                || board.Figures.Find(f => f.Id == route.FigureId) is not { } mover
                || !EffectRuntime.InPlay(mover) || MovementView.Step(MovementFootprint.Of(mover)) != route.Path[^1])
                return null;
            return route;
        }
    }

    internal static void MoveAlongPath(RuleBatchContext rules, FigureView figure, Cell[] path,
        bool push, bool mobileTransit, Action<Cell, MovementView> arrived, MovementReach? regionExit = null,
        bool spendPoints = false, string? audience = null, int? immediatePoints = null)
    {
        var board = rules.Board;
        var end = path[^1];
        var report = MovementView.Travel(figure, path, regionExit?.Footprints, push,
            spendPoints || immediatePoints.HasValue ? ActionEngine.Movement(rules.Room, board, figure) : null);
        if (InterruptPath(rules, figure, path, push, mobileTransit: mobileTransit, report: report,
                audience: audience, budget: immediatePoints))
        {
            // 被离格响应打断时还没走到，走完剩下的路再写。
            if (board.Figures.Find(item => item.Id == figure.Id) is { } moved && moved.X == end.X && moved.Y == end.Y)
                arrived(end, report);
            return;
        }
        var footprints = regionExit?.Footprints;
        var landing = footprints?[^1];
        board.Figures[board.Figures.FindIndex(item => item.Id == figure.Id)] = figure with
        {
            X = end.X, Y = end.Y, W = landing?.W ?? figure.W, H = landing?.H ?? figure.H
        };
        arrived(end, report);
        if (rules.Story is not null)
            rules.RegionMovement = new(board.Map.Id, figure.Id, new(figure.X!.Value, figure.Y!.Value), path)
            {
                StartFootprint = footprints is null ? null : MovementFootprint.Of(figure),
                Footprints = footprints
            };
        NotifyMovementPath(rules, figure, path, push ? "push" : "voluntary", footprints, regionExit: regionExit is not null);
    }

    // 效果和插入移动不花当前激活的移动点，也可能嵌在普通移动响应中，单独保存剩余路线。
    internal static bool InterruptPath(RuleBatchContext rules, FigureView figure, IReadOnlyList<Cell> path,
        bool push, InsertedAction? order = null, bool resuming = false, bool mobileTransit = false, Cell[]? walked = null,
        MovementView? report = null, string? audience = null, bool exitChecked = true,
        int? budget = null, MovementCost spent = default)
    {
        // 即时移动只有这笔独立点数，没有插入行动。两者都须在当前格结完响应才走下一格。
        var stepwise = order is not null || budget.HasValue;
        var checkSteps = stepwise && path.Count > 1;
        if (!resuming && !checkSteps && !HasExitResponses(rules) && !(order is not null && StepwisePush(rules, figure)))
            return false;
        var board = rules.Board;
        var index = board.Figures.IndexOf(figure);
        var mode = push ? "push" : "voluntary";
        var current = figure;
        budget ??= order?.MoveBudget(rules, figure);
        var pricing = stepwise && order?.CountSpaces != true ? ActionEngine.Movement(rules.Room, board, figure) : null;
        // 中断时只保存已经走过的路线，续走失败也不能把未走的格子算进去。
        var route = rules.Story is null ? null : new List<Cell>(walked ?? [new(figure.X!.Value, figure.Y!.Value)]);
        RemainingPath Pause(MovementFootprint from, int taken, bool checkedExit) =>
            new(figure.Id, from, [.. path.Skip(taken)], push, order, mobileTransit, route?.ToArray(), report, audience,
                checkedExit, stepwise ? rules.SuspendFollowingWork() : null, budget, stepwise ? spent : null);

        for (var i = 0; i < path.Count; i++)
        {
            var origin = MovementFootprint.Of(current);
            var start = rules.AppendedHookIndex;
            if ((!resuming || !exitChecked || i > 0) && InterruptExit(rules, current, origin with { Cell = path[i] }, mode))
            {
                var remaining = Pause(origin, i, true);
                var data = JsonSerializer.SerializeToElement(remaining, Database.Json);
                if (resuming)
                    rules.ContinueAfterAppendedHooks(start, ResumePath, data);
                else
                    rules.EnqueueContinuation(ResumePath, data);
                return true;
            }
            if (order is not null && i == path.Count - 1 && BoardActions.StartMassivePush(rules, current,
                    origin with { Cell = path[i] }, [path[i]], null, order, report: report))
                return true;
            // 过格时记下实际加价，响应中的位移不能改变已走路段的费用。
            if (pricing is not null)
            {
                var entry = pricing.Entry(origin, origin with { Cell = path[i] });
                spent = new(spent.Cost + entry.Cost, spent.DifficultExtra + entry.DifficultExtra,
                    spent.EnemyExtra + entry.EnemyExtra);
            }
            board.Figures[index] = current with { X = path[i].X, Y = path[i].Y };
            if (route is not null)
            {
                route.Add(path[i]);
                rules.RegionMovement = new(board.Map.Id, figure.Id, route[0], [.. route.Skip(1)]);
                // 逐格移动有独立的触发编号，只揭开已走到的部分。
                if (stepwise)
                    rules.Story!.RevealAdjacentRegions(new(board.Map.Id, figure.Id, origin.Cell, [path[i]])
                        { StartFootprint = origin });
            }
            NotifyMovementPath(rules, current, [path[i]], mode, pathId: $"movement:{RoomState.NewId()}",
                hasMoreSteps: i + 1 < path.Count);
            current = board.Figures[index];
            // 插入移动也可能在进格时引出反击。恢复时仍要检查下一格的离格前响应。
            if (stepwise && i + 1 < path.Count && rules.AppendedHookIndex > start)
            {
                var remaining = Pause(MovementFootprint.Of(current), i + 1, false);
                var data = JsonSerializer.SerializeToElement(remaining, Database.Json);
                if (order is null && !resuming)
                    rules.EnqueueContinuation(ResumePath, data);
                else
                    rules.ContinueAfterAppendedHooks(start, ResumePath, data);
                return true;
            }
        }
        order?.CompleteMove(rules, current, report);
        return true;
    }

    internal static void PlaceInterruptedPath(RuleBatchContext rules, string optionId, JsonElement? data)
    {
        var path = data!.Value.Deserialize<RemainingPath>(Database.Json)!;
        var mover = rules.Board.Figures.Single(item => item.Id == path.FigureId);
        var placed = rules.PlaceInterruptedMover(mover, optionId, path.Audience);
        path.Order?.AfterMove(rules, placed);
    }

    internal static void ResumeInterruptedPath(RuleBatchContext rules, RuleTrigger trigger)
    {
        if (rules.Story?.IsEnded == true)
            return;
        if (rules.HasPendingInsertedActions && rules.Board.Attack is null)
        {
            rules.DeferAfterInsertedActions(ResumePath, trigger.Data!.Value);
            return;
        }
        var path = trigger.Data!.Value.Deserialize<RemainingPath>(Database.Json)!;
        rules.RestoreFollowingWork(path.Following);
        var mover = rules.Board.Figures.Find(f => f.Id == path.FigureId);
        if (mover is null || !EffectRuntime.InPlay(mover) || MovementFootprint.Of(mover) != path.From)
            return;
        var movement = ActionEngine.Movement(rules.Room, rules.Board, mover, allowMassivePush: path.Order is not null,
            allowMovementLinks: !path.Push, voluntary: !path.Push, mobileTransit: path.MobileTransit);
        var walked = path.WalkedReport(rules.Room);
        var report = path.Report;
        var spent = path.Spent ?? new MovementCost(walked?.Cost ?? 0, walked?.DifficultExtra ?? 0, walked?.EnemyExtra ?? 0);
        var budget = path.Budget ?? path.Order?.MoveBudget(rules, mover);
        var remaining = budget.HasValue
            ? budget.Value - (path.Order?.CountSpaces == true ? (walked?.Path.Length ?? 1) - 1 : (int)spent.Cost)
            : int.MaxValue;
        if (MoveBlocked(rules.Room.Package, rules.Board, mover, voluntary: !path.Push) is not null
            || movement.ValidatePath(path.Steps, remaining, countSpaces: path.Order?.CountSpaces == true).Reason is not null)
        {
            if (path.Order is null && budget.HasValue && walked is not null)
                LogArrival(mover, path.From.Cell, walked);
            // 不能留在同格时只安置移动者，不扣外层行动的余额。
            var landing = ActionEngine.Movement(rules.Room, rules.Board, mover, allowMassivePush: false);
            if (!landing.CanEnd(path.From.Cells()))
            {
                var audience = StoryVisibility.Intersect(path.Audience, FigureDamage.Audience(rules.Board, mover.Id));
                var stops = landing.NearestPlacements(path.From);
                if (stops.Length == 0)
                    throw new OperationError("移动中断，没有可放置的空格");
                path.Order?.LogMove(rules, mover, walked);
                rules.Ask(path.Order?.ChooseSeat ?? mover.Owner, "effect", "无法继续移动，放到最近的哪个空格？",
                    stops.Select(stop => stop.Option(mover.W)).ToArray(), "movement.placePath",
                    JsonSerializer.SerializeToElement(path with { Audience = audience }, Database.Json),
                    figureId: mover.Id, hideOptionCount: audience is not null);
                return;
            }
            if (budget.HasValue && walked is not null)
            {
                var from = walked.Path[^2];
                NotifyEarlyEnd(rules, mover, new(new(from.X!.Value, from.Y!.Value), from.W, from.H), path.From);
            }
            path.Order?.CompleteMove(rules, mover, walked);
            return;
        }
        if (budget.HasValue && path.Order?.CountSpaces != true && report is not null)
        {
            var rest = MovementView.Travel(mover, path.Steps, null, false, movement);
            report = report with { Cost = spent.Cost + rest.Cost, DifficultExtra = spent.DifficultExtra + rest.DifficultExtra,
                EnemyExtra = spent.EnemyExtra + rest.EnemyExtra };
        }
        InterruptPath(rules, mover, path.Steps, path.Push, path.Order, resuming: true, mobileTransit: path.MobileTransit, walked: path.Walked,
            report: report, audience: path.Audience, exitChecked: path.ExitChecked, budget: path.Budget, spent: spent);
        // 插入移动自己写落点。效果移动被打断过的，走完在这里补写。
        var end = path.Steps[^1];
        if (path.Order is null && rules.Board.Figures.Find(f => f.Id == path.FigureId) is { } moved && moved.X == end.X && moved.Y == end.Y)
            LogArrival(moved, end, report);

        void LogArrival(FigureView figure, Cell cell, MovementView? route)
        {
            var name = GroupDisplay.InSentence(rules.Room, rules.Board, figure);
            rules.Log("effect.result", name + ArrivalText(rules, path.Push, cell, route),
                StoryVisibility.Intersect(path.Audience, FigureDamage.Audience(rules.Board, figure.Id)), route,
                summary: budget.HasValue && route is not null ? BattleReport.Walk(name, route) : null);
        }
    }

    internal static string ArrivalText(RuleBatchContext rules, bool push, Cell end, MovementView? report = null) =>
        $"{(push ? "被推动" : "移动")}{report?.RouteText() ?? LogLocation.To(rules.Room, rules.Board, end.X, end.Y)}{report?.CostText()}。";

    private static bool CrossedImpassable(BoardState board, MovementFootprint previous, MovementFootprint next,
        Cell[] from, Cell[] to)
    {
        bool Line(Cell a, Cell b)
        {
            var edgeId = a.X == b.X ? $"h:{a.X},{Math.Max(a.Y, b.Y)}" : $"v:{Math.Max(a.X, b.X)},{a.Y}";
            return board.Map.Edges.Any(edge => edge.Kind == "impassable" && edge.Id == edgeId);
        }

        // 转向时看留在原地的占格和新占的邻格之间有没有线。
        if (previous.W != next.W || previous.H != next.H)
            return from.Intersect(to).Any(kept => to.Except(from).Any(entered =>
                Math.Abs(kept.X - entered.X) + Math.Abs(kept.Y - entered.Y) == 1 && Line(kept, entered)));

        var dx = next.Cell.X - previous.Cell.X;
        var dy = next.Cell.Y - previous.Cell.Y;
        if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1)
            return false;
        // 正交平移看底座前沿越过的边。
        if (dx == 0 || dy == 0)
            return to.Except(from).Any(cell => Line(new(cell.X - dx, cell.Y - dy), cell));
        // 斜移有两条拐角路线，都碰到线才说明起点和终点分在线的两侧。只有一条碰到，是从线的端头绕过去。
        return from.Any(cell =>
        {
            var end = new Cell(cell.X + dx, cell.Y + dy);
            bool Blocked(Cell corner) => Line(cell, corner) || Line(corner, end);
            return Blocked(new(end.X, cell.Y)) && Blocked(new(cell.X, end.Y));
        });
    }

    internal static Dictionary<string, JsonElement> StepValues(RuleBatchContext context, FigureView figure,
        MovementFootprint previous, MovementFootprint next, string mode)
    {
        var from = previous.Cells();
        var to = next.Cells();
        return EffectRuntime.Fields(("movement.figure", figure.Id), ("movement.figure.owner", figure.Owner),
            ("movement.figure.mobile", EffectRuntime.IsMobile(context.Board, figure)),
            ("movement.figure.massive", ActionEngine.IsMassive(context.Room, figure)),
            ("movement.crossedImpassable", mode != "place" && CrossedImpassable(context.Board, previous, next, from, to)),
            ("movement.mode", mode), ("activation.figure", context.Board.Activation?.FigureId),
            ("movement.fromX", previous.Cell.X), ("movement.fromY", previous.Cell.Y),
            ("movement.toX", next.Cell.X), ("movement.toY", next.Cell.Y),
            ("movement.fromSpace", SpaceId(previous.Cell)), ("movement.toSpace", SpaceId(next.Cell)),
            ("movement.fromSpaces", from.Select(SpaceId).ToArray()), ("movement.toSpaces", to.Select(SpaceId).ToArray()),
            ("movement.leftSpaces", from.Except(to).Select(SpaceId).ToArray()),
            ("movement.enteredSpaces", to.Except(from).Select(SpaceId).ToArray()));
    }

    internal static void NotifyEarlyEnd(RuleBatchContext context, FigureView figure,
        MovementFootprint from, MovementFootprint to)
    {
        var values = StepValues(context, figure, from, to, "voluntary");
        values["movement.lastStep"] = JsonSerializer.SerializeToElement(true);
        var passing = new Dictionary<string, JsonElement>(values) { ["movement.lastStep"] = JsonSerializer.SerializeToElement(false) };
        context.EnqueueMovementEnd(new(figure.Owner, figure.Id, Values: values), new(figure.Owner, figure.Id, Values: passing));
    }

    internal static void NotifyMovementPath(RuleBatchContext? context, FigureView figure, IReadOnlyList<Cell> steps,
        string mode = "voluntary", IReadOnlyList<MovementFootprint>? footprints = null, string? pathId = null,
        bool hasMoreSteps = false, bool regionExit = false)
    {
        if (context is null)
            return;
        var previous = MovementFootprint.Of(figure);
        // 插入行动和效果可在同一批中多次移动，按当次路径揭图，不消费上一段路径。
        if (context.Story is { } story && pathId is null && mode != "place")
            story.RevealAdjacentRegions(new(context.Board.Map.Id, figure.Id, previous.Cell, [.. steps])
            {
                StartFootprint = previous,
                Footprints = footprints?.ToArray()
            });
        HashSet<(string Timing, string Effect)>? pathEffects = regionExit ? [] : null;
        for (var step = 0; step < steps.Count; step++)
        {
            var next = footprints?[step] ?? (previous with { Cell = steps[step] });
            var from = previous.Cells();
            var to = next.Cells();
            var action = context.Board.ActionState;
            if (mode == "voluntary" && context.Board.Activation?.FigureId == figure.Id
                && from.Except(to).Any(cell => action.StartingSpaces.Contains(SpaceId(cell))))
                context.Board.ActionState = action with { LeftStartingSpace = true };
            var values = StepValues(context, figure, previous, next, mode);
            // 逐步执行的路径每次只传一格。只有实际走到末步才报告终点。
            values["movement.lastStep"] = JsonSerializer.SerializeToElement(!hasMoreSteps && step + 1 == steps.Count);
            var key = pathId ?? $"movement:{context.Sequence}:{figure.Id}:{step}";
            context.EnqueueMovementStep(key, new(figure.Owner, figure.Id, Values: values), pathEffects);
            previous = next;
        }
    }

    private static string SpaceId(Cell cell) => $"cell:{cell.X}:{cell.Y}";

    internal static FigureView Discard(BoardState board, PackageDef package, FigureView figure, string conditionId)
    {
        if (!Discardable(board, package, figure).Contains(conditionId))
            throw new OperationError("这个状态不能用特殊行动弃置");

        // 先弃置，之后 A 包派发行动结束。解除流血的行动不会再次受流血疲劳。
        return FigureDamage.SetConditions(board, figure, FigureDamage.Conditions(board, figure)
            .Where(condition => condition.Id != conditionId).ToArray());
    }

    private static void ResolveTiming(RuleBatchContext context, RuleTrigger trigger, ConditionTiming timing)
    {
        if (trigger.Data?.Deserialize<FigureTimingData>(Database.Json) is not { FigureId: { } id } data
            || context.Board.Figures.Find(item => item.Id == id) is not { Defeated: false, IsWithdrawn: false } figure
            || figure.GroupId != data.GroupId || figure.Owner != data.Seat)
            return;
        // 激活结束事件入队时桌面的激活已清空。插入行动则要核对原激活的棋子。
        var own = timing == ConditionTiming.ActivationEnded
            || !data.PartOfPaidAction && ActionEngine.InOwnActivation(context.Board, id);
        Resolve(context, figure, new(timing) { IsOwnActivation = own });
    }

    private static void Resolve(RuleBatchContext context, FigureView figure, ConditionEvent ruleEvent, string? audience = null)
    {
        if (figure.Conditions.Length == 0)
            return;
        var applied = FigureDamage.Conditions(context.Board, figure);
        var result = ConditionEngine.ResolveEvent(applied, Definitions(context.Room.Package, figure), ruleEvent);
        audience ??= FigureDamage.Audience(context.Board, figure.Id);

        // 保留原实例，不触发弃置后再添加的连锁效果。
        var removed = applied.Where(item => result.RemovedInstanceIds.Contains(item.InstanceId)
            && !Retained(context.Board, context.Room.Package, figure, item.Id)).ToArray();
        if (removed.Length != 0)
        {
            FigureDamage.SetConditions(context.Board, figure, applied.Except(removed).ToArray());
            foreach (var condition in removed)
            {
                NotifyConditionChange(context, figure, condition.Id, applied: false);
                context.Log("figure.conditionDiscard",
                    $"{GroupDisplay.InSentence(context.Room, context.Board, figure)}弃置{ConditionName(context.Room.Package, condition.Id)}", audience,
                    changes: [new("condition.remove", figure.Id, ConditionId: condition.Id)]);
            }
        }
        if (result.SufferStrain != 0)
        {
            context.Log("figure.strain", $"{GroupDisplay.InSentence(context.Room, context.Board, figure)}因流血承受 {result.SufferStrain} 点疲劳", audience);
            SkirmishStrain.Suffer(context, figure, result.SufferStrain, result.StrainConditionId is { } id
                ? new(new("condition", id, ConditionName(context.Room.Package, id)), audience) : null);
        }
    }

    internal static string ConditionName(PackageDef package, string id) =>
        package.Conditions.FirstOrDefault(condition => condition.Id == id) is { } definition
            ? ContentName.Display(definition.Name, definition.NameZh) : id;

    private static AppliedCondition[] ForQuery(FigureView figure) =>
        figure.Conditions.Select(id => new AppliedCondition(id, id)).ToArray();

    private static Dictionary<string, FigureConditionDefinition> Definitions(PackageDef package, FigureView figure, string? focusDieId = null) =>
        figure.Conditions.Distinct().ToDictionary(id => id, id => Definition(package, id, focusDieId));

    internal static FigureConditionDefinition Definition(PackageDef package, string id, string? focusDieId)
    {
        return ConditionEngine.CanonicalId(package, id) switch
        {
            ConditionEngine.Stunned => new(id)
            {
                Restrictions = ConditionRestriction.Attack | ConditionRestriction.VoluntaryLeaveSpace,
                SpecialActionDiscard = true
            },
            ConditionEngine.Bleeding => new(id)
            {
                SpecialActionDiscard = true,
                Triggers = [new(ConditionTiming.ActionResolved) { SufferStrain = 1, OwnActivationOnly = true }]
            },
            ConditionEngine.Weakened => new(id)
            {
                Modifiers = [new(ConditionRollRole.Attack) { Surge = -1 }, new(ConditionRollRole.Defense) { Evade = -1 }],
                Triggers = [new(ConditionTiming.ActivationEnded) { Remove = true, OwnActivationOnly = true }]
            },
            ConditionEngine.Focused => Focus(package, id, focusDieId),
            ConditionEngine.Hidden => new(id)
            {
                Modifiers = [new(ConditionRollRole.Attack) { Surge = 1 }, new(ConditionRollRole.Defense) { Accuracy = -2 }],
                Triggers = [new(ConditionTiming.AttackResolved) { Remove = true, RollRole = ConditionRollRole.Attack }]
            },
            _ => new(id)
        };
    }

    private static FigureConditionDefinition Focus(PackageDef package, string id, string? focusDieId)
    {
        var green = focusDieId ?? package.Dice.FirstOrDefault(die => die.Pool == "attack" &&
            (die.Id is "green" or "attack-green" or "green-attack"
             || die.Color.Equals("green", StringComparison.OrdinalIgnoreCase)
             || ContentName.Display(die.Name, die.NameZh).Trim() is "绿骰" or "绿色骰" or "绿色攻击骰"))?.Id;
        return new(id)
        {
            Modifiers = green is null ? [] : [new(ConditionRollRole.Attack) { AddedDice = [green] },
                new(ConditionRollRole.Test) { AddedDice = [green] }],
            Triggers =
            [
                new(ConditionTiming.AttackResolved)
                {
                    Remove = true, RequiresRollParticipation = true, RollRole = ConditionRollRole.Attack
                },
                new(ConditionTiming.TestResolved)
                {
                    Remove = true, RequiresRollParticipation = true, RollRole = ConditionRollRole.Test
                }
            ]
        };
    }
}

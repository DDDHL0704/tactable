using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules;

internal sealed partial class RuleBatchContext
{
    internal bool StartMovement(FigureView figure, MovementFootprint[] footprints, int firstCost, int paidStrain)
    {
        var audience = StoryVisibility.CanSeeFigure(Board, figure.Id, null) ? null : figure.Owner;
        var movement = new PendingMovement(Board.Map.Id, Board.Activation?.Id, figure.Id, Seat, audience,
            MovementFootprint.Of(figure), footprints, StartedWounded: figure.IsWounded);
        // 先结算支付疲劳引发的响应，再从原地按现有续走规则逐步复核。
        if (paidStrain > 0)
        {
            batch.Movement = movement;
            return true;
        }
        return ApplyMovementStep(movement, figure, firstCost, resuming: false);
    }

    // 改道时还没有路线结果，中止时当前激活者也可能已换人。始终按原移动者点名。
    private string? resumingMoverId;

    private StoryLog DescribeMovement(StoryLog line)
    {
        var id = line.Movement?.FigureId ?? resumingMoverId;
        var mover = Board.Figures.Find(f => f.Id == id) ?? Room.Board.Figures.Find(f => f.Id == id);
        if (mover is null)
            return line;

        // 走完已有路线短句。中止、改道和重新放置要在原句里保留原因。
        var name = GroupDisplay.InSentence(Room, Board, mover);
        var summary = line.Summary ?? $"{name}，{line.Text}";
        if (line.Summary is null)
            line = line with { Text = summary, Summary = summary };
        if (line.Movement is null)
            return line;

        if (line.Movement.Mode == "move" && mover.Id == resumingMoverId && Board.Activation?.FigureId == mover.Id)
            summary += $"，剩{Board.ActionState.MovementPoints}移动点";
        return line with { Summary = summary, NamedMoverId = summary.Contains(name, StringComparison.Ordinal) ? mover.Id : null };
    }

    private bool ContinueMovement()
    {
        if (batch.Movement is not { } movement)
            return false;
        // 进格引出的行动必须在触发格结清，否则续走会改变射程和可选目标。
        if (ContinueInsertedActions() || ContinueAfterInsertedActions())
            return true;
        resumingMoverId = movement.FigureId;
        batch.Movement = null;

        var figure = ActionEngine.CurrentFigure(Board);
        var previousStep = movement.NextStep == 0 ? movement.Origin : movement.Footprints[movement.NextStep - 1];
        // 首次负伤可能已经结束激活。仍在原地的棋子由原控制席安置。
        if (Story?.IsEnded != true && Board.Map.Id == movement.MapId
            && Board.Figures.Find(item => item.Id == movement.FigureId) is { IsWounded: true } wounded
            && StatusDeployment.IsOnMap(wounded) && MovementFootprint.Of(wounded) == previousStep
            && (movement.StartedWounded ?? Room.Board.Figures.Find(item => item.Id == wounded.Id)?.IsWounded) == false)
        {
            Seat = movement.Seat;
            return InterruptMovement(movement, wounded, previousStep, blocked: true, wounded: true);
        }
        if (Story?.IsEnded == true || Board.Map.Id != movement.MapId || Board.Activation?.Id != movement.ActivationId
            || figure is null || figure.Id != movement.FigureId || MovementFootprint.Of(figure) != previousStep)
        {
            RestoreLegalStop(movement, previousStep);
            var partial = movement.NextStep > 0 ? movement.Report() : null;
            Log("figure.move", $"移动中止{partial?.CostText()}", movement.Audience, partial, order: movement.Order);
            return false;
        }

        Seat = movement.Seat;
        var blocked = Board.ActionState.BlockedActions.Contains("move") || ActionEngine.MoveBlocked(Room, Board, figure) is not null;
        if (blocked || ResumeMovementCost(movement, figure, previousStep) is not { } cost)
            return InterruptMovement(movement, figure, previousStep, blocked);

        var previous = Story?.CaptureHookState();
        ApplyMovementStep(movement, figure, cost, resuming: true);
        BoardActions.FollowObjectiveTokens(Board);
        if (previous is not null)
        {
            var step = movement.Footprints[movement.NextStep];
            var reveal = new RegionMovement(movement.MapId, figure.Id, previousStep.Cell, [step.Cell])
            {
                StartFootprint = previousStep,
                Footprints = [step]
            };
            Story!.AfterOperation(BeforeUnrecordedChanges(previous), Seat, movement: reveal);
            if (Story.CheckState(canRunEvents: !IsPaused))
                batch.Choice = null;
        }
        return true;
    }

    internal bool CanStopHere(FigureView figure)
    {
        if (batch.Movement is not { NextStep: > 0 } movement || movement.FigureId != figure.Id
            || movement.MapId != Board.Map.Id)
            return true;

        // 途中判定集合可能直接结束任务。与中断选格共用同一停留规则。
        var step = movement.Footprints[movement.NextStep - 1];
        return MovementFootprint.Of(figure) != step
            || ActionEngine.Movement(Room, Board, figure, allowMassivePush: false).CanEnd(step.Cells());
    }

    private void RestoreLegalStop(PendingMovement movement, MovementFootprint interrupted)
    {
        var index = Board.Figures.FindIndex(item => item.Id == movement.FigureId);
        if (Board.Map.Id != movement.MapId || index < 0 || !StatusDeployment.IsOnMap(Board.Figures[index]))
            return;
        var mover = Board.Figures[index];
        if (MovementFootprint.Of(mover) != interrupted)
            return;

        // 任务或激活已终止时不再发起新的移动选择。
        var engine = ActionEngine.Movement(Room, Board, mover, allowMassivePush: false);
        if (engine.CanEnd(interrupted.Cells()))
            return;
        var stop = movement.Footprints.Take(movement.NextStep - 1).Reverse().Append(movement.Origin)
            .FirstOrDefault(item => engine.CanEnd(item.Cells()))
            ?? throw new OperationError("移动中断，沿途没有可停留的位置");
        Board.Figures[index] = mover with { X = stop.Cell.X, Y = stop.Cell.Y, W = stop.W, H = stop.H };
        BoardActions.FollowObjectiveTokens(Board);
        Log("figure.move", $"移动结束，重新安置{LogLocation.To(Room, Board, stop.Cell.X, stop.Cell.Y, "，位于")}", movement.Audience,
            MovementView.Place(mover, Board.Figures[index]));
    }

    private IEnumerable<MovementReach> Continuations(FigureView figure) =>
        ActionEngine.Movement(Room, Board, figure, allowMassivePush: FigureConditionHooks.StepwisePush(this, figure))
            .Reroutes(MovementFootprint.Of(figure), Board.ActionState.MovementPoints);

    private bool InterruptMovement(PendingMovement movement, FigureView figure, MovementFootprint here, bool blocked, bool wounded = false)
    {
        var engine = ActionEngine.Movement(Room, Board, figure, allowMassivePush: false);
        var at = CellLabel.For(here.Cell.X, here.Cell.Y);
        var hasPoints = Board.Activation?.Id == movement.ActivationId && Board.ActionState.MovementPoints > 0;
        var reason = wounded ? "负伤中止移动" : blocked ? "已不能移动" : "原路线下一步已不能走";
        if (engine.CanEnd(here.Cells()))
        {
            var report = movement.NextStep > 0 ? movement.Report() : null;
            Log("figure.move", $"{reason}，停在{at}{(hasPoints ? "，保留剩余移动点" : "")}{report?.CostText()}", movement.Audience, report, order: movement.Order);
            if (movement.NextStep == 0)
                return false;
            var from = movement.NextStep == 1 ? movement.Origin : movement.Footprints[movement.NextStep - 2];
            FigureConditionHooks.NotifyEarlyEnd(this, figure, from, here);
            return true;
        }

        // 规则参考手册第 15、19 页。改道仍是同一次移动，只有无路可走时才改为放置。
        batch.Movement = movement;
        if (!blocked && Board.ActionState.MovementPoints > 0)
        {
            var options = Continuations(figure).Select(move =>
            {
                var option = (move.Footprints?[^1] ?? here with { Cell = move.Cell }).Option(figure.W);
                return option with { Label = $"移动到{option.Label}", MoveCost = new(move.Cost, move.DifficultExtra, move.EnemyExtra) };
            }).ToArray();
            if (options.Length > 0)
            {
                Log("figure.move", $"{reason}，{at}不能停留，需从这里改道", movement.Audience);
                Ask(movement.Seat, "effect", $"已花 {movement.Spent} 点移动，从{at}接着走到哪格？还剩 {Board.ActionState.MovementPoints} 点移动",
                    options, "movement.resume", figureId: figure.Id, hideOptionCount: movement.Audience is not null);
                return true;
            }
        }

        var stops = engine.NearestPlacements(here);
        if (stops.Length == 0)
            throw new OperationError("移动中断，没有可放置的空格");
        if (hasPoints)
            Board.ActionState = Board.ActionState with { MovementPoints = 0 };
        var partial = movement.NextStep > 0 ? movement.Report() : null;
        Log("figure.move", $"{reason}，{at}不能停留且无法继续{(hasPoints ? "，清空剩余移动点" : "")}{partial?.CostText()}",
            movement.Audience, partial, order: movement.Order);
        Ask(movement.Seat, "effect", "无法继续移动，放到最近的哪个空格？",
            stops.Select(stop => stop.Option(figure.W)).ToArray(), "movement.place", figureId: figure.Id,
            hideOptionCount: movement.Audience is not null);
        return true;
    }

    internal void ResumeMovementAt(string optionId)
    {
        var movement = batch.Movement!;
        var figure = ActionEngine.CurrentFigure(Board)!;
        var here = MovementFootprint.Of(figure);
        var move = Continuations(figure).Single(item => (item.Footprints?[^1] ?? here with { Cell = item.Cell }).Option(figure.W).Id == optionId);
        // 只替换未走的一段。沿用逐步扣费、离格和进格响应，以及整条路线的战报。
        batch.Movement = movement with
        {
            Footprints = [.. movement.Footprints[..movement.NextStep], .. move.Footprints ?? move.Path.Select(cell => here with { Cell = cell })],
            ExitChecked = false
        };
    }

    internal void PlaceInterruptedMover(string optionId)
    {
        var movement = batch.Movement!;
        batch.Movement = null;
        PlaceInterruptedMover(Board.Figures.Single(item => item.Id == movement.FigureId), optionId, movement.Audience);
    }

    internal FigureView PlaceInterruptedMover(FigureView figure, string optionId, string? audience)
    {
        var stop = ActionEngine.Movement(Room, Board, figure, allowMassivePush: false)
            .NearestPlacements(MovementFootprint.Of(figure)).Single(item => item.Option(figure.W).Id == optionId);
        var placed = figure with { X = stop.Cell.X, Y = stop.Cell.Y, W = stop.W, H = stop.H };
        Board.Figures[Board.Figures.IndexOf(figure)] = placed;
        BoardActions.FollowObjectiveTokens(Board);
        FigureConditionHooks.NotifyMovementPath(this, figure, [stop.Cell], "place", [stop]);
        Log("figure.move", $"放到最近空格{CellLabel.For(stop.Cell.X, stop.Cell.Y)}", audience, MovementView.Place(figure, placed));
        return placed;
    }

    private int? ResumeMovementCost(PendingMovement movement, FigureView figure, MovementFootprint previous)
    {
        var next = movement.Footprints[movement.NextStep];
        var last = movement.NextStep == movement.Footprints.Length - 1;
        var points = Board.ActionState.MovementPoints;
        // 响应可能改变门、占格或费用。扣费前用当前棋盘重新校验。
        var push = last && FigureConditionHooks.StepwisePush(this, figure);
        var engine = ActionEngine.Movement(Room, Board, figure, allowMassivePush: push);
        // 规则参考手册第 19 页。费用变高后不能用最后一点走进只能穿过的格。
        if (!last && engine.Entry(previous, next).Cost == points && !engine.CanEnd(next.Cells()))
            return null;
        if (next.W != previous.W || next.H != previous.H)
        {
            var rotation = engine.ValidateRotation(next.Cells(), points, allowPush: push, requireEnd: last);
            return rotation.Reason is null ? (int?)rotation.Cost : null;
        }
        var move = engine.ValidatePath([next.Cell], points, requireEnd: last);
        return move.Reason is null ? (int?)move.Cost : null;
    }

    private bool ApplyMovementStep(PendingMovement movement, FigureView figure, int cost, bool resuming)
    {
        var step = movement.NextStep;
        var next = movement.Footprints[step];
        // 离格响应时棋子仍在原格。续跑会重新检查存活、移动限制、路径和费用。
        if (!movement.ExitChecked && FigureConditionHooks.InterruptExit(this, figure, next))
        {
            batch.Movement = movement with { ExitChecked = true };
            return true;
        }
        var entry = ActionEngine.Movement(Room, Board, figure).Entry(MovementFootprint.Of(figure), next);
        var advanced = movement with
        {
            // 路线可能要等中断答完才出战报，从迈出第一步时开始排。
            Order = movement.Order ?? NextOrder(),
            NextStep = step + 1, Spent = movement.Spent + cost, ExitChecked = false,
            DifficultExtra = movement.DifficultExtra + entry.DifficultExtra,
            EnemyExtra = movement.EnemyExtra + entry.EnemyExtra
        };
        if (step + 1 == movement.Footprints.Length && FigureConditionHooks.StepwisePush(this, figure)
            && BoardActions.StartMassivePush(this, figure, next, [next.Cell], [next], report: advanced.Report()))
            return true;
        var cell = next.Cell;

        Board.ActionState = Board.ActionState with { MovementPoints = Board.ActionState.MovementPoints - cost };
        Board.Figures[Board.Figures.FindIndex(item => item.Id == figure.Id)] =
            figure with { X = cell.X, Y = cell.Y, W = next.W, H = next.H };
        if (Story is not null)
        {
            // 剧情只看到已经走过的格子，待选存档也保留实际底座。
            var visited = movement.Footprints[..(step + 1)];
            RegionMovement = new(movement.MapId, figure.Id, movement.Origin.Cell,
                visited.Select(footprint => footprint.Cell).ToArray())
            {
                StartFootprint = movement.Origin,
                Footprints = visited
            };
        }
        FigureConditionHooks.NotifyMovementPath(this, figure, [cell], footprints: [next],
            pathId: $"movement:{batch.Id}:{figure.Id}:{step}", hasMoreSteps: step + 1 < movement.Footprints.Length);

        if (step + 1 < movement.Footprints.Length)
            batch.Movement = advanced;
        else if (resuming)
        {
            var report = advanced.Report();
            var name = GroupDisplay.InSentence(Room, Board, figure);
            Log("figure.move", $"移动 {name}{report.RouteText()}，花费 {report.Cost} 点移动{report.ExtraText()}",
                movement.Audience, report, order: advanced.Order, summary: BattleReport.Walk(name, report));
        }
        else
            RecordMovement(advanced.Report(), advanced.Order);
        return batch.Movement is not null;
    }
}

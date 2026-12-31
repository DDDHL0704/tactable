using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Stories;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    private const string MassivePushChoice = "figure.massivePush";
    private const string MassivePushContinuation = "figure.continueMassivePush";

    private sealed record PushPlacement(string FigureId, Cell Cell, MovementFootprint? Placement = null)
    {
        public MovementFootprint At(FigureView figure) => Placement ?? new(Cell, figure.W, figure.H);

        public ChoiceOptionView Option() => Placement is { } fit
            ? new($"{Cell.X},{Cell.Y},{fit.W},{fit.H}",
                string.Join("、", fit.Cells().Select(cell => CellLabel.For(cell.X, cell.Y)))) { Cell = Cell }
            : new($"{Cell.X},{Cell.Y}", CellLabel.For(Cell.X, Cell.Y)) { Cell = Cell };
    }
    private sealed record PushMovement(string MoverId, MovementFootprint Destination, Cell[] Path, MovementFootprint[]? Footprints,
        string[] Displaced, PushPlacement[] Placements, bool ResolvedOverlap = false, InsertedAction? Inserted = null, bool Deployment = false,
        string[]? CheckedExits = null, MovementView? Report = null);

    internal static (MovementView Report, int Remaining)? PendingOverlap(PendingChoice choice, IEnumerable<QueuedRuleHook> hooks)
    {
        var move = choice.HandlerId == MassivePushChoice
            ? choice.Data?.Deserialize<PushMovement>(JsonSerializerOptions.Web)
            : hooks.FirstOrDefault(h => h.Continuation && h.EffectId == MassivePushContinuation)?
                .Trigger.Data?.GetProperty("move").Deserialize<PushMovement>(Database.Json);
        return move?.Report is { } report ? (report, move.Path.Length) : null;
    }

    internal static void RegisterMassivePush(RuleHooks hooks)
    {
        hooks.RegisterContinuation(MassivePushContinuation, ContinueAfterOverlap);
        hooks.RegisterChoice(MassivePushChoice,
            (context, option, data) =>
            {
                var move = data!.Value.Deserialize<PushMovement>(JsonSerializerOptions.Web)!;
                var coordinates = option.Split(',');
                var cell = new Cell(int.Parse(coordinates[0]), int.Parse(coordinates[1]));
                var placement = coordinates.Length == 4
                    ? new MovementFootprint(cell, int.Parse(coordinates[2]), int.Parse(coordinates[3])) : null;
                ContinueMassivePush(context, move with
                {
                    Placements = [.. move.Placements, new(move.Displaced[move.Placements.Length], cell, placement)]
                });
            });
    }

    internal static bool CanDeployOver(RoomState room, BoardState board, FigureView mover, Cell cell)
    {
        if (!ActionEngine.IsMassive(room, mover))
            return false;
        var destination = new MovementFootprint(cell, mover.W, mover.H);
        var overlaps = Overlapping(board, mover, destination.Cells().ToHashSet());
        if (overlaps.Any(figure => !ActionEngine.CanBePushed(room, board, figure)))
            return false;
        // 预览也要给每枚被推棋子留出合法空位。部署棋子此时可能还没加入棋盘。
        var move = new PushMovement(mover.Id, destination, [], null, overlaps.Select(item => item.Id).ToArray(), []);
        return overlaps.Length == 0 || ValidPushCells(room, board, mover, move, overlaps[0]).Length > 0;
    }

    internal static FigureView[] Overlapping(BoardState board, FigureView mover, HashSet<Cell> footprint) =>
        board.Figures.Where(other => other.Id != mover.Id && StatusDeployment.IsOnMap(other)
            && MovementFootprint.Of(other).Cells().Any(footprint.Contains))
            .OrderBy(other => other.Owner == mover.Owner ? 0 : 1).ToArray();

    internal static void DeploymentPush(RuleBatchContext? rules, FigureView figure)
    {
        if (rules is null || rules.IsPreview || !ActionEngine.IsMassive(rules.Room, figure))
            return;
        var placed = rules.Board.Figures.Single(item => item.Id == figure.Id);
        StartMassivePush(rules, placed, MovementFootprint.Of(placed), [], null, deployment: true);
    }

    internal static bool StartMassivePush(RuleBatchContext rules, FigureView mover, MovementFootprint destination,
        IReadOnlyList<Cell> path, MovementFootprint[]? footprints, InsertedAction? inserted = null, bool deployment = false,
        MovementView? report = null)
    {
        var room = rules.Room;
        var board = rules.Board;
        if (!ActionEngine.IsMassive(room, mover))
            return false;
        var footprint = destination.Cells().ToHashSet();
        var displaced = Overlapping(board, mover, footprint).Where(other => ActionEngine.CanBePushed(room, board, other))
            .Select(other => other.Id).ToArray();
        if (displaced.Length == 0)
            return false;

        // 待选期间保留原棋盘及移动点。所有落点确认后一起写入。
        var move = new PushMovement(mover.Id, destination, [.. path], footprints, displaced, [], Inserted: inserted, Deployment: deployment,
            Report: deployment ? null : report ?? MovementView.Travel(mover, path, footprints, false,
                inserted?.CountSpaces == true ? null : ActionEngine.Movement(room, board, mover)));
        var data = JsonSerializer.SerializeToElement(new
        {
            seat = mover.Owner,
            figureId = mover.Id,
            values = EffectRuntime.Fields(("movement.figure", mover.Id), ("movement.figure.owner", mover.Owner),
                ("movement.mode", deployment ? "place" : "voluntary"),
                ("movement.toSpaces", EffectRuntime.CellRefs(footprint)), ("movement.overlappingFigures", displaced)),
            move,
            origin = MovementFootprint.Of(mover)
        }, Database.Json);
        if (!rules.Enqueue(RuleTiming.FigureBeforeDisplacement, $"movement:{mover.Id}:{rules.Sequence}:overlap", data,
                MassivePushContinuation))
        {
            // 部署还要完成整组落位和扣费，不能在中途抢占剧情的待选。
            if (deployment)
                rules.EnqueueContinuation(MassivePushContinuation, data);
            else
                ContinueMassivePush(rules, move);
        }
        return true;
    }

    private static void ContinueAfterOverlap(RuleBatchContext context, RuleTrigger trigger)
    {
        var data = trigger.Data!.Value;
        var move = data.GetProperty("move").Deserialize<PushMovement>(Database.Json)!;
        if (move.Displaced.Append(move.MoverId).Any(context.ShouldWaitForDefeat))
        {
            // 致命伤可能先提出击败替代待选，等仍在场的棋子确定后再找推离格。
            context.EnqueueContinuation(MassivePushContinuation, data);
            return;
        }

        var figures = context.Board.Figures;
        if (figures.Find(figure => figure.Id == move.MoverId) is not { } mover || !EffectRuntime.InPlay(mover)
            || MovementFootprint.Of(mover) != data.GetProperty("origin").Deserialize<MovementFootprint>(Database.Json))
            return;
        var footprint = move.Destination.Cells().ToHashSet();
        var occupants = Overlapping(context.Board, mover, footprint);
        // 响应后只推离原名单。新占位者不能被顺带推走，也不能留在底座下。
        if (occupants.Any(other => !move.Displaced.Contains(other.Id)
                || !ActionEngine.CanBePushed(context.Room, context.Board, other)))
        {
            StopBlockedPush(context, move with { ResolvedOverlap = true }, mover);
            return;
        }
        var remaining = occupants.Select(figure => figure.Id).ToArray();
        var resumed = move with { Displaced = remaining, ResolvedOverlap = true, Placements = [] };
        // 离格响应可能击败被推者或腾出更近的格。只沿用仍合法的连续选择。
        foreach (var occupant in occupants)
        {
            var prior = move.Placements.FirstOrDefault(item => item.FigureId == occupant.Id);
            if (prior is null || !ValidPushCells(context.Room, context.Board, mover, resumed, occupant).Contains(prior))
                break;
            resumed = resumed with { Placements = [.. resumed.Placements, prior] };
        }
        ContinueMassivePush(context, resumed);
    }

    private static void ContinueMassivePush(RuleBatchContext context, PushMovement move)
    {
        var board = context.Board;
        var mover = board.Figures.Single(figure => figure.Id == move.MoverId);
        while (move.Placements.Length < move.Displaced.Length)
        {
            var displaced = board.Figures.Single(figure => figure.Id == move.Displaced[move.Placements.Length]);
            var candidates = ValidPushCells(context.Room, board, mover, move, displaced);
            if (candidates.Length == 0)
            {
                StopBlockedPush(context, move, mover);
                return;
            }
            if (candidates.Length > 1)
            {
                var owner = displaced.Owner is "p1" or "p2" ? displaced.Owner : mover.Owner;
                context.Ask(owner, MassivePushChoice, $"{GroupDisplay.InSentence(context.Room, context.Board, displaced, owner)}移到最近的哪个空格？",
                    candidates.Select(candidate => candidate.Option()).ToArray(), MassivePushChoice, JsonSerializer.SerializeToElement(move, JsonSerializerOptions.Web),
                    figureId: displaced.Id);
                return;
            }

            move = move with { Placements = [.. move.Placements, candidates[0]] };
        }

        // 全部落点写入前仍能按原位置攻击。续跑跳过已经检查的棋子，包括选择跳过的响应。
        for (var i = 0; i < move.Placements.Length; i++)
        {
            var placement = move.Placements[i];
            if (move.CheckedExits?.Contains(placement.FigureId) == true)
                continue;
            var figure = board.Figures.Single(item => item.Id == placement.FigureId);
            if (!FigureConditionHooks.InterruptExit(context, figure, placement.At(figure),
                    placement.Placement is null ? "push" : "place"))
                continue;
            var pending = move with { CheckedExits = move.Displaced[..(i + 1)] };
            context.EnqueueContinuation(MassivePushContinuation, JsonSerializer.SerializeToElement(new
            {
                move = pending, origin = MovementFootprint.Of(mover)
            }, Database.Json));
            return;
        }

        foreach (var placement in move.Placements)
        {
            var index = board.Figures.FindIndex(figure => figure.Id == placement.FigureId);
            var figure = board.Figures[index];
            var end = placement.At(figure);
            board.Figures[index] = figure with { X = end.Cell.X, Y = end.Cell.Y, W = end.W, H = end.H };
            var pushed = placement.Placement is null;
            FigureConditionHooks.NotifyMovementPath(context, figure, [end.Cell], pushed ? "push" : "place", [end]);
            var name = GroupDisplay.InSentence(context.Room, board, figure);
            var path = pushed ? MovementView.Travel(figure, [end.Cell], [end], true, null)
                : MovementView.Place(figure, board.Figures[index]);
            context.Log(MassivePushChoice, $"{(pushed ? "推离" : "放置")} {name}到 {CellLabel.For(placement.Cell.X, placement.Cell.Y)}",
                StoryVisibility.CanSeeFigure(board, figure.Id, null) ? null : "p1", path,
                summary: BattleReport.Move(name, path));
        }

        StopMovement(board, mover);
        if (move.Deployment)
            return;
        var moverIndex = board.Figures.FindIndex(figure => figure.Id == mover.Id);
        board.Figures[moverIndex] = mover with { X = move.Destination.Cell.X, Y = move.Destination.Cell.Y,
            W = move.Destination.W, H = move.Destination.H };
        FigureConditionHooks.NotifyMovementPath(context, mover, move.Path, footprints: move.Footprints);
        if (context.Story is not null)
            context.RegionMovement = new(board.Map.Id, mover.Id, new(mover.X!.Value, mover.Y!.Value), move.Path)
            {
                StartFootprint = move.Footprints is null ? null : MovementFootprint.Of(mover),
                Footprints = move.Footprints
            };
        if (move.Inserted is not null)
            move.Inserted.CompleteMove(context, mover, move.Report);
        else if (move.Report is { } report)
        {
            var name = GroupDisplay.InSentence(context.Room, board, mover);
            context.Log("figure.move", $"移动 {name}{report.RouteText()}{report.CostText()}",
                StoryVisibility.CanSeeFigure(board, mover.Id, null) ? null : mover.Owner, report,
                summary: BattleReport.Walk(name, report));
        }
    }

    private static void StopBlockedPush(RuleBatchContext context, PushMovement move, FigureView mover)
    {
        if (move.Deployment || !move.ResolvedOverlap)
            throw new OperationError("棋子没有可推离的空位");
        StopMovement(context.Board, mover);
        move.Inserted?.CompleteMove(context, mover);
        context.Log(MassivePushChoice, $"{GroupDisplay.InSentence(context.Room, context.Board, mover)}留在原位，目标底座无法完成推离",
            StoryVisibility.CanSeeFigure(context.Board, mover.Id, null) ? null : "p1");
    }

    private static void StopMovement(BoardState board, FigureView mover)
    {
        var state = board.ActionState;
        board.ActionState = state with
        {
            DisplacingFigures = [.. state.DisplacingFigures, mover.Id],
            MovementPoints = board.Activation?.FigureId == mover.Id ? 0 : state.MovementPoints
        };
    }

    private static PushPlacement[] ValidPushCells(RoomState room, BoardState board, FigureView mover, PushMovement move, FigureView displaced)
    {
        // 重叠响应可能在选定终点后才赋予禁推。
        if (ActionEngine.PushPrevented(board, displaced))
            return [];
        var placed = move.Placements.ToDictionary(placement => placement.FigureId);
        var figures = board.Figures.Where(figure => figure.Id != mover.Id && StatusDeployment.IsOnMap(figure)).Select(figure =>
        {
            var footprint = placed.TryGetValue(figure.Id, out var prior) ? prior.At(figure) : MovementFootprint.Of(figure);
            return new Figure(figure.Id, figure.Owner, footprint.Cells());
        }).Append(new Figure(mover.Id, mover.Owner, move.Destination.Cells())).ToArray();
        var engine = ActionEngine.MovementFor(room, board, displaced, figures, voluntary: false);
        var choices = engine.ClosestPushCells().Select(cell => new PushPlacement(displaced.Id, cell)).ToArray();
        if (choices.Length == 0 && displaced.W * displaced.H > 1)
            choices = engine.NearestPlacements(MovementFootprint.Of(displaced))
                .Select(fit => new PushPlacement(displaced.Id, fit.Cell, fit)).ToArray();
        var next = move.Placements.Length + 1;
        if (next == move.Displaced.Length)
            return choices;

        // 只让玩家选能完成整次推离的最近格。较远格不会自动替代最近格。
        var nextFigure = board.Figures.Single(figure => figure.Id == move.Displaced[next]);
        return choices.Where(candidate => ValidPushCells(room, board, mover,
            move with { Placements = [.. move.Placements, candidate] }, nextFigure).Length > 0).ToArray();
    }
}

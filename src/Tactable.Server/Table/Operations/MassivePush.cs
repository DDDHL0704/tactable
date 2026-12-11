using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    private const string MassivePushChoice = "figure.massivePush";

    private sealed record PushPlacement(string FigureId, Cell Cell);
    private sealed record PushMovement(string MoverId, MovementFootprint Destination, Cell[] Path, MovementFootprint[]? Footprints,
        string[] Displaced, PushPlacement[] Placements);

    internal static void RegisterMassivePush(RuleHooks hooks) => hooks.RegisterChoice(MassivePushChoice,
        (context, option, data) =>
        {
            var move = data!.Value.Deserialize<PushMovement>(JsonSerializerOptions.Web)!;
            var coordinates = option.Split(',');
            var cell = new Cell(int.Parse(coordinates[0]), int.Parse(coordinates[1]));
            ContinueMassivePush(context, move with
            {
                Placements = [.. move.Placements, new(move.Displaced[move.Placements.Length], cell)]
            });
        });

    private bool StartMassivePush(FigureView mover, MovementFootprint destination, IReadOnlyList<Cell> path,
        MovementFootprint[]? footprints, int cost)
    {
        if (!ActionEngine.IsMassive(room, mover))
            return false;
        var footprint = destination.Cells().ToHashSet();
        var displaced = board.Figures.Where(other => other.Id != mover.Id && StatusDeployment.IsOnMap(other)
            && ActionEngine.CanBePushed(room, other) && MovementFootprint.Of(other).Cells().Any(footprint.Contains))
            .OrderBy(other => other.Owner == mover.Owner ? 0 : 1).Select(other => other.Id).ToArray();
        if (displaced.Length == 0)
            return false;

        // 待选期间保留原棋盘及移动点。所有落点确认后一起写入。
        board.ActionState = board.ActionState with { MovementPoints = board.ActionState.MovementPoints + cost };
        ContinueMassivePush(rules!, new(mover.Id, destination, [.. path], footprints, displaced, []));
        return true;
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
                throw new OperationError("失去行动能力的棋子没有可推离的空位");
            if (candidates.Length > 1)
            {
                var owner = displaced.Owner is "p1" or "p2" ? displaced.Owner : mover.Owner;
                context.Ask(owner, MassivePushChoice, $"为 {displaced.Label} 选择最近的空位",
                    candidates.Select(cell => new ChoiceOptionView(PushOptionId(cell), CellLabel.For(cell.X, cell.Y))
                    {
                        Cell = cell
                    }).ToArray(), MassivePushChoice, JsonSerializer.SerializeToElement(move, JsonSerializerOptions.Web));
                return;
            }

            move = move with { Placements = [.. move.Placements, new(displaced.Id, candidates[0])] };
        }

        foreach (var placement in move.Placements)
        {
            var index = board.Figures.FindIndex(figure => figure.Id == placement.FigureId);
            var figure = board.Figures[index];
            board.Figures[index] = figure with { X = placement.Cell.X, Y = placement.Cell.Y };
            FigureConditionHooks.NotifyMovement(context, figure, new(figure.X!.Value, figure.Y!.Value), placement.Cell, 0);
            context.Log(MassivePushChoice, $"推离 {figure.Label} 到 {CellLabel.For(placement.Cell.X, placement.Cell.Y)}",
                StoryVisibility.CanSeeFigure(board, figure.Id, null) ? null : "p1");
        }

        var moverIndex = board.Figures.FindIndex(figure => figure.Id == mover.Id);
        board.Figures[moverIndex] = mover with { X = move.Destination.Cell.X, Y = move.Destination.Cell.Y,
            W = move.Destination.W, H = move.Destination.H };
        FigureConditionHooks.NotifyMovementPath(context, mover, new(mover.X!.Value, mover.Y!.Value), move.Path);
        board.ActionState = board.ActionState with { MovementPoints = 0, MovementStoppedByPush = true };
        if (context.Story is not null)
            context.RegionMovement = new(board.Map.Id, mover.Id, new(mover.X!.Value, mover.Y!.Value), move.Path)
            {
                StartFootprint = move.Footprints is null ? null : MovementFootprint.Of(mover),
                Footprints = move.Footprints
            };
    }

    private static Cell[] ValidPushCells(RoomState room, BoardState board, FigureView mover, PushMovement move, FigureView displaced)
    {
        var placed = move.Placements.ToDictionary(placement => placement.FigureId, placement => placement.Cell);
        var figures = board.Figures.Where(StatusDeployment.IsOnMap).Select(figure =>
        {
            var current = MovementFootprint.Of(figure);
            var footprint = figure.Id == mover.Id ? move.Destination
                : current with { Cell = placed.GetValueOrDefault(figure.Id, current.Cell) };
            return new Figure(figure.Id, figure.Owner, footprint.Cells());
        }).ToArray();
        var engine = ActionEngine.MovementFor(room, board, displaced, figures);
        var choices = engine.ClosestPushCells();
        var next = move.Placements.Length + 1;
        if (next == move.Displaced.Length)
            return choices;

        // 只让玩家选能完成整次推离的最近格。较远格不会自动替代最近格。
        var nextFigure = board.Figures.Single(figure => figure.Id == move.Displaced[next]);
        return choices.Where(cell => ValidPushCells(room, board, mover,
            move with { Placements = [.. move.Placements, new(displaced.Id, cell)] }, nextFigure).Length > 0).ToArray();
    }

    private static string PushOptionId(Cell cell) => $"{cell.X},{cell.Y}";
}

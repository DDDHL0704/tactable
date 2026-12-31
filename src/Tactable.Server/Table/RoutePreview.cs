using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

internal sealed record RouteRequest(string FigureId, int X, int Y, JsonElement Path = default, int? Strain = null,
    string? ChoiceId = null);
internal sealed record RouteView(long ViewOrder, bool Ok, RouteStep[] Steps);

internal sealed partial class RoomService
{
    public async Task<RouteView> QueryRoute(string connectionId, RouteRequest request)
    {
        var (room, seat, order) = await Locked(() =>
        {
            if (!TryGetClient(connectionId, out var current, out var client))
                throw Error("请先加入房间");
            return (current, current.SeatOf(client.PlayerId), client.Push.ViewOrder);
        });
        return RoutePreview.Plan(room, seat, order, request);
    }
}

internal static class RoutePreview
{
    internal static RouteView Plan(RoomState room, string? seat, long order, RouteRequest request)
    {
        var b = room.Board;
        var choice = room.PendingBatch?.Choice;
        var invalid = new RouteView(order, false, []);
        if (seat is null || choice is null && b.Phase != BoardState.ActivationPhase || b.SkirmishReadySeats is not null
            || room.CampaignTaskStatus == RoomState.SettledTask || b.SkirmishResult is not null || room.UndoRequest is not null
            || b.Story is { ResultId: not null } or { DeploymentWindowOpen: true }
            || choice?.Id != request.ChoiceId || choice is not null && choice.Seat != seat
            || request.Strain is < 1 or > 2 || request.Path.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Array))
            return invalid;
        var board = MovementPreview.VisibleBoard(b, seat);
        room = room with { Board = board };
        var actor = board.Figures.Find(f => f.Id == request.FigureId && StatusDeployment.IsOnMap(f));
        if (actor is null || ActionEngine.MoveBlocked(room, board, actor) is not null)
            return invalid;
        var rules = MovementPreview.Context(room, seat);
        var destination = new Cell(request.X, request.Y);
        var start = MovementFootprint.Of(actor);
        MovementFootprint[] route;
        MovementEngine? engine = null;
        int[]? costs = null;
        var spaces = false;
        if (choice is not null)
        {
            if (choice.HandlerId != InsertedAction.HandlerId || choice.Data is not { } data
                || request.Path.ValueKind == JsonValueKind.Array || request.Strain is not null
                || !choice.Options.Any(o => o.Cell == destination)
                || data.Deserialize<InsertedAction>(Database.Json) is not { } inserted || inserted.FigureId != actor.Id
                || inserted.Reach(rules, actor).FirstOrDefault(c => c.Cell == destination) is not { } move)
                return invalid;
            route = move.Footprints ?? [.. move.Path.Select(cell => start with { Cell = cell })];
            spaces = inserted.CountSpaces;
        }
        else
        {
            if (board.Activation?.Seat != seat || ActionEngine.CurrentFigure(board)?.Id != actor.Id || actor.Owner != seat)
                return invalid;
            if (request.Strain is { } strain)
            {
                if (ActionEngine.StrainMoveReason(room, board, actor) is not null
                    || board.ActionState.StrainMoveUses + strain > 2
                    || ActionEngine.Endurance(room, board, actor) is not { } limit || actor.Strain + strain > limit)
                    return invalid;
                board.ActionState = board.ActionState with { MovementPoints = board.ActionState.MovementPoints + strain,
                    StrainMoveUses = board.ActionState.StrainMoveUses + strain };
                actor = actor with { Strain = actor.Strain + strain };
                board.Figures[board.Figures.FindIndex(f => f.Id == actor.Id)] = actor;
            }
            try
            {
                engine = ActionEngine.Movement(room, board, actor);
                var plan = ActionEngine.PlanMovement(room, board, seat, actor, destination, request.Path, engine);
                costs = plan.Costs;
                route = plan.Footprints ?? [.. plan.Path.Select(cell => start with { Cell = cell })];
            }
            catch (OperationError)
            {
                return invalid;
            }
        }
        if (route.Length == 0)
            return invalid;
        var steps = new RouteStep[route.Length];
        MovementPreview.Walk(rules, actor, route, engine ?? ActionEngine.Movement(room, board, actor),
            costs, spaces, steps);
        return new(order, true, steps);
    }
}

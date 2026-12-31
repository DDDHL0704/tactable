using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed record RouteRequest(string FigureId, int X, int Y, JsonElement Path = default, int? Strain = null,
    string? ChoiceId = null);
internal sealed record RouteView(long ViewOrder, bool Ok, RouteStep[] Steps);
internal sealed record RouteStep(int X, int Y, bool Rotate, long Cost, int DifficultExtra, int EnemyExtra,
    RouteEvent[] Events);
internal sealed record RouteEvent(Cell At, string Kind, string? SourceId = null, string? SourceLabel = null,
    int? Amount = null, bool Possible = false);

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
    private static readonly RuleHooks Hooks = new();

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
        // 先裁掉暗子、盖牌和手牌。离格前的私有响应不能改变预报，连路径长度也不能变。
        var board = b with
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
        room = room with { Board = board };
        var actor = board.Figures.Find(f => f.Id == request.FigureId && StatusDeployment.IsOnMap(f));
        if (actor is null || ActionEngine.MoveBlocked(room, board, actor) is not null)
            return invalid;
        var story = board.Story is not null && room.Package.Scenarios.Any(s => s.Id == room.ScenarioId && s.Script is not null)
            ? new StoryEngine(room, board, room.Seq) : null;
        var rules = new RuleBatchContext(room, board, seat, story, Hooks, new("route"), preview: true);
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
        return new(order, true, Describe(rules, actor, route, costs, spaces,
            engine ?? ActionEngine.Movement(room, board, actor)));
    }

    private static RouteStep[] Describe(RuleBatchContext rules, FigureView actor, MovementFootprint[] route,
        int[]? costs, bool spaces, MovementEngine engine)
    {
        var board = rules.Board;
        var index = board.Figures.IndexOf(actor);
        var previous = MovementFootprint.Of(actor);
        var legal = previous;
        var result = new RouteStep[route.Length];
        var stopped = false;
        var seen = new HashSet<string>();
        for (var i = 0; i < route.Length; i++)
        {
            var next = route[i];
            var entry = spaces ? new MovementCost(1, 0, 0) : engine.Entry(previous, next);
            var cost = costs is null ? entry.Cost : costs[i];
            var events = new List<RouteEvent>();
            if (!stopped)
            {
                var last = i == route.Length - 1;
                var values = FigureConditionHooks.StepValues(rules, actor, previous, next, "voluntary");
                var window = new EffectWindow(actor.Owner, actor.Id, Values: values);
                EffectRuntime.RouteEvents(rules, window, RuleTiming.FigureBeforeLeaveSpace, previous.Cell, seen, events);
                // 离格前仍站在原处，离格及入格检查使用走完这步的底座。这里只移动查询副本。
                actor = actor with { X = next.Cell.X, Y = next.Cell.Y, W = next.W, H = next.H };
                board.Figures[index] = actor;
                if (costs is not null)
                    board.ActionState = board.ActionState with { MovementPoints = board.ActionState.MovementPoints - costs[i] };
                if (board.Activation?.FigureId == actor.Id && previous.Cells().Except(next.Cells())
                    .Any(c => board.ActionState.StartingSpaces.Contains($"cell:{c.X}:{c.Y}")))
                    board.ActionState = board.ActionState with { LeftStartingSpace = true };
                values["movement.lastStep"] = JsonSerializer.SerializeToElement(last);
                EffectRuntime.RouteEvents(rules, window, RuleTiming.FigureLeaveSpace, previous.Cell, seen, events);
                EffectRuntime.RouteEvents(rules, window, RuleTiming.FigureEnterSpace, next.Cell, seen, events);
                rules.Story?.RouteEvents(actor, previous, next, seen, events);
                if (engine.MustStop(next) && !events.Any(e => e.Kind == "stop" && !e.Possible))
                    events.Add(new(next.Cell, "stop"));
                if (engine.CanEnd(next.Cells()))
                    legal = next;
                // 在只能路过的占格被中断，要标上一个合法底座，不能让玩家误以为会停在同伴身上。
                for (var j = 0; j < events.Count; j++)
                    if (events[j] is { Kind: "stop", Possible: false } stop)
                    {
                        events[j] = stop with { At = legal.Cell };
                        stopped = true;
                    }
            }
            result[i] = new(next.Cell.X, next.Cell.Y, previous.W != next.W, cost, entry.DifficultExtra,
                entry.EnemyExtra, [.. events.Distinct()]);
            previous = next;
        }
        return result;
    }
}

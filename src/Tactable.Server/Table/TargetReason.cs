using System.Text.Json.Serialization;
using Tactable.Geometry;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed record TargetReasonRequest(string FigureId, string Action, AttackTarget? Target,
    string? WeaponId = null, string? EffectId = null, string? ChoiceId = null, string? OptionId = null);
internal sealed record TargetReasonView(long ViewOrder, bool Ok,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TargetReason? Reason);
internal sealed record TargetBlocker(string Kind, string? Id, int? X, int? Y, string? EdgeId);
internal sealed record SuggestedStep(int X, int Y, bool Rotate = false);
internal sealed record SuggestedPosition(int X, int Y, int Cost, bool UsesMoveAction, SuggestedStep[] Path);
internal sealed record TargetReason(string Code, int? Current = null, int? Limit = null, int? Missing = null,
    string? ProtectorId = null, string? Attribute = null, string? SourceLabel = null, TargetBlocker? Blocker = null)
{
    public bool PositionRelated => Code is "distance" or "sight" or "doorClosed";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SuggestedPosition? Nearest { get; init; }
    internal static readonly TargetReason Unavailable = new("unavailable");
    internal static readonly TargetReason Ineligible = new("ineligible");
    internal static TargetReason Short(string code, int current, int limit) =>
        new(code, current, limit, Math.Max(0, limit - current));
}

internal sealed partial class RoomService
{
    public async Task<TargetReasonView> QueryTargetReason(string connectionId, TargetReasonRequest request)
    {
        var (room, seat, order) = await Locked(() =>
        {
            if (!TryGetClient(connectionId, out var current, out var client))
                throw Error("请先加入房间");
            return (current, current.SeatOf(client.PlayerId), client.Push.ViewOrder);
        });
        return ExplainTarget(room, seat, order, request);
    }

    internal static TargetReasonView ExplainTarget(RoomState room, string? seat, long order, TargetReasonRequest request)
    {
        var board = room.Board;
        var choice = room.PendingBatch?.Choice;
        var unknown = new TargetReasonView(order, false, TargetReason.Unavailable);
        if (seat is null || request.Target is not { Id.Length: > 0 } target
            || request.Action is not ("attack" or "interact" or "effect.activate")
            || board.Activation?.Seat != seat || board.Phase != BoardState.ActivationPhase
            || board.SkirmishReadySeats is not null || room.CampaignTaskStatus == RoomState.SettledTask
            || board.Story is { ResultId: not null } or { DeploymentWindowOpen: true } || board.SkirmishResult is not null
            || room.UndoRequest is not null || choice is not null && choice.Seat != seat
            || ActionEngine.CurrentFigure(board) is not { X: not null, Y: not null, IsIncapacitated: false } actor
            || actor.Id != request.FigureId || !StoryVisibility.CanSeeFigure(board, actor.Id, seat))
            return unknown;

        board = VisibleTargetBoard(room, seat);
        room = room with { Board = board };
        var visible = target.Kind switch
        {
            "figure" => board.Figures.Any(f => f.Id == target.Id && StatusDeployment.IsOnMap(f)),
            "token" => board.Tokens.Any(t => t.Id == target.Id),
            "door" => DoorObjects.Find(board, DoorObjects.Groups(room, board), target.Id) is not null,
            "region" => MissionInteractions.Region(room, board, target.Id) is { } area
                && (seat == "p1" || !area.PrivateLocation && (board.Story!.RevealedRegions.Contains(area.Id)
                    || MissionInteractions.RegionIds(room, board).Contains(area.Id)
                    || choice?.Options.Any(o => o.Region?.Id == area.Id) == true
                    || area.Deployment is not null && board.Story.ActiveRegions.Contains(area.Id))),
            _ => false
        };
        if (!visible)
            return unknown;
        if (choice is not null)
        {
            if (request.ChoiceId != choice.Id)
                return new(order, false, new("waiting"));
            if (request.Action == "effect.activate")
            {
                if (choice.HandlerId == EffectRuntime.ChoiceHandlerId)
                    return EffectRuntime.PendingTarget(room, seat, order, actor, choice, request, target);
                if (request.EffectId is null)
                    return unknown;
            }
            var match = choice.Options.Any(o => (request.OptionId is null || request.OptionId == o.Id)
                && (o.Target == target || o.TargetIds?.Contains(target.Id) == true
                    || target.Kind == "token" && o.TokenId == target.Id
                    || target.Kind == "region" && o.Region?.Id == target.Id));
            return new(order, match, match ? null : TargetReason.Ineligible);
        }
        if (request.ChoiceId is not null)
            return unknown;

        var reason = new BoardActions(room, board, seat, default).CheckTarget(actor, target, request);
        if (reason?.PositionRelated == true)
            reason = reason with { Nearest = Nearest(room, seat, actor, target, request) };
        return new(order, reason is null, reason);
    }

    // 裁剪发生在建图和发现能力之前，不能从射线、手牌响应或建议格反推暗子。
    private static BoardState VisibleTargetBoard(RoomState room, string seat)
    {
        var b = room.Board;
        var groups = b.Groups.Where(g => StoryVisibility.CanSeeGroup(b, g.Id, seat)).ToList();
        return b with
        {
            Figures = b.Figures.Where(f => StoryVisibility.CanSeeFigure(b, f.Id, seat)).ToList(),
            Groups = groups,
            Tokens = b.Tokens.Where(t => b.Story is { } story
                ? StoryVisibility.CanSeeToken(story, t.Id, seat) : TokenFaces.CanSee(room, b, t, seat)).ToList(),
            Zones = b.Zones.Select(z => z with
            {
                Cards = z.Cards.Where(c => (c.SecretOwner is null || c.SecretOwner == seat)
                    && (c.FaceUp || z.Visibility == "all" || z.Visibility == "owner" && z.Owner == seat)
                    && (c.AttachedToGroupId is null || groups.Any(g => g.Id == c.AttachedToGroupId))).ToList()
            }).ToList()
        };
    }

    private static SuggestedPosition? Nearest(RoomState room, string seat, FigureView actor, AttackTarget target,
        TargetReasonRequest request)
    {
        var b = room.Board;
        if (ActionEngine.MoveBlocked(room, b, actor) is not null)
            return null;
        var active = b.Activation!;
        MovementEngine? movement = null;
        BoardState? visible = null;
        var points = b.ActionState.MovementPoints;
        var index = b.Figures.IndexOf(actor);
        var inRange = request.Action == "attack"
            ? new BoardActions(room, b, seat, default).MeleeFilter(actor, target, request.WeaponId) : null;
        // 方底座没有转向。没有零费格和跨区通路时，每点最多沿任一轴走一格。
        var ordinarySteps = inRange is not null && actor.W == actor.H && !TokenEntryCosts.CanMoveFree(b)
            && (actor.W > 1 || StoryMovementLinks.Resolve(room, b, actor.Owner) is null);
        var left = 16;
        // 先试已有点数。买一次移动行动后，仍要在扣过行动和路费的局面验证出手。
        var free = points > 0 || TokenEntryCosts.CanMoveFree(b) ? Search(b, false) : null;
        if (free is not null || left == 0 || ActionEngine.ActionReason(room, b, active, actor, "move") is not null
            || !ActionEngine.CanGainMovementPoints(b, actor, moveAction: true))
            return free;
        if (request.Action == "attack" && active.ActionsLeft < 2)
            return null;
        var speed = ActionEngine.Speed(room, b, actor);
        if (speed <= 0)
            return null;
        var restricted = b.ActionState.RestrictedActions.ToList();
        restricted.Remove("move");
        return Search(b with
        {
            Activation = active with { ActionsLeft = active.ActionsLeft - 1 },
            ActionState = b.ActionState with
            {
                MovementPoints = points + speed, RestrictedActions = [.. restricted],
                ActionsByKind = new(b.ActionState.ActionsByKind) { ["move"] = b.ActionState.ActionsByKind.GetValueOrDefault("move") + 1 }
            }
        }, true);

        SuggestedPosition? Search(BoardState budget, bool paid)
        {
            var mp = budget.ActionState.MovementPoints;
            if (ordinarySteps && !inRange!(actor, mp))
                return null;
            visible ??= MovementPreview.VisibleBoard(b, seat);
            // 买点后可能先轮到别的棋子选落点，不能保证建议的路径还走得通。
            if (paid)
            {
                var after = visible with { Activation = budget.Activation, ActionState = budget.ActionState };
                var rules = MovementPreview.Context(room with { Board = after }, seat);
                if (EffectRuntime.HasRouteRules(rules, RuleTiming.MoveAction)
                    && EffectRuntime.RouteResponses(rules, RuleTiming.MoveAction,
                        new(seat, actor.Id, Values: EffectRuntime.Fields(("movement.figure", actor.Id)))).Any())
                    return null;
            }
            movement ??= ActionEngine.Movement(room, visible, actor, seat);
            foreach (var step in Candidates(movement, actor, mp))
            {
                // 普攻没有移动点费用，加点不改变这些格子的判定。互动可能要另付点数。
                if (paid && request.Action == "attack" && step.Cost <= points)
                    continue;
                if (left == 0)
                    return null;
                left--;
                var moved = actor with { X = step.Cell.X, Y = step.Cell.Y,
                    W = step.Rotate ? actor.H : actor.W, H = step.Rotate ? actor.W : actor.H };
                if (inRange is not null && !inRange(moved, 0))
                    continue;
                var path = step.Path.Select(c => new MovementFootprint(c, moved.W, moved.H)).ToArray();
                var costs = new int[path.Length];
                if (step.Rotate)
                    costs[0] = step.Cost;
                else if (!movement.ValidatePath(step.Path, mp, stepCosts: costs).IsLegal)
                    continue;
                var walked = visible with { Figures = [.. visible.Figures], Activation = budget.Activation,
                    ActionState = budget.ActionState };
                var rules = MovementPreview.Context(room with { Board = walked }, seat);
                if (!MovementPreview.Walk(rules, actor, path, movement, costs))
                    continue;
                // 重新带上本席可见的装备和互动目标，只接收试走后的棋子与余额。
                var copy = budget with { Figures = walked.Figures, ActionState = walked.ActionState };
                var actions = new BoardActions(room with { Board = copy }, copy, seat, default);
                if (actions.CheckTarget(copy.Figures[index], target, request, explain: false) is null)
                    return new(step.Cell.X, step.Cell.Y, step.Cost, paid,
                        [.. step.Path.Select(c => new SuggestedStep(c.X, c.Y, step.Rotate))]);
            }
            return null;
        }
    }

    // 同价层内按步数、行、列比较，转向与平移一起排。调用方找到可用格或耗尽名额就停止寻路。
    private static IEnumerable<(Cell Cell, int Cost, IReadOnlyList<Cell> Path, bool Rotate)> Candidates(
        MovementEngine movement, FigureView actor, int points)
    {
        var turns = movement.RotationOptions(MovementFootprint.Of(actor), points).OrderBy(r => r.Cost).ToArray();
        var turn = 0;
        using var walk = movement.ReachByCost(points).GetEnumerator();
        var more = walk.MoveNext();
        var layer = new List<(Cell Cell, int Cost, IReadOnlyList<Cell> Path, bool Rotate)>();
        while (more || turn < turns.Length)
        {
            var cost = Math.Min(more ? walk.Current.Cost : int.MaxValue,
                turn < turns.Length ? (int)turns[turn].Cost : int.MaxValue);
            layer.Clear();
            while (more && walk.Current.Cost == cost)
            {
                var step = walk.Current;
                if (step.CanEnd && step.Previous is not null)
                    layer.Add((step.Cell, step.Cost, step.Path, false));
                more = walk.MoveNext();
            }
            while (turn < turns.Length && turns[turn].Cost == cost)
            {
                var xy = turns[turn++].Cell;
                var cell = new Cell(xy[0], xy[1]);
                layer.Add((cell, cost, [cell], true));
            }
            foreach (var position in layer.OrderBy(p => p.Path.Count).ThenBy(p => p.Cell.Y).ThenBy(p => p.Cell.X))
                yield return position;
        }
    }
}

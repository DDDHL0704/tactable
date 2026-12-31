using Tactable.Geometry;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed record LandingRequest(string FigureId, int X, int Y);
internal sealed record LandingEffect(string Id, string Label, string[] TargetIds);
internal sealed record LandingView(long ViewOrder, string[] AttackTargetIds, LandingEffect[] Effects);

internal sealed partial class RoomService
{
    public async Task<LandingView> QueryLanding(string connectionId, LandingRequest request)
    {
        var (room, seat, order) = await Locked(() =>
        {
            if (!TryGetClient(connectionId, out var current, out var client))
                throw Error("请先加入房间");
            return (current, current.SeatOf(client.PlayerId), client.Push.ViewOrder);
        });
        return Landing(room, seat, order, request);
    }

    internal static LandingView Landing(RoomState room, string? seat, long order, LandingRequest request)
    {
        var board = room.Board;
        var choice = room.PendingBatch?.Choice;
        var empty = new LandingView(order, [], []);
        if (seat is null || board.Activation?.Seat != seat || board.Phase != BoardState.ActivationPhase
            || board.SkirmishReadySeats is not null || room.CampaignTaskStatus == RoomState.SettledTask
            || board.Story is { ResultId: not null } or { DeploymentWindowOpen: true } || board.SkirmishResult is not null
            || room.UndoRequest is not null || choice is not null && choice.Seat != seat
            || ActionEngine.CurrentFigure(board) is not { X: not null, Y: not null, IsIncapacitated: false } actor
            || actor.Id != request.FigureId || !StoryVisibility.CanSeeFigure(board, actor.Id, seat))
            return empty;

        // 先裁掉不可见的对象，否则即使过滤了结果，落点能否停留、射线是否被挡仍会泄露位置。
        board = board with
        {
            Figures = board.Figures.Where(f => StoryVisibility.CanSeeFigure(board, f.Id, seat)).ToList(),
            Groups = board.Groups.Where(g => StoryVisibility.CanSeeGroup(board, g.Id, seat)).ToList(),
            // 剧本中的暗面也可能是公开的攻击目标。只返回实例编号，翻面仍由实战处理。
            Tokens = board.Tokens.Where(t => board.Story is { } story
                ? StoryVisibility.CanSeeToken(story, t.Id, seat)
                : TokenFaces.CanSee(room, board, t, seat)).ToList()
        };
        room = room with { Board = board };
        var cell = new Cell(request.X, request.Y);
        if (choice is not null)
            return new(order, EffectRuntime.PendingLanding(room, seat, actor, cell, choice), []);
        if (ActionEngine.PaidAttackReason(room, board, actor) is not null
            || !ActionEngine.Movement(room, board, actor, seat).CanEnd(cell))
            return empty;

        var moved = actor with { X = cell.X, Y = cell.Y };
        board.Figures[board.Figures.IndexOf(actor)] = moved;
        // 只忽略行动余额，已用过攻击、特殊行动限次、状态和其他费用仍走实战判定。
        board.Activation = board.Activation! with
        {
            ActionsLeft = Math.Max(2 + board.ActionState.RestrictedActions.Length, board.Activation.ActionsLeft)
        };
        if (FigureConditionHooks.AttackBlocked(room.Package, board, moved) is not null)
            return empty;
        var targets = new BoardActions(room, board, seat, default).AttackOptions(moved).Targets;
        return new(order, targets, EffectRuntime.LandingEffects(room, seat, moved));
    }
}

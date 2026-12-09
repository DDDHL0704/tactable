using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules;

internal static class ActionProjection
{
    public static ActionContext Create(RoomState room, string? seat)
    {
        var board = room.Board;
        var activation = board.Activation;
        var ended = board.Story?.ResultId is not null || room.CampaignTaskStatus == RoomState.SettledTask;
        var phase = ended ? "ended" : board.Phase;
        var choice = room.PendingBatch?.Choice;
        var activeSeat = choice?.Seat ?? (ended ? null
            : phase == BoardState.StatusPhase ? room.Mode == "campaign" ? "p1" : board.Initiative
            : activation?.Seat ?? BoardActions.ActivationTurn(board));
        var reason = activeSeat is not null && seat != activeSeat
            ? $"当前轮到{room.Seats[activeSeat].Label}" : null;
        ActionOptionView[] available = [];
        if (choice is null && !ended)
        {
            if (phase == BoardState.StatusPhase)
                available = [new("statusDone", "statusDone", room.Mode == "campaign" ? "完成部署和增援" : "进入下一回合",
                    reason is null, reason)];
            else if (activation is not null)
                available = ActivationOptions(room, seat, reason);
            else
            {
                var groups = BoardActions.AvailableActivationGroups(board)
                    .Where(group => group.Owner == activeSeat && StoryVisibility.CanSeeGroup(board, group.Id, seat))
                    .Select(group => group.Id).ToArray();
                var startReason = reason ?? (groups.Length == 0 ? "本轮没有可激活的部署组" : null);
                available = [new("activationStart", "activation.start", "开始激活", startReason is null, startReason, groups)];
            }
        }

        return new(phase, activeSeat, activation?.Id, activation?.GroupId, activation?.FigureId,
            activation?.FigureId is null ? 0 : 2 + board.ActionState.GrantedActions - activation.ActionsLeft, activation?.ActionsLeft ?? 0,
            activation is null ? 0 : board.ActionState.MovementPoints,
            activation is null ? 0 : board.ActionState.StrainMoveUses,
            available, seat == activeSeat ? null : activeSeat, choice?.View(seat));
    }

    private static ActionOptionView[] ActivationOptions(RoomState room, string? seat, string? turnReason)
    {
        var board = room.Board;
        var active = board.Activation!;
        var figure = ActionEngine.CurrentFigure(board);
        var nextFigures = BoardActions.RemainingActivationFigures(board, active)
            .Where(candidate => StoryVisibility.CanSeeFigure(board, candidate.Id, seat)).Select(candidate => candidate.Id).ToArray();
        var select = Option("activation.figure", "选择下一枚棋子", turnReason, nextFigures);
        if (active.FigureId is null)
            return [select];

        var actorReason = turnReason ?? (figure is null ? "当前没有可行动的棋子" : null);
        string? ActionReason(string kind) => actorReason ?? ActionEngine.ActionReason(board, active, kind);
        var leaveReason = actorReason ?? FigureConditionHooks.MoveBlocked(room.Package, figure!, voluntary: true);
        var attackBlocked = actorReason is null ? FigureConditionHooks.AttackBlocked(room.Package, figure!) : null;
        var points = board.ActionState.MovementPoints;
        var cells = leaveReason is null && points > 0
            ? ActionEngine.Movement(room, board, figure!, seat).Reach(points)
                .Where(cell => cell.CanEnd && (cell.Cell.X != figure!.X || cell.Cell.Y != figure.Y))
                .Select(cell => new[] { cell.Cell.X, cell.Cell.Y }).ToArray()
            : [];
        var attackActions = new BoardActions(room, board, active.Seat, default);
        var attackReason = ActionReason("attack") ?? attackBlocked;
        var attacks = attackReason is null ? attackActions.AttackTargetIds(figure!) : [];
        var interactReason = ActionReason("interact");
        var interactions = interactReason is null && board.Story is { } story
            ? board.Tokens.Where(token => StoryVisibility.CanSeeToken(story, token.Id, seat))
                .Select(token => token.Id).ToArray()
            : [];

        return
        [
            Option("move", "移动行动", attackBlocked ?? leaveReason ?? ActionReason("move")),
            Option("figure.move", "花费移动点", leaveReason ?? (points == 0 ? "没有可用移动点"
                : cells.Length == 0 ? "没有可达格" : null), cells: cells),
            Option("action.strainMove", "支付疲劳换移动点",
                actorReason ?? ActionEngine.StrainMoveReason(room, board, figure!)),
            Option("attack", "攻击", attackReason ?? (attacks.Length == 0 ? "没有合法目标" : null), attacks),
            Option("interact", "互动", interactReason ?? (interactions.Length == 0 ? "没有合法目标" : null), interactions),
            Option("rest", "休息", ActionReason("rest") ??
                (ActionEngine.Endurance(room, board, figure!) is null ? "只有英雄可以休息" : null)),
            Option("endActivation", "结束激活", turnReason),
            .. nextFigures.Length > 0 ? new[] { select } : []
        ];
    }

    private static ActionOptionView Option(string type, string label, string? reason,
        string[]? targets = null, int[][]? cells = null) =>
        new(type, type, label, reason is null, reason, targets, cells);
}

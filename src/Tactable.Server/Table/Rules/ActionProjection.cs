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
        if (room.PendingBatch?.Choice is { } choice)
            return new(phase, choice.Seat, activation?.Id, activation?.GroupId, activation?.FigureId,
                activation is null ? 0 : 2 - activation.ActionsLeft, activation?.ActionsLeft ?? 0,
                0, 0, [], seat == choice.Seat ? null : choice.Seat, choice.View(seat));

        var activeSeat = ended ? null : activation?.Seat
            ?? (board.Phase == BoardState.StatusPhase && room.Mode == "campaign" ? "p1" : BoardActions.ActivationTurn(board));
        var waitingFor = (string?)null;
        var available = new List<ActionOptionView>();

        if (board.Story?.ResultId is null && board.Phase == BoardState.StatusPhase && room.Mode == "campaign")
        {
            var enabled = seat == "p1";
            available.Add(new("statusDone", "statusDone", "完成部署和增援", enabled,
                enabled ? null : "等待指挥官方确认"));
        }
        else if (activation is { } current)
        {
            var enabled = seat == current.Seat;
            var reason = enabled ? null : $"当前轮到{room.Seats[current.Seat].Label}";
            var actionsEnabled = enabled && current.ActionsLeft > 0;
            var actionsReason = actionsEnabled ? null : reason ?? "本次激活的行动已用完";
            available.Add(new("move", "move", "移动", actionsEnabled, actionsReason));
            available.Add(new("attack", "attack", "攻击", actionsEnabled, actionsReason));
            available.Add(new("interact", "interact", "互动", actionsEnabled, actionsReason));
            available.Add(new("rest", "rest", "休息", actionsEnabled, actionsReason));
            available.Add(new("special", "special", "特殊行动", actionsEnabled, actionsReason));
            available.Add(new("endActivation", "endActivation", "结束激活", enabled, reason));
        }
        else if (board.Story?.ResultId is null && board.Phase == BoardState.ActivationPhase)
        {
            var groups = board.Groups.Where(group => !group.Activated
                && StoryVisibility.CanSeeGroup(board, group.Id, seat)
                && BoardActions.DeployedActivationFigures(board, group.Id).Any()).ToArray();
            var canStart = activeSeat is not null && seat == activeSeat && groups.Any(group => group.Owner == activeSeat);
            var startReason = canStart ? null
                : activeSeat is null ? "本轮没有可激活的部署组"
                : seat != activeSeat ? $"当前轮到{room.Seats[activeSeat].Label}"
                : "没有可激活的部署组";
            available.Add(new("activationStart", "activation.start", "开始激活", canStart, startReason,
                groups.Where(group => group.Owner == activeSeat).Select(group => group.Id).ToArray()));
        }

        if (waitingFor is null && activeSeat is not null && seat != activeSeat)
            waitingFor = activeSeat;
        return new(phase, activeSeat, activation?.Id, activation?.GroupId, activation?.FigureId,
            activation is null ? 0 : 2 - activation.ActionsLeft, activation?.ActionsLeft ?? 0,
            0, 0, available.ToArray(), waitingFor, null);
    }
}

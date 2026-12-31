using System.Text.Json;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

internal static class ActivationReselection
{
    // 只给主动选人、且没有结算其他事情的操作留资格。之后的待选答复不会再给它补资格。
    internal static bool IsSelection(string type, RuleBatchContext rules, IReadOnlyList<StoryLog> logs)
    {
        var before = rules.Room.Board;
        var after = rules.Board;
        return type is "activation.start" or "activation.figure" && before.Activation?.FigureId is null
            && after.Activation is { FigureId: not null } active && active.Seat == rules.Seat
            && !rules.ActivationInterrupted && !after.ActionState.IsInsertedAction
            && logs.All(log => log.Type is "activation.start" or "activation.figure")
            && before.RandomPositions.SequenceEqual(after.RandomPositions)
            && before.Zones.Select(zone => zone.Cards.Count).SequenceEqual(after.Zones.Select(zone => zone.Cards.Count));
    }

    // 从组内选下一枚时，只能回到同组的待选位置。首枚换人则按指定棋子重新开始整组。
    internal static UndoSnapshot? Prepare(RoomState room, string seat, ref string type, ref OperationInput input)
    {
        if (type is not ("activation.start" or "activation.figure") || room.ReselectStep(seat) is not { } step)
            return null;

        var current = room.Board.Activation!;
        if (type == "activation.figure")
        {
            var figureId = input.Text("figureId");
            if (figureId == current.FigureId)
                throw new OperationError("这枚棋子正在行动");
            if (step.Board.Activation is null)
            {
                type = "activation.start";
                input = new(JsonSerializer.SerializeToElement(new { current.GroupId, figureId }, Database.Json));
            }
        }
        else
        {
            if (step.Board.Activation is not null)
                throw new OperationError("只能在本组内换人");
            if (input.Text("groupId") == current.GroupId
                && (input.OptionalText("figureId") is not { } next || next == current.FigureId))
                throw new OperationError("请选择其他行动单位");
        }
        return step;
    }

    internal static ActionOptionView? OtherGroups(RoomState room, string? seat)
    {
        if (room.ReselectStep(seat) is not { Board.Activation: null } step)
            return null;
        var groups = BoardActions.AvailableActivationGroups(step.Board)
            .Where(group => group.Owner == seat && group.Id != room.Board.Activation!.GroupId)
            .ToDictionary(group => group.Id, group => GroupDisplay.Group(step.Board, group));
        return groups.Count == 0 ? null : new("activationStart", "activation.start", "换人", true, TargetIds: [.. groups.Keys])
            { TargetLabels = groups, Reselect = true };
    }
}

using Tactable.Geometry;

namespace Tactable.Server.Table.Rules;

internal sealed record ObjectiveTokenState(string Id, Cell Cell, string? CarrierFigureId = null);

internal sealed record ObjectiveTokenResult(ObjectiveTokenState? Token, string? Reason)
{
    public bool IsLegal => Reason is null;
}

internal static class ObjectiveTokenEngine
{
    public static ObjectiveTokenResult PickUp(ObjectiveTokenState token, string figureId, Cell figureCell,
        bool figureCanCarry, bool withinInteractionRange)
    {
        if (token.CarrierFigureId is not null)
            return new(null, "任务标记已被携带");
        if (!figureCanCarry)
            return new(null, "该棋子不能携带任务标记");
        if (!withinInteractionRange)
            return new(null, "棋子不在任务标记的互动范围内");

        return new(token with { Cell = figureCell, CarrierFigureId = figureId }, null);
    }

    public static ObjectiveTokenState FollowCarrier(ObjectiveTokenState token, string figureId, Cell destination) =>
        token.CarrierFigureId == figureId ? token with { Cell = destination } : token;

    // 在坐标被清空前调用。负伤、退出和普通击败都用原格掉落。
    public static ObjectiveTokenState DropOnWoundOrDefeat(ObjectiveTokenState token, string figureId, Cell originalCell) =>
        token.CarrierFigureId == figureId ? token with { Cell = originalCell, CarrierFigureId = null } : token;

    public static ObjectiveTokenResult Transfer(ObjectiveTokenState token, string fromFigureId,
        string toFigureId, Cell recipientCell, bool ruleAllowsTransfer, bool recipientCanCarry,
        bool withinTransferRange)
    {
        if (token.CarrierFigureId != fromFigureId)
            return new(null, "该棋子没有携带任务标记");
        if (!ruleAllowsTransfer)
            return new(null, "规则不允许交接任务标记");
        if (fromFigureId == toFigureId || !recipientCanCarry)
            return new(null, "接收棋子不能携带任务标记");
        if (!withinTransferRange)
            return new(null, "接收棋子不在交接位置");

        return new(token with { Cell = recipientCell, CarrierFigureId = toFigureId }, null);
    }
}

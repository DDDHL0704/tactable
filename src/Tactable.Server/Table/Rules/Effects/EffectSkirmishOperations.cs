using System.Text.Json;
using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules.Effects;

// 还没轮到的座位，以及进入循环前已有的选择。随续跑状态保存，待选和重启后接着轮。
internal sealed record EffectSeatLoop(string[] Remaining, Dictionary<string, JsonElement> Choices);

internal sealed partial class EffectExecution
{
    private void ForEachSeat()
    {
        var loop = Step.SeatLoop ?? new EffectSeatLoop(SeatOrder(), Choices());
        // 可跳过的待选不写新值。换边前清掉上一方的选择，避免另一方跳过后仍按它结算。
        foreach (var key in Choices().Keys)
            state.Values.Remove(key);
        foreach (var (key, value) in loop.Choices)
            state.Values[key] = value;
        if (loop.Remaining is not [var seat, .. var rest])
            return;

        var operations = Read<EffectOp[]>("operations")!;
        state.Steps.InsertRange(1, [
            .. operations.Select(operation => Step with { Operation = operation, Seat = seat, SeatLoop = null }),
            Step with { SeatLoop = loop with { Remaining = rest } }]);
    }

    private string[] SeatOrder()
    {
        var first = ArgText("order") == "reverse" ? EffectRuntime.Opponent(Board.Initiative) : Board.Initiative;
        string[] seats = [first, EffectRuntime.Opponent(first)];
        return seats[..Number("limit", 1, seats.Length)];
    }

    private Dictionary<string, JsonElement> Choices() => state.Values
        .Where(item => item.Key.StartsWith("choice.", StringComparison.Ordinal)).ToDictionary();

    private void Score()
    {
        // 同一场景可以拿去开别的模式，那里没有胜利点。
        if (rules.Room.Mode != "skirmish")
            return;
        var count = Read<TargetSpec>("per") is { } per ? Candidates(per, limit: true).Length : 1;
        var points = CheckNumber((long)Number("points") * count);
        if (points == 0)
            return;
        SkirmishControl.Award(rules, Seat, (int)points, ArgText("reason") ?? "完成任务目标");
        state.Changed = true;
    }

    // 沿用现有标记控制规则。被携带、无人相邻和双方都相邻的标记没有控制方。
    private bool ControlledBy(EffectTarget target, string side)
    {
        var token = Board.Tokens.Find(item => item.Id == target.Id);
        return token is not null && TableGeometry.TokenController(rules.Room, Board, token, Geometry(null))
            == (side == "owner" ? Seat : EffectRuntime.Opponent(Seat));
    }
}

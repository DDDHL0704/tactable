using System.Text.Json;
using Tactable.Geometry;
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
        // 双方都做完一遍后，条件还成立就再来一遍，例如还有没移动过的标记。
        if (loop.Remaining.Length == 0 && Read<ConditionExpr>("repeatWhile") is { } again && Matches(again))
            loop = loop with { Remaining = SeatOrder() };
        if (loop.Remaining is not [var seat, .. var rest])
            return;

        state.LoopActor = state.LoopActor is null || state.LoopActor == seat ? seat : "";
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
        // 同一场景可以拿去开别的模式，那里没有胜利分。
        if (rules.Room.Mode != "skirmish")
            return;
        var count = Read<TargetSpec>("per") is { } per ? Candidates(per, limit: true).Length : 1;
        var points = CheckNumber((long)Number("points") * count);
        if (points == 0)
            return;
        SkirmishControl.Award(rules, Seat, (int)points, ArgText("reason") ?? "完成任务目标");
        state.Changed = true;
    }

    // 几条规则可能选中同一枚棋子。先合并成一份名单，再逐个结算，避免重复受伤。
    private void CollectTargets()
    {
        var key = ArgText("storeAs")!;
        var previous = Value(key) is { ValueKind: JsonValueKind.Array } stored
            ? stored.EnumerateArray().Select(EffectRuntime.Text).OfType<string>() : [];
        var ids = previous.Concat(Candidates(Read<TargetSpec>("target")!, limit: true, targetable: true).Select(item => item.Id))
            .Distinct(StringComparer.Ordinal).ToArray();
        state.Values[key] = JsonSerializer.SerializeToElement(ids);
        state.Values[key + ".count"] = JsonSerializer.SerializeToElement(ids.Length);
    }

    // 任务提供的互动不走通用互动入口，仍要遵守棋子不能互动的限制。
    private bool CanInteract(string reference) => FindTarget(Reference(reference))?.Figure is { } figure
        && EffectRuntime.InPlay(figure) && EffectRuntime.InteractionBlocked(rules.Room, Board, figure, allowCrate: false) is null;

    // 与 markOnce 的 targetRef 配套。用过的对象不再列入候选，免得白花行动。
    private bool HasTargetMark(EffectTarget target, string key) => Board.Effects.Marks.Any(mark =>
        mark.TargetId == target.Id && mark.Key == key && (mark.Seat is null || mark.Seat == Seat)
        && (mark.EffectId is null || mark.EffectId == Definition.Id || mark.EffectId == Source.Id)
        && mark.Period == EffectRuntime.Period(Board, mark.Scope, state.Window.AttackId));

    private bool HasMarkerCount(EffectTarget target, MarkerCountSpec spec) => Compare(
        JsonSerializer.SerializeToElement(MarkerTotal(target, spec.MarkerId!)), spec.Operator!, spec.Value!.Value);

    private long MarkerTotal(EffectTarget target, string markerId)
    {
        var markers = target.Figure?.Markers ?? target.Kind switch
        {
            "deploymentGroup" => FindMarkerGroup(target.Id)?.Markers,
            "token" or "damageable" => FindMarkerToken(target.Id)?.Markers,
            _ => null
        };
        return markerId == "power"
            ? InstanceMarkers.Power.Sum(marker => (long)InstanceMarkers.Count(markers, marker.Id))
            : InstanceMarkers.Count(markers, markerId);
    }

    private static bool IsWithin(BoardGeometry geometry, EffectTarget space, EffectTarget figure, TargetSpec nearby) =>
        nearby.Kind == "adjacent"
            ? Points(figure).Any(cell => geometry.IsAdjacent(space.Point, cell))
                && !Points(figure).Any(cell => geometry.IsWithin(space.Point, cell, 0))
            : nearby.Range is { } range && Points(figure).Any(cell => geometry.IsWithin(space.Point, cell, range));

    // 隔着墙量不出距离也算远离。
    private bool IsAwayFrom(EffectTarget target, AwayFromSpec away)
    {
        if (SpatialAnchor(away.Ref) is not { } center)
            return false;
        var geometry = Geometry(center.Figure);
        return !Points(center).Any(origin => Points(target).Any(destination =>
            geometry.Distance(origin, destination) <= away.Range));
    }

    // 沿用现有标记控制规则。被携带、无人相邻和双方都相邻的标记没有控制方。
    private bool ControlledBy(EffectTarget target, string side)
    {
        var token = Board.Tokens.Find(item => item.Id == target.Id);
        return token is not null && TableGeometry.TokenController(rules.Room, Board, token, Geometry(null))
            == (side == "owner" ? Seat : EffectRuntime.Opponent(Seat));
    }
}

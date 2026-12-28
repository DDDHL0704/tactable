using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private EffectTarget? SpatialAnchor(string? reference)
    {
        if (reference is null)
            return Anchor(null);

        // 事件可以保留离场前的整块底座，也可以引用还在桌上的对象。
        var value = Value(reference);
        if (value.ValueKind == JsonValueKind.Object
            && value.TryGetProperty("x", out var x) && x.TryGetInt32(out var cellX)
            && value.TryGetProperty("y", out var y) && y.TryGetInt32(out var cellY))
            return Space(cellX, cellY);

        if (value.ValueKind == JsonValueKind.Array)
        {
            var cells = value.EnumerateArray().SelectMany(item => Single(EffectRuntime.Text(item)))
                .Where(item => item.Kind == "space").Select(item => item.Point.Cell).Distinct().ToArray();
            return cells.Length == 0 ? null : Space(cells[0].X, cells[0].Y) with { Cells = cells };
        }

        var targets = ContextTargets(reference).Take(2).ToArray();
        return targets.Length == 1 ? targets[0] : null;
    }

    private EffectTarget? SpatialObject(string id)
    {
        if (id.StartsWith("mission.token.", StringComparison.Ordinal))
        {
            var reference = id["mission.token.".Length..];
            return SpatialObjects("token").FirstOrDefault(item =>
                Board.Story?.Tokens.GetValueOrDefault(item.Id)?.Ref == reference);
        }

        if (id.StartsWith("mission.door.", StringComparison.Ordinal))
            return SpatialObjects("door").FirstOrDefault(item => item.Id == id["mission.door.".Length..]);

        return SpatialObjects("token").FirstOrDefault(item => item.Id == id)
            ?? SpatialObjects("door").FirstOrDefault(item => item.Id == id);
    }

    private IEnumerable<EffectTarget> SpatialObjects(string kind)
    {
        if (kind == "token")
        {
            foreach (var token in Board.Tokens.Where(item => Board.Story is null
                || StoryVisibility.CanSeeToken(Board.Story, item.Id, Seat)))
            {
                // 双面标记朝下也认得出，要区分两面就用 tokenSide 筛选。
                var known = token.FaceUp || Board.Story is null && TokenFaces.IsTwoSided(rules.Room, token);
                // 计分标记的背面也能显示名字，但不改变按定义筛选效果目标的范围。
                var label = known ? token.Label : TokenFaces.PublicLabel(rules.Room, Board, token);
                yield return new(token.Id, label, kind, token.Owner,
                    TableGeometry.ObjectSightEndpoint(rules.Room, Board, token), [], TokenDefId: known ? token.DefId : null);
            }
            yield break;
        }

        var groups = DoorObjects.Groups(rules.Room, Board);
        var ids = groups.Select(item => item.Id).Concat(Board.Map.Edges.Where(edge => edge.Kind == "door"
            && !groups.Any(group => group.EdgeIds.Contains(edge.Id))).Select(edge => edge.Id));
        foreach (var id in ids)
        {
            if (DoorObjects.Find(Board, groups, id) is { } door && DoorObjects.Cells(Board, door) is { Length: > 0 } cells)
                yield return new(id, DoorLabel.For(Board.Map, door), kind, null, MeasureTarget.At(cells[0]), [], Cells: cells);
        }
    }

    // 能打坏的门也是物件。没有生命值、已打开或已打坏的门不会受到伤害。
    private EffectTarget[] DamageableDoors()
    {
        var damageable = Board.DoorObjects.Where(item => item.Value is { Health: not null, IsIncapacitated: false })
            .Select(item => item.Key).ToHashSet();
        if (damageable.Count == 0)
            return [];
        var groups = DoorObjects.Groups(rules.Room, Board);
        return SpatialObjects("door").Where(item => damageable.Contains(item.Id)
            && !DoorObjects.IsOpen(Board, DoorObjects.Find(Board, groups, item.Id)!)).ToArray();
    }

    private static IEnumerable<MeasureTarget> Points(EffectTarget target) => target.Cells is { } cells
        ? cells.Select(MeasureTarget.At) : [target.Point];

    private bool HasSight(BoardGeometry geometry, EffectTarget anchor, EffectTarget target, bool ignoreFigures)
    {
        if (TestTeamDistance(anchor, target).HasValue)
            return true;
        var sight = new AttackSight(IgnoreFigures: ignoreFigures);
        // 视线条件自身只检查几何，避免递归发现同一批被动效果。
        if (anchor.Figure is { } observer && state.Trigger.Timing != RuleTiming.VisibilityCheck)
        {
            if (target.Figure is { } subject && observer.Id != subject.Id
                && EffectRuntime.BlocksFigureSight(rules.Room, Board, geometry, observer, subject))
                return false;
            sight = EffectRuntime.ObserverSight(rules.Room, Board, geometry, observer, sight, target.Figure);
        }
        return Points(anchor).Any(origin => Points(target).Any(destination =>
            sight.CanSee(geometry, origin, destination, ignoreTargetOccupants: target.Kind is "token" or "damageable")));
    }
}

internal static partial class EffectRuntime
{
    internal static string[] CellRefs(IEnumerable<Cell> cells) =>
        cells.Select(cell => $"cell:{cell.X}:{cell.Y}").ToArray();
}

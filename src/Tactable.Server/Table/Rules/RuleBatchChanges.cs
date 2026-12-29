using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules;

internal sealed partial class RuleBatchContext
{
    // 同一次提交内，先由对应明细取走，剩下的才写进操作摘要。
    private readonly List<LogChange> pendingChanges = [];

    private int? PathIndex => batch.Movement is { NextStep: > 0, Audience: null } move
        && StoryVisibility.CanSeeFigure(Board, move.FigureId, null) ? move.NextStep
        : RegionMovement is { Steps.Length: > 0 } region && StoryVisibility.CanSeeFigure(Board, region.FigureId, null)
            ? region.Steps.Length : null;

    internal LogChange[]? Capture(LogChange[]? changes, int? step = null) =>
        changes?.Select(change => change.Capture(Board, step ?? change.PathIndex ?? PathIndex)).ToArray();

    internal void Note(LogChange change) => pendingChanges.Add(change.Capture(Board, PathIndex));

    internal void NoteFigure(FigureView before, FigureView after, string? audience = null, string? source = null)
    {
        var damage = after.Damage - before.Damage;
        if (damage != 0)
            Note(new(damage > 0 ? "damage" : "heal", before.Id, Amount: Math.Abs(damage),
                SourceFigureId: source, Audience: audience));
        if (after.Strain != before.Strain)
            Note(new("strain", before.Id, Amount: after.Strain - before.Strain, SourceFigureId: source, Audience: audience));
        foreach (var id in after.Conditions.Except(before.Conditions))
            Note(new("condition.add", before.Id, ConditionId: id, SourceFigureId: source, Audience: audience));
        foreach (var id in before.Conditions.Except(after.Conditions))
            Note(new("condition.remove", before.Id, ConditionId: id, SourceFigureId: source, Audience: audience));
    }

    internal LogChange[]? TakePlacements() => Take(item => item.Kind is "deploy" or "reinforce");

    internal LogChange[]? TakeChanges(string? figureId = null) =>
        Take(item => figureId is null || item.FigureId == figureId);

    private LogChange[]? Take(Predicate<LogChange> match)
    {
        if (pendingChanges.Count == 0)
            return null;
        var result = pendingChanges.FindAll(match);
        pendingChanges.RemoveAll(match);
        return result.Count == 0 ? null : result.ToArray();
    }
}

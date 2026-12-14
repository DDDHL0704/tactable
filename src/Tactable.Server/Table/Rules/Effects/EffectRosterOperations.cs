using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private void ValidateRoster()
    {
        var sourceFigure = Board.Figures.Find(figure => figure.Id == Source.FigureId);
        if (sourceFigure is null)
            return;

        var faction = ArgText("faction")!;
        var units = rules.Room.Package.Units.ToDictionary(unit => unit.Id);
        if (!units.TryGetValue(sourceFigure.UnitDefId, out var sourceUnit) || sourceUnit.Faction != faction)
            return;

        var allowedTags = Read<string[]>("tags")!;
        var maxGroups = Number("maxGroups", minimum: 0);
        var foreignGroups = Board.Groups
            .Where(group => group.Owner == Source.Seat)
            .Select(group => (Group: group, Unit: units[group.UnitDefId]))
            .Where(entry => entry.Unit.Faction != faction)
            .ToArray();
        if (foreignGroups.Any(entry => !(entry.Unit.Tags ?? []).Intersect(allowedTags).Any()))
            throw new OperationError("异阵营小组必须带有允许的标签");
        if (foreignGroups.Length > maxGroups)
            throw new OperationError($"异阵营的指定标签小组不能超过 {maxGroups} 组");
    }
}

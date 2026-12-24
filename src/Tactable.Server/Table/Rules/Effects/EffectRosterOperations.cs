using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private void ValidateRoster()
    {
        if (Board.Figures.Find(figure => figure.Id == Source.FigureId) is { } figure
            && rules.Room.Package.Units.Single(unit => unit.Id == figure.UnitDefId).Faction == ArgText("faction")
            && SkirmishRoster.MixedUnitProblem(rules, Source.Seat, Step.Operation) is { } problem)
            throw new OperationError(problem);
    }
}

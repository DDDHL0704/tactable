using System.Text.Json;
using static Tactable.Server.Content.PackageValidation;

namespace Tactable.Server.Content;

internal sealed partial class EffectValidation
{
    private bool ValidateMissionUnitOperation(string type, Arguments args, OperationScope scope)
    {
        if (type is not ("tokenToUnit" or "removeMissionUnit" or "discardFigure"))
            return false;
        Require(scope.MissionSource, $"{args.Label}只能用于任务来源");
        args.Target("target", scope.Target);
        if (type != "tokenToUnit")
            return true;
        args.Check("unitDefId", value => String(value) is { } id && units.Any(unit => unit.Id == id
            && unit is { Figures: 1, HasDeploymentCard: false, Mode: null or "skirmish" }));
        args.Check("companion", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
        return true;
    }
}

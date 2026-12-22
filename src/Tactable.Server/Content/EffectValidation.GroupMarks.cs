using System.Text.Json;
using Tactable.Server.Table.Rules;
using static Tactable.Server.Content.PackageValidation;

namespace Tactable.Server.Content;

internal sealed partial class EffectValidation
{
    private readonly HashSet<string> missionRegions;

    // 部署组上的暗放标记、击败分翻倍和延后部署，只给任务来源用。
    private bool ValidateGroupMarkOperation(string type, Arguments args, OperationScope scope)
    {
        if (type is not ("doubleDefeatPoints" or "placeSecretMarker" or "revealSecretMarkers" or "setAsideGroup" or "deployAsideGroup"))
            return false;
        Require(scope.MissionSource, $"{args.Label}只能用于任务来源");
        if (type == "doubleDefeatPoints")
        {
            Require(OnlyAt(scope.Timing, RuleTiming.FigureDefeated), $"{args.Label}只能用于 figure.defeated");
            return true;
        }

        args.Target("target");
        Require(ReadObject<TargetSpec>(args["target"], args.Label + "的 target").ObjectKind == "deploymentGroup",
            $"{args.Label}的 target 必须筛选部署组");
        if (type == "setAsideGroup")
            Require(OnlyAt(scope.Timing, RuleTiming.SkirmishBeforeZones, RuleTiming.SkirmishBeforeDeployment),
                $"{args.Label}只能用于开局部署前");
        if (type is "revealSecretMarkers" or "setAsideGroup")
            return true;
        if (type == "deployAsideGroup")
        {
            args.Check("regionId", value => String(value) is { } id && missionRegions.Contains(id));
            return true;
        }
        args.Check("markerId", value => MarkerId(String(value)));
        args.String("label");
        args.Check("optional", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
        return true;
    }
}

using System.Text.Json;
using Tactable.Server.Table.Rules;
using static Tactable.Server.Content.PackageValidation;

namespace Tactable.Server.Content;

internal sealed partial class EffectValidation
{
    // 部署组上的暗放标记和击败分翻倍，只给任务来源用。
    private static bool ValidateGroupMarkOperation(string type, Arguments args, OperationScope scope)
    {
        if (type is not ("doubleDefeatPoints" or "placeSecretMarker" or "revealSecretMarkers"))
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
        if (type == "revealSecretMarkers")
            return true;
        args.Check("markerId", value => MarkerId(String(value)));
        args.String("label");
        args.Check("optional", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
        return true;
    }
}

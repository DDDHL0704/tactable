using static Tactable.Server.Content.PackageValidation;

namespace Tactable.Server.Content;

internal sealed partial class EffectValidation
{
    private static bool UsesCondition(ConditionExpr? expression, string type) => expression is not null
        && (expression.Type == type || UsesCondition(expression.Not, type)
            || (expression.All ?? []).Concat(expression.Any ?? []).Any(item => UsesCondition(item, type)));

    private static void ValidateMarkerCount(TargetSpec target, string label) =>
        Require(target.MarkerCount is null || target.ObjectKind is "figure" or "hero" or "token" or "deploymentGroup"
            && target.MarkerCount is { } count && (MarkerId(count.MarkerId) || count.MarkerId == "power")
            && ValidComparison(count.Operator, count.Value, numeric: true),
            $"{label}的 markerCount 需要棋子、标记物或部署组目标，以及 markerId、operator 和整数 value");

    // 遭遇战任务用的操作。它们替双方结算，只允许任务来源使用。
    private bool ValidateSkirmishOperation(string type, Arguments args, OperationScope scope, int depth)
    {
        switch (type)
        {
            case "forEachSeat":
                Require(scope.MissionSource, $"{args.Label}只能用于任务来源");
                args.Check("order", value => String(value) is "initiative" or "reverse", optional: true);
                args.Check("limit", value => Integer(value, 1) && value.GetInt32() <= 2, optional: true);
                ValidateBranch(args, "operations", scope, depth);
                break;
            case "score":
                Require(scope.MissionSource, $"{args.Label}只能用于任务来源");
                args.Value("points", 0);
                args.String("reason", optional: true);
                args.Target("per", optional: true, each: true);
                if (args.Has("per"))
                    Require(ReadObject<TargetSpec>(args["per"], args.Label + "的 per").Kind is not ("playerChoice" or "random"),
                        $"{args.Label}的 per 只数数，请用 all 或其他不需要选择的 kind");
                break;
            case "collectTargets":
                args.Target("target", each: true);
                Require(ReadObject<TargetSpec>(args["target"], args.Label + "的 target").Kind is not ("playerChoice" or "random"),
                    $"{args.Label}收下全部符合筛选的对象，请用 all 或其他不需要选择的 kind");
                args.String("storeAs");
                break;
            default:
                return false;
        }
        return true;
    }
}

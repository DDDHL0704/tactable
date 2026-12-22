using System.Text.Json;
using static Tactable.Server.Content.PackageValidation;

namespace Tactable.Server.Content;

internal sealed partial class EffectValidation
{
    private readonly ILookup<string, string[]> tokenPools;

    // 翻标记和随机堆，只给任务来源用。
    private bool ValidateTokenSideOperation(string type, Arguments args, OperationScope scope, int depth)
    {
        if (type is not ("flipToken" or "drawPoolToken" or "hidePoolTokens"))
            return false;
        Require(scope.MissionSource, $"{args.Label}只能用于任务来源");
        if (type == "flipToken")
        {
            args.Target("target");
            Require(ReadObject<TargetSpec>(args["target"], args.Label + "的 target").ObjectKind == "token",
                $"{args.Label}的 target 必须筛选标记物");
            args.Check("side", value => String(value) is "front" or "back", optional: true);
            args.Check("optional", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
            return true;
        }

        args.Check("pool", value => String(value) is { } id && tokenPools.Contains(id));
        if (type == "hidePoolTokens")
            return true;
        args.Check("previous", value => String(value) is "keep" or "hide" or "discard", optional: true);
        args.Check("cases", value => value.ValueKind == JsonValueKind.Object && value.EnumerateObject().Any(), optional: true);
        if (!args.Has("cases"))
            return true;
        var faces = tokenPools[String(args["pool"])!].SelectMany(ids => ids).ToHashSet(StringComparer.Ordinal);
        foreach (var item in args["cases"].EnumerateObject())
        {
            Require(faces.Contains(item.Name), $"{args.Label}的 cases 引用了堆里没有的标记「{item.Name}」");
            ValidateBranch(new(new() { [item.Name] = item.Value }, $"{args.Label}的 cases"), item.Name, scope, depth);
        }
        return true;
    }
}

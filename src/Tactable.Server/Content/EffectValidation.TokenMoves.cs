using System.Text.Json;
using static Tactable.Server.Content.PackageValidation;

namespace Tactable.Server.Content;

internal sealed partial class EffectValidation
{
    private static bool Direction(JsonElement value) => String(value) is "north" or "south" or "east" or "west";

    // 两枚标记换位和暗放一批标记，只给任务来源用。
    private bool ValidateTokenMoveOperation(string type, Arguments args, OperationScope scope)
    {
        if (type is not ("swapTokens" or "placeHiddenTokens"))
            return false;
        Require(scope.MissionSource, $"{args.Label}只能用于任务来源");
        args.String("storeAs", optional: true);
        if (type == "swapTokens")
        {
            foreach (var key in new[] { "target", "with" })
            {
                args.Target(key);
                Require(ReadObject<TargetSpec>(args[key], $"{args.Label}的 {key}") is { ObjectKind: "token", Kind: not "random" },
                    $"{args.Label}的 {key} 必须筛选标记物");
            }
            args.Check("optional", value => value.ValueKind is JsonValueKind.True or JsonValueKind.False, optional: true);
            return true;
        }

        args.Check("tokenDefIds", value => ArrayOf(value, id => String(id) is { } text && tokenIds.Contains(text), 8)
            && value.GetArrayLength() > 0);
        args.Target("destination");
        Require(ReadObject<TargetSpec>(args["destination"], $"{args.Label}的 destination") is { ObjectKind: "space", Kind: not "random" },
            $"{args.Label}的 destination 必须筛选格子");
        args.Check("apart", value => Integer(value, 0), optional: true);
        return true;
    }
}

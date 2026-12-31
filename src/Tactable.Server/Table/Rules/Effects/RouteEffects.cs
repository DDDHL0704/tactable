using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;

namespace Tactable.Server.Table.Rules.Effects;

internal static partial class EffectRuntime
{
    internal static void RouteEvents(RuleBatchContext rules, EffectWindow window, string timing, Cell at,
        HashSet<string> seen, List<RouteEvent> events)
    {
        // 离格前当前只有手牌响应。不能连有没有这张牌都告诉对方。
        if (timing == RuleTiming.FigureBeforeLeaveSpace ||
            !EffectsAt(rules.Room.Package, timing).Any(pair => PublicRouteRule(pair.Effect)))
            return;
        var trigger = new RuleTrigger(timing, "route", JsonSerializer.SerializeToElement(window, Database.Json), rules.Seat);
        foreach (var source in Discover(rules, trigger).DistinctBy(s => s.Id))
        {
            var def = source.Definition;
            if (source.Hidden || !PublicRouteRule(def) || seen.Contains(source.Id)
                || Prepare(rules, new(source.Id, trigger), source: source) is not { } state)
                continue;
            var execution = new EffectExecution(rules, state);
            if (!execution.CanPayPreviewCosts())
                continue;
            var label = def.NameZh ?? def.Name ?? ChoiceSource.Of(rules, source, rules.Seat).Label;
            var optional = def.Cost?.Optional == true || def.Choices is { Length: > 0 } || def.Fallback == "manual";
            var start = events.Count;
            foreach (var op in def.Operations)
            {
                var args = op.Arguments;
                var spec = args?.GetValueOrDefault("target") ?? default;
                var selector = Text(Field(spec, "selector"));
                var mover = Text(Field(spec, "kind")) switch
                {
                    "self" => source.FigureId == window.FigureId,
                    "context" => selector is "movement.figure" or "activation.figure"
                        && Text(window.Values!.GetValueOrDefault(selector)) == window.FigureId,
                    _ => false
                };
                optional |= args?.GetValueOrDefault("optional").ValueKind == JsonValueKind.True;
                if (mover && op.Type == "damage")
                {
                    var amount = args!.GetValueOrDefault("amount");
                    int? value = !optional && amount.ValueKind == JsonValueKind.Number && amount.TryGetInt32(out var n)
                        ? n : null;
                    events.Add(new(at, "damage", source.FigureId, label, value, optional));
                }
                else if (mover && StopsMovement(rules.Room.Package, op))
                    events.Add(new(at, "stop", source.FigureId, label, Possible: optional));
                else
                    events.Add(new(at, "reaction", source.FigureId, label, Possible: optional || op.Type is
                        "choose" or "if" or "roll" or "test" or "extraAttack" or "insertAction" or "forEachTarget"));
                // 选择、检定和嵌套动作会改变后面的条件。不要把后续分支当成确定伤害。
                if (op.Type is "choose" or "if" or "roll" or "test" or "extraAttack" or "insertAction")
                    optional = true;
            }
            if (start < events.Count && !optional && EffectiveLimits(def) is { } limit
                && (limit.Once == true || limit.PerActivation == 1 || limit.PerRound == 1 || limit.PerTask == 1))
                seen.Add(source.Id);
        }
    }

    private static bool StopsMovement(PackageDef package, EffectOp op)
    {
        if (op.Arguments is not { } args)
            return false;
        if (op.Type == "applyCondition" && Text(args.GetValueOrDefault("conditionId")) is { } id)
            return ConditionEngine.CanonicalId(package, id) == ConditionEngine.Stunned
                || package.Conditions.Any(c => c.Id == id && c.PreventVoluntaryExit);
        return op.Type == "setActivationActionAvailability"
            && args.GetValueOrDefault("available").ValueKind == JsonValueKind.False
            && args.GetValueOrDefault("actions") is { ValueKind: JsonValueKind.Array } actions
            && actions.EnumerateArray().Any(a => a.ValueEquals("move"));
    }

    // 只判断能从已展示内容核实的条件。任务在触发后才公开的文字不能用于沿途提示。
    private static bool PublicRouteRule(EffectDef def) =>
        def.Visibility is null or "all" && !def.Source.SecretAgenda && def.Source.CommandResponse is null
        && (def.Source.Kind is "unit" or "condition" or "card" || def.Visibility == "all")
        && PublicCondition(def.Conditions);

    private static bool PublicCondition(ConditionExpr? condition) => condition?.Type switch
    {
        null => true,
        "all" => condition.All!.All(PublicCondition),
        "any" => condition.Any!.All(PublicCondition),
        "not" => PublicCondition(condition.Not),
        "compare" => KnownRef(condition.Ref) && condition.Value is { } value && PublicValue(value),
        "hasTargets" => condition.Target is { ObjectKind: "figure" or "space" or "token",
            Kind: "context" or "adjacent" or "range" or "self" } spec
            && (spec.Kind != "context" || KnownRef(spec.Selector)),
        "tag" or "sharedTag" or "phase" or "round" or "distance" or "lineOfSight" or "figureState"
            or "activationMovement" => true,
        _ => false
    };

    private static bool KnownRef(string? key) => key is "activation.figure" or "source.figure" or "room.mode"
        || key?.StartsWith("movement.", StringComparison.Ordinal) == true;

    private static bool PublicValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Array => value.EnumerateArray().All(PublicValue),
        JsonValueKind.Object => KnownRef(Text(Field(value, "ref"))),
        JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => true,
        _ => false
    };
}

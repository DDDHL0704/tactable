using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;

namespace Tactable.Server.Table.Rules.Effects;

internal static partial class EffectRuntime
{
    // 一次试走只筛一遍可能在场的来源。离格前当前只有手牌响应，不检查手牌。
    internal static bool HasRouteRules(RuleBatchContext rules, string timing) =>
        EffectsAt(rules.Room.Package, timing).Any(pair => PublicRouteRule(pair.Effect) && (pair.Effect.Source.Kind switch
        {
            "unit" => rules.Board.Figures.Any(f => f.UnitDefId == pair.Effect.Source.Ref),
            "condition" => rules.Board.Figures.Any(f => f.Conditions.Contains(pair.Effect.Source.Ref)),
            "card" => rules.Board.Zones.Any(z => z.Cards.Any(c => c.DefId == pair.Effect.Source.Ref))
                || pair.Effect.Source.RoundGrant || pair.Effect.Source.ActivationGrant || pair.Effect.Source.CommandThisRound,
            "scenario" => pair.Effect.Source.Ref == rules.Room.ScenarioId,
            "mission" => pair.Effect.Source.Ref == (rules.Board.Story?.MissionId ?? rules.Room.MissionId),
            _ => true
        }));

    // 只读查询共用正式响应的来源、条件、费用和首步候选，不执行待选。
    internal static IEnumerable<(ActiveEffect Source, EffectExecution Execution)> RouteResponses(
        RuleBatchContext rules, string timing, EffectWindow window, HashSet<string>? seen = null)
    {
        var trigger = new RuleTrigger(timing, "route", JsonSerializer.SerializeToElement(window, Database.Json), rules.Seat);
        foreach (var source in Discover(rules, trigger).DistinctBy(s => s.Id))
        {
            var def = source.Definition;
            if (source.Hidden || !PublicRouteRule(def) || seen?.Contains(source.Id) == true
                || Prepare(rules, new(source.Id, trigger), source: source) is not { } state)
                continue;
            var execution = new EffectExecution(rules, state);
            if (execution.CanPayPreviewCosts() && execution.CanStart() && execution.HasRouteTargets())
                yield return (source, execution);
        }
    }

    internal static void RouteEvents(RuleBatchContext rules, EffectWindow window, string timing, Cell[] changed,
        HashSet<string> seen, List<RouteEvent> events)
    {
        if (changed.Length == 0)
            return;
        foreach (var (source, execution) in RouteResponses(rules, timing, window, seen))
        {
            var def = source.Definition;
            var at = execution.RouteCell(def.Conditions, changed) ?? changed[0];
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
                if (timing == RuleTiming.FigureBeforeDisplacement && op.Type == "forEachTarget"
                    && selector == "movement.overlappingFigures"
                    && args!["operations"].Deserialize<EffectOp[]>(Database.Json) is [{ Type: "damage", Arguments: { } damage }]
                    && !damage.ContainsKey("target") && damage["amount"].ValueKind == JsonValueKind.Number
                    && damage["amount"].TryGetInt32(out var perFigure))
                {
                    foreach (var hit in execution.DisplacedTargets(spec.Deserialize<TargetSpec>(Database.Json)!))
                    {
                        var cell = MovementFootprint.Of(hit).Cells().First(changed.Contains);
                        events.Add(new(cell, "damage", source.FigureId, label, optional ? null : perFigure, optional, hit.Id));
                    }
                }
                else if (mover && op.Type == "damage")
                {
                    var amount = args!.GetValueOrDefault("amount");
                    int? value = !optional && amount.ValueKind == JsonValueKind.Number && amount.TryGetInt32(out var n)
                        ? n : null;
                    events.Add(new(at, "damage", source.FigureId, label, value, value is null, window.FigureId));
                }
                else if (mover && op.Type == "setActivationActionAvailability" && !optional)
                {
                    if (rules.Board.Activation?.FigureId == window.FigureId && EffectExecution.SetAvailability(rules.Board,
                        args!["actions"].Deserialize<string[]>(Database.Json)!, args["available"].GetBoolean()))
                        events.Add(new(at, StopsMovement(rules.Room.Package, op) ? "stop" : "reaction",
                            source.FigureId, label) { Applied = true });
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
        "hasTargets" => condition.Target is { ObjectKind: "figure" or "hero" or "space" or "token",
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

internal sealed partial class EffectExecution
{
    // CanStart 不会展开遍历。与正式 ForEach 一样，空集不执行内层动作。
    internal bool HasRouteTargets() => state.Steps is not [{ Operation.Type: "forEachTarget" }]
        || TargetSpecFor("target") is { } spec && Candidates(spec, limit: true, targetable: true).Length > 0;

    // 和 forEachTarget 共用范围、阵营和目标资格，不能把同格友方也报成受伤。
    internal IEnumerable<FigureView> DisplacedTargets(TargetSpec spec) =>
        Candidates(spec, limit: true, targetable: true).Select(t => t.Figure).OfType<FigureView>();

    // 用实际条件筛选命中的新进格。宽底座平移和转向时，左上角可能还在原底座里。
    internal Cell? RouteCell(ConditionExpr? condition, Cell[] changed)
    {
        if (changed.Length < 2 || condition is null)
            return null;
        if (condition.Type is "all" or "any")
        {
            foreach (var child in (condition.All ?? condition.Any)!)
                if (RouteCell(child, changed) is { } matched)
                    return matched;
        }
        if (condition is { Type: "hasTargets", Target: { ObjectKind: "space" or "token" } spec })
            foreach (var candidate in Candidates(spec, limit: false))
                if (changed.Contains(candidate.Point.Cell))
                    return candidate.Point.Cell;
        return null;
    }
}

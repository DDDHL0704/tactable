using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed record DeploymentCost(int Base, long Delta, string[] Cards)
{
    public long Total => Math.Max(0, Base + Delta);

    public static void Enqueue(RuleBatchContext rules, GroupView group, string figureId, string kind, int baseCost,
        bool optionalDeployment = false) =>
        EffectRuntime.Enqueue(rules, RuleTiming.DeployCost, Key(group, kind), new(Seat: group.Owner, FigureId: figureId,
            Values: EffectRuntime.Fields(("deploy.figure", figureId), ("deploy.groupId", group.Id),
                ("deploy.unitDefId", group.UnitDefId), ("deploy.seat", group.Owner),
                ("deploy.costKind", kind), ("deploy.baseCost", baseCost), ("deploy.optional", optionalDeployment))));

    public static DeploymentCost Resolve(BoardState board, RuleBatchContext? rules, GroupView group, string figureId,
        string kind, int baseCost)
    {
        var outputs = rules is null ? [] : EffectRuntime.TakeOutputs(rules, Key(group, kind))
            .Where(output => output.Type == "modifyCost"
                && EffectRuntime.Text(output.Arguments["targetId"]) == figureId
                && EffectRuntime.Text(output.Arguments["costKind"]) == kind).ToArray();
        var delta = board.Effects.CostModifiers.Where(item => item.Matches(group, kind))
            .Sum(item => (long)item.Delta) + outputs.Sum(output => (long)output.Arguments["delta"].GetInt32());
        var cards = outputs.Select(output => EffectRuntime.Text(output.Arguments.GetValueOrDefault("sourceCardId")))
            .OfType<string>().Distinct().ToArray();
        return new(baseCost, delta, cards);
    }

    private static string Key(GroupView group, string kind) => $"{kind}:{group.Id}";
}

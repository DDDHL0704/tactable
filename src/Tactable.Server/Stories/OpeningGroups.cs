using Tactable.Server.Content;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    internal const string OpenGroupsKind = "story.openGroups";

    internal const string OpeningMarkers = "story.openingMarkers";

    private bool ScriptSelectsGroups() => (room.Package.Effects ?? []).Any(effect => effect.Source.Kind == "scenario"
            && effect.Source.Ref == room.ScenarioId
            && effect.Operations.Any(op => op.Type == "selectOpenDeploymentGroups"));

    private static int OpeningTotal(UnitDef unit, Dictionary<string, int> shared) =>
        shared.GetValueOrDefault(unit.Id, unit.DeploymentCopies ?? 1);

    internal static void RestoreOpeningTotals(RuleBatch? batch, PackageDef package, string scenarioId)
    {
        if (batch?.Choice is not { OpenGroups: { } menu } choice || menu.Candidates.All(item => item.Total > 0))
            return;

        // 旧档已确定候选和剩余数。只按开房时的包补总数，不重算选择资格。
        var shared = package.Scenarios.Single(item => item.Id == scenarioId).Script?.Setup?.SharedOpenSlotLimits ?? [];
        var units = package.Units.ToDictionary(unit => unit.Id);
        var candidates = menu.Candidates.Select(item => item.Total > 0 ? item
            : item with { Total = OpeningTotal(units[item.UnitDefId], shared) }).ToArray();
        batch.Choice = choice with { OpenGroups = menu with { Candidates = candidates } };
    }

    internal void OfferOpeningGroups(RuleBatchContext rules)
    {
        if (ScriptSelectsGroups())
        {
            BeginBeforeHeroes(rules);
            return;
        }
        var setup = script.Setup!;
        var shared = setup.SharedOpenSlotLimits ?? [];
        var limits = room.Package.Units.Where(unit => unit.Side == "p1" && unit.HasDeploymentCard != false && unit.OpenGroupEligible != false
                && (!unit.Unique || state.UnearnedUniqueUnits?.Contains(unit.Id) != true))
            .ToDictionary(unit => unit.Id, unit => OpeningTotal(unit, shared));
        var remaining = RemainingOpeningDeploymentCopies(limits);
        var exhausted = new List<UnitDef>();
        var units = AvailableOpeningDeploymentUnits([.. limits.Keys], remaining, exhausted: exhausted);
        var candidates = units.Select(unit => new OpenGroupCandidate(unit.Id, unit.Cost,
            unit.Unique ? 1 : remaining[unit.Id], shared.ContainsKey(unit.Id), limits[unit.Id])).ToArray();
        // 同名的不同版本只能选其一。共享名额中的所有牌合占一格。
        var ordinary = units.Where(unit => !shared.ContainsKey(unit.Id)).ToArray();
        var names = ordinary.Where(unit => unit.Unique).Select(unit => unit.Name).ToHashSet();
        var capacity = ordinary.Where(unit => !unit.Unique).Sum(unit => remaining[unit.Id]) + names.Count;
        if (units.Any(unit => shared.ContainsKey(unit.Id) && (!unit.Unique || !names.Contains(unit.Name))))
            capacity++;
        var count = Math.Min(setup.OpenGroupCount!.Value, capacity);
        if (count == 0)
        {
            BeginBeforeHeroes(rules);
            return;
        }
        rules.Ask("p1", OpenGroupsKind, $"有{count}个名额，选哪些开放组？", [new("confirm", "确认开放组")],
            OpenGroupsKind, hideOptionCount: true, openGroups: new(count, candidates)
            {
                Unavailable = exhausted.Select(unit => new UnavailableOpenGroup(unit.Id, unit.Cost, limits[unit.Id],
                    $"本关初始组和预备组已用完 {limits[unit.Id]} 张")).ToArray()
            });
    }

    internal void SelectOpeningGroups(OpenGroupSelection menu, string[] ids)
    {
        var candidates = menu.Candidates.ToDictionary(item => item.UnitDefId);
        foreach (var (id, count) in ids.CountBy(id => id))
        {
            if (!candidates.TryGetValue(id, out var candidate))
                throw new OperationError("有部署组不在本关可选名单中");
            if (count > candidate.Remaining)
                throw new OperationError("同一部署组超过剩余份数");
        }
        var shared = ids.Count(id => candidates[id].Shared);
        if (ids.Length - shared + Math.Min(1, shared) != menu.Count)
            throw new OperationError($"请选择恰好占用 {menu.Count} 个名额的开放组");
        var units = ids.Select(id => room.Package.Units.Single(unit => unit.Id == id)).ToArray();
        if (units.Where(unit => unit.Unique).CountBy(unit => unit.Name).Any(pair => pair.Value > 1))
            throw new OperationError("同名的独有单位不能重复选择");
        foreach (var unit in units)
            AddOpenDeploymentGroup(unit, 0, null);
    }

    internal void BeginBeforeHeroes(RuleBatchContext rules)
    {
        // 单独选组、预留波次的开场效果也要在特殊设置前完成。
        if (!rules.StartOpeningReservations())
            BeginOpeningMarkers(rules);
    }

    internal void BeginOpeningMarkers(RuleBatchContext rules)
    {
        if (script.Setup?.BeforeHeroPlacementEventId is { } id)
            RunEvent(script.Events.Single(item => item.Id == id), offerChoice: true);
        if (!rules.IsPaused)
            BeginOpeningSetup(rules);
    }
}

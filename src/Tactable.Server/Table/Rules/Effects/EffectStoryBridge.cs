using Tactable.Server.Content;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    internal StoryLog ReserveDeploymentGroup(string reference)
    {
        var group = board.Groups.Find(item => item.Id == reference);
        if (group is null || group.Owner != "p1")
            throw new OperationError("找不到效果使用的指挥官方部署组");
        var unit = room.Package.Units.Single(item => item.Id == group.UnitDefId);
        var figures = board.Figures.Where(figure => figure.GroupId == group.Id).ToArray();
        if (!StatusDeployment.Options(board, room.Package, group, unit, figures).Deploy)
            throw new OperationError("所选部署组当前不能预留");
        state.OpenDeploymentGroups?.Remove(group.Id);
        state.AdditionalOpenDeploymentGroups.Remove(group.Id);
        state.UnrevealedReserveGroups[group.Id] = group.FigureIds;
        return new("deploy.reserve", $"预留部署组 {group.Label}", "p1");
    }

    // 剧本变体和原单位可能共用一张牌。旧包没有牌号时仍按单位扣份。
    private static (string? Card, string? Unit) DeploymentKey(UnitDef unit) =>
        unit.CardId is null ? (null, unit.Id) : (unit.CardId, null);

    internal List<UnitDef> AvailableOpeningDeploymentUnits(string[] unitIds,
        IReadOnlyDictionary<string, int>? remainingCopies = null, bool openGroups = false,
        List<UnitDef>? exhausted = null)
    {
        var assigned = (script.Setup?.Groups ?? []).Select(group => group.UnitDefId)
            .Concat(board.Groups.Where(group => group.Owner == "p1").Select(group => group.UnitDefId)).ToHashSet();
        var excluded = state.IgnoreOpenDeploymentRosterExclusions
            ? [] : script.RosterExclusions?.GetValueOrDefault("p1") ?? [];
        var occupiedUniqueNames = room.Package.Units
            .Where(unit => unit.Unique && (assigned.Contains(unit.Id) || excluded.Contains(unit.Id)))
            .Select(unit => unit.Name).ToHashSet();
        var units = room.Package.Units.ToDictionary(unit => unit.Id);
        var usedCards = assigned.Select(id => DeploymentKey(units[id])).ToHashSet();
        var eligible = unitIds.Select(id => units[id]).Where(unit => !excluded.Contains(unit.Id)
            && (!openGroups || unit.OpenGroupEligible != false && unit.HasDeploymentCard != false)
            && MeetsOpenDeploymentEligibility(unit)).ToList();
        var available = eligible.Where(unit => (remainingCopies is not null && remainingCopies.TryGetValue(unit.Id, out var copies)
                ? copies > 0 : !usedCards.Contains(DeploymentKey(unit)))
            && (!unit.Unique || !occupiedUniqueNames.Contains(unit.Name))).DistinctBy(DeploymentKey).ToList();
        if (exhausted is not null && remainingCopies is not null)
        {
            // 同一部署牌可能有多个剧本变体。有可选版本时不再显示灰项。
            var selectable = available.Select(DeploymentKey).ToHashSet();
            var setupCards = (script.Setup?.Groups ?? []).Where(group => group.Seat == "p1")
                .Select(group => DeploymentKey(units[group.UnitDefId])).ToHashSet();
            exhausted.AddRange(eligible.Where(unit => remainingCopies[unit.Id] == 0
                && setupCards.Contains(DeploymentKey(unit)) && !selectable.Contains(DeploymentKey(unit)))
                .DistinctBy(DeploymentKey));
        }
        return available;
    }

    internal Dictionary<string, int> RemainingOpeningDeploymentCopies(Dictionary<string, int> limits) =>
        RemainingOpeningDeploymentCopies(board, script.Setup, room.Package, limits);

    internal static Dictionary<string, int> RemainingOpeningDeploymentCopies(BoardState board,
        StorySetup? setup, PackageDef package, Dictionary<string, int> limits)
    {
        if (limits.Count == 0)
            return [];
        var existingGroups = board.Groups.Where(group => group.Owner == "p1").ToArray();
        var units = package.Units.ToDictionary(unit => unit.Id);
        var existingIds = existingGroups.Select(group => group.Id).ToHashSet();
        // 已建立的剧本组与只在布置中预留的组各占一份。
        var assigned = (setup?.Groups ?? [])
            .Where(group => group.Seat == "p1" && !existingIds.Contains(board.Story!.Groups.GetValueOrDefault(group.Ref) ?? ""))
            .Select(group => group.UnitDefId)
            .Concat(existingGroups.Select(group => group.UnitDefId)).CountBy(id => DeploymentKey(units[id])).ToDictionary();
        return limits.ToDictionary(pair => pair.Key,
            pair => Math.Max(0, pair.Value - assigned.GetValueOrDefault(DeploymentKey(units[pair.Key]))));
    }

    internal StoryLog[] ReserveDeploymentGroups(string id, IReadOnlyList<UnitDef> units, bool noReinforce, bool noRedeploy)
    {
        if (state.DeploymentReservations.ContainsKey(id))
            throw new OperationError("该任务的部署预留已存在");
        var groups = units.Select(unit => BoardActions.AddGroup(board, unit, "p1",
            ContentName.Display(unit.Name, unit.NameZh))).ToArray();
        state.DeploymentReservations.Add(id, groups.Select(group => group.Id).ToArray());
        foreach (var group in groups)
        {
            state.UnrevealedReserveGroups.Add(group.Id, group.FigureIds);
            if (noReinforce)
                state.NoReinforceGroups.Add(group.Id);
            if (noRedeploy)
                state.NoRedeployGroups.Add(group.Id);
        }
        return groups.Select(group => new StoryLog("deploy.reserve", $"预留部署组 {group.Label}", "p1")).ToArray();
    }

    internal void RevealOpenDeploymentGroups()
    {
        state.OpenDeploymentGroupsPublic = true;
        // 开放组和剧情预备组共用隐藏名单，只揭示已经进入部署手牌的实例。
        foreach (var id in state.OpenDeploymentGroups ?? [])
            state.UnrevealedReserveGroups.Remove(id);
        foreach (var id in state.AdditionalOpenDeploymentGroups)
            state.UnrevealedReserveGroups.Remove(id);
    }

    internal StoryLog[] RegisterOpenDeploymentGroups(IReadOnlyList<UnitDef> units)
    {
        if (state.OpenDeploymentGroups is not null)
            throw new OperationError("该任务的自选部署组已选定");
        var groups = units.Select(unit => BoardActions.AddGroup(board, unit, "p1",
            ContentName.Display(unit.Name, unit.NameZh))).ToArray();
        state.OpenDeploymentGroups = groups.Select(group => group.Id).ToHashSet();
        if (!state.OpenDeploymentGroupsPublic)
            foreach (var group in groups)
                state.UnrevealedReserveGroups.Add(group.Id, group.FigureIds);
        return groups.Select(group => new StoryLog("deploy.selectOpen", $"选定自选部署组 {group.Label}", "p1")).ToArray();
    }

    internal UnitDef[] AvailableAdditionalOpenDeploymentUnits(string[] unitIds, int maxCopies)
    {
        var configured = (script.Setup?.Groups ?? []).Where(group => !state.Groups.ContainsKey(group.Ref))
            .Select(group => group.UnitDefId);
        var existing = board.Groups.Where(group => group.Owner == "p1").Select(group => group.UnitDefId)
            .Concat(configured).CountBy(id => id).ToDictionary();
        var excluded = state.IgnoreOpenDeploymentRosterExclusions
            ? [] : script.RosterExclusions?.GetValueOrDefault("p1") ?? [];
        var unavailableUnique = room.Package.Units.Where(unit => unit.Unique && existing.ContainsKey(unit.Id))
            .Select(unit => unit.Name).Concat(board.DefeatedUniqueUnits).ToHashSet();
        var units = room.Package.Units.ToDictionary(unit => unit.Id);
        return unitIds.Select(id => units[id]).Where(unit => !excluded.Contains(unit.Id)
            && MeetsOpenDeploymentEligibility(unit)
            && existing.GetValueOrDefault(unit.Id) < maxCopies
            && (!unit.Unique || !unavailableUnique.Contains(unit.Name))).ToArray();
    }

    private bool MeetsOpenDeploymentEligibility(UnitDef unit) =>
        (unit.Mode is null || unit.Mode == room.Mode) && !ExcludedByOpenDeploymentRules(unit, script, state);

    internal static bool ExcludedByOpenDeploymentRules(UnitDef unit, MissionScript script, StoryState state) =>
        state.SetAsideAllies.Values.Any(ally => ally.UnitDefId == unit.Id)
        || unit.Faction is { } faction && script.OpenDeploymentExcludedFactions?.Contains(faction) == true
            && !state.OpenDeploymentIgnoredFactions.Contains(faction)
        || script.OpenDeploymentExcludedTags?.Any(tag => !state.OpenDeploymentIgnoredTags.Contains(tag)
            && unit.Tags?.Contains(tag) == true) == true;

    internal StoryLog AddOpenDeploymentGroup(UnitDef unit, int firstDeployDiscount, string[]? sharedUnitDefIds)
    {
        var group = BoardActions.AddGroup(board, unit, "p1", ContentName.Display(unit.Name, unit.NameZh));
        if (!state.OpenDeploymentGroupsPublic)
            state.UnrevealedReserveGroups.Add(group.Id, group.FigureIds);
        state.AdditionalOpenDeploymentGroups.Add(group.Id);
        if (firstDeployDiscount > 0)
            board.Effects.CostModifiers.Add(new(group.Id, "deploy", -firstDeployDiscount, "task", "task", UntilDeployed: true)
            {
                SharedUnitDefIds = sharedUnitDefIds
            });
        return new("deploy.addOpenGroup", $"将 {group.Label} 加入开放部署组", "p1");
    }

    internal StoryLog? DeployFromEffect(string reference, string? regionId,
        Func<FigureView, MovementFootprint[], MovementFootprint?> choose)
    {
        if (script.Setup?.Groups.Any(group => group.Ref == reference) == true)
            return Deploy(reference, regionId, choose: choose);

        var group = board.Groups.Find(item => item.Id == reference);
        if (group is null || group.Owner != "p1")
            throw new OperationError("找不到效果使用的指挥官方部署组");
        var unit = room.Package.Units.Single(item => item.Id == group.UnitDefId);
        var figures = board.Figures.Where(figure => figure.GroupId == group.Id).ToArray();
        var reserved = state.UnrevealedReserveGroups.ContainsKey(group.Id);
        if (!reserved && !StatusDeployment.Options(board, room.Package, group, unit, figures).Deploy)
            throw new OperationError("所选部署组当前不能从预备部署区部署");
        if (reserved && figures.Any(figure => figure.X is not null || figure.Y is not null
                || figure.Defeated || state.EvacuatedFigures.Contains(figure.Id)))
            throw new OperationError("所选预留部署组当前不能部署");

        var region = Regions.FirstOrDefault(item => item.Id == regionId)
            ?? throw new OperationError("当前地图找不到效果指定的部署区");
        return PlaceGroup(group, region.Cells, PublicDestination(region), choose);
    }
}

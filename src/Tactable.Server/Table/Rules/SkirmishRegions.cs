using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

// 遭遇战任务的命名区域。结构沿用剧本区域，只用编号、名字和格子。
internal static class SkirmishRegions
{
    internal const string OwnZone = "zone.self";
    internal const string OpponentZone = "zone.opponent";

    // 双方部署区也按区域处理，相对当前结算的一方命名，换边开局后仍指实际归属。
    internal static IEnumerable<StoryRegion> For(RoomState room, BoardState board, string seat)
    {
        if (SkirmishControl.Scenario(room, board) is not { } scenario)
            yield break;
        foreach (var region in scenario.Regions ?? [])
            yield return region;
        foreach (var (id, owner) in new[] { (OwnZone, seat), (OpponentZone, EffectRuntime.Opponent(seat)) })
            if (SkirmishControl.Zones(scenario, board, owner).ToArray() is { Length: > 0 } zones)
                yield return new(id, zones[0].Name, null, zones.SelectMany(zone => zone.Cells).ToArray(), null);
    }

    // 编号和板块、内建部署区重名会让任务指错地方。
    internal static bool Valid(ScenarioDef scenario, MapDef map) => scenario.Regions is not { } regions
        || scenario.Script is null && regions.Length > 0
            && regions.Select(region => region?.Id).Distinct().Count() == regions.Length
            && regions.All(region => region is { Cells.Length: > 0 }
                && !string.IsNullOrWhiteSpace(region.Id) && !string.IsNullOrWhiteSpace(region.Name)
                && !region.Id.StartsWith("zone.", StringComparison.Ordinal)
                && map.TileCells?.ContainsKey(region.Id) != true
                && region.Cells.All(cell => cell is [var x, var y] && PackageValidation.IsPlayableCell(map, x, y))
                && region.Cells.DistinctBy(cell => (cell[0], cell[1])).Count() == region.Cells.Length
                && region == new StoryRegion(region.Id, region.Name, region.NameZh, region.Cells, null));
}

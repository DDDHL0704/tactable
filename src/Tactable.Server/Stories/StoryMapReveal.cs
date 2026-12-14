using Tactable.Geometry;
using Tactable.Server.Content;

namespace Tactable.Server.Stories;

internal static class StoryMapReveal
{
    public static bool IsVisible(StoryRegion region, StoryState? story) =>
        !region.Hidden || story?.RevealedRegions.Contains(region.Id) == true;

    public static StoryDoor[] VisibleDoors(StoryMapStage stage, StoryState story)
    {
        var hidden = HiddenEdges(stage, story.RevealedRegions);
        return (stage.Doors ?? []).Where(door => !door.EdgeIds.Any(hidden.Contains)).ToArray();
    }

    public static MapDef[] PublicMaps(PackageDef package)
    {
        var initial = package.Scenarios.Where(scenario => scenario.Script?.Regions?.Any(region => region.Hidden) == true)
            .ToLookup(scenario => scenario.MapId);
        return package.Maps.Select(map =>
        {
            if (!initial.Contains(map.Id))
                return map;
            var scripts = initial[map.Id].Select(scenario => scenario.Script!).ToArray();
            return Apply(new(StoryMapStage.Initial, map, scripts.SelectMany(script => script.Regions ?? []).ToArray(),
                scripts.SelectMany(script => script.Doors ?? []).ToArray()), new HashSet<string>());
        }).ToArray();
    }

    public static HashSet<string> HiddenEdges(StoryMapStage stage, IReadOnlySet<string> revealed) =>
        HiddenEdges(stage, HiddenCells(HiddenRegions(stage, revealed)));

    public static MapDef Apply(StoryMapStage stage, IReadOnlySet<string> revealed)
    {
        var regions = HiddenRegions(stage, revealed);
        var map = stage.Map;
        if (regions.Length == 0)
            return map with { Edges = [.. map.Edges] };

        var cells = HiddenCells(regions);
        var edges = HiddenEdges(stage, cells);
        var images = regions.SelectMany(region => region.MapImageIndices ?? []).ToHashSet();
        var terrain = map.Terrain.Select(row => row.ToCharArray()).ToArray();
        foreach (var cell in cells)
            terrain[cell.Y][cell.X] = '_';
        return map with
        {
            Terrain = terrain.Select(row => new string(row)).ToArray(),
            Edges = map.Edges.Where(edge => !edges.Contains(edge.Id)).ToArray(),
            Images = map.Images.Where((_, index) => !images.Contains(index)).ToArray(),
            TerrainOverrides = map.TerrainOverrides?.Select(rule => rule with
                {
                    Cells = rule.Cells.Where(cell => !cells.Contains(new(cell[0], cell[1]))).ToArray()
                }).Where(rule => rule.Cells.Length > 0).ToArray()
        };
    }

    internal static HashSet<Cell> HiddenCells(IEnumerable<StoryRegion> regions) =>
        regions.SelectMany(region => region.Cells).Select(cell => new Cell(cell[0], cell[1])).ToHashSet();

    private static StoryRegion[] HiddenRegions(StoryMapStage stage, IReadOnlySet<string> revealed) =>
        (stage.Regions ?? []).Where(region => region.Hidden && !revealed.Contains(region.Id)).ToArray();

    private static HashSet<string> HiddenEdges(StoryMapStage stage, HashSet<Cell> cells)
    {
        HashSet<string> edges = [];
        foreach (var cell in cells)
        {
            edges.Add($"v:{cell.X},{cell.Y}");
            edges.Add($"v:{cell.X + 1},{cell.Y}");
            edges.Add($"h:{cell.X},{cell.Y}");
            edges.Add($"h:{cell.X},{cell.Y + 1}");
        }

        // 多格门的边同时出现，避免能从另一格提前互动。
        foreach (var door in stage.Doors ?? [])
            if (door.EdgeIds.Any(edges.Contains))
                edges.UnionWith(door.EdgeIds);
        return edges;
    }
}

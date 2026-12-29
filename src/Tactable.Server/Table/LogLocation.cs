using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Stories;

namespace Tactable.Server.Table;

internal static class LogLocation
{
    public static string Route(Cell from, Cell to) =>
        $" 从第 {from.Y + 1} 行第 {from.X + 1} 列到第 {to.Y + 1} 行第 {to.X + 1} 列";

    // 只用落位当时公开的区域。待选的格子和结构化路径仍保留精确坐标。
    public static string To(RoomState room, BoardState board, int x, int y, string prefix = "到") =>
        To(room, board, [new(x, y)], prefix);

    public static string To(RoomState room, BoardState board, IEnumerable<Cell> cells, string prefix = "到")
    {
        var regions = StoryDeploymentCells.CurrentStage(room, board)?.Regions;
        if (regions is null)
            return "";
        var visible = regions.Where(region => !region.PrivateLocation && StoryMapReveal.IsVisible(region, board.Story))
            .OrderBy(region => region.Cells.Length).ToArray();
        var names = cells.Select(cell => visible.FirstOrDefault(region =>
                region.Cells.Any(pair => pair[0] == cell.X && pair[1] == cell.Y)))
            .OfType<StoryRegion>().Select(region => ContentName.Display(region.Name, region.NameZh))
            .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct().ToArray();
        return names.Length == 0 ? "" : prefix + string.Join("、", names);
    }
}

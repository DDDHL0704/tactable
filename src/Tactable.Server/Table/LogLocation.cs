using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Stories;

namespace Tactable.Server.Table;

internal static class LogLocation
{
    public static string Route(Cell from, Cell to) =>
        $"从第 {from.Y + 1} 行第 {from.X + 1} 列到第 {to.Y + 1} 行第 {to.X + 1} 列";

    public static string Cells(IEnumerable<Cell> cells) =>
        string.Join("、", cells.Select(cell => CellLabel.For(cell.X, cell.Y)));

    public static string DeploymentSummary(string label, int count, string? point = null) =>
        $"部署 {label} ×{count}" + (point is null ? "" : $"，从{point}进场");

    public static string PointName(StoryRegion point)
    {
        if (!string.IsNullOrWhiteSpace(point.NameZh))
            return point.NameZh.Trim();
        var name = string.IsNullOrWhiteSpace(point.Name) ? point.Id : point.Name;
        return name.ToLowerInvariant() switch
        {
            "red" or "红" => "红色部署点",
            "green" or "绿" => "绿色部署点",
            "blue" or "蓝" => "蓝色部署点",
            "yellow" or "黄" => "黄色部署点",
            _ => name
        };
    }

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

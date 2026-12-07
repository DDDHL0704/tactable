using Tactable.Geometry;

namespace Tactable.Geometry.Tests;

internal static class AsciiBoard
{
    // Matching letters form one figure. A and F are friendly, B and E hostile.
    // Edge annotations use the same IDs, kinds and door state as content packs.
    public static BoardGeometry Parse(string layout, MapEdge[]? edges = null, GeometrySettings? settings = null,
        int? width = null, int? height = null)
    {
        var rows = layout.Trim().Split('\n', StringSplitOptions.TrimEntries);
        var figures = new Dictionary<char, List<Cell>>();
        var terrain = new string[rows.Length];

        for (var y = 0; y < rows.Length; y++)
        {
            var row = rows[y].ToCharArray();
            for (var x = 0; x < row.Length; x++)
            {
                var label = row[x];
                if (!char.IsAsciiLetterUpper(label))
                {
                    continue;
                }

                if (!figures.TryGetValue(label, out var cells))
                {
                    cells = [];
                    figures.Add(label, cells);
                }

                cells.Add(new(x, y));
                row[x] = '.';
            }

            terrain[y] = new(row);
        }

        return new(
            width ?? rows.Max(row => row.Length), height ?? rows.Length, terrain, edges ?? [],
            figures.Select(pair => new Figure(pair.Key.ToString(), pair.Key is 'A' or 'F' ? "p1" : "p2", pair.Value)),
            settings);
    }

    public static MeasureTarget A => MeasureTarget.ForFigure("A");
    public static MeasureTarget B => MeasureTarget.ForFigure("B");
    public static MeasureTarget At(int x, int y) => MeasureTarget.At(new(x, y));
}

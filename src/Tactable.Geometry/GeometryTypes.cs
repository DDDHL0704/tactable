namespace Tactable.Geometry;

public readonly record struct Cell(int X, int Y);

public record MapEdge(string Id, string Kind, bool Open = false);

public record Figure(string Id, string Owner, IReadOnlyList<Cell> Cells);

public record GeometrySettings(
    string Diagonal = "oneRoute",
    bool BlockLosCorners = true,
    bool AllowLosGrazing = true);

public record ReachCell(int X, int Y, int Cost, bool CanEnd);

public record MeasureResult(int? Distance, bool Adjacent, bool Los, int[][]? LosLines);

public readonly record struct MeasureTarget
{
    private MeasureTarget(string? figureId, Cell cell)
    {
        FigureId = figureId;
        Cell = cell;
    }

    public string? FigureId { get; }
    public Cell Cell { get; }

    public static MeasureTarget ForFigure(string figureId) => new(figureId, default);
    public static MeasureTarget At(Cell cell) => new(null, cell);
}

namespace Tactable.Geometry;

public readonly record struct Cell(int X, int Y);

public record MapEdge(string Id, string Kind, bool Open = false);

public record Figure(string Id, string Owner, IReadOnlyList<Cell> Cells)
{
    public bool Incapacitated { get; init; }
    public bool Mobile { get; init; }
    public bool Companion { get; init; }
    public bool Massive { get; init; }
}

public record GeometrySettings(
    string Diagonal = "oneRoute",
    bool BlockLosCorners = true,
    bool AllowLosGrazing = true);

public record ReachCell(int X, int Y, int Cost, bool CanEnd);

public record MeasureResult(int? Distance, bool Adjacent, bool Los, int[][]? LosLines);

public readonly record struct MeasureTarget
{
    private MeasureTarget(string? figureId, Cell cell, bool designatedCell = false, bool mobileObject = false, bool allowSight = false)
    {
        FigureId = figureId;
        Cell = cell;
        HasDesignatedCell = designatedCell;
        IsMobileObject = mobileObject;
        AllowObjectSight = allowSight;
    }

    public string? FigureId { get; }
    public Cell Cell { get; }
    internal bool HasDesignatedCell { get; }
    internal bool IsObject { get; private init; }
    internal string? ObjectId { get; private init; }
    internal bool IsMobileObject { get; }
    internal bool AllowObjectSight { get; }

    public static MeasureTarget ForFigure(string figureId) => new(figureId, default);
    public static MeasureTarget ForFigureCell(string figureId, Cell cell) => new(figureId, cell, designatedCell: true);
    public static MeasureTarget At(Cell cell) => new(null, cell);
    public static MeasureTarget ForObject(Cell cell, string? objectId = null) =>
        new(null, cell) { IsObject = true, ObjectId = objectId };
    public static MeasureTarget ForMobileObject(Cell cell, bool allowSight = false, string? objectId = null) =>
        new(null, cell, mobileObject: true, allowSight: allowSight) { IsObject = true, ObjectId = objectId };
}

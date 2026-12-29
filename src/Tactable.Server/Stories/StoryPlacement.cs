using System.Text.Json.Serialization;
using Tactable.Geometry;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Stories;

public sealed record StoryPlacementDef(string Seat)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RegionId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool StrictRegion { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ActiveDeployment { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryPlacementOrigin? Origin { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Within { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MinDistance { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Nearest { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AllowOccupied { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IgnoreTerrain { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? PushSpaces { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? VisibleFromSeat { get; init; }
}

public sealed record StoryPlacementOrigin(string Kind)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Ref { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[]? Cell { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[][]? Cells { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? RegionIds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NearestToOpenedDoor { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PerGroup { get; init; }
}

internal static class StoryPlacement
{
    internal static MovementFootprint[] NearestDeploymentCells(RoomState room, BoardState board, FigureView figure, Cell[] origins,
        MovementFootprint[] selected, int remaining, Cell? otherOrigin = null, TokenView? replacingToken = null, bool rotate = true)
    {
        var geometry = TableGeometry.For(board, room.Package, figure);
        var distances = geometry.CellsByDistance(origins).ToDictionary(item => item.Cell, item => item.Distance);
        // 分点部署时，即使两侧不连通，组内后续棋子也能从另一个部署点入场。
        var other = remaining > 0 && otherOrigin is { } point
            ? geometry.CellsByDistance([point]).Select(item => item.Cell).ToHashSet() : null;
        var candidates = Fits(room, board, new(figure.Owner), null, [], figure, replacingToken, deploy: true, rotate: rotate)
            .Where(fit => !selected.Any(fit.Overlaps))
            .Select(cell => (Cell: cell, Distance: cell.Cells()
                .Min(point => distances.GetValueOrDefault(point, int.MaxValue))))
            .Where(item => item.Distance < int.MaxValue || other?.Overlaps(item.Cell.Cells()) == true)
            .OrderBy(item => item.Distance).ToArray();
        var spaces = candidates.Select(item => item.Cell).ToArray();
        foreach (var range in candidates.TakeWhile(item => item.Distance < int.MaxValue).GroupBy(item => item.Distance))
        {
            var viable = range.Where(item => BoardActions.CanFitRemaining(spaces, item.Cell, remaining))
                .Select(item => item.Cell).ToArray();
            if (viable.Length > 0)
                return viable;
        }
        return [];
    }

    public static Cell[] Candidates(RoomState room, BoardState board, StoryPlacementDef placement,
        HashSet<Cell>? area, Cell[] origins, FigureView? figure, TokenView? movingToken = null,
        bool deploy = false, bool measureFootprint = false, HashSet<Cell>? excluded = null,
        string? movementSeat = null, int furtherPushSteps = 0) =>
        Fits(room, board, placement, area, origins, figure, movingToken, deploy, measureFootprint, excluded,
            movementSeat, furtherPushSteps, rotate: false).Select(fit => fit.Cell).ToArray();

    internal static MovementFootprint[] Fits(RoomState room, BoardState board, StoryPlacementDef placement,
        HashSet<Cell>? area, Cell[] origins, FigureView? figure, TokenView? movingToken = null,
        bool deploy = false, bool measureFootprint = true, HashSet<Cell>? excluded = null,
        string? movementSeat = null, int furtherPushSteps = 0, bool rotate = true)
    {
        var map = board.Map;
        var reserved = deploy && figure is not null ? OpeningHeroPlacement.ReservedCells(room, board) : null;
        var occupied = figure is null && placement.AllowOccupied
            ? []
            : board.Figures.Where(other => other.Id != figure?.Id && StatusDeployment.IsOnMap(other))
                .SelectMany(other => Footprint(other, new(other.X!.Value, other.Y!.Value))).ToHashSet();
        // 用标记表示的单位也只能穿过中立单位，不能停在其上。普通物件仍可共格。
        var movingUnit = movementSeat is not null || movingToken is { DefId: { } id }
            && room.Package.Tokens.Any(def => def.Id == id && def.CountsAsFigure);
        var neutral = figure is null ? null : TableGeometry.NeutralCells(board, room.Package, movingToken?.Id);
        if (figure is null && movingUnit && !placement.AllowOccupied)
            occupied.UnionWith(TableGeometry.GroundCells(board, room.Package, def => def.CountsAsFigure, movingToken?.Id) ?? []);
        var interior = ActionEngine.ForbiddenInterior(room, board, figure);
        var massiveDeployment = deploy && figure is not null && ActionEngine.IsMassive(room, figure);
        var ignoreLandingTerrain = placement.IgnoreTerrain || massiveDeployment;
        var terrain = ignoreLandingTerrain ? map.Terrain
            : TableGeometry.Terrain(board, room.Package, figure, moving: true, ignoredTokenId: movingToken?.Id);
        var ignoreEdge = TableGeometry.TraversalOverride(board, figure, moving: true);
        var geometry = TableGeometry.For(board, room.Package, figure, ignoredTokenId: movingToken?.Id,
            ignoreTerrain: placement.IgnoreTerrain);
        // 忽略地形的标记物仍不能越过墙、关闭的门或地图外格。
        var pushDestinations = placement.PushSpaces is { } spaces && movingToken is not null
            ? placement.IgnoreTerrain
                ? geometry.CellsByDistance([new Cell(movingToken.X, movingToken.Y)])
                    .TakeWhile(item => item.Distance <= spaces).Select(item => item.Cell).ToHashSet()
                : PushDestinations(room, board, terrain, movingToken, spaces, ignoreEdge, movementSeat)
            : null;
        // 巨型底座落位时能跨地形边，不能跨墙和关闭的门。部署点测距仍按原地图。
        var landingGeometry = massiveDeployment && !placement.IgnoreTerrain
            ? TableGeometry.For(board, room.Package, figure, ignoreTerrain: true)
            : geometry;
        var distances = placement.Origin is not null
            ? geometry.CellsByDistance(origins).TakeWhile(item => item.Distance <= (placement.Within ?? int.MaxValue))
                .ToDictionary(item => item.Cell, item => item.Distance)
            : null;
        var observers = board.Figures.Where(other => placement.VisibleFromSeat is not null
                && MissionAffiliation.Seat(room.Package, other) == placement.VisibleFromSeat
                && StatusDeployment.IsOnMap(other) && StoryVisibility.CanSeeGroup(board, other.GroupId, placement.Seat))
            .Select(other => (Target: MeasureTarget.ForFigure(other.Id), Geometry: TableGeometry.For(board, room.Package, other)))
            .ToArray();
        var deploymentArea = deploy && figure is not null
            ? StoryDeploymentCells.AllowedCells(StoryDeploymentCells.CurrentStage(room, board), board, figure)
            : null;
        var candidates = new List<MovementFootprint>();
        var nearestDistance = int.MaxValue;
        // 两个朝向共用同一个最近距离，固定布置和推动只看原朝向。
        FigureView?[] poses = rotate && figure is not null && figure.W != figure.H
            ? [figure, figure with { W = figure.H, H = figure.W }] : [figure];
        foreach (var pose in poses)
        for (var y = 0; y < map.Height; y++)
        for (var x = 0; x < map.Width; x++)
        {
            var cell = new Cell(x, y);
            if (area?.Contains(cell) == false || pushDestinations?.Contains(cell) == false)
                continue;
            var footprint = Footprint(pose, cell).ToHashSet();
            if (reserved?.Overlaps(footprint) == true || excluded?.Overlaps(footprint) == true
                || neutral?.Overlaps(footprint) == true)
                continue;
            if (footprint.Any(point => point.X >= map.Width || point.Y >= map.Height
                    || (ignoreLandingTerrain ? terrain[point.Y][point.X] == '_'
                        : !TableGeometry.IsDeployableTerrain(terrain[point.Y][point.X])) || interior?.Contains(point) == true
                    || deploymentArea?.Contains(point) == false
                    || placement.StrictRegion && area?.Contains(point) == false))
                continue;
            if (occupied.Overlaps(footprint) && (!deploy || pose is null || !BoardActions.CanDeployOver(room, board, pose, cell)))
            {
                // 逐格推中立人物时，可以经过有人格，但不能在这里停，也不能走进余步内没有空格的死路。
                if (furtherPushSteps == 0 || !movingUnit || movingToken is null || cell == new Cell(movingToken.X, movingToken.Y)
                    || !PushDestinations(room, board, terrain, movingToken with { X = x, Y = y }, furtherPushSteps, ignoreEdge, movementSeat)
                        .Any(end => !occupied.Contains(end) && TableGeometry.IsDeployableTerrain(terrain[end.Y][end.X])))
                    continue;
            }
            if (placement.VisibleFromSeat is not null && !observers.Any(observer =>
                    observer.Geometry.Measure(observer.Target, MeasureTarget.At(cell), ignoreTargetCellOccupants: true).Los))
                continue;
            if (!FitsAcrossEdges(landingGeometry, ignoreEdge, footprint))
                continue;
            if (distances is not null)
            {
                // 部署距离取整个底座到起点的最短距离。跨在起点上的棋子距离为零。
                var distance = deploy || measureFootprint
                    ? footprint.Min(point => distances.GetValueOrDefault(point, int.MaxValue))
                    : distances.GetValueOrDefault(cell, int.MaxValue);
                if (distance == int.MaxValue || distance < (placement.MinDistance ?? 0)
                    || placement.Nearest && distance > nearestDistance)
                    continue;
                if (placement.Nearest && distance < nearestDistance)
                {
                    candidates.Clear();
                    nearestDistance = distance;
                }
            }
            candidates.Add(new(cell, pose?.W ?? 1, pose?.H ?? 1));
        }
        return [.. candidates];
    }

    private static HashSet<Cell> PushDestinations(RoomState room, BoardState board, string[] terrain,
        TokenView token, int spaces, Func<string, IReadOnlyList<Cell>, bool>? ignoreEdge, string? movementSeat)
    {
        var map = board.Map;
        var settings = room.Package.Settings?.Geometry;
        var marker = new Figure(token.Id, movementSeat ?? token.Owner ?? "", [new(token.X, token.Y)]);
        // 按点移动要算穿过敌人的费用，按格推动只在落点检查占位。
        Figure[] figures = movementSeat is null ? [] : board.Figures.Where(StatusDeployment.IsOnMap)
            .Select(other => new Figure(other.Id, other.Owner, MovementFootprint.Of(other).Cells())
            { Incapacitated = other.IsIncapacitated }).ToArray();
        var movement = new MovementEngine(map.Width, map.Height, terrain,
            map.Edges.Select(edge => new MapEdge(edge.Id, edge.Kind, edge.Open)), marker, figures,
            new(settings?.Diagonal == "bothRoutes" ? "bothRoutes" : "oneRoute"), ignoreEdge: ignoreEdge,
            hostileCells: movementSeat is null || room.Package.Tokens.Any(def => def.Id == token.DefId && def.HostileFigure)
                ? null : TableGeometry.GroundCells(board, room.Package, def => def.HostileFigure));
        return movement.Reach(spaces, countSpaces: movementSeat is null).Where(item => item.CanEnd).Select(item => item.Cell).ToHashSet();
    }

    private static bool FitsAcrossEdges(BoardGeometry geometry, Func<string, IReadOnlyList<Cell>, bool>? ignoreEdge,
        HashSet<Cell> footprint)
    {
        if (footprint.Count == 1)
            return true;
        var cells = footprint.ToArray();
        foreach (var point in cells)
        {
            var neighbors = geometry.StepNeighbors(point, edge => ignoreEdge?.Invoke(edge, cells) == true).ToHashSet();
            var right = new Cell(point.X + 1, point.Y);
            var down = new Cell(point.X, point.Y + 1);
            if (footprint.Contains(right) && !neighbors.Contains(right) || footprint.Contains(down) && !neighbors.Contains(down))
                return false;
        }
        return true;
    }

    internal static IEnumerable<Cell> Footprint(FigureView? figure, Cell anchor)
    {
        for (var y = 0; y < (figure?.H ?? 1); y++)
        for (var x = 0; x < (figure?.W ?? 1); x++)
            yield return new(anchor.X + x, anchor.Y + y);
    }
}

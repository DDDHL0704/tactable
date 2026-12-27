namespace Tactable.Geometry;

public sealed partial class BoardGeometry
{
    private static readonly Cell[] StepOffsets =
    [
        new(-1, -1), new(0, -1), new(1, -1), new(-1, 0),
        new(1, 0), new(-1, 1), new(0, 1), new(1, 1)
    ];

    private readonly int _width;
    private readonly int _height;
    private readonly string[] _terrain;
    private readonly Dictionary<string, Figure> _figures;
    private readonly ILookup<Cell, Figure> _occupants;
    private readonly Dictionary<Edge, string> _blockingEdges = [];
    private readonly Dictionary<Edge, string> _impassableEdges = [];
    private readonly GeometrySettings _settings;
    private readonly HashSet<Cell>? _sightBlockers;
    private readonly HashSet<Cell>? _distanceBlockers;
    private readonly bool _requireBothRoutes;
    private readonly HashSet<Cell>? _neutralCells;
    private readonly HashSet<Cell>? _lookouts;
    private readonly BoardGeometry? _withoutWalls;

    public BoardGeometry(
        int width,
        int height,
        IReadOnlyList<string> terrain,
        IEnumerable<MapEdge> edges,
        IEnumerable<Figure> figures,
        GeometrySettings? settings = null,
        IEnumerable<Cell>? sightBlockers = null, IEnumerable<Cell>? distanceBlockers = null,
        IEnumerable<Cell>? lookoutCells = null, IEnumerable<Cell>? neutralCells = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        _width = width;
        _height = height;
        _terrain = terrain.ToArray();
        _sightBlockers = sightBlockers?.ToHashSet();
        _distanceBlockers = distanceBlockers?.ToHashSet();
        _settings = settings ?? new();
        _requireBothRoutes = _settings.Diagonal switch
        {
            "oneRoute" => false,
            "bothRoutes" => true,
            _ => throw new ArgumentException("未知的斜走设置。", nameof(settings))
        };

        // 从瞭望格往外看、往外数，或反过来，都当作没有墙。门和阻挡边不是墙，照常挡住。
        _neutralCells = neutralCells?.ToHashSet();
        if (lookoutCells is not null)
        {
            _lookouts = lookoutCells.ToHashSet();
            _withoutWalls = new(width, height, terrain, edges.Where(edge => edge.Kind != "wall"), figures, settings,
                sightBlockers, distanceBlockers, neutralCells: _neutralCells);
        }

        foreach (var edge in edges)
        {
            var coordinates = Edge.Parse(edge.Id);
            switch (edge.Kind)
            {
                case "door" when edge.Open:
                    break;
                case "wall" or "door" or "blocking":
                    _blockingEdges[coordinates] = edge.Id;
                    break;
                case "impassable":
                    _impassableEdges[coordinates] = edge.Id;
                    break;
                default:
                    throw new ArgumentException($"未知的边类型 {edge.Kind}。", nameof(edges));
            }
        }

        _figures = figures.Select(figure => figure with { Cells = figure.Cells.ToArray() })
            .ToDictionary(figure => figure.Id, StringComparer.Ordinal);
        _occupants = _figures.Values
            .SelectMany(figure => figure.Cells.Select(cell => (cell, figure)))
            .ToLookup(item => item.cell, item => item.figure);
    }

    public IReadOnlyList<ReachCell> Reach(string figureId, int mp)
    {
        if (mp < 0 || !_figures.TryGetValue(figureId, out var figure) ||
            figure.Cells.Count != 1 || BlocksStep(figure.Cells[0], moving: true))
        {
            return [];
        }

        var start = figure.Cells[0];
        var reached = new Dictionary<Cell, ReachCell>
        {
            [start] = new(start.X, start.Y, 0, _neutralCells?.Contains(start) != true && !_occupants[start].Any(other => other.Id != figure.Id))
        };
        var queue = new PriorityQueue<Cell, int>();
        queue.Enqueue(start, 0);

        while (queue.TryDequeue(out var cell, out var cost))
        {
            if (cost != reached[cell].Cost)
            {
                continue;
            }

            foreach (var next in Neighbors(cell, moving: true))
            {
                var occupied = _neutralCells?.Contains(next) == true;
                var hostile = false;
                foreach (var other in _occupants[next])
                {
                    if (other.Id != figure.Id)
                    {
                        occupied = true;
                        hostile |= !other.Incapacitated && other.Owner != figure.Owner;
                    }
                }

                var stepCost = 1 + (TerrainAt(next) == '~' ? 1 : 0) + (hostile ? 1 : 0);
                var remaining = mp - cost;
                // A figure may pass through an occupied space only with movement points left.
                if (stepCost > remaining || (occupied && stepCost == remaining))
                {
                    continue;
                }

                var newCost = cost + stepCost;
                if (!reached.TryGetValue(next, out var best) || newCost < best.Cost)
                {
                    reached[next] = new(next.X, next.Y, newCost, !occupied);
                    queue.Enqueue(next, newCost);
                }
            }
        }

        return reached.Values.OrderBy(cell => cell.Y).ThenBy(cell => cell.X).ToArray();
    }

    public int? Distance(MeasureTarget from, MeasureTarget to) =>
        CountSpaces(Resolve(from), Resolve(to), from, to);

    // 瞭望格只改数格和视线。隔着墙的格仍不相邻。
    public bool IsAdjacent(MeasureTarget from, MeasureTarget to) => Adjacent(from, to, NearDistance(from, to));

    // 同伴与同格的其他棋子和物件互相相邻。裸坐标仍表示格子，数格仍为零。
    private bool Adjacent(MeasureTarget from, MeasureTarget to, int? distance) =>
        distance == 1 || distance == 0 && from.FigureId != to.FigureId
        && (SharesCellAsCompanion(from, to) || SharesCellAsCompanion(to, from));

    private bool SharesCellAsCompanion(MeasureTarget from, MeasureTarget to) =>
        from.FigureId is { } id && _figures.TryGetValue(id, out var figure) && figure.Companion
        && (to.FigureId is not null || to.IsObject);

    // 1 格以内就是同格或相邻，所以隔着墙的瞭望格不算。2 格以上按数格。
    public bool IsWithin(MeasureTarget from, MeasureTarget to, int spaces) =>
        spaces == 1 ? NearDistance(from, to) is not null : Distance(from, to) <= spaces;

    // 同格是 0，相邻是 1，再远就没有值。
    private int? NearDistance(MeasureTarget from, MeasureTarget to) =>
        CountSpaces(Resolve(from), Resolve(to), from, to, nearOnly: true);

    public MeasureResult Measure(MeasureTarget from, MeasureTarget to, bool ignoreTargetCellOccupants = false)
    {
        var sources = Resolve(from);
        var targets = Resolve(to);
        var distance = CountSpaces(sources, targets, from, to);
        var lines = FindSightLines(sources, targets, from, to, ignoreTargetCellOccupants);
        return new(distance, _lookouts is null ? Adjacent(from, to, distance) : IsAdjacent(from, to), lines is not null, lines);
    }

    public bool HasSight(MeasureTarget from, MeasureTarget to, Cell? sightOrigin = null, bool ignoreFigures = false,
        bool ignoreTargetCellOccupants = false, IReadOnlySet<string>? ignoredFigureIds = null)
    {
        IReadOnlyList<Cell> sources = sightOrigin is { } origin ? [origin] : Resolve(from);
        return FindSightLines(sources, Resolve(to), from, to, ignoreTargetCellOccupants,
            ignoreFigures, sightOrigin.HasValue, ignoredFigureIds) is not null;
    }

    // 视线由量的一方来画，只要有一种画法不经过这些格就算绕开了，返回空集。两端所在的格不算经过。
    public IReadOnlySet<Cell> CellsUnderSight(MeasureTarget from, MeasureTarget to, IReadOnlyCollection<Cell> cells,
        Cell? sightOrigin = null, bool ignoreFigures = false, IReadOnlySet<string>? ignoredFigureIds = null)
    {
        var crossed = new HashSet<Cell>();
        IReadOnlyList<Cell> sources = sightOrigin is { } origin ? [origin] : Resolve(from);
        var clear = FindSightLines(sources, Resolve(to), from, to, ignoreTargetCellOccupants: false, ignoreFigures,
            sightOrigin.HasValue, ignoredFigureIds, (sight, source, target) =>
            {
                var passed = cells.Where(cell => cell != source && cell != target
                    && sight.IntersectsInterior(new(cell.X, cell.Y, cell.X + 1, cell.Y + 1))).ToArray();
                crossed.UnionWith(passed);
                return passed.Length == 0;
            });
        return clear is null ? crossed : new HashSet<Cell>();
    }

    private IReadOnlyList<Cell> Resolve(MeasureTarget target)
    {
        if (target.FigureId is null)
        {
            return [target.Cell];
        }

        if (!_figures.TryGetValue(target.FigureId, out var figure))
            return [];
        // 指定占格只限制端点，视线仍要按目标棋子的身份排除它的底座。
        return target.HasDesignatedCell
            ? figure.Cells.Contains(target.Cell) ? [target.Cell] : []
            : figure.Cells;
    }

    private bool MobileEndpoint(Cell cell, string? figureId) =>
        TerrainAt(cell) == '#' && figureId is not null && _figures.TryGetValue(figureId, out var figure)
        && (figure.Mobile || figure.Massive) && figure.Cells.Contains(cell);

    private bool IsDistanceEndpointInBlockingTerrain(Cell cell, MeasureTarget target) =>
        target.IsMobileObject ? TerrainAt(cell) == '#' : MobileEndpoint(cell, target.FigureId);

    private int? CountSpaces(IReadOnlyList<Cell> sources, IReadOnlyList<Cell> targets, MeasureTarget source,
        MeasureTarget target, bool nearOnly = false)
    {
        var mobile = sources.Where(cell => IsDistanceEndpointInBlockingTerrain(cell, source))
            .Concat(targets.Where(cell => IsDistanceEndpointInBlockingTerrain(cell, target))).ToHashSet();
        var goal = targets.Where(cell => !BlocksStep(cell, moving: false, mobile.Contains)).ToHashSet();
        if (goal.Count == 0)
        {
            return null;
        }

        foreach (var (cell, distance) in nearOnly
                     ? Spread(sources, mobile.Contains) : CellsByDistance(sources, mobile.Contains))
        {
            if (nearOnly && distance > 1)
                return null;
            if (goal.Contains(cell))
                return distance;
        }

        return null;
    }

    public IEnumerable<(Cell Cell, int Distance)> CellsByDistance(MeasureTarget source) =>
        CellsByDistance(Resolve(source), cell => IsDistanceEndpointInBlockingTerrain(cell, source));

    public IEnumerable<Cell> CellsWithin(IEnumerable<Cell> sources, int spaces) =>
        (spaces == 1 ? Spread(sources, allowTerrainCell: null) : CellsByDistance(sources))
            .TakeWhile(item => item.Distance <= spaces).Select(item => item.Cell);

    public IEnumerable<(Cell Cell, int Distance)> CellsByDistance(IEnumerable<Cell> sources) =>
        CellsByDistance(sources, allowTerrainCell: null);

    private IEnumerable<(Cell Cell, int Distance)> CellsByDistance(IEnumerable<Cell> sources,
        Func<Cell, bool>? allowTerrainCell)
    {
        if (_lookouts is null)
            return Spread(sources, allowTerrainCell);
        // 一端在瞭望格上时按没有墙来数，再和绕墙走的数法取小。
        var from = sources.ToArray();
        return Spread(from, allowTerrainCell)
            .Concat(_withoutWalls!.Spread(from, allowTerrainCell).Where(item => _lookouts.Contains(item.Cell)))
            .Concat(_withoutWalls.Spread(from.Where(_lookouts.Contains), allowTerrainCell))
            .GroupBy(item => item.Cell).Select(group => group.MinBy(item => item.Distance))
            .OrderBy(item => item.Distance);
    }

    private IEnumerable<(Cell Cell, int Distance)> Spread(IEnumerable<Cell> sources,
        Func<Cell, bool>? allowTerrainCell)
    {
        var seen = sources.Where(cell => !BlocksStep(cell, moving: false, allowTerrainCell)).ToHashSet();
        var queue = new Queue<(Cell Cell, int Distance)>();
        foreach (var cell in seen)
        {
            queue.Enqueue((cell, 0));
        }

        while (queue.TryDequeue(out var item))
        {
            yield return item;
            // 可以数到该格，也可以从该格起算，但不能继续穿过它。
            if (item.Distance > 0 && _distanceBlockers?.Contains(item.Cell) == true)
                continue;

            foreach (var next in Neighbors(item.Cell, moving: false, allowTerrainCell: allowTerrainCell))
            {
                if (seen.Add(next))
                {
                    queue.Enqueue((next, item.Distance + 1));
                }
            }
        }
    }

    public IEnumerable<Cell> StepNeighbors(Cell from, Func<string, bool>? ignoreEdge = null,
        Func<Cell, bool>? allowTerrainCell = null) => Neighbors(from, moving: true, ignoreEdge, allowTerrainCell);

    private IEnumerable<Cell> Neighbors(Cell from, bool moving, Func<string, bool>? ignoreEdge = null,
        Func<Cell, bool>? allowTerrainCell = null)
    {
        foreach (var offset in StepOffsets)
        {
            var to = new Cell(from.X + offset.X, from.Y + offset.Y);
            if (BlocksStep(to, moving, allowTerrainCell))
            {
                continue;
            }

            if (offset.X == 0 || offset.Y == 0)
            {
                if (!BlocksBetween(from, to, moving, ignoreEdge))
                {
                    yield return to;
                }

                continue;
            }

            // An orthogonal route only tests the shared corner. The step still enters one cell.
            var horizontal = RouteOpen(from, new(to.X, from.Y), to, moving, ignoreEdge, allowTerrainCell);
            var vertical = RouteOpen(from, new(from.X, to.Y), to, moving, ignoreEdge, allowTerrainCell);
            if (_requireBothRoutes ? horizontal && vertical : horizontal || vertical)
            {
                yield return to;
            }
        }
    }

    private bool RouteOpen(Cell from, Cell via, Cell to, bool moving, Func<string, bool>? ignoreEdge,
        Func<Cell, bool>? allowTerrainCell) =>
        !BlocksStep(via, moving, allowTerrainCell) && !BlocksBetween(from, via, moving, ignoreEdge)
            && !BlocksBetween(via, to, moving, ignoreEdge);

    private bool BlocksStep(Cell cell, bool moving, Func<Cell, bool>? allowTerrainCell = null) =>
        TerrainAt(cell) switch
        {
            '.' or '~' => false,
            'x' => moving && allowTerrainCell?.Invoke(cell) != true,
            '#' => allowTerrainCell?.Invoke(cell) != true,
            _ => true
        };

    private char TerrainAt(Cell cell) =>
        cell.X >= 0 && cell.X < _width && cell.Y >= 0 && cell.Y < _height &&
        cell.Y < _terrain.Length && _terrain[cell.Y] is { } row && cell.X < row.Length
            ? row[cell.X]
            : '_';

    private bool BlocksBetween(Cell first, Cell second, bool moving, Func<string, bool>? ignoreEdge = null)
    {
        var edge = new Edge(
            new(Math.Max(first.X, second.X), Math.Max(first.Y, second.Y)),
            Horizontal: first.Y != second.Y);
        return (_blockingEdges.TryGetValue(edge, out var id)
                || moving && _impassableEdges.TryGetValue(edge, out id))
            && ignoreEdge?.Invoke(id) != true;
    }

    private readonly record struct Edge(Cell Start, bool Horizontal)
    {
        public Cell End => Horizontal ? new(Start.X + 1, Start.Y) : new(Start.X, Start.Y + 1);

        public static Edge Parse(string id)
        {
            var separator = id.IndexOf(',');
            if (id.Length < 5 || id[0] is not ('h' or 'v') || id[1] != ':' || separator < 3 ||
                !int.TryParse(id.AsSpan(2, separator - 2), out var x) ||
                !int.TryParse(id.AsSpan(separator + 1), out var y) ||
                x < 0 || y < 0 || (id[0] == 'h' ? x : y) == int.MaxValue)
            {
                throw new ArgumentException($"无效的地图边 {id}。", nameof(id));
            }

            return new(new(x, y), id[0] == 'h');
        }
    }
}

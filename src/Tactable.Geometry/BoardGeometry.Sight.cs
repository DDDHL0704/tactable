namespace Tactable.Geometry;

public sealed record SightBlock(Cell? Cell = null, string? FigureId = null, string? EdgeId = null);

public sealed partial class BoardGeometry
{
    // 只在点查失败时跟踪一处遮挡。任一对射线成功，其他角度遇到的遮挡就不能作为原因。
    public SightBlock? SightBlocker(MeasureTarget from, MeasureTarget to, Cell? origin = null,
        bool ignoreFigures = false, bool ignoreTargetOccupants = false, IReadOnlySet<string>? ignoredFigures = null)
    {
        SightBlock? first = null;
        IReadOnlyList<Cell> sources = origin is { } cell ? [cell] : Resolve(from);
        var lines = FindSightLines(sources, Resolve(to), from, to, ignoreTargetOccupants, ignoreFigures,
            ignoredFigureIds: ignoredFigures, blocked: obstacle => first ??= obstacle);
        return lines is null ? first : null;
    }

    private int[][]? FindSightLines(
        IReadOnlyList<Cell> sources, IReadOnlyList<Cell> targets, MeasureTarget from, MeasureTarget to,
        bool ignoreTargetCellOccupants, bool ignoreFigures = false, bool ignoreSourceCellOccupants = false,
        IReadOnlySet<string>? ignoredFigureIds = null, Func<SightTriangle, Cell, Cell, bool>? accept = null,
        Action<SightBlock>? blocked = null)
    {
        var sourceId = from.FigureId;
        var targetId = to.FigureId;
        if (sourceId is not null && sourceId == targetId || from.ObjectId is not null && from.ObjectId == to.ObjectId)
        {
            return null;
        }

        // 规则参考手册第 6 页。同格的不同目标互不挡线。裸坐标和门边格不代表另一个目标。
        if (sourceId is not null && (targetId is not null || to.IsObject)
            || from.IsObject && targetId is not null || from.ObjectId is not null && to.ObjectId is not null)
        {
            foreach (var cell in sources)
                if (targets.Contains(cell) && Resolve(from).Contains(cell)
                    && (!BlocksStep(cell, moving: false) || SightEndpoint(cell, from) || SightEndpoint(cell, to)))
                    return [[cell.X, cell.Y, cell.X + 1, cell.Y], [cell.X, cell.Y, cell.X + 1, cell.Y + 1]];
        }

        // 巨型棋子只在作为视线端点时忽略沿途棋子，墙、门和地形仍会遮挡。
        ignoreFigures |= sourceId is not null && _figures.GetValueOrDefault(sourceId)?.Massive == true
            || targetId is not null && _figures.GetValueOrDefault(targetId)?.Massive == true;
        foreach (var source in sources.Where(cell => !BlocksStep(cell, moving: false) || SightEndpoint(cell, from)))
        {
            var starts = Corners(source);
            foreach (var target in targets.Where(cell => cell != source
                && (!BlocksStep(cell, moving: false) || SightEndpoint(cell, to))))
            {
                var ends = Corners(target);
                var lookout = _lookouts is not null && (_lookouts.Contains(source) || _lookouts.Contains(target));
                var view = lookout ? _withoutWalls! : this;
                foreach (var start in starts)
                {
                    for (var index = 0; index < ends.Length; index++)
                    {
                        var first = ends[index];
                        var second = ends[(index + 1) % ends.Length];
                        var side = Cross(first, second, start);
                        // A zero-area triangle has a zero-length ray or overlapping rays.
                        if (side == 0)
                        {
                            continue;
                        }

                        var baseEdge = new Edge(
                            new(Math.Min(first.X, second.X), Math.Min(first.Y, second.Y)),
                            Horizontal: first.Y == second.Y);
                        // Corners are clockwise in screen coordinates, with the target on the positive side.
                        if (side < 0 && view._blockingEdges.TryGetValue(baseEdge, out var id))
                        {
                            blocked?.Invoke(new(EdgeId: id));
                            continue;
                        }

                        if (view.SightIsClear(new(start, first, second), source, target, from, to,
                                ignoreTargetCellOccupants, ignoreFigures || lookout, ignoreSourceCellOccupants, ignoredFigureIds, blocked)
                            && accept?.Invoke(new(start, first, second), source, target) != false)
                        {
                            return [[start.X, start.Y, first.X, first.Y], [start.X, start.Y, second.X, second.Y]];
                        }
                    }
                }
            }
        }

        return null;
    }

    private bool SightEndpoint(Cell cell, MeasureTarget point) =>
        point.AllowObjectSight && cell == point.Cell && TerrainAt(cell) == '#' || MobileEndpoint(cell, point.FigureId);

    private bool SightIsClear(SightTriangle sight, Cell source, Cell target, MeasureTarget from, MeasureTarget to,
        bool ignoreTargetCellOccupants, bool ignoreFigures, bool ignoreSourceCellOccupants,
        IReadOnlySet<string>? ignoredFigureIds, Action<SightBlock>? blocked)
    {
        // 端点例外只作用于本次查询，另一条射线穿过同一格时仍要被挡住。
        bool AllowEndpoint(Cell cell) => cell == source && SightEndpoint(cell, from)
            || cell == target && SightEndpoint(cell, to);
        // 只遮挡视线的格子可以是端点。射线内部和共角判定使用同一份遮挡信息。
        bool BlocksSight(Cell cell) => BlocksStep(cell, moving: false, AllowEndpoint)
            || cell != source && cell != target && _sightBlockers?.Contains(cell) == true;
        if (_settings.BlockLosCorners &&
            (!CornersAreOpen(sight.Start, sight.First, source, target, BlocksSight, blocked) ||
             !CornersAreOpen(sight.Start, sight.Second, source, target, BlocksSight, blocked)))
        {
            return false;
        }

        foreach (var edge in _blockingEdges.Keys)
        {
            if (ObstructsSight(sight, Bounds.Between(edge.Start, edge.End)))
            {
                blocked?.Invoke(new(EdgeId: _blockingEdges[edge]));
                return false;
            }
        }

        // The default permits contact on the triangle boundary. Strict grazing also
        // inspects cells just outside the box, which can touch the boundary rays.
        var bounds = sight.Box;
        var minX = _settings.AllowLosGrazing ? bounds.Left : bounds.Left - 1;
        var minY = _settings.AllowLosGrazing ? bounds.Top : bounds.Top - 1;
        var maxX = _settings.AllowLosGrazing ? bounds.Right - 1 : bounds.Right;
        var maxY = _settings.AllowLosGrazing ? bounds.Bottom - 1 : bounds.Bottom;
        for (var y = minY; y <= maxY; y++)
        {
            for (var x = minX; x <= maxX; x++)
            {
                var cell = new Cell(x, y);
                var figureBlocks = !ignoreFigures && !(ignoreTargetCellOccupants && cell == target)
                    && !(ignoreSourceCellOccupants && cell == source)
                    && (cell != source && cell != target && _neutralCells?.Contains(cell) == true
                        || _occupants[cell].Any(figure => !figure.Incapacitated && !figure.Companion
                            && figure.Id != from.FigureId && figure.Id != to.FigureId
                            && ignoredFigureIds?.Contains(figure.Id) != true));
                if ((BlocksSight(cell) || figureBlocks) &&
                    ObstructsSight(sight, new(x, y, x + 1, y + 1)))
                {
                    if (blocked is not null)
                    {
                        var occupant = figureBlocks ? _occupants[cell].FirstOrDefault(f => !f.Incapacitated && !f.Companion
                            && f.Id != from.FigureId && f.Id != to.FigureId && ignoredFigureIds?.Contains(f.Id) != true) : null;
                        blocked(new(cell, occupant?.Id));
                    }
                    return false;
                }
            }
        }

        return true;
    }

    private bool ObstructsSight(SightTriangle sight, Bounds obstacle) =>
        sight.IntersectsInterior(obstacle) ||
        (!_settings.AllowLosGrazing &&
         (TouchesOpenSegment(sight.Start, sight.First, obstacle) ||
          TouchesOpenSegment(sight.Start, sight.Second, obstacle)));

    private bool CornersAreOpen(Cell start, Cell end, Cell source, Cell target, Func<Cell, bool> blocksSight, Action<SightBlock>? blocked)
    {
        var direction = new Cell(Math.Sign(end.X - start.X), Math.Sign(end.Y - start.Y));
        var reverse = new Cell(-direction.X, -direction.Y);
        if (!CanJoinAtVertex(start, TowardCell(start, source), direction, blocksSight, blocked) ||
            !CanJoinAtVertex(end, reverse, TowardCell(end, target), blocksSight, blocked))
        {
            return false;
        }

        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var steps = GreatestCommonDivisor(Math.Abs(dx), Math.Abs(dy));
        var stepX = dx / steps;
        var stepY = dy / steps;
        for (var step = 1; step < steps; step++)
        {
            if (!CanJoinAtVertex(new(start.X + stepX * step, start.Y + stepY * step), reverse, direction, blocksSight, blocked))
            {
                return false;
            }
        }

        return true;
    }

    private bool CanJoinAtVertex(Cell vertex, Cell from, Cell to, Func<Cell, bool> blocksSight, Action<SightBlock>? blocked)
    {
        // A ray along a grid edge can use either quadrant touching that side.
        // Figures do not seal the corners of walls or blocked terrain.
        Span<Cell> cells =
        [
            new(vertex.X - 1, vertex.Y - 1), new(vertex.X, vertex.Y - 1),
            vertex, new(vertex.X - 1, vertex.Y)
        ];
        Span<bool> open = stackalloc bool[4];
        Span<bool> reached = stackalloc bool[4];
        for (var i = 0; i < cells.Length; i++)
        {
            open[i] = !blocksSight(cells[i]);
            reached[i] = open[i] && MatchesDirection(TowardCell(vertex, cells[i]), from);
        }

        bool changed;
        do
        {
            changed = false;
            for (var i = 0; i < cells.Length; i++)
            {
                var next = (i + 1) % cells.Length;
                if (open[i] && open[next] && reached[i] != reached[next]
                    && !BlocksBetween(cells[i], cells[next], moving: false))
                {
                    reached[i] = reached[next] = true;
                    changed = true;
                }
            }
        } while (changed);

        for (var i = 0; i < cells.Length; i++)
        {
            if (reached[i] && MatchesDirection(TowardCell(vertex, cells[i]), to))
            {
                return true;
            }
        }

        if (blocked is not null)
        {
            for (var i = 0; i < cells.Length; i++)
            {
                var j = (i + 1) % cells.Length;
                if (reached[i] == reached[j])
                    continue;
                var edge = new Edge(new(Math.Max(cells[i].X, cells[j].X), Math.Max(cells[i].Y, cells[j].Y)),
                    Horizontal: cells[i].Y != cells[j].Y);
                if (_blockingEdges.TryGetValue(edge, out var id))
                    blocked(new(EdgeId: id));
                else if (!open[i] || !open[j])
                {
                    var obstacle = open[i] ? cells[j] : cells[i];
                    if (TerrainAt(obstacle) != '_')
                        blocked(new(obstacle));
                }
            }
        }
        return false;
    }

    private static Cell[] Corners(Cell cell) =>
        [cell, new(cell.X + 1, cell.Y), new(cell.X + 1, cell.Y + 1), new(cell.X, cell.Y + 1)];

    private static Cell TowardCell(Cell vertex, Cell cell) =>
        new(cell.X < vertex.X ? -1 : 1, cell.Y < vertex.Y ? -1 : 1);

    private static bool MatchesDirection(Cell quadrant, Cell direction) =>
        (direction.X == 0 || quadrant.X == direction.X) && (direction.Y == 0 || quadrant.Y == direction.Y);

    private static int GreatestCommonDivisor(int first, int second)
    {
        while (second != 0)
        {
            (first, second) = (second, first % second);
        }

        return first;
    }

    private static long Cross(Cell start, Cell end, Cell point) =>
        ((long)end.X - start.X) * ((long)point.Y - start.Y) -
        ((long)end.Y - start.Y) * ((long)point.X - start.X);

    private static bool TouchesOpenSegment(Cell start, Cell end, Bounds bounds)
    {
        // Clip the segment to the obstacle using exact fractions so a single
        // vertex contact counts in strict mode, except at the two endpoints.
        var lower = new Fraction(0, 1);
        var upper = new Fraction(1, 1);
        return ClipAxis(start.X, end.X, bounds.Left, bounds.Right, ref lower, ref upper) &&
            ClipAxis(start.Y, end.Y, bounds.Top, bounds.Bottom, ref lower, ref upper) &&
            lower.Numerator < lower.Denominator && upper.Numerator > 0;
    }

    private static bool ClipAxis(int start, int end, int min, int max, ref Fraction lower, ref Fraction upper)
    {
        var delta = (long)end - start;
        if (delta == 0)
        {
            return min <= start && start <= max;
        }

        var enter = delta > 0 ? new Fraction((long)min - start, delta) : new((long)start - max, -delta);
        var exit = delta > 0 ? new Fraction((long)max - start, delta) : new((long)start - min, -delta);
        lower = lower.CompareTo(enter) < 0 ? enter : lower;
        upper = upper.CompareTo(exit) > 0 ? exit : upper;
        return lower.CompareTo(upper) <= 0;
    }

    private readonly record struct Fraction(long Numerator, long Denominator)
    {
        public int CompareTo(Fraction other) =>
            (Numerator * other.Denominator).CompareTo(other.Numerator * Denominator);
    }

    private readonly record struct Bounds(int Left, int Top, int Right, int Bottom)
    {
        public static Bounds Between(Cell first, Cell second) =>
            new(Math.Min(first.X, second.X), Math.Min(first.Y, second.Y),
                Math.Max(first.X, second.X), Math.Max(first.Y, second.Y));
    }

    private readonly record struct SightTriangle(Cell Start, Cell First, Cell Second)
    {
        public Bounds Box => new(
            Math.Min(Start.X, Math.Min(First.X, Second.X)), Math.Min(Start.Y, Math.Min(First.Y, Second.Y)),
            Math.Max(Start.X, Math.Max(First.X, Second.X)), Math.Max(Start.Y, Math.Max(First.Y, Second.Y)));

        public bool IntersectsInterior(Bounds obstacle)
        {
            var box = Box;
            // The separating axes are X, Y and the three triangle-side normals.
            // Strict projection overlap leaves grazing edges and vertices outside.
            return box.Left < obstacle.Right && obstacle.Left < box.Right &&
                box.Top < obstacle.Bottom && obstacle.Top < box.Bottom &&
                ProjectsInside(Start, First, Second, obstacle) &&
                ProjectsInside(First, Second, Start, obstacle) &&
                ProjectsInside(Second, Start, First, obstacle);
        }

        private static bool ProjectsInside(Cell from, Cell to, Cell opposite, Bounds obstacle)
        {
            var projection = Cross(from, to, opposite);
            var a = Cross(from, to, new(obstacle.Left, obstacle.Top));
            var b = Cross(from, to, new(obstacle.Right, obstacle.Top));
            var c = Cross(from, to, new(obstacle.Right, obstacle.Bottom));
            var d = Cross(from, to, new(obstacle.Left, obstacle.Bottom));
            var min = Math.Min(Math.Min(a, b), Math.Min(c, d));
            var max = Math.Max(Math.Max(a, b), Math.Max(c, d));
            return projection > 0 ? min < projection && max > 0 : min < 0 && max > projection;
        }
    }
}

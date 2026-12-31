using Tactable.Geometry;

namespace Tactable.Server.Table.Rules;

internal sealed record MovementFootprint(Cell Cell, int W, int H)
{
    public static MovementFootprint Of(FigureView figure) => new(new(figure.X!.Value, figure.Y!.Value), figure.W, figure.H);

    public FigureView Orient(FigureView figure) => figure.W == W && figure.H == H ? figure : figure with { W = W, H = H };

    public bool Overlaps(MovementFootprint other) =>
        Cell.X < other.Cell.X + other.W && other.Cell.X < Cell.X + W
        && Cell.Y < other.Cell.Y + other.H && other.Cell.Y < Cell.Y + H;

    public ChoiceOptionView Option(int defaultWidth, string? id = null)
    {
        id ??= FormattableString.Invariant($"{Cell.X},{Cell.Y}");
        var label = CellLabel.For(Cell.X, Cell.Y);
        if (W != H)
            label += $"（{W}×{H}）";
        return new(W == defaultWidth ? id : id + ":turn", label) { Cell = Cell, W = W, H = H };
    }

    public IEnumerable<MovementFootprint> Covering(Cell destination)
    {
        (int W, int H)[] sizes = W == H ? [(W, H)] : [(W, H), (H, W)];
        return from size in sizes
               from dy in Enumerable.Range(0, size.H)
               from dx in Enumerable.Range(0, size.W)
               select new MovementFootprint(new(destination.X - dx, destination.Y - dy), size.W, size.H);
    }

    public IEnumerable<MovementFootprint> Turns()
    {
        if (W == H || W * H is not (2 or 6))
            yield break;
        for (var y = Cell.Y - W + 1; y < Cell.Y + H; y++)
        for (var x = Cell.X - H + 1; x < Cell.X + W; x++)
            yield return new(new(x, y), H, W);
    }

    public Cell[] Cells() =>
        [.. from dy in Enumerable.Range(0, H)
            from dx in Enumerable.Range(0, W)
            select new Cell(Cell.X + dx, Cell.Y + dy)];
}

internal sealed record MovementReach(Cell Cell, int Cost, bool CanEnd, IReadOnlyList<Cell> Path)
{
    public Cell? Previous { get; init; }
    public int DifficultExtra { get; init; }
    public int EnemyExtra { get; init; }
    public MovementFootprint[]? Footprints { get; init; }
}

internal sealed record MovementPathValidation(long? Cost, string? Reason)
{
    public bool IsLegal => Reason is null;
}

internal sealed record MovementRotationValidation(long? Cost, string? Reason)
{
    public bool IsLegal => Reason is null;
}

internal sealed class MovementEngine
{
    // 实际路线会算进暗面标记和隐藏棋子带来的额外费用。
    internal bool HideCost { get; init; }

    private readonly BoardGeometry _geometry;
    private readonly string[] _terrain;
    private readonly int _width;
    private readonly int _height;
    private readonly HashSet<Cell> _occupied;
    private readonly HashSet<Cell> _blockedEnd;
    private readonly HashSet<Cell> _hostile;
    private readonly Cell? _start;
    private readonly Cell[] _offsets;
    private readonly int _difficultTerrainCost;
    private readonly Dictionary<Cell, int>? _entryCosts;
    private readonly bool _ignoreHostileMovementCost;
    private readonly bool _restrictTerrainEnd;
    private readonly bool _mobile;
    private readonly HashSet<Cell>? _forbiddenCells;
    private readonly HashSet<Cell>? _massiveInterior;
    private readonly HashSet<Cell> _startingCells;
    private readonly HashSet<string> _terrainEdges;
    private readonly HashSet<Cell>? _noStopCells;
    private readonly Func<Cell, bool>? _blocksExit;
    private readonly HashSet<string> _startingTerrainEdges;
    private readonly Func<string, IReadOnlyList<Cell>, bool>? _ignoreEdge;
    private readonly ILookup<Cell, Cell>? _movementLinks;
    private readonly IReadOnlyList<HashSet<Cell>> _noExitRegions;
    private readonly IReadOnlyList<(HashSet<Cell> Cells, HashSet<Cell> Steps)> _directionRegions;

    public MovementEngine(int width, int height, IReadOnlyList<string> terrain, IEnumerable<MapEdge> edges,
        Figure mover, IEnumerable<Figure> figures, GeometrySettings? settings = null, int difficultTerrainCost = 2,
        Func<string, IReadOnlyList<Cell>, bool>? ignoreEdge = null, HashSet<string>? pushableIds = null,
        bool ignoreHostileMovementCost = false, bool mobile = false, ILookup<Cell, Cell>? movementLinks = null,
        IReadOnlyList<HashSet<Cell>>? noExitRegions = null,
        IReadOnlyList<(HashSet<Cell> Cells, HashSet<Cell> Steps)>? directionRegions = null,
        HashSet<Cell>? noStopCells = null, Func<Cell, bool>? blocksExit = null, HashSet<Cell>? forbiddenCells = null,
        bool restrictTerrainEnd = false, HashSet<string>? companionIds = null, Dictionary<Cell, int>? entryCosts = null,
        HashSet<Cell>? massiveInterior = null, IEnumerable<Cell>? hostileCells = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(difficultTerrainCost, 1);
        _width = width;
        _height = height;
        _terrain = terrain.ToArray();
        _difficultTerrainCost = difficultTerrainCost;
        _entryCosts = entryCosts;
        _ignoreHostileMovementCost = ignoreHostileMovementCost || mobile;
        _restrictTerrainEnd = restrictTerrainEnd;
        _mobile = mobile;
        _forbiddenCells = forbiddenCells;
        _massiveInterior = massiveInterior;
        _ignoreEdge = ignoreEdge;
        _noExitRegions = noExitRegions ?? [];
        _directionRegions = directionRegions ?? [];
        _noStopCells = noStopCells;
        _blocksExit = blocksExit;

        var mapEdges = edges.ToArray();
        var terrainEdges = mapEdges.Where(edge => edge.Kind is "blocking" or "impassable").ToArray();
        _terrainEdges = mobile ? terrainEdges.Select(edge => edge.Id).ToHashSet() : [];
        _geometry = new(width, height, _terrain, mapEdges, [], settings);

        var others = figures.Where(figure => figure.Id != mover.Id).ToArray();
        _occupied = others.SelectMany(figure => figure.Cells).ToHashSet();
        // 同伴可以共格。只放宽移动落点，要求空格的放置效果仍检查全部占格。
        var regular = companionIds is { Count: > 0 }
            ? others.Where(other => !companionIds.Contains(other.Id)).ToArray()
            : others;
        _blockedEnd = companionIds?.Contains(mover.Id) == true
            ? []
            : regular.Where(other => pushableIds?.Contains(other.Id) != true)
                .SelectMany(other => other.Cells).ToHashSet();
        _hostile = regular.Where(figure => !figure.Incapacitated && figure.Owner != mover.Owner
                && figure.Owner != "neutral" && mover.Owner != "neutral")
            .SelectMany(figure => figure.Cells).ToHashSet();
        if (hostileCells is not null && mover.Owner != "neutral")
            _hostile.UnionWith(hostileCells);
        var cells = mover.Cells.ToArray();
        _startingCells = cells.ToHashSet();
        // 一对端点只能连接单格底座。
        _movementLinks = cells.Length == 1 ? movementLinks : null;
        _startingTerrainEdges = [];
        // 机动结束后，底座可离开它原先跨过的地形边。
        foreach (var cell in cells)
        {
            if (_startingCells.Contains(new(cell.X - 1, cell.Y)))
                _startingTerrainEdges.Add($"v:{cell.X},{cell.Y}");
            if (_startingCells.Contains(new(cell.X, cell.Y - 1)))
                _startingTerrainEdges.Add($"h:{cell.X},{cell.Y}");
        }
        _startingTerrainEdges.IntersectWith(terrainEdges.Select(edge => edge.Id));
        if (cells.Length > 0 && CanOccupy(cells, leavingOrigin: true))
        {
            var anchor = cells.OrderBy(cell => cell.Y).ThenBy(cell => cell.X).First();
            _start = anchor;
            _offsets = cells.Select(cell => new Cell(cell.X - anchor.X, cell.Y - anchor.Y)).ToArray();
        }
        else
        {
            _offsets = [];
        }
    }

    // 路径从起点之后的第一步开始。可路过的占用格也返回，调用方用 CanEnd 区分落点。
    public IReadOnlyList<MovementReach> Reach(int movementPoints, bool countSpaces = false, Cell? destination = null)
        => ReachByCost(movementPoints, countSpaces, destination).OrderBy(c => c.Cell.Y).ThenBy(c => c.Cell.X).ToArray();

    // 每个格子出队时费用和前驱都已确定。最近格只消费需要的费用层，单点选路只读到终点。
    internal IEnumerable<MovementReach> ReachByCost(int movementPoints, bool countSpaces = false, Cell? destination = null)
    {
        if (_start is not { } start || movementPoints < 0)
            yield break;

        var reached = new Dictionary<Cell, PathNode> { [start] = new(0, null, CanEnd(start)) };
        var queue = new PriorityQueue<Cell, int>();
        queue.Enqueue(start, 0);
        while (queue.TryDequeue(out var from, out var cost))
        {
            if (cost != reached[from].Cost)
                continue;
            if (destination is null || from == destination)
                yield return Result(from, reached[from]);
            if (from == destination)
                yield break;
            // 没有特殊进格费用时，每步至少花一点。点数花完的边界格无需再展开。
            if (cost == movementPoints && _entryCosts is null)
                continue;

            foreach (var to in MovementNeighbors(from, Footprint(from)))
            {
                // 同价不换前驱。已知不能更省时免去整块底座的逐边检查。
                if (reached.TryGetValue(to, out var best) && best.Cost <= cost + (_entryCosts is null ? 1L : 0L))
                    continue;
                if (StepCost(from, to, countSpaces) is not { } stepCost)
                    continue;

                var total = cost + stepCost.Cost;
                var canEnd = CanEnd(to);
                if (total > movementPoints || (total == movementPoints && !canEnd && _entryCosts is null))
                    continue;

                if (!reached.TryGetValue(to, out best) || total < best.Cost)
                {
                    reached[to] = new((int)total, from, canEnd,
                        reached[from].DifficultExtra + stepCost.DifficultExtra,
                        reached[from].EnemyExtra + stepCost.EnemyExtra);
                    queue.Enqueue(to, (int)total);
                }
            }
        }

        MovementReach Result(Cell cell, PathNode node) => new(cell, node.Cost, node.CanEnd, BuildPath(cell, reached))
        {
            Previous = node.Previous, DifficultExtra = node.DifficultExtra, EnemyExtra = node.EnemyExtra
        };
    }

    // 改道可以连走带转。同一左上格的两种朝向是两个落点，续走时还要逐步复核底座。
    internal IEnumerable<MovementReach> Reroutes(MovementFootprint origin, int points)
    {
        if (!origin.Turns().Any())
            return Reach(points).Where(move => move.CanEnd && move.Path.Count > 0);

        var reached = new Dictionary<MovementFootprint, MovementReach>
        {
            [origin] = new(origin.Cell, 0, false, []) { Footprints = [] }
        };
        var queue = new PriorityQueue<MovementFootprint, int>();
        queue.Enqueue(origin, 0);
        while (queue.TryDequeue(out var current, out var cost))
        {
            var route = reached[current];
            if (cost != route.Cost)
                continue;
            var before = current.Cells();
            var translations = MovementNeighbors(current.Cell, before).Select(cell => current with { Cell = cell });
            foreach (var to in translations.Concat(current.Turns()))
            {
                var after = to.Cells();
                MovementCost? step = current.W == to.W ? StepCost(current.Cell, to.Cell, before, after)
                    : ValidateRotation(before, after, points - cost, allowPush: true, requireEnd: false).IsLegal
                        ? Entry(current, to) : null;
                if (step is not { } entry)
                    continue;
                var total = cost + entry.Cost;
                var canEnd = CanEnd(after);
                if (total > points || total == points && !canEnd
                    || reached.TryGetValue(to, out var best) && total >= best.Cost)
                    continue;
                reached[to] = new(to.Cell, (int)total, canEnd, [.. route.Path, to.Cell])
                {
                    Footprints = [.. route.Footprints!, to],
                    DifficultExtra = route.DifficultExtra + entry.DifficultExtra,
                    EnemyExtra = route.EnemyExtra + entry.EnemyExtra
                };
                queue.Enqueue(to, (int)total);
            }
        }
        return reached.Values.Where(move => move.CanEnd).OrderBy(move => move.Cell.Y).ThenBy(move => move.Cell.X);
    }

    // allowShort 表示不必走满，可在途中任一合法落点停下。
    public IReadOnlyList<Dictionary<Cell, Cell[]>> SpaceSteps(int steps, HashSet<Cell> landings, bool allowShort = false)
    {
        if (_start is not { } start || steps <= 0 || landings.Count == 0)
            return [];

        // 同一格可在不同步数到达。先记录每步的通路，再倒推哪些通路能走满并合法停下。
        var route = new List<Dictionary<Cell, Cell[]>>(steps);
        var neighbors = new Dictionary<Cell, Cell[]>();
        HashSet<Cell> reached = [start];
        for (var step = 0; step < steps && reached.Count > 0; step++)
        {
            var layer = new Dictionary<Cell, Cell[]>();
            foreach (var from in reached)
            {
                if (!neighbors.TryGetValue(from, out var next))
                {
                    next = MovementNeighbors(from, Footprint(from))
                        .Where(to => StepCost(from, to, countSpaces: true) is not null).ToArray();
                    neighbors.Add(from, next);
                }
                layer.Add(from, next);
            }
            route.Add(layer);
            reached = layer.Values.SelectMany(next => next).ToHashSet();
        }
        reached.IntersectWith(landings);
        for (var step = route.Count - 1; step >= 0; step--)
        {
            var layer = route[step];
            route[step] = layer
                .Select(entry => (entry.Key, Next: entry.Value.Where(reached.Contains).ToArray()))
                .Where(entry => entry.Next.Length > 0)
                .ToDictionary(entry => entry.Key, entry => entry.Next);
            reached = route[step].Keys.ToHashSet();
            if (allowShort && step > 0)
                reached.UnionWith(layer.Keys.Where(landings.Contains));
        }
        return reached.Contains(start) ? route : [];
    }

    // 放置跳过路径和自愿移动的禁停限制，仍要给中立单位留出占格。
    public bool CanPlaceAt(Cell cell, HashSet<Cell>? neutral = null) => CanPlaceCells(Footprint(cell), neutral);

    public bool CanPlaceFootprint(MovementFootprint footprint, HashSet<Cell>? neutral) =>
        CanPlaceCells(footprint.Cells(), neutral);

    private bool CanPlaceCells(Cell[] cells, HashSet<Cell>? neutral) =>
        cells.Length > 0 && CanOccupy(cells) && !cells.Any(_occupied.Contains) && neutral?.Overlaps(cells) != true;

    public MovementPathValidation ValidatePath(IReadOnlyList<Cell> path, int movementPoints, bool requireEnd = true,
        bool countSpaces = false, int[]? stepCosts = null)
    {
        if (_start is not { } from)
            return new(null, "棋子没有可用的起点");
        if (movementPoints < 0)
            return new(null, "移动点不能为负");

        long cost = 0;
        for (var index = 0; index < path.Count; index++)
        {
            var to = path[index];
            if (StepCost(from, to, countSpaces) is not { } stepCost)
                return new(null, "路上有一步走不通，换条路");

            if (stepCosts is not null && stepCost.Cost <= movementPoints)
                stepCosts[index] = (int)stepCost.Cost;
            cost += stepCost.Cost;
            from = to;
        }

        if (cost > movementPoints)
            return new(cost, HideCost ? "移动点不足" : $"还差{cost - movementPoints}移动点");
        if (requireEnd && Footprint(from).Any(_blockedEnd.Contains))
            return new(cost, "落点有棋子，换个空位");
        if (requireEnd && _noStopCells?.Overlaps(Footprint(from)) == true)
            return new(cost, "不能主动停在该标记格");
        if (requireEnd && !CanOccupy(Footprint(from)))
            return new(cost, "地形挡住了，换个落点");
        return new(cost, null);
    }

    public (int[] Cell, long Cost)[] RotationOptions(MovementFootprint current, int movementPoints)
    {
        if (current.W == current.H || _offsets.Length is not (2 or 6) || movementPoints < 0)
            return [];

        return [.. from turned in current.Turns()
                   let result = ValidateRotation(turned.Cells(), movementPoints, allowPush: true)
                   where result.Reason is null
                   select (new[] { turned.Cell.X, turned.Cell.Y }, result.Cost!.Value)];
    }

    public MovementRotationValidation ValidateRotation(IReadOnlyList<Cell> targetCells, int movementPoints, bool allowPush = false,
        bool requireEnd = true)
    {
        if (_start is not { } start)
            return new(null, "棋子没有可用的起点");
        if (movementPoints < 0)
            return new(null, "移动点不能为负");
        if (_offsets.Length is not (2 or 6))
            return new(null, "只有两格或六格棋子可以转向");

        return ValidateRotation(Footprint(start), targetCells.ToArray(), movementPoints, allowPush, requireEnd);
    }

    private MovementRotationValidation ValidateRotation(Cell[] before, Cell[] after, int movementPoints,
        bool allowPush, bool requireEnd)
    {
        if (after.Length != before.Length || after.Distinct().Count() != after.Length)
            return new(null, "转向后的底座形状不合法");
        if (!IsQuarterTurn(after))
            return new(null, "转向后的底座不是九十度转向");
        if (after.Intersect(before).Count() < (before.Length + 1) / 2)
            return new(null, "转向后没有保留一半底座");
        if (_blocksExit is not null && before.Any(_blocksExit))
            return new(null, "相邻时不能主动离开所在格");
        if (!StaysInRequiredRegions(before, after))
            return new(null, "棋子不能离开该区域");
        if (requireEnd && _noStopCells?.Overlaps(after) == true)
            return new(null, "不能主动停在该标记格");
        if (!CanOccupy(after) || after.Any((allowPush ? _blockedEnd : _occupied).Contains))
            return new(null, "转向后放不下底座，换个位置");
        var cost = EntryPoints([.. after.Except(before)]).Cost;
        return new(cost, movementPoints >= cost ? null : HideCost ? "移动点不足" : $"转向还差{cost - movementPoints}移动点");

        bool IsQuarterTurn(Cell[] cells)
        {
            foreach (var clockwise in new[] { true, false })
            {
                var rotated = before.Select(offset => clockwise
                    ? new Cell(-offset.Y, offset.X)
                    : new Cell(offset.Y, -offset.X)).ToArray();
                foreach (var rotatedCell in rotated)
                foreach (var targetCell in cells)
                {
                    var translation = new Cell(targetCell.X - rotatedCell.X, targetCell.Y - rotatedCell.Y);
                    var translated = rotated.Select(cell => new Cell(
                        cell.X + translation.X, cell.Y + translation.Y));
                    if (translated.ToHashSet().SetEquals(cells))
                        return true;
                }
            }

            return false;
        }
    }

    public Cell[] ClosestPushCells() => ClosestPushPaths().Select(move => move.Cell).ToArray();

    // 大型棋子确实推不出去时才改为放置。按两副底座之间的格距取最近一层，允许换朝向。
    public MovementFootprint[] NearestPlacements(MovementFootprint original)
    {
        var before = original.Cells();
        var found = new HashSet<MovementFootprint>();
        int? nearest = null;
        foreach (var (cell, distance) in _geometry.CellsByDistance(_startingCells))
        {
            if (distance > nearest)
                break;
            foreach (var placement in original.Covering(cell))
            {
                var after = placement.Cells();
                if (!CanPlaceCells(after, _noStopCells) || !StaysInRequiredRegions(before, after))
                    continue;
                nearest = distance;
                found.Add(placement);
            }
        }
        return [.. found.OrderBy(item => item.Cell.Y).ThenBy(item => item.Cell.X).ThenBy(item => item.W)];
    }

    // 推离不花移动点。排除的格子只限制落点，地形和阻挡边仍限制整条路线。
    public MovementReach[] ClosestPushPaths(HashSet<Cell>? excluded = null,
        Func<Cell[], bool>? canLand = null)
    {
        if (_start is not { } start)
            return [];

        var frontier = new List<Cell> { start };
        var reached = new Dictionary<Cell, PathNode> { [start] = new(0, null, false) };
        while (frontier.Count > 0)
        {
            var free = frontier.Where(cell => CanEnd(cell)
                    && (excluded is null || !Footprint(cell).Any(excluded.Contains))
                    && (canLand is null || canLand(Footprint(cell))))
                .OrderBy(cell => cell.Y).ThenBy(cell => cell.X)
                .Select(cell => new MovementReach(cell, reached[cell].Cost, true, BuildPath(cell, reached))).ToArray();
            if (free.Length > 0)
                return free;

            var next = new List<Cell>();
            foreach (var from in frontier)
            foreach (var to in Neighbors(from, Footprint(from)))
            {
                if (_offsets.Length > 1 && from.X != to.X && from.Y != to.Y)
                    continue;
                if (!reached.ContainsKey(to) && StepCost(from, to, voluntary: false) is not null)
                {
                    reached.Add(to, new(reached[from].Cost + 1, from, false));
                    next.Add(to);
                }
            }

            frontier = next;
        }

        return [];
    }

    // 只有整区强制清场且普通推法无解时，战役巨型才可经过室内。落点仍检查整副底座。
    public MovementReach[] RegionExitPaths(MovementFootprint origin, HashSet<Cell> excluded)
    {
        var ordinary = ClosestPushPaths(excluded);
        if (ordinary.Length > 0 || _start is null || !origin.Turns().Any() && _massiveInterior is not { Count: > 0 })
            return ordinary;

        // 交错的阻挡边也可能让双格底座只能转向通过。只有战役巨型有可放宽的室内禁格。
        var frontier = new List<MovementFootprint> { origin };
        var previous = new Dictionary<MovementFootprint, MovementFootprint?> { [origin] = null };
        while (frontier.Count > 0)
        {
            var exits = (from fit in frontier
                         let cells = fit.Cells()
                         where !excluded.Overlaps(cells) && CanEnd(cells)
                         orderby fit.Cell.Y, fit.Cell.X, fit.W
                         select Route(fit)).ToArray();
            if (exits.Length > 0)
                return exits;

            var next = new List<MovementFootprint>();
            foreach (var from in frontier)
            {
                var before = from.Cells();
                var translations = Neighbors(from.Cell, before)
                    .Where(cell => before.Length == 1 || from.Cell.X == cell.X || from.Cell.Y == cell.Y)
                    .Select(cell => new MovementFootprint(cell, from.W, from.H));
                foreach (var to in translations.Concat(from.Turns()))
                {
                    if (previous.ContainsKey(to))
                        continue;
                    var after = to.Cells();
                    if (!StaysInRequiredRegions(before, after) || !CanOccupy(after, transitInterior: true))
                        continue;
                    if (from.W == to.W)
                    {
                        if (before.Zip(after).Any(pair => !Neighbors(pair.First, before).Contains(pair.Second)))
                            continue;
                    }
                    else if (after.Intersect(before).Count() * 2 < before.Length)
                        continue;
                    previous.Add(to, from);
                    next.Add(to);
                }
            }
            frontier = next;
        }
        return [];

        MovementReach Route(MovementFootprint end)
        {
            var path = new Stack<MovementFootprint>();
            var step = end;
            while (previous[step] is { } parent)
            {
                path.Push(step);
                step = parent;
            }
            return new(end.Cell, path.Count, true, path.Select(fit => fit.Cell).ToArray()) { Footprints = path.ToArray() };
        }
    }

    private MovementCost? StepCost(Cell from, Cell to, bool countSpaces = false, bool voluntary = true)
    {
        return StepCost(from, to, Footprint(from), Footprint(to), countSpaces, voluntary);
    }

    private MovementCost? StepCost(Cell from, Cell to, Cell[] before, Cell[] after,
        bool countSpaces = false, bool voluntary = true)
    {
        // 参考规则第 16、27 页。大型底座只能正交平移，每个占格沿同一方向过边。
        if (_offsets.Length > 1 && from.X != to.X && from.Y != to.Y)
            return null;
        // 按每一步出发时的底座判定。跨进区域后，限制从下一步开始生效。
        var delta = new Cell(to.X - from.X, to.Y - from.Y);
        if (voluntary && _blocksExit is not null && before.Any(_blocksExit))
            return null;
        if (voluntary && _directionRegions.Any(region => region.Cells.Overlaps(before) && !region.Steps.Contains(delta)))
            return null;
        if (!StaysInRequiredRegions(before, after)
            || before.Zip(after).Any(pair => !MovementNeighbors(pair.First, before).Contains(pair.Second))
            || ((_offsets.Length > 1 || _forbiddenCells is not null || _massiveInterior is not null) && !CanOccupy(after, leavingOrigin: true)))
            return null;
        if (countSpaces)
            return new(1, 0, 0);

        return EntryPoints([.. after.Except(before)]);
    }

    // 规则参考手册第 11、12、16、19 页。进入才加费，大底座已经压着的格不再算。同一步每类费用只收一次。
    internal MovementCost Entry(MovementFootprint from, MovementFootprint to) =>
        EntryPoints([.. to.Cells().Except(from.Cells())]);

    private MovementCost EntryPoints(Cell[] entered)
    {
        var terrainCost = !_mobile && entered.Any(cell => TerrainAt(cell) == '~') ? _difficultTerrainCost : 1;
        var special = EntryCost(entered);
        var enemy = !_ignoreHostileMovementCost && entered.Any(_hostile.Contains) ? 1 : 0;
        return new((long)(special ?? terrainCost) + enemy, special is null ? Math.Max(0, terrainCost - 1) : 0, enemy);
    }

    private int? EntryCost(Cell[] entered)
    {
        if (_entryCosts is null)
            return null;
        int? cost = null;
        foreach (var cell in entered)
            if (_entryCosts.TryGetValue(cell, out var points))
                cost = Math.Max(cost ?? 0, points);
        return cost;
    }

    // 大底座有一格在区内就算进区。逐步比较底座，防止一条路径先进入再离开。
    private bool StaysInRequiredRegions(Cell[] before, Cell[] after) =>
        _noExitRegions.All(region => !region.Overlaps(before) || region.Overlaps(after));

    private bool CanOccupy(Cell[] cells, bool leavingOrigin = false, bool transitInterior = false)
    {
        // 路过时按机动处理，落地时检查整个底座，包括原本就有机动的棋子。
        if (_restrictTerrainEnd && !leavingOrigin && cells.Any(cell => TerrainAt(cell) is '#' or 'x'))
            return false;
        if (_forbiddenCells?.Overlaps(cells) == true || !transitInterior && _massiveInterior?.Overlaps(cells) == true)
            return false;
        if (cells.Any(cell => TerrainAt(cell) is not ('.' or '~')
            && !AllowTerrain(cell, leavingOrigin)))
            return false;

        // 平移时底座也不能顺着墙或关门滑到边的两侧。
        var footprint = cells.ToHashSet();
        foreach (var cell in cells)
        {
            var right = new Cell(cell.X + 1, cell.Y);
            var below = new Cell(cell.X, cell.Y + 1);
            if ((footprint.Contains(right) && !Neighbors(cell, cells, leavingOrigin, allowStartingEdges: true).Contains(right))
                || (footprint.Contains(below) && !Neighbors(cell, cells, leavingOrigin, allowStartingEdges: true).Contains(below)))
                return false;
        }

        return true;
    }

    private char TerrainAt(Cell cell) => cell.X >= 0 && cell.X < _width && cell.Y >= 0 && cell.Y < _height
        && cell.Y < _terrain.Length && cell.X < _terrain[cell.Y].Length ? _terrain[cell.Y][cell.X] : '_';

    // 修正结束时允许棋子从原占格走出。新落点仍须满足普通移动规则。
    private bool AllowTerrain(Cell cell, bool leavingOrigin) => TerrainAt(cell) is '#' or 'x'
        && (_mobile || leavingOrigin && _startingCells.Contains(cell));

    private IEnumerable<Cell> Neighbors(Cell cell, Cell[] footprint, bool leavingOrigin = true,
        bool allowStartingEdges = false) =>
        _geometry.StepNeighbors(cell,
            id => _terrainEdges.Contains(id) || (allowStartingEdges && leavingOrigin && _startingTerrainEdges.Contains(id))
                || _ignoreEdge?.Invoke(id, footprint) == true,
            point => AllowTerrain(point, leavingOrigin));

    private IEnumerable<Cell> MovementNeighbors(Cell cell, Cell[] footprint)
    {
        var local = Neighbors(cell, footprint);
        return _movementLinks is null ? local : local.Union(_movementLinks[cell].Where(destination =>
            TerrainAt(destination) is '.' or '~' || AllowTerrain(destination, leavingOrigin: true)));
    }

    private Cell[] Footprint(Cell anchor) =>
        _offsets.Select(offset => new Cell(anchor.X + offset.X, anchor.Y + offset.Y)).ToArray();

    internal bool MustStop(MovementFootprint at) => _blocksExit is not null && at.Cells().Any(_blocksExit);

    internal bool CanEnd(Cell anchor) => CanEnd(Footprint(anchor));

    internal bool CanEnd(Cell[] cells)
    {
        return !cells.Any(_blockedEnd.Contains) && _noStopCells?.Overlaps(cells) != true && CanOccupy(cells);
    }

    private static Cell[] BuildPath(Cell cell, Dictionary<Cell, PathNode> reached)
    {
        var path = new Stack<Cell>();
        while (reached[cell].Previous is { } previous)
        {
            path.Push(cell);
            cell = previous;
        }
        return path.ToArray();
    }

    private readonly record struct PathNode(int Cost, Cell? Previous, bool CanEnd, int DifficultExtra = 0, int EnemyExtra = 0);
}

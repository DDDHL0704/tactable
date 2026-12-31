using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Stories;

namespace Tactable.Server.Table;

internal static partial class TableGeometry
{
    public static bool IsDeployableTerrain(char terrain) => terrain is '.' or '~';

    public static string[] Terrain(BoardState board, PackageDef package, FigureView? actor,
        bool moving = false, string? ignoredTokenId = null, string? ignoredTargetTokenId = null)
    {
        var map = board.Map;
        var cells = new Dictionary<Cell, char>();

        // 先叠公开标记，再应用该棋子的例外。标记叠放时取最强的阻挡。
        foreach (var token in board.Tokens)
        {
            if (token.Id == ignoredTokenId || token.Id == ignoredTargetTokenId
                || TokenTerrain(board, package, token) is not { } terrain
                || !PackageValidation.IsPlayableCell(map, token.X, token.Y))
                continue;

            var cell = new Cell(token.X, token.Y);
            var previous = cells.GetValueOrDefault(cell, map.Terrain[cell.Y][cell.X]);
            if (TerrainRank(terrain[0], moving) > TerrainRank(previous, moving))
                cells[cell] = terrain[0];
        }

        foreach (var rule in map.TerrainOverrides ?? [])
        {
            if ((!rule.MovementOnly || moving) && Matches(board, actor, rule))
                foreach (var cell in rule.Cells)
                    cells[new(cell[0], cell[1])] = rule.Terrain[0];
        }

        if (cells.Count == 0)
            return map.Terrain;
        var rows = (string[])map.Terrain.Clone();
        foreach (var row in cells.GroupBy(item => item.Key.Y))
        {
            var text = rows[row.Key].ToCharArray();
            foreach (var (cell, terrain) in row)
                text[cell.X] = terrain;
            rows[row.Key] = new string(text);
        }
        return rows;
    }

    public static string? TokenTerrain(BoardState board, PackageDef package, TokenView token) =>
        token.FaceUp && (board.Story is null || StoryVisibility.CanSeeToken(board.Story, token.Id, null))
            ? token.Terrain ?? package.Tokens.FirstOrDefault(def => def.Id == token.DefId)?.Terrain : null;

    public static Func<string, IReadOnlyList<Cell>, bool>? TraversalOverride(BoardState board, FigureView? actor,
        bool moving)
    {
        var passages = new Dictionary<string, Cell[]?>(StringComparer.Ordinal);
        foreach (var edge in board.Map.Edges)
        {
            var rules = (edge.PassThrough ?? []).Where(rule => (moving || !rule.MovementOnly) && (rule.OpenForAll || Matches(board, actor, rule))
                && (rule.TokenDefIds is null || HasMatchingEdgeTokens(board, edge.Id, rule.TokenDefIds))).ToArray();
            if (rules.Length == 0)
                continue;
            // 只合并显式同组门段的相邻格。每段本身能否通行仍单独检查。
            var adjacent = rules.Any(rule => rule.AdjacentGroup is not null)
                    ? board.Map.Edges.Where(other => other.Id == edge.Id || other.PassThrough?.Any(candidate =>
                        candidate.AdjacentGroup is { } group && rules.Any(rule => rule.AdjacentGroup == group)) == true)
                        .SelectMany(other => EdgeCells(other.Id)).Distinct().ToArray()
                    : EdgeCells(edge.Id);
            // 寻路时移动者在棋盘上仍停在起点。只固定旁人的判定，移动者用每步出发时的底座。
            if (rules.Any(rule => !rule.Adjacent || rule.OpenForAll && board.Figures.Any(figure =>
                    (!moving || actor?.Id != figure.Id) && figure is { Defeated: false, X: not null, Y: not null }
                    && Matches(board, figure, rule)
                    && Cells(figure, board.Map.Width, board.Map.Height).Any(adjacent.Contains))))
                passages[edge.Id] = null;
            else if (rules.Any(rule => !rule.OpenForAll || moving && actor is not null && Matches(board, actor, rule)))
                passages[edge.Id] = adjacent;
        }

        return passages.Count == 0 ? null : (id, footprint) =>
            passages.TryGetValue(id, out var adjacent) && (adjacent is null || footprint.Any(adjacent.Contains));
    }

    private static bool Matches(BoardState board, FigureView? actor, TerrainScope rule) =>
        (rule.Seat is null || actor?.Owner == rule.Seat)
        && (rule.UnitDefIds is null || actor is not null && rule.UnitDefIds.Contains(actor.UnitDefId))
        && (rule.TrackerId is null || board.Trackers.Any(tracker => tracker.Value >= rule.MinValue
            && (tracker.Id == rule.TrackerId && tracker.Owner is null
                // 双方各一份的计数器看发起棋子那一方的。
                || actor is not null && tracker.Owner == actor.Owner && tracker.Id == $"{rule.TrackerId}-{actor.Owner}")));

    private static bool HasMatchingEdgeTokens(BoardState board, string edgeId, string[] tokenDefIds)
    {
        // 双方共用地图边。暗置标记不能通过测量或寻路暴露。
        var cells = EdgeCells(edgeId);
        return tokenDefIds.Any(defId => cells.All(cell => board.Tokens.Any(token =>
            token.DefId == defId && token.X == cell.X && token.Y == cell.Y && token.FaceUp
            && (board.Story is null || StoryVisibility.CanSeeToken(board.Story, token.Id, null)))));
    }

    // 与指定格共边、但被墙隔开的格。
    internal static HashSet<Cell> CellsAcrossWall(BoardState board, IEnumerable<Cell> cells)
    {
        var from = cells.ToHashSet();
        return board.Map.Edges.Where(edge => edge.Kind == "wall").Select(edge => EdgeCells(edge.Id))
            .Where(pair => pair.Any(from.Contains)).SelectMany(pair => pair).Where(cell => !from.Contains(cell)).ToHashSet();
    }

    private static Cell[] EdgeCells(string id)
    {
        var pair = id[2..].Split(',');
        var x = int.Parse(pair[0]);
        var y = int.Parse(pair[1]);
        return [new(x, y), id[0] == 'h' ? new(x, y - 1) : new(x - 1, y)];
    }

    private static int TerrainRank(char terrain, bool moving) => terrain switch
    {
        '#' => 3,
        'x' when moving => 2,
        '~' => 1,
        _ => 0
    };
}

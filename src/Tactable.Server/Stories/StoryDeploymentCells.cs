using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Stories;

internal static class StoryDeploymentCells
{
    // 携带关系先记在棋盘上，投影时才会填进标记。
    internal static bool OnGround(BoardState board, TokenView token) =>
        token.CarrierFigureId is null && !board.Interaction.Carriers.ContainsKey(token.Id);

    public static StoryMapStage? CurrentStage(RoomState room, BoardState board)
    {
        if (board.Story is not { } story)
            return null;
        var scenario = room.Package.Scenarios.Single(scenario => scenario.Id == room.ScenarioId);
        var map = room.Package.Maps.Single(map => map.Id == scenario.MapId);
        return scenario.Script?.FindMapStage(story.MapStageId, map);
    }

    public static HashSet<Cell>? AllowedCells(StoryMapStage? stage, BoardState board, FigureView figure)
    {
        // 没有适用区域时不限制。明确给出空区域时，该阶段没有合法落格。
        var areas = stage?.Regions?.Where(region => StoryMapReveal.IsVisible(region, board.Story)
            && region.DeploymentUnitDefIds?.Contains(figure.UnitDefId) == true
            && !(region.DeploymentExemptMobile && EffectRuntime.IsMobile(board, figure))).ToArray();
        return areas is { Length: > 0 }
            ? areas.SelectMany(region => region.Cells).Select(cell => new Cell(cell[0], cell[1])).ToHashSet()
            : null;
    }

    public static HashSet<Cell>? NearHeroes(RoomState room, BoardState board, FigureView figure)
    {
        if (board.Story is not { } story
            || room.Package.Scenarios.Single(item => item.Id == room.ScenarioId).Script?.OptionalDeploymentMinHeroDistance
                is not { } minimum)
            return null;

        var geometry = TableGeometry.For(board, room.Package);
        var blocked = new HashSet<Cell>();
        var terrain = ActionEngine.IsMassive(room, figure) || EffectRuntime.IsMobile(board, figure)
            ? TableGeometry.Terrain(board, room.Package, actor: null) : null;
        foreach (var hero in board.Figures.Where(f => story.HeroGroups.Contains(f.GroupId) && StatusDeployment.IsOnMap(f)))
        {
            var source = MeasureTarget.ForFigure(hero.Id);
            blocked.UnionWith(geometry.CellsByDistance(source).TakeWhile(step => step.Distance < minimum)
                .Select(step => step.Cell));
            // 机动或巨型棋子可占用阻挡格。该格只能作数格终点，不能让距离穿过它。
            if (terrain is null)
                continue;
            for (var y = 0; y < terrain.Length; y++)
            for (var x = 0; x < terrain[y].Length; x++)
                if (terrain[y][x] == '#' && geometry.Distance(source, MeasureTarget.ForMobileObject(new(x, y))) < minimum)
                    blocked.Add(new(x, y));
        }
        return blocked;
    }

    public static StoryRegion[] ResolveRegions(StoryMapStage? stage, BoardState board)
    {
        return (stage?.Regions ?? []).Where(region => StoryMapReveal.IsVisible(region, board.Story)).Select(region => region.TokenDefId is { } defId && board.Story is { } story
            ? region with
            {
                Cells = region.Cells.Concat(board.Tokens.Where(token => token.DefId == defId && token.FaceUp
                        && OnGround(board, token)
                        && StoryVisibility.CanSeeToken(story, token.Id, null)
                        && PackageValidation.IsPlayableCell(board.Map, token.X, token.Y))
                    .Select(token => new[] { token.X, token.Y }))
                    .DistinctBy(cell => (cell[0], cell[1])).ToArray()
            }
            : region).ToArray();
    }

    public static HashSet<Cell> ActivePoints(RoomState room, BoardState board, string seat)
    {
        if (board.Story is not { } story)
            return [];
        var cells = ResolveRegions(CurrentStage(room, board), board)
            .Where(region => region.Deployment?.Seat == seat && story.ActiveRegions.Contains(region.Id))
            .SelectMany(region => region.Cells)
            .Select(cell => new Cell(cell[0], cell[1])).ToHashSet();
        cells.UnionWith(FromTokens(board, room.Package, seat));
        return cells;
    }

    public static Cell[] FromTokens(BoardState board, PackageDef package, string seat)
    {
        var definitions = package.Tokens.Where(definition => definition.EdgeDeploymentSeat == seat)
            .Select(definition => definition.Id).ToHashSet();
        var story = board.Story;
        if (definitions.Count == 0 || story is null)
            return [];

        var candidates = board.Tokens.Where(token => token.DefId is { } id && definitions.Contains(id)
                && token.FaceUp && OnGround(board, token) && StoryVisibility.CanSeeToken(story, token.Id, null))
            .Select(token => new Cell(token.X, token.Y)).ToHashSet();
        if (candidates.Count == 0)
            return [];
        var outerCells = OuterCells(board.Map);
        return [.. candidates.Where(outerCells.Contains)];
    }

    private static HashSet<Cell> OuterCells(MapDef map)
    {
        Cell[] offsets = [new(1, 0), new(0, 1), new(-1, 0), new(0, -1)];
        var outerCells = new HashSet<Cell>();
        // 带一圈空白格从外向内找外缘，避免把地图中间的封闭空洞当成外缘。
        var seen = new HashSet<Cell> { new(-1, -1) };
        var pending = new Queue<Cell>(seen);
        while (pending.TryDequeue(out var cell))
        {
            foreach (var offset in offsets)
            {
                var next = new Cell(cell.X + offset.X, cell.Y + offset.Y);
                if (next.X < -1 || next.X > map.Width || next.Y < -1 || next.Y > map.Height || !seen.Add(next))
                    continue;
                if (PackageValidation.IsPlayableCell(map, next.X, next.Y))
                    outerCells.Add(next);
                else
                    pending.Enqueue(next);
            }
        }
        return outerCells;
    }
}

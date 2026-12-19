using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal static partial class TableGeometry
{
    public static BoardGeometry For(BoardState board, PackageDef package, FigureView? actor = null,
        string? ignoredTokenId = null, string? ignoredTargetTokenId = null, bool ignoreTerrain = false)
    {
        var map = board.Map;
        var settings = package.Settings?.Geometry;
        var massiveUnits = package.Units.Where(unit => unit.Massive).Select(unit => unit.Id).ToHashSet();
        var figures = board.Figures.Where(figure => !figure.Defeated && figure.X is not null && figure.Y is not null)
            .Select(figure => new Figure(figure.Id, figure.Owner, Cells(figure, map.Width, map.Height))
            {
                Incapacitated = figure.IsIncapacitated, Mobile = EffectRuntime.IsMobile(board, figure),
                Massive = massiveUnits.Contains(figure.UnitDefId)
            });

        // 以前保存的内容包可能带有旧版契约的占位值。
        var diagonal = settings?.Diagonal == "bothRoutes" ? "bothRoutes" : "oneRoute";
        var ignoresEdge = TraversalOverride(board, actor);
        var footprint = actor is { X: not null, Y: not null } && ignoresEdge is not null
            ? Cells(actor, map.Width, map.Height) : [];
        // 忽略地形时仍沿地图上的格子计距，墙和关闭的门照常阻挡。
        var terrain = ignoreTerrain
            ? map.Terrain.Select(row => new string(row.Select(cell => cell == '_' ? '_' : '.').ToArray())).ToArray()
            : Terrain(board, package, actor, ignoredTokenId: ignoredTokenId, ignoredTargetTokenId: ignoredTargetTokenId);
        return new(map.Width, map.Height, terrain,
            map.Edges.Where(edge => (!ignoreTerrain || edge.Kind is not ("blocking" or "impassable"))
                    && ignoresEdge?.Invoke(edge.Id, footprint) != true)
                .Select(edge => new MapEdge(edge.Id, edge.Kind, edge.Open)), figures,
            new(diagonal, settings?.BlockLosCorners ?? true, settings?.AllowLosGrazing ?? true));
    }

    internal static string? TokenController(RoomState room, BoardState board, TokenView token, BoardGeometry geometry)
    {
        if (board.Interaction.Carriers.ContainsKey(token.Id))
            return null;
        var target = TokenEndpoint(room, board, token);
        var nearby = board.Figures.Where(figure => EffectRuntime.InPlay(figure) && !figure.IsIncapacitated
            && geometry.Distance(target, MeasureTarget.ForFigure(figure.Id)) is <= 1
            && !EffectRuntime.ControlBlocked(room, board, figure))
            .Select(figure => MissionAffiliation.Seat(room.Package, figure))
            .OfType<string>().Distinct().Take(2).ToArray();
        return nearby.Length == 1 ? nearby[0] : null;
    }

    public static MeasureTarget TokenEndpoint(RoomState room, BoardState board, TokenView token)
    {
        var cell = new Cell(token.X, token.Y);
        var mobile = MissionInteractions.TokenRef(board, token.Id) is { } reference
            && room.Package.Scenarios.Single(scenario => scenario.Id == room.ScenarioId)
                .Script?.MobileDistanceEndpointRefs?.Contains(reference) == true;
        return mobile ? MeasureTarget.ForMobileObject(cell) : MeasureTarget.At(cell);
    }

    public static MeasureTarget Target(BoardState board, JsonElement value, string? seat)
    {
        var input = new OperationInput(value);
        var figureId = input.OptionalText("figureId");
        var x = input.OptionalInt("x");
        var y = input.OptionalInt("y");
        if (figureId is not null && x is null && y is null)
        {
            if (board.Figures.All(figure => figure.Id != figureId || !StoryVisibility.CanSeeGroup(board, figure.GroupId, seat)))
                throw new OperationError("找不到棋子");
            return MeasureTarget.ForFigure(figureId);
        }

        if (figureId is null && x is { } left && y is { } top
            && left >= 0 && left < board.Map.Width && top >= 0 && top < board.Map.Height)
        {
            return MeasureTarget.At(new Cell(left, top));
        }

        throw new OperationError("测量点须为棋子或地图内坐标");
    }

    private static Cell[] Cells(FigureView figure, int mapWidth, int mapHeight)
    {
        var left = figure.X!.Value;
        var top = figure.Y!.Value;
        var width = Math.Min(figure.W, mapWidth - left);
        var height = Math.Min(figure.H, mapHeight - top);
        return (from x in Enumerable.Range(left, width)
                from y in Enumerable.Range(top, height)
                select new Cell(x, y)).ToArray();
    }
}

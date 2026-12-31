using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal static partial class TableGeometry
{
    public static BoardGeometry For(BoardState board, PackageDef package, FigureView? actor = null,
        string? ignoredTokenId = null, string? ignoredTargetTokenId = null, bool ignoreTerrain = false)
    {
        var map = board.Map;
        var settings = package.Settings?.Geometry;
        var companions = board.Groups.Where(group => group.IsCompanion).Select(group => group.Id).ToHashSet();
        var massiveUnits = package.Units.Where(unit => unit.Massive).Select(unit => unit.Id).ToHashSet();
        var figures = board.Figures.Where(figure => !figure.Defeated && figure.X is not null && figure.Y is not null)
            .Select(figure => new Figure(figure.Id, figure.Owner, Cells(figure, map.Width, map.Height))
            {
                Incapacitated = figure.IsIncapacitated, Mobile = EffectRuntime.IsMobile(board, figure),
                Companion = companions.Contains(figure.GroupId), Massive = massiveUnits.Contains(figure.UnitDefId)
            });

        // 以前保存的内容包可能带有旧版契约的占位值。
        var diagonal = settings?.Diagonal == "bothRoutes" ? "bothRoutes" : "oneRoute";
        var ignoresEdge = TraversalOverride(board, actor, moving: false);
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
            new(diagonal, settings?.BlockLosCorners ?? true, settings?.AllowLosGrazing ?? true),
            GroundCells(board, package, def => def.BlocksSight), GroundCells(board, package, def => def.BlocksDistance),
            map.LookoutCells?.Select(cell => new Cell(cell[0], cell[1])),
            GroundCells(board, package, def => def.CountsAsFigure && !def.TransparentToSight));
    }

    internal static IEnumerable<Cell>? GroundCells(BoardState board, PackageDef package, Func<TokenDef, bool> applies,
        string? ignoredTokenId = null)
    {
        var blockingIds = package.Tokens.Where(applies).Select(def => def.Id).ToHashSet();
        return blockingIds.Count == 0 ? null : board.Tokens.Where(token =>
                token.Id != ignoredTokenId && token.FaceUp && token.DefId is { } id && blockingIds.Contains(id)
                && token.CarrierFigureId is null && !board.Interaction.Carriers.ContainsKey(token.Id)
                && (board.Story is null || StoryVisibility.CanSeeToken(board.Story, token.Id, null)))
            .Select(token => new Cell(token.X, token.Y));
    }

    internal static HashSet<Cell>? NeutralCells(BoardState board, PackageDef package, string? ignoredTokenId = null) =>
        GroundCells(board, package, def => def.CountsAsFigure, ignoredTokenId)?.ToHashSet();

    internal static string? TokenController(RoomState room, BoardState board, TokenView token, BoardGeometry geometry)
    {
        if (board.Interaction.Carriers.ContainsKey(token.Id))
            return null;
        if (board.Effects.TerminalController is { } owner && SkirmishCommandCards.IsTerminal(room, board, token))
            return owner;
        var target = TokenEndpoint(room, board, token);
        // 对两席都敌对的任务单位只争夺控制，自己没有领取收益的座位。
        if (GroundCells(board, room.Package, def => def.HostileFigure)?.Any(cell =>
                geometry.IsWithin(target, MeasureTarget.At(cell), 1)) == true)
            return null;
        return Controller(room, board, "token", token.Id,
            figure => geometry.IsWithin(target, MeasureTarget.ForFigure(figure.Id), 1));
    }

    internal static string? RegionController(RoomState room, BoardState board, StoryRegion region)
    {
        // 规则参考手册第 9 页。区域只看底座实际占格，相邻的棋子不算。
        var cells = region.Cells.Select(point => new Cell(point[0], point[1])).ToHashSet();
        if (GroundCells(board, room.Package, def => def.HostileFigure)?.Any(cells.Contains) == true)
            return null;
        return Controller(room, board, "tile", region.Id, figure => BoardActions.OccupiedCells(board, figure).Any(cells.Contains));
    }

    private static string? Controller(RoomState room, BoardState board, string kind, string id,
        Func<FigureView, bool> participates)
    {
        var participants = board.Figures.Where(figure => figure.Owner is "p1" or "p2"
            && EffectRuntime.InPlay(figure) && !figure.IsIncapacitated && participates(figure)
            && !EffectRuntime.ControlBlocked(room, board, figure))
            .Select(figure => MissionAffiliation.Seat(room.Package, figure))
            .OfType<string>();
        // 先排除不能参与控制的棋子，再按实例扣减。剩余人数只判断是否为零，不比较多数。
        var seats = participants.GroupBy(seat => seat)
            .Where(group => group.Count() > board.Effects.ControlReductions.Count(r =>
                r.Kind == kind && r.Id == id && r.Seat == group.Key))
            .Select(group => group.Key).ToArray();
        return seats.Length == 1 ? seats[0] : null;
    }

    public static MeasureTarget TokenEndpoint(RoomState room, BoardState board, TokenView token)
    {
        var cell = new Cell(token.X, token.Y);
        // 遭遇战任务会把标记摆在阻挡格上，旁边的棋子要能互动和控制。只作量距端点，阻挡格本身仍不能穿过。
        if (room.Mode == "skirmish")
            return MeasureTarget.ForMobileObject(cell);
        var mobile = MissionInteractions.TokenRef(board, token.Id) is { } reference
            && room.Package.Scenarios.Single(scenario => scenario.Id == room.ScenarioId)
                .Script?.MobileDistanceEndpointRefs?.Contains(reference) == true;
        return mobile ? MeasureTarget.ForMobileObject(cell) : MeasureTarget.ForObject(cell);
    }

    internal static MeasureTarget ObjectSightEndpoint(RoomState room, BoardState board, TokenView token)
    {
        var cell = new Cell(token.X, token.Y);
        var enabled = MissionInteractions.TokenRef(board, token.Id) is { } reference
            && room.Package.Scenarios.Single(scenario => scenario.Id == room.ScenarioId)
                .Script?.ObjectSightEndpointRefs?.Contains(reference) == true;
        return enabled ? MeasureTarget.ForMobileObject(cell, allowSight: true, objectId: token.Id)
            : MeasureTarget.ForObject(cell, token.Id);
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

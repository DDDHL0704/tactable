using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    private const string InvalidLanding = "有棋子或标记物在新地图外，请指定位置或收起";

    internal static int[]? ScriptedTokenLanding(StoryState story, StoryAction action, string tokenId) =>
        story.Tokens.GetValueOrDefault(tokenId)?.Ref is { } reference
            ? action.TokenLandings?.GetValueOrDefault(reference) : null;

    // 预览只检查棋子重叠，不执行换图、剧情和标记物迁移。跨界底座整体留在原地。
    private bool OffsetClear(string eventId)
    {
        var action = script.Events.Single(item => item.Id == eventId).Actions![0];
        var region = CurrentStage.Regions?.SingleOrDefault(item => item.Id == action.OffsetRegionId);
        if (region is null || state.MapStageId == action.StageId)
            return false;
        var cells = region.Cells.Select(cell => (cell[0], cell[1])).ToHashSet();
        var occupied = new HashSet<(long, long)>();
        foreach (var figure in board.Figures)
        {
            if (figure.X is not { } x || figure.Y is not { } y)
                continue;
            var footprint = Footprint(figure, x, y).ToArray();
            var shift = footprint.All(cells.Contains);
            foreach (var (column, row) in footprint)
            {
                var point = shift ? OffsetPoint(action, column, row) : (column, row);
                if (!occupied.Add(point))
                    return false;
            }
        }
        return true;
    }

    private static (long X, long Y) OffsetPoint(StoryAction action, int x, int y, int width = 1, int height = 1)
    {
        var dx = (long)action.Offset[0].GetInt32();
        var dy = (long)action.Offset[1].GetInt32();
        // 顺时针时底座左下格变成新左上格，逆时针时取右上格。
        return action.OffsetRotation switch
        {
            90 => (dx - y - height + 1, dy + x),
            -90 => (dx + y, dy - x - width + 1),
            _ => (dx + x, dy + y)
        };
    }

    private StoryLog SwitchMap(StoryAction action, JsonElement mapMoves)
    {
        var id = action.StageId!;
        var reset = action.Reset == true;
        if (id == state.MapStageId)
            throw new OperationError("已经在这个地图阶段");

        var target = id == StoryMapStage.Initial
            ? script.FindMapStage(id, room.Package.Maps.Single(map => map.Id ==
                room.Package.Scenarios.Single(scenario => scenario.Id == room.ScenarioId).MapId))!
            : script.FindMapStage(id, board.Map) ?? throw new OperationError("找不到地图阶段");

        var revealed = reset ? [] : (target.Regions ?? []).Where(region => region.Hidden
            && state.RevealedRegions.Contains(region.Id)
            && CurrentStage.Regions?.Any(previous => previous.Id == region.Id && previous.Hidden) == true)
            .Select(region => region.Id).ToHashSet();
        var targetMap = StoryMapReveal.Apply(target, revealed);

        var moves = new OperationInput(mapMoves);
        if (mapMoves.ValueKind != JsonValueKind.Undefined)
        {
            var expected = moves.Property("seq");
            if (expected.ValueKind != JsonValueKind.Number || !expected.TryGetInt64(out var value))
                throw OperationInput.Missing("mapMoves.seq");
            if (value != room.Seq)
                throw new OperationError("桌面已更新，请重新指定落点");
        }

        var offsetCells = SourceCells(action.OffsetRegionId, "当前地图找不到平移区域");
        var stowTokenCells = SourceCells(action.StowTokensInRegionId, "当前地图找不到标记物收起区域");
        var departingCells = SourceCells(action.DepartingRegionId, "当前地图找不到离场区域");
        var departingLandings = action.DepartingLandingRegionId is { } landingRegionId
            ? RegionCells(target, landingRegionId, "目标地图找不到离场棋子的落点区域") : null;
        var adjustments = action.OwnerAdjustments ?? action.FactionAdjustments;
        if (adjustments?.Values.Any(adjustment => adjustment.Damage < 0 || adjustment.Strain < 0) == true)
            throw new OperationError("换图前的伤害和疲劳不能为负数");

        HashSet<(int, int)>? SourceCells(string? regionId, string error) =>
            regionId is null ? null : RegionCells(CurrentStage, regionId, error);

        static HashSet<(int X, int Y)> RegionCells(StoryMapStage stage, string regionId, string error)
        {
            var region = stage.Regions?.SingleOrDefault(region => region.Id == regionId)
                ?? throw new OperationError(error);
            return region.Cells.Select(cell => (cell[0], cell[1])).ToHashSet();
        }

        (long X, long Y) ShiftedLanding(int x, int y, bool applyOffset, int width = 1, int height = 1)
            => applyOffset && !reset && action.Offset.ValueKind == JsonValueKind.Array
                ? OffsetPoint(action, x, y, width, height) : (x, y);

        (int X, int Y)? DefaultLanding((long X, long Y) point) =>
            !reset && point.X >= 0 && point.X < targetMap.Width && point.Y >= 0 && point.Y < targetMap.Height
                ? ((int)point.X, (int)point.Y) : null;

        // 旧图的标记还未迁移，只用目标地图和该棋子的地形规则判断落点。
        var landingBoard = board with { Map = targetMap, Tokens = [] };
        var interior = room.Mode == "campaign"
            ? targetMap.InteriorCells?.Select(cell => (cell[0], cell[1])).ToHashSet() : null;
        var figureTerrains = new Dictionary<string, (string[] Rows, bool Mobile)>();
        bool ValidFigureLanding(FigureView figure, (int X, int Y) point, bool allowInterior = false)
        {
            if (!PackageValidation.IsPlayableCell(targetMap, point.X, point.Y)
                || figure.W > target.Map.Width - point.X || figure.H > target.Map.Height - point.Y)
                return false;
            var footprint = Footprint(figure, point.X, point.Y);
            var massive = ActionEngine.IsMassive(room, figure);
            if (massive && !allowInterior && interior?.Overlaps(footprint) == true && !ActionEngine.HasMassiveInteriorPermission(board, figure))
                return false;
            if (!action.NearestLanding)
                return footprint.All(cell => PackageValidation.IsPlayableCell(targetMap, cell.X, cell.Y));

            if (!figureTerrains.TryGetValue(figure.Id, out var terrain))
                figureTerrains[figure.Id] = terrain = (TableGeometry.Terrain(landingBoard, room.Package, figure, moving: true),
                    massive || EffectRuntime.IsMobile(board, figure));

            return footprint.All(cell => PackageValidation.IsPlayableCell(targetMap, cell.X, cell.Y)
                && (terrain.Mobile || TableGeometry.IsDeployableTerrain(terrain.Rows[cell.Y][cell.X])));
        }

        var occupied = new HashSet<(int X, int Y)>();

        (int X, int Y)? NearestFigureLanding(FigureView figure, (long X, long Y) origin, HashSet<(int, int)>? region,
            bool allowInterior = false)
        {
            var cells = region is null ? Enumerable.Range(0, target.Map.Height).SelectMany(row =>
                Enumerable.Range(0, target.Map.Width).Select(column => (X: column, Y: row))) : region;
            var candidates = cells
                .Where(point => ValidFigureLanding(figure, point, allowInterior)
                    && Footprint(figure, point.X, point.Y).All(cell => !occupied.Contains(cell)
                        && (region is null || region.Contains(cell))))
                .OrderBy(point => Math.Max(Math.Abs(point.X - origin.X), Math.Abs(point.Y - origin.Y)))
                .ThenBy(point => point.Y).ThenBy(point => point.X);
            return candidates.Cast<(int X, int Y)?>().FirstOrDefault();
        }

        (int X, int Y)? NearestTokenLanding(long x, long y) =>
            Enumerable.Range(0, target.Map.Height).SelectMany(row =>
                Enumerable.Range(0, target.Map.Width).Select(column => (X: column, Y: row)))
            .Where(point => PackageValidation.IsPlayableCell(targetMap, point.X, point.Y))
            .OrderBy(point => Math.Max(Math.Abs(point.X - x), Math.Abs(point.Y - y)))
            .ThenBy(point => point.Y).ThenBy(point => point.X)
            .Select(point => ((int X, int Y)?)point).FirstOrDefault();

        var placedFigures = board.Figures.Where(figure => figure.X is not null && figure.Y is not null).ToArray();
        var figureMoves = ReadMoves(moves, "figures", "figureId", placedFigures.Select(figure => figure.Id).ToHashSet(), "棋子");
        var tokenMoves = ReadMoves(moves, "tokens", "tokenId", board.Tokens.Select(token => token.Id).ToHashSet(), "标记物");

        var landings = new List<(FigureView Figure, (long X, long Y) Origin, (int X, int Y)? Cell, bool Explicit,
            HashSet<(int, int)>? Region)>();
        foreach (var original in placedFigures)
        {
            var figure = original;
            var x = figure.X!.Value;
            var y = figure.Y!.Value;
            var departing = departingCells?.Overlaps(Footprint(figure, x, y)) == true;
            var adjustment = departing ? AdjustForDeparture(figure) : null;
            if (adjustment is not null)
            {
                FigureDamage.AdjustFromStory(batch!, figure, adjustment.Damage, adjustment.Strain, [], [], null);
                figure = board.Figures.First(item => item.Id == figure.Id);
                if (figure.X is null || figure.Y is null)
                    continue;
                x = figure.X.Value;
                y = figure.Y.Value;
            }
            var region = departing ? departingLandings : null;
            // 离场棋子先让保留段的棋子占位，再从平移坐标找下一段的最近空格。
            var shift = region is not null || offsetCells is null || Footprint(figure, x, y).All(offsetCells.Contains);
            var origin = ShiftedLanding(x, y, shift, figure.W, figure.H);
            if (shift && action.OffsetRotation is not null)
                figure = figure with { W = figure.H, H = figure.W };
            var explicitMove = figureMoves.TryGetValue(figure.Id, out var move);
            var cell = explicitMove ? move : region is null ? DefaultLanding(origin) : null;
            landings.Add((figure, origin, cell, explicitMove, region));
        }

        StoryFactionAdjustment? AdjustForDeparture(FigureView figure)
        {
            if (action.OwnerAdjustments is not null)
                return MissionAffiliation.Seat(room.Package, figure) is { } seat
                    ? action.OwnerAdjustments.GetValueOrDefault(seat) : null;
            return MissionAffiliation.Faction(room.Package, figure) is { } faction
                ? action.FactionAdjustments?.GetValueOrDefault(faction) : null;
        }

        // 先保留原地和平移落点，再检查手动落点，最后逐枚找最近空位。
        var placed = new Dictionary<string, (int X, int Y)>();
        foreach (var (figure, _, cell, explicitMove, region) in landings.OrderBy(landing =>
            landing.Explicit ? 2 : landing.Cell == (landing.Figure.X, landing.Figure.Y) ? 0 : 1))
        {
            if (cell is not { } point || !ValidFigureLanding(figure, point))
            {
                if (explicitMove ? cell is not null : !reset && !action.NearestLanding)
                    throw new OperationError(InvalidLanding);
                continue;
            }

            var footprint = Footprint(figure, point.X, point.Y).ToArray();
            if (region is not null && !footprint.All(region.Contains))
                throw new OperationError("棋子的完整底座必须在目标落点区域内");
            if (occupied.Overlaps(footprint))
            {
                if (explicitMove || !action.NearestLanding)
                    throw new OperationError("落点被占");
                continue;
            }
            occupied.UnionWith(footprint);
            placed.Add(figure.Id, point);
        }

        var stowed = new List<string>();
        // 只带回这次换图收起的盟友，不能把更早离场的棋子从备战区带回。
        state.StowedOpeningAllies.Clear();
        foreach (var (figure, origin, _, explicitMove, region) in landings)
        {
            (int X, int Y)? cell = placed.TryGetValue(figure.Id, out var point) ? point : null;
            if (cell is null && !reset && !explicitMove)
            {
                cell = NearestFigureLanding(figure, origin, region);
                if (cell is null)
                {
                    if (!ActionEngine.IsMassive(room, figure))
                        throw new OperationError(InvalidLanding);
                    // 剧本强制换图优先于室内禁入。只放宽本次找位，不给后续移动增加权限。
                    cell = NearestFigureLanding(figure, origin, region, allowInterior: true);
                    if (cell is null)
                        stowed.Add(GroupDisplay.InSentence(room, board, figure));
                }
                if (cell is { } nearest)
                    occupied.UnionWith(Footprint(figure, nearest.X, nearest.Y));
            }
            if (cell is null && (figure.GroupId == state.OpeningAllyGroupId || state.ExtraAllyGroupIds.Contains(figure.GroupId)))
                state.StowedOpeningAllies.Add(figure.Id);
            board.Figures[board.Figures.FindIndex(item => item.Id == figure.Id)] = figure with { X = cell?.X, Y = cell?.Y };
        }

        foreach (var groupId in placedFigures.Select(figure => figure.GroupId).Distinct())
        {
            if (GroupAttachments.OffMap(board, groupId))
                GroupAttachments.ReturnSupply(board, groupId, batch);
        }

        for (var i = board.Tokens.Count - 1; i >= 0; i--)
        {
            var token = board.Tokens[i];
            var point = (token.X, token.Y);
            var origin = ShiftedLanding(token.X, token.Y, offsetCells is null || offsetCells.Contains(point));
            (int X, int Y)? cell = null;
            if (tokenMoves.TryGetValue(token.Id, out var move))
                cell = move;
            else if (ScriptedTokenLanding(state, action, token.Id) is { } landing)
                cell = (landing[0], landing[1]);
            else if (!reset && !(stowTokenCells?.Contains(point) == true && !board.Interaction.Carriers.ContainsKey(token.Id)))
            {
                var destination = DefaultLanding(origin);
                cell = destination is { } candidate && PackageValidation.IsPlayableCell(targetMap, candidate.X, candidate.Y)
                    ? destination
                    : action.NearestLanding ? NearestTokenLanding(origin.X, origin.Y) : null;
                if (cell is null)
                    throw new OperationError(InvalidLanding);
            }
            if (cell is null)
            {
                // 收起只改变布置，避免被剧情当作已拿取或摧毁的标记物。
                board.Tokens.RemoveAt(i);
                state.Tokens.Remove(token.Id);
                continue;
            }
            var (x, y) = cell.Value;
            if (!PackageValidation.IsPlayableCell(targetMap, x, y))
                throw new OperationError(InvalidLanding);
            board.Tokens[i] = token with { X = x, Y = y };
        }

        var previousRegions = Regions;
        var activeRegions = (target.Regions ?? []).Where(region => !reset && region.Deployment is not null
                && previousRegions.Any(previous => previous.Id == region.Id && previous.Deployment is not null)
                ? state.ActiveRegions.Contains(region.Id) : region.Deployment?.Active == true)
            .Select(region => region.Id).ToArray();
        state.ActiveRegions.Clear();
        state.ActiveRegions.UnionWith(activeRegions);
        var previousDoors = Doors;
        state.RevealedRegions.Clear();
        state.RevealedRegions.UnionWith(revealed);
        var targetDoors = StoryMapReveal.VisibleDoors(target, state);
        var keptDoors = reset || action.RestoreDoors ? [] : targetDoors.Where(door =>
            previousDoors.Any(previous => previous.Id == door.Id && previous.EdgeIds.ToHashSet().SetEquals(door.EdgeIds))).ToArray();
        var previousDamage = action.RestoreDoors
            ? board.DoorObjects.ToDictionary(pair => pair.Key, pair => pair.Value.Damage)
            : null;
        board.Map = targetMap with { Edges = SwitchEdges(targetMap, keptDoors) };
        state.PlacedDoors.Clear();
        DoorObjects.Initialize(board, targetDoors, keptDoors.Select(door => door.Id));
        if (previousDamage is not null)
        {
            // 换图使用新阶段的门属性和位置，搬过仍在场的同编号门的伤害。
            foreach (var (doorId, damage) in previousDamage)
            {
                if (board.DoorObjects.TryGetValue(doorId, out var door) && door.Health.HasValue)
                    board.DoorObjects[doorId] = door with { Damage = damage };
            }
        }
        if (reset)
            state.HeroRoles.Clear();
        state.MapStageId = id;
        ClearSignals();
        var text = $"切换到地图「{ContentName.Display(target.Map.Name, target.Map.NameZh)}」";
        if (stowed.Count > 0)
            text += $"。{string.Join("、", stowed)} 没有可用落点，收回备战区";
        return new("map.switch", text);
    }

    private EdgeDef[] SwitchEdges(MapDef target, StoryDoor[] keptDoors)
    {
        var kept = keptDoors.SelectMany(door => door.EdgeIds).ToHashSet();
        var previousEdges = board.Map.Edges.ToDictionary(edge => edge.Id);
        // 旧地图中已拆除的门边不在快照里，切换后也保持拆除。
        return target.Edges.Select(edge => !kept.Contains(edge.Id) ? edge
            : previousEdges.TryGetValue(edge.Id, out var previous) ? previous with { OpenSeats = edge.OpenSeats } : null)
            .OfType<EdgeDef>().ToArray();
    }

    private static Dictionary<string, (int X, int Y)?> ReadMoves(OperationInput moves, string field, string idField,
        HashSet<string> placed, string label)
    {
        var value = moves.Property(field);
        var result = new Dictionary<string, (int X, int Y)?>();
        if (value.ValueKind == JsonValueKind.Undefined)
            return result;
        foreach (var entry in OperationInput.Elements(value, field))
        {
            var input = new OperationInput(entry);
            var id = input.Text(idField);
            if (!placed.Contains(id))
                throw new OperationError($"找不到地图上的{label}");

            var cell = input.Property("cell");
            (int, int)? destination = null;
            if (cell.ValueKind != JsonValueKind.Null)
            {
                if (cell.ValueKind != JsonValueKind.Array || cell.GetArrayLength() != 2
                    || cell[0].ValueKind != JsonValueKind.Number || !cell[0].TryGetInt32(out var x)
                    || cell[1].ValueKind != JsonValueKind.Number || !cell[1].TryGetInt32(out var y))
                    throw OperationInput.Missing("cell");
                destination = (x, y);
            }
            if (!result.TryAdd(id, destination))
                throw new OperationError($"同一{label}只能指定一次落点");
        }
        return result;
    }
}

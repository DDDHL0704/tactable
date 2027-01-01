using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    internal const string PlacementChoiceKind = "story.placeCell";

    private sealed record PlacementFrame(string? EventId, int NextAction, string? Timing, bool OfferChoice,
        string? FollowUpChoiceId = null, JsonElement? MapMoves = null, int EventNumber = 0, string? Reason = null,
        string? ChoiceSeat = null, int? PathIndex = null);
    private sealed record PlacementChoice(PlacementFrame[] Frames, ChoiceContinuation Signals,
        FigureView[] Figures, Cell[] Selected, Cell[] Candidates, Cell? SelectedOrigin = null,
        Dictionary<string, Cell>? GroupOrigins = null);

    private readonly List<PlacementFrame> placementFrames = [];
    private Dictionary<string, Cell>? groupOrigins;

    // 动态部署即便只写了区域或坐标，也要选朝向。开局固定摆位仍按原图。
    private StoryAction WithDeploymentPlacement(StoryAction action, PlacementFrame frame)
    {
        if (batch is null || action.Placement is not null)
            return action;
        if (action.Type == "deploy")
        {
            var definition = script.Setup!.Groups.Single(group => group.Ref == action.GroupRef);
            var cells = action.Cells ?? (action.RegionId is null ? definition.Cells : null);
            var region = action.RegionId ?? definition.RegionId;
            if (cells is null ? region is null : frame.EventId is null)
                return action;
            var size = room.Package.Units.Single(unit => unit.Id == definition.UnitDefId).Size;
            if (size.W != size.H)
                return action with { Cells = cells, RegionId = cells is null ? region : null,
                    Placement = new(definition.Seat) { RegionId = region } };
        }
        if (action.Type == "deploy.reserved" && action.RegionId is { } reservedRegion
            && ReservedGroups(action.ReservationId!).Any(group => board.Figures.Any(f => f.GroupId == group.Id && f.W != f.H)))
            return action with { Placement = new("p1") { RegionId = reservedRegion } };
        return action;
    }

    public void ResumePlacement(string option, JsonElement data)
    {
        var pending = data.Deserialize<PlacementChoice>(Database.Json)!;
        groupOrigins = pending.GroupOrigins;
        RestoreChoiceSignals(pending.Signals);
        placementFrames.AddRange(pending.Frames);
        var frame = placementFrames[^1];
        var actions = frame.EventId is { } id ? script.Events.Single(item => item.Id == id).Actions : script.Setup?.Actions;
        var action = WithDeploymentPlacement(actions![frame.NextAction - 1], frame);
        var selected = pending.Selected;
        var cell = pending.Candidates.Single(cell => PlacementOptionId(cell) == option.Split(':')[0]);
        var turn = option.EndsWith(":turn", StringComparison.Ordinal);
        if (turn && action.Type != "figure.replace")
        {
            var figure = pending.Figures[selected.Length];
            pending.Figures[selected.Length] = figure with { W = figure.H, H = figure.W };
        }
        // 一次推几格写成连着几条逐格推动，选了停下，后面几条就不再问。
        if (action is { Type: "token.move", Placement.PushSpaces: not null } && ObjectToken(action.Ref!) is { } pushed
            && cell == new Cell(pushed.X, pushed.Y))
            placementFrames[^1] = frame with { NextAction = frame.NextAction + FollowingPushes(action).Length };
        var entry = action.Type == "deploy.openWindow"
            ? OpenNearestWindow(action, frame.Timing, cell)
            : action.Type == "figure.replace"
            ? ReplaceFigure(action, frame.Timing, cell, turn)
            : ChoosesDeploymentOrigin(action) && pending.SelectedOrigin is null
            ? ContinuePlacement(action, pending.Figures, selected, frame.Timing, cell)
            : SelectPlacement(action, pending.Figures, cell, ref selected, pending.SelectedOrigin)
                ?? ContinuePlacement(action, pending.Figures, selected, frame.Timing,
                    StartsNextGroup(action, pending.Figures, selected.Length) ? null : pending.SelectedOrigin);
        if (entry is not null)
        {
            RecordAction(frame, entry);
            CheckResult(frame.Timing);
        }

        ResumeActionFrames(pending.Signals.Timing);
    }

    private void ResumeActionFrames(string? originalTiming)
    {
        // 先续跑提出待选的事件，再由内到外续跑调用它的事件。
        while (placementFrames.Count > 0 && !IsEnded && !StoryActionsPaused)
        {
            var frame = placementFrames[^1];
            placementFrames.RemoveAt(placementFrames.Count - 1);
            RunActions(frame);
        }
        var paused = StoryActionsPaused;
        placementFrames.Clear();
        waitingForInsertedActions = false;
        if (paused || state.OpeningRulesPending)
            return;
        if (originalTiming is { } timing)
            RunStoryTiming(timing);
        else
            Check();
    }

    // 紧跟在当前动作后面、同一方继续推同一枚标记的动作。
    private StoryAction[] FollowingPushes(StoryAction action)
    {
        var frame = placementFrames[^1];
        var actions = frame.EventId is { } id ? script.Events.Single(item => item.Id == id).Actions : script.Setup?.Actions;
        return [.. actions!.Skip(frame.NextAction).TakeWhile(next => next is { Type: "token.move", Placement.PushSpaces: not null }
            && next.Ref == action.Ref && next.Placement!.Seat == action.Placement!.Seat)];
    }

    private static string PlacementOptionId(Cell cell) => FormattableString.Invariant($"{cell.X},{cell.Y}");

    private void RecordAction(PlacementFrame frame, StoryLog entry)
    {
        if (batch is not null)
            entry = batch.CaptureLog(entry, frame.PathIndex);
        if (frame.EventId is not { } id)
        {
            logs.Add(entry);
            return;
        }
        var item = script.Events.Single(item => item.Id == id);
        // 逐枚落位会推进操作序号，动作仍属于发起部署的那次事件。旧待选可能没存事件序号。
        var actions = frame.EventNumber > 0
            ? state.Events[frame.EventNumber - 1].Actions
            : state.Events.Last(eventItem => eventItem.Id == id).Actions;
        // 换图日志随地图公开，其余动作按事件的受众投影。
        if (entry.Type != "map.switch")
            entry = entry with { Audience = StoryVisibility.Intersect(entry.Audience, item.Audience) };
        if (!StoryVisibility.CanSeeEvent(item, actions, "p2") && StoryVisibility.CanSeeEvent(item, [entry], "p2"))
            RevealEventTitle(item, frame);
        logs.Add(entry);
        actions.Add(entry);
    }

    // 出现第一条英雄方看得到的动作时，把标题也公开。中途等过选择的，原来那条已经写进房间日志，另补一条给英雄方。
    private void RevealEventTitle(StoryEventDef item, PlacementFrame frame)
    {
        if (EventTitle(item, frame.Timing, frame.Reason, frame.ChoiceSeat) is not { } title)
            return;
        var hidden = title with { Audience = StoryVisibility.Intersect(item.Audience, "p1") };
        var index = logs.FindLastIndex(entry => entry == hidden);
        if (index >= 0)
            logs[index] = title;
        else
            logs.Add(title with { Audience = StoryVisibility.Only("p2") });
    }

    private StoryLog? OpenNearestWindow(StoryAction action, string? timing, Cell? selected = null)
    {
        if (state.DeploymentWindowOpen)
            return new(action.Type, "剧本部署窗口已打开");

        var claim = action.NearestToClaimedTokenRefs!.Select(reference => state.RemovedTokens.GetValueOrDefault(reference)?.Claim)
            .OfType<StoryClaim>().Where(item => item.StageId == state.MapStageId).MaxBy(item => item.Sequence);
        if (claim is null)
            return new(action.Type, "当前地图没有符合条件的认领位置", "p1");

        // 先选部署点，再交给普通窗口处理费用、最近合法落点和关窗续跑。
        var points = Regions.Where(region => action.RegionIds!.Contains(region.Id) && region.Deployment?.Seat == "p1"
                && state.ActiveRegions.Contains(region.Id) && region.Cells.Length > 0)
            .ToLookup(region => new Cell(region.Cells[0][0], region.Cells[0][1]));
        var nearest = TableGeometry.For(board, room.Package).CellsByDistance([new(claim.X, claim.Y)])
            .Where(item => points.Contains(item.Cell)).GroupBy(item => item.Distance).FirstOrDefault()
            ?.Select(item => item.Cell).ToArray() ?? [];
        if (nearest.Length == 0)
            return new(action.Type, "当前没有可达的启用部署点", "p1");
        if (nearest.Length > 1 && selected is null)
        {
            AskPlacement("p1", "用最近的哪个部署点？", [], [], nearest, timing);
            return null;
        }
        return OpenDeploymentWindow(action with { RegionId = points[selected ?? nearest[0]].First().Id });
    }

    private StoryLog? StartPlacement(StoryAction action, string? audience, string? timing)
    {
        groupOrigins = null;
        var placement = action.Placement!;
        if (batch is null || !StoryVisibility.Allows(audience, placement.Seat))
            throw new OperationError("当前事件不能发出放置待选");

        FigureView[] figures = action.Type switch
        {
            "deploy" => PlacementFigures(action.GroupRef!),
            "ally.deploy" => ReservedAllyFigures(action.ReservationId!),
            "deploy.defeated" => ExistingGroupFigures(action).Where(figure => figure.Defeated
                && !figure.IsWithdrawn && !state.EvacuatedFigures.Contains(figure.Id)
                && figure.Owner == placement.Seat).ToArray(),
            "deploy.reserved" => ReservedGroups(action.ReservationId!).SelectMany(group => group.FigureIds
                .Select(id => board.Figures.Find(figure => figure.Id == id))
                .OfType<FigureView>().Where(figure => !figure.Defeated && !figure.IsWithdrawn
                    && !state.EvacuatedFigures.Contains(figure.Id))).ToArray(),
            // 只放回入过场又被换图收起的棋子，还没部署的组不算。
            "figure.place" => board.Figures.Where(figure => (action.OffMapOnly
                    ? !IsDeployed(figure) && state.DeployedFigures.Contains(figure.Id) && !figure.Defeated
                        && !figure.IsWithdrawn && !state.EvacuatedFigures.Contains(figure.Id)
                    : IsDeployed(figure))
                && (action.Selector is { } selector ? SelectsFigure(selector, figure)
                    : figure.Id == interactingFigureId)).ToArray(),
            "hero.place" => board.Figures.Where(figure => !figure.Defeated && !figure.IsWithdrawn
                && !state.EvacuatedFigures.Contains(figure.Id)
                && (state.HeroGroups.Contains(figure.GroupId) || action.IncludeOpeningAlly
                    && figure.Owner == "p2" && state.StowedOpeningAllies.Contains(figure.Id))
                && (!action.OffMapOnly || figure.X is null && figure.Y is null)
                && (action.HeroId is null || state.HeroIdsByGroup.GetValueOrDefault(figure.GroupId) == action.HeroId)
                && (action.UnitDefId is null || action.UnitDefId == figure.UnitDefId)).ToArray(),
            _ => []
        };
        if (action.Type is not ("token.place" or "token.move") && figures.Length == 0)
            return action.Type is "ally.deploy" or "deploy.reserved" or "deploy.defeated" ? null : new(action.Type, "当前没有可放置的棋子", placement.Seat);

        return ContinuePlacement(action, figures, [], timing);
    }

    private FigureView[] PlacementFigures(string reference)
    {
        var definition = script.Setup!.Groups.Single(item => item.Ref == reference);
        var group = GetOrCreateStoryGroup(definition);
        return board.Figures.Where(figure => figure.GroupId == group.Id && !figure.Defeated && !figure.IsWithdrawn
            && !state.EvacuatedFigures.Contains(figure.Id)).ToArray();
    }

    // 同组共用起点。手选落格和唯一落格自动放置后，都可能刚好轮到下一组。
    private static bool StartsNextGroup(StoryAction action, FigureView[] figures, int next) =>
        action.Placement?.Origin?.PerGroup == true && figures[next - 1].GroupId != figures[next].GroupId;

    private StoryLog? ContinuePlacement(StoryAction action, FigureView[] figures, Cell[] selected, string? timing,
        Cell? selectedOrigin = null)
    {
        var placement = action.Placement!;
        var movingToken = action.Type == "token.move" ? ObjectToken(action.Ref!) : null;
        if (action.Type == "token.move" && (movingToken is null || board.Interaction.Carriers.ContainsKey(movingToken.Id)
            || !StoryVisibility.CanSeeToken(state, movingToken.Id, placement.Seat)))
            return new(action.Type, "当前没有可移动的标记物", placement.Seat);

        var area = action.Type == "deploy" && action.Cells is { } anchors
            ? anchors.Select(c => new Cell(c[0], c[1])).ToHashSet() : PlacementArea(placement);
        var deploy = IsDeployment(action);
        var stepBoard = board with { Figures = [.. board.Figures] };
        for (var i = 0; i < selected.Length; i++)
            WritePlacement(stepBoard, figures[i], selected[i]);

        if (ChoosesDeploymentOrigin(action) && selectedOrigin is null)
        {
            var first = figures[selected.Length];
            var originsForChoice = placement.Origin!.RegionIds is { } regions
                ? Regions.Where(region => regions.Contains(region.Id) && region.Deployment?.Seat == placement.Seat
                        && region.Cells.Length > 0)
                    .Select(region => new Cell(region.Cells[0][0], region.Cells[0][1]))
                : StoryDeploymentCells.ActivePoints(room, board, placement.Seat);
            if (placement.Origin.NearestToOpenedDoor)
            {
                // 先按门到部署点的距离找起点，再用部署规则找棋子的落点。
                var deploymentPoints = originsForChoice.ToHashSet();
                var nearest = TableGeometry.For(board, room.Package).CellsByDistance(OpenedDoorCells())
                    .Where(item => deploymentPoints.Contains(item.Cell))
                    .GroupBy(item => item.Distance).FirstOrDefault();
                originsForChoice = nearest?.Select(item => item.Cell) ?? [];
            }
            var points = originsForChoice.Distinct()
                .OrderBy(cell => cell.Y).ThenBy(cell => cell.X)
                .Where(cell => StoryPlacement.Fits(room, stepBoard, placement, area, [cell], first,
                    deploy: true).Length > 0).ToArray();
            if (points.Length == 0)
                return new(action.Type, placement.Origin.RegionIds is null
                    ? "当前没有可用的启用部署点" : "当前没有可用的指定部署点", placement.Seat);
            if (points.Length > 1)
            {
                AskPlacement(placement.Seat, $"{GroupDisplay.InSentence(room, board, first, placement.Seat)}从哪个部署点进场？",
                    figures, selected, points, timing);
                return null;
            }
            selectedOrigin = points[0];
        }

        var origins = selectedOrigin is { } point ? [point] : PlacementOrigins(placement);
        for (;;)
        {
            var figure = figures.ElementAtOrDefault(selected.Length);
            if (placement.Origin is { Kind: "figureCells", Cells: { } cells } && figure is not null)
            {
                // 规则参考手册第 10 页。按原组内序号找起点，跳过已离场的棋子不会改变后续起点。
                var group = board.Groups.Single(item => item.Id == figure.GroupId);
                var index = Array.IndexOf(group.FigureIds, figure.Id);
                if (index < 0 || index >= cells.Length)
                    return new(action.Type, "部署棋子没有对应的起点", placement.Seat);
                origins = [new(cells[index][0], cells[index][1])];
            }
            var furtherSteps = movingToken is not null && placement == new StoryPlacementDef(placement.Seat) { PushSpaces = 1 }
                ? FollowingPushes(action).TakeWhile(next => next.Placement == placement).Count() : 0;
            var fits = figure is null ? null : placement.Origin?.Kind == "splitCells"
                ? SplitCandidates(placement, area, figures, selected)
                : StoryPlacement.Fits(room, stepBoard, placement, area, origins, figure, deploy: deploy);
            var candidates = fits?.Select(fit => fit.Cell).ToArray()
                ?? StoryPlacement.Candidates(room, stepBoard, placement, area, origins, null, movingToken,
                    furtherPushSteps: furtherSteps);
            if (candidates.Length == 0)
                return new(action.Type, "当前没有合法放置格", placement.Seat);
            if (candidates.Length > 1)
            {
                var prompt = movingToken is null ? PlacementPrompt(action)
                    : $"把{(StoryVisibility.CanSeeTokenFace(state, movingToken, placement.Seat) ? movingToken.Label : "暗面标记")}放到哪格？";
                if (movingToken is not null && placement.PushSpaces is { } spaces)
                    prompt += $"，{(candidates.Contains(new(movingToken.X, movingToken.Y)) ? "最多还能" : "还要")}推 "
                        + $"{spaces + FollowingPushes(action).Sum(next => next.Placement!.PushSpaces!.Value)} 格";
                AskPlacement(placement.Seat, prompt, figures, selected, candidates, timing, selectedOrigin,
                    figure is null ? null : new(figure.Id, GroupDisplay.InSentence(room, board, figure, placement.Seat), selected.Length + 1, figures.Length, selected),
                    // “至多几格”拆成一格一格问，当前这格就是不再推。
                    deploymentCell: deploy && figure is not null,
                    hideOptionCount: action.Audience is not (null or "all") || action.FaceUp == false
                        || movingToken is not null && (!StoryVisibility.CanSeeToken(state, movingToken.Id, null) || !movingToken.FaceUp)
                        || placement.Origin?.Kind == "token",
                    poses: fits?.Select(fit => fit.Option(figure!.W)).ToArray(),
                    stay: placement.PushSpaces is not null && movingToken is not null ? new(movingToken.X, movingToken.Y) : null);
                return null;
            }
            if (fits is not null)
                figures[selected.Length] = figure = fits[0].Orient(figure!);
            var log = SelectPlacement(action, figures, candidates[0], ref selected, selectedOrigin);
            if (log is not null)
                return log;
            if (StartsNextGroup(action, figures, selected.Length))
                return ContinuePlacement(action, figures, selected, timing);
            WritePlacement(stepBoard, figure!, candidates[0]);
        }
    }

    // 各起点分到的棋子数最多差一枚。没满的起点各取离它最近的合法格，由放置方挑。
    private MovementFootprint[] SplitCandidates(StoryPlacementDef placement, HashSet<Cell>? area, FigureView[] figures, Cell[] selected)
    {
        var points = placement.Origin!.Cells!.Select(cell => new Cell(cell[0], cell[1])).ToArray();
        var (even, extra) = Math.DivRem(figures.Length, points.Length);
        var counts = new int[points.Length];
        var stepBoard = board with { Figures = [.. board.Figures] };
        for (var i = 0;; i++)
        {
            var near = Enumerable.Range(0, points.Length)
                .Where(p => counts[p] < even || counts[p] == even && counts.Count(count => count > even) < extra)
                .Select(p => (Point: p, Cells: StoryPlacement.Fits(room, stepBoard, placement, area, [points[p]],
                    figures[i], measureFootprint: true))).ToArray();
            if (i == selected.Length)
                return near.SelectMany(item => item.Cells).Distinct().ToArray();
            // 已选的格重新归到起点，才知道哪个起点满了。
            counts[near.First(item => item.Cells.Contains(new(selected[i], figures[i].W, figures[i].H))).Point]++;
            WritePlacement(stepBoard, figures[i], selected[i]);
        }
    }

    private static bool IsDeployment(StoryAction action) =>
        action.Type is "deploy" or "ally.deploy" or "deploy.reserved" or "deploy.defeated";

    private static bool ChoosesDeploymentOrigin(StoryAction action) =>
        IsDeployment(action)
        && action.Placement?.Origin?.Kind is "activeDeployment" or "deploymentRegions";

    // 放标记时写清放什么、放在哪个区域。棋子的名字在 placement 里。
    private string PlacementPrompt(StoryAction action)
    {
        if (action.Type != "token.place")
            return "放在哪格？";
        var definition = room.Package.Tokens.Single(token => token.Id == action.DefId);
        var label = action.FaceUp == false ? "暗面标记" : ScenarioToken.Label(definition, action.Name, action.NameZh);
        var region = Regions.FirstOrDefault(item => item.Id == action.Placement!.RegionId);
        return region is null || region.PrivateLocation && action.Placement!.Seat != "p1"
            ? $"把{label}放到哪格？" : $"把{label}放到{region.NameZh ?? region.Name}的哪格？";
    }

    private void AskPlacement(string seat, string prompt, FigureView[] figures, Cell[] selected, Cell[] candidates,
        string? timing, Cell? selectedOrigin = null, PlacementChoiceView? figurePlacement = null, Cell? stay = null,
        ChoiceOptionView[]? poses = null, bool deploymentCell = false, bool hideOptionCount = false)
    {
        var options = poses ?? candidates.Select(cell => cell == stay ? new ChoiceOptionView(PlacementOptionId(cell), "停在这里")
            : new ChoiceOptionView(PlacementOptionId(cell), CellLabel.For(cell.X, cell.Y)) { Cell = cell }).ToArray();
        var data = new PlacementChoice([.. placementFrames], SaveChoiceSignals(timing),
            figures, selected, candidates.Distinct().ToArray(), selectedOrigin, groupOrigins);
        // 选起点时还没有 Placement。起点和朝向都按这一枚所属组判断。
        if (selected.Length < figures.Length && !StoryVisibility.CanSeeGroup(board, figures[selected.Length].GroupId, null))
            hideOptionCount = true;
        batch!.Ask(seat, PlacementChoiceKind, prompt, options, PlacementChoiceKind,
            JsonSerializer.SerializeToElement(data, Database.Json), figurePlacement, source: ChoiceSource.Mission(room),
            deploymentCell: deploymentCell, hideOptionCount: hideOptionCount || PrivatePlacementEvent());
    }

    private bool PrivatePlacementEvent() => placementFrames.Any(frame => frame.EventId is { } id
        && script.Events.Any(item => item.Id == id && item.Audience is not (null or "all")));

    private StoryLog MoveStoryToken(TokenView token, string reference, Cell cell)
    {
        // 连续选格结束后才检查事件，保留中途踏入又离开的区域。
        tokenSteps.Add(new(reference, new(token.X, token.Y), cell));
        board.Tokens[board.Tokens.IndexOf(token)] = token with { X = cell.X, Y = cell.Y };
        var label = token.FaceUp ? token.Label : "暗面标记";
        var place = LogLocation.To(room, board, cell.X, cell.Y);
        return new("token.move", cell == new Cell(token.X, token.Y) ? $"{label}留在原地" : $"移动{label}{place}",
            state.Tokens[token.Id].Audience);
    }

    private DeploymentOrigin? DeploymentPoint(StoryAction action, Cell? origin, Cell landing)
    {
        var placement = action.Placement!;
        // 转为选朝向时，原动作指定的部署区仍是起点。单独的 placement.regionId 只限制落格。
        if (action is { Type: "deploy" or "deploy.reserved", RegionId: { } regionId })
            return DeploymentOrigin.FromRegion(Regions.FirstOrDefault(r => r.Id == regionId));
        // 按任务指定的起点找名字。最近合法格可能已经在起点区域外。
        if (placement.Origin is { Kind: "token", Ref: { } reference })
        {
            var token = ObjectToken(reference);
            if (token is null || !StoryVisibility.CanSeeToken(state, token.Id, "p1")
                || !StoryVisibility.CanSeeTokenFace(state, token, "p1"))
                return null;
            return new(token.Label, !token.FaceUp || !StoryVisibility.CanSeeToken(state, token.Id, null));
        }
        if (placement.Origin is { Kind: "door" or "openedDoor" } door)
        {
            var ids = door.Ref is { } id ? new[] { id } : opened.ToArray();
            var names = ids.Select(key => DoorLabel.ForLog(room, board,
                Doors.FirstOrDefault(item => item.Id == key || item.EdgeIds.Contains(key)) ?? new(key, [key])));
            return ids.Length == 0 ? null : new(string.Join("、", names.Distinct()), false);
        }
        if (origin is { } point)
            return DeploymentOrigin.FromRegion(Regions.FirstOrDefault(r => r.Deployment?.Seat == placement.Seat
                && (placement.Origin?.RegionIds?.Contains(r.Id) ?? state.ActiveRegions.Contains(r.Id))
                && r.Cells.Any(c => c[0] == point.X && c[1] == point.Y)));
        if (placement.Origin is { Kind: "cell", Cell: [var x, var y] })
            return DeploymentOrigin.FromRegion(Regions.Where(r => r.Deployment is not null || r.PrivateName)
                .Where(r => r.Cells.Any(c => c[0] == x && c[1] == y)).MinBy(r => r.Cells.Length));
        if (placement.Origin is { Kind: "region" } area)
            return DeploymentOrigin.FromRegion(Regions.FirstOrDefault(r => r.Id == area.Ref));
        if (placement.Origin is null && placement.ActiveDeployment == true)
            return DeploymentOrigin.FromRegion(Regions.FirstOrDefault(r => r.Deployment?.Seat == placement.Seat && state.ActiveRegions.Contains(r.Id)
                && r.Cells.Any(c => c[0] == landing.X && c[1] == landing.Y)));
        return null;
    }

    private StoryLog? SelectPlacement(StoryAction action, FigureView[] figures, Cell cell, ref Cell[] selected,
        Cell? selectedOrigin)
    {
        if (action.Type == "token.place")
            return PlaceToken(action.Ref, action.DefId!, cell.X, cell.Y, action.FaceUp ?? true, action.Audience,
                action.Attackable, action.Name, action.NameZh);

        if (action.Type == "token.move")
            return MoveStoryToken(ObjectToken(action.Ref!)!, action.Ref!, cell);

        // 分组挑起点时，手选落格可能跨好几次待选。不能用最后一组的起点描述整批。
        if (action.Placement?.Origin?.PerGroup == true && selectedOrigin is { } origin)
            (groupOrigins ??= [])[figures[selected.Length].GroupId] = origin;
        selected = [.. selected, cell];
        if (selected.Length < figures.Length)
            return null;
        var groupIds = figures.Select(figure => figure.GroupId).Distinct();
        var newlyDeployed = IsDeployment(action)
            ? groupIds.Where(id => !board.Figures.Any(figure => figure.GroupId == id && IsDeployed(figure))).ToHashSet()
            : [];
        for (var i = 0; i < figures.Length; i++)
        {
            if (action.Type == "deploy.defeated")
                BoardActions.RestoreDefeatedFigure(batch!, figures[i], selected[i]);
            else
            {
                WritePlacement(board, figures[i], selected[i]);
                if (IsDeployment(action))
                    BoardActions.DeploymentPush(batch, figures[i]);
            }
            state.UnrevealedReserveGroups.Remove(figures[i].GroupId);
        }
        foreach (var group in board.Groups.Where(group => newlyDeployed.Contains(group.Id)).ToArray())
            CompleteGroupDeployment(group.Id);
        if (action.Type == "hero.place" && action.Damage is > 0)
            foreach (var figure in figures)
                FigureDamage.ApplyDamage(batch!, figure.Id, action.Damage.Value, cause: new("rule"));
        string Names(IEnumerable<FigureView> items) =>
            string.Join("、", items.Select(figure => GroupDisplay.InSentence(room, board, figure)));
        if (action.Type == "hero.place")
            return new(action.Type, $"放置 {Names(figures)}，落在{LogLocation.Cells(selected)}");
        if (!IsDeployment(action))
            return new(action.Type, $"放置 {Names(figures)}{LogLocation.To(room, board, selected)}");

        // 回放按变化在战报中的顺序编号，绕回同一点时不能并进前一段。
        Cell? OriginAt(int index) => groupOrigins?.TryGetValue(figures[index].GroupId, out var point) == true
            ? point : selectedOrigin;
        var reports = new List<StoryLog>();
        for (var start = 0; start < figures.Length;)
        {
            var point = OriginAt(start);
            var end = start + 1;
            while (end < figures.Length && OriginAt(end) == point)
                end++;
            var run = figures[start..end];
            var groups = run.GroupBy(f => f.GroupId)
                .Select(unit => (board.Groups.Single(g => g.Id == unit.Key), unit.Count())).ToArray();
            reports.Add(DeploymentReport(Names(run), groups, DeploymentPoint(action, point, selected[start]),
                selected[start..end], run.Select(f => new LogChange(newlyDeployed.Contains(f.GroupId)
                    ? "deploy" : "reinforce", f.Id)).ToArray()));
            start = end;
        }
        return CombineDeployments(action.Type, [.. reports]);
    }

    internal void CompleteGroupDeployment(string groupId)
    {
        var group = board.Groups.Single(item => item.Id == groupId);
        GroupAttachments.Deployed(batch!, FinishDeployment(group, newlyDeployed: true));
    }

    private static void WritePlacement(BoardState target, FigureView figure, Cell cell)
    {
        var index = target.Figures.FindIndex(item => item.Id == figure.Id);
        target.Figures[index] = target.Figures[index] with { X = cell.X, Y = cell.Y, W = figure.W, H = figure.H };
    }

    private HashSet<Cell>? PlacementArea(StoryPlacementDef placement)
    {
        if (placement.RegionId is null && placement.ActiveDeployment != true)
            return null;
        if (placement.RegionId is null && placement.ActiveDeployment == true)
            return StoryDeploymentCells.ActivePoints(room, board, placement.Seat);
        return Regions.Where(region => (placement.RegionId is null || region.Id == placement.RegionId)
                && (placement.ActiveDeployment != true || region.Deployment?.Seat == placement.Seat
                    && state.ActiveRegions.Contains(region.Id)))
            .SelectMany(region => region.Cells).Select(cell => new Cell(cell[0], cell[1])).ToHashSet();
    }

    private Cell[] PlacementOrigins(StoryPlacementDef placement) => placement.Origin switch
    {
        { Kind: "cell", Cell: { } cell } => [new(cell[0], cell[1])],
        { Kind: "token", Ref: { } reference } when ObjectToken(reference) is { CarrierFigureId: null } token
            && StoryVisibility.CanSeeToken(state, token.Id, placement.Seat) => [new(token.X, token.Y)],
        { Kind: "door", Ref: { } reference } => (Doors.FirstOrDefault(door => door.Id == reference)?.EdgeIds
                ?? [reference])
            .Where(id => board.Map.Edges.Any(edge => edge.Id == id && edge.Kind == "door"))
            .SelectMany(CellsAtDoor).Distinct().ToArray(),
        { Kind: "openedDoor" } origin => OpenedDoorCells(origin.Ref),
        // 剧本指定整块区域时，所有格同时作为距离零的起点，不限制最终落点。
        { Kind: "region", Ref: { } reference } => Regions.Where(region => region.Id == reference)
            .SelectMany(region => region.Cells).Select(cell => new Cell(cell[0], cell[1])).ToArray(),
        { Kind: "activeDeployment" } => [.. StoryDeploymentCells.ActivePoints(room, board, placement.Seat)],
        { Kind: "defeatedGroup", Ref: { } reference } => (previousFigures ?? [])
            .Where(figure => figure.GroupId == state.Groups.GetValueOrDefault(reference) && IsDeployed(figure)
                && board.Figures.Any(current => current.Id == figure.Id && current.Defeated))
            .SelectMany(figure => StoryPlacement.Footprint(figure, new(figure.X!.Value, figure.Y!.Value))).Distinct().ToArray(),
        _ => []
    };

    private Cell[] OpenedDoorCells(string? reference = null) => opened
        .Where(id => reference is null || reference == id)
        .SelectMany(id => Doors.FirstOrDefault(door => door.Id == id)?.EdgeIds ?? [id])
        .SelectMany(CellsAtDoor).Distinct().ToArray();

    private static Cell[] CellsAtDoor(string id)
    {
        var coordinates = id[2..].Split(',');
        var x = int.Parse(coordinates[0]);
        var y = int.Parse(coordinates[1]);
        return [new(x, y), id[0] == 'v' ? new(x - 1, y) : new(x, y - 1)];
    }
}

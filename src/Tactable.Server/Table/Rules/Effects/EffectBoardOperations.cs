using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private void ModifyThreatLevel()
    {
        var duration = Read<DurationSpec>("duration")!;
        var delta = Number("delta", int.MinValue);
        if (!Board.Trackers.Any(tracker => tracker.Id == "threat-level"))
            throw new OperationError("当前房间没有威胁等级计数器");
        Board.Effects.TrackerModifiers.Add(new(ModePreset.ThreatLevel, delta, duration.Type, Period(duration.Type)));
        EffectRuntime.RefreshChangedHealth(rules, levelChanged: true);
        state.Changed = true;
    }

    private int? StatValue(FigureView figure, string stat) => stat switch
    {
        "speed" => ActionEngine.Speed(rules.Room, Board, figure),
        "strain" => FigureDamage.Endurance(rules.Room, Board, figure),
        "health" => FigureRules.CurrentHealth(figure, ActionEngine.Unit(rules.Room, figure)),
        "accuracy" => EffectRuntime.AdjustStat(Board, figure.Id, stat, 0),
        "powerLimit" => Math.Min(EffectRuntime.AdjustStat(Board, figure.Id, stat, InstanceMarkers.PowerLimit),
            InstanceMarkers.MaximumPowerLimit),
        _ => null
    };

    private void ReportStat(string? summary, string? audience)
    {
        if (summary is not null)
            rules.Log("effect.result", $"{EffectLabel}，{summary}。", StoryVisibility.Intersect(Audience, audience),
                summary: summary, resultOrder: ResultOrder(summary));
    }

    private void ModifyStat()
    {
        if (Target() is not { Figure: { } figure })
            return;
        var duration = Read<DurationSpec>("duration")!.Type;
        var stat = ArgText("stat")!;
        var period = duration == "attachment" ? Source.CardId! : Period(duration);
        var delta = Number("delta", stat == "powerLimit" ? 1 : int.MinValue);
        var before = StatValue(figure, stat);
        Board.Effects.Stats.Add(new(figure.Id, stat, delta, duration, period)
        {
            Origin = stat == "accuracy" ? ChoiceSource : null,
            SourceCardId = duration == "task" && state.Trigger.Timing == RuleTiming.MissionStart
                && stat is "health" or "speed" or "strain" ? Source.CardId : null
        });
        if (stat == "health")
            EffectRuntime.RefreshHealth(rules.Room, Board, figure.Id);
        var current = FigureDamage.RequireFigure(Board, figure.Id);
        ReportStat(BattleReport.Stat(GroupDisplay.InSentence(rules.Room, Board, current), stat, before,
            StatValue(current, stat), duration), FigureDamage.Audience(Board, figure.Id));
        state.Changed = true;
    }

    private void IgnoreMovementCost()
    {
        if (Target() is not { Figure: { } figure })
            return;
        var cost = ArgText("cost")!;
        var duration = Read<DurationSpec>("duration")!.Type;
        var period = duration == "attachment" ? Source.CardId! : Period(duration);
        var waiver = new EffectStat(figure.Id, $"ignoreMovementCost:{cost}", 1, duration, period);
        // 任务会在部署、布置完成和回合开始重复检查全场。同一回合的同项减免只授予一次。
        if (Source.Scope == RuleHookScope.Mission && duration == "round" && Board.Effects.Stats.Contains(waiver))
            return;
        Board.Effects.Stats.Add(waiver);
        state.Changed = true;
    }

    private void GrantMobile()
    {
        var group = ArgText("groupRef") is { } groupRef
            ? Board.Groups.Find(item => item.Id == Reference(groupRef)
                && StoryVisibility.CanSeeGroup(Board, item.Id, Seat))
            : null;
        var figure = ArgText("groupRef") is null ? FigureTarget() : null;
        if (group is null && figure is null)
            return;
        var duration = Read<DurationSpec>("duration")!.Type;
        var period = duration == "attachment" ? Source.CardId! : Period(duration);
        var modifier = new EffectStat(figure?.Id ?? "", "mobile", 1, duration, period) { GroupId = group?.Id };
        if (Board.Effects.Stats.Contains(modifier))
            return;
        Board.Effects.Stats.Add(modifier);
        if (figure is not null)
            ReportStat(BattleReport.Stat(GroupDisplay.InSentence(rules.Room, Board, figure), "mobile", null, null, duration),
                FigureDamage.Audience(Board, figure.Id));
        else if (group is not null && StoryVisibility.CanSeeGroup(Board, group.Id, null))
            ReportStat(BattleReport.Stat(group.Label, "mobile", null, null, duration), null);
        state.Changed = true;
    }

    private bool RequiresMovementCandidate => state.Steps.FirstOrDefault()?.Operation.Type == "move"
        && Read<bool>("requireCandidate");

    // 按格数移动不发移动点，推动也不使用目标自己的移动点。
    private bool AllowsEffectMovement(EffectTarget target) => target.Figure is { } figure && ArgText("mode") switch
    {
        "push" => !ActionEngine.PushPrevented(Board, figure),
        _ when ActionEngine.StoppedByPush(Board, figure) => false,
        "voluntarySpaces" or "exactSpaces" => true,
        _ => ActionEngine.CanGainMovementPoints(Board, figure)
    };

    private bool CanMoveFigure(EffectTarget target)
    {
        var mode = ArgText("mode");
        if (!AllowsEffectMovement(target) || target.Figure is not { X: not null, Y: not null } figure
            || MovementBlock(figure, mode) is not null)
            return false;
        if (mode == "exactSpaces")
            return SpaceSteps(figure).Steps.Count > 0;
        if (TargetSpecFor("occupiedTarget") is not null)
            return OccupiedTargetCandidates().Any(occupant => OccupiedTargetDestinations(figure, occupant, mode).Count > 0);
        var reachable = MovementDestinations(figure, mode);
        return TargetCandidates(TargetSpecFor("destination"),
            item => item.Kind == "space" && reachable.ContainsKey(item.Point.Cell)).Length > 0;
    }

    private string? MovementBlock(FigureView figure, string? mode)
    {
        if (Board.Activation?.FigureId == figure.Id && mode != "push")
        {
            if (mode is "voluntarySpaces" or "exactSpaces")
                return ActionEngine.MoveBlocked(rules.Room, Board, figure);
            if (Read<bool>("requireCandidate") && Board.ActionState.BlockedActions.Contains("move"))
                return "本次激活不能执行移动";
        }
        return FigureConditionHooks.MoveBlocked(rules.Room.Package, rules.Board, figure, voluntary: mode != "push");
    }

    private int MovementPoints(FigureView figure)
    {
        var points = Number("points", fallback: ActionEngine.Speed(rules.Room, Board, figure));
        return Arg("points").ValueKind == JsonValueKind.Undefined && ArgText("mode") is null or "voluntary"
            ? SkirmishAttachments.MoveBudget(rules.Room, Board, figure, points) : points;
    }

    private Dictionary<Cell, MovementReach> MovementDestinations(FigureView figure, string? mode,
        HashSet<string>? allowEndOnFigureIds = null)
    {
        var allowStay = Read<bool>("allowStay");
        return ActionEngine.Movement(rules.Room, Board, figure, allowMassivePush: false,
                allowMovementLinks: mode != "push", voluntary: mode != "push",
                allowEndOnFigureIds: allowEndOnFigureIds, mobileTransit: Read<bool>("mobileTransit"))
            .Reach(MovementPoints(figure), countSpaces: mode is "push" or "voluntarySpaces")
            .Where(item => item.CanEnd && (item.Path.Count > 0 || allowStay))
            .ToDictionary(item => item.Cell);
    }

    private EffectTarget[] OccupiedTargetCandidates() => TargetCandidates(TargetSpecFor("occupiedTarget"))
        .Where(item => item.Figure is { X: not null, Y: not null }).ToArray();

    private Dictionary<Cell, MovementReach> OccupiedTargetDestinations(FigureView mover, EffectTarget occupant, string? mode)
    {
        var occupiedCells = MovementFootprint.Of(occupant.Figure!).Cells().ToHashSet();
        return MovementDestinations(mover, mode, [occupant.Id])
            .Where(item => item.Value.Path.Count > 0
                && MovementFootprint.Of(mover with { X = item.Key.X, Y = item.Key.Y })
                    .Cells().Any(occupiedCells.Contains))
            .ToDictionary(item => item.Key, item => item.Value);
    }

    private (IReadOnlyList<Dictionary<Cell, Cell[]>> Steps, HashSet<Cell> Landings) SpaceSteps(FigureView figure)
    {
        var movement = ActionEngine.Movement(rules.Room, Board, figure, allowMassivePush: false,
            mobileTransit: Read<bool>("mobileTransit"));
        var landings = TargetCandidates(TargetSpecFor("destination"))
            .Select(target => target.Point.Cell).Where(movement.CanEnd).ToHashSet();
        return (movement.SpaceSteps(MovementPoints(figure), landings, allowShort: ArgText("mode") != "exactSpaces"), landings);
    }

    // exactSpaces 必须走满。choosePath 可以提前停下，经过哪些格由玩家定，不用最短路线代选。
    private Cell[]? PickSpacePath(FigureView figure, bool optional)
    {
        const string stop = "finish";
        var exact = ArgText("mode") == "exactSpaces";
        var (steps, landings) = SpaceSteps(figure);
        if (steps.Count == 0)
            return null;
        var path = new List<Cell>();
        var from = new Cell(figure.X!.Value, figure.Y!.Value);
        while (path.Count < steps.Count && steps[path.Count].TryGetValue(from, out var next))
        {
            var options = next.OrderBy(cell => cell.Y).ThenBy(cell => cell.X)
                .Select(cell => new ChoiceOptionView($"cell:{cell.X}:{cell.Y}", CellLabel.For(cell.X, cell.Y)) { Cell = cell }).ToList();
            if (!exact && path.Count > 0 && landings.Contains(from))
                options.Add(new(stop, "停在这里"));
            var selected = Pick($"destination:{path.Count}", [.. options],
                $"{GroupDisplay.InSentence(rules.Room, Board, figure, Seat)}第{path.Count + 1}步走到哪格？（{(exact ? "共" : "最多")}{steps.Count}步）",
                always: true, optional: optional && path.Count == 0);
            if (selected is null)
                return null;
            if (selected == stop)
                break;
            from = options.First(option => option.Id == selected).Cell ?? from;
            path.Add(from);
        }
        return [.. path];
    }

    private void Move()
    {
        var storeAs = ArgText("storeAs");
        if (storeAs is not null)
            state.Values[storeAs] = JsonSerializer.SerializeToElement<string?>(null);
        var storeOccupiedAs = ArgText("storeOccupiedAs");
        if (storeOccupiedAs is not null)
            state.Values[storeOccupiedAs] = JsonSerializer.SerializeToElement<string?>(null);
        if (Target(legal: RequiresMovementCandidate ? CanMoveFigure : AllowsEffectMovement)
            is not { Figure: { X: not null, Y: not null } figure })
            return;
        var mode = ArgText("mode");
        var push = mode == "push";
        var exactSpaces = mode == "exactSpaces";
        var voluntarySpaces = mode == "voluntarySpaces";
        var countSpaces = push || voluntarySpaces;
        Cell[] path;
        var optional = Arg("optional").ValueKind == JsonValueKind.True;
        var direction = ArgText("direction");
        var blocked = MovementBlock(figure, mode);
        if (blocked is not null)
        {
            // 按格移动受限时跳过这个棋子，继续结算剩余效果。
            if (voluntarySpaces || exactSpaces || optional || direction is not null)
                return;
            throw new OperationError(blocked);
        }
        if (direction is not null)
            path = StraightPath(figure, direction, Number("points", 1, 1));
        else if (TargetSpecFor("occupiedTarget") is not null)
        {
            var occupant = Target("occupiedTarget", item => item.Figure is not null
                    && OccupiedTargetDestinations(figure, item, mode).Count > 0,
                $"进入哪枚棋子占的格子？", optional: optional);
            if (occupant?.Figure is not { } occupiedFigure)
                return;
            var destinations = OccupiedTargetDestinations(figure, occupant, mode);
            var options = destinations.Select(item => new ChoiceOptionView(
                $"cell:{item.Key.X}:{item.Key.Y}", CellLabel.For(item.Key.X, item.Key.Y)) { Cell = item.Key }).ToArray();
            var selected = Pick("occupiedDestination", options,
                $"进入{GroupDisplay.InSentence(rules.Room, Board, occupiedFigure, Seat)}占的哪格？");
            if (selected is null)
                return;
            var destination = destinations.First(item => $"cell:{item.Key.X}:{item.Key.Y}" == selected).Value;
            if (storeOccupiedAs is not null)
                state.Values[storeOccupiedAs] = JsonSerializer.SerializeToElement(occupiedFigure.Id);
            path = [.. destination.Path];
        }
        else
        {
            var raw = Arg("destination");
            if (raw.ValueKind == JsonValueKind.String)
            {
                var reference = raw.GetString()!;
                var value = Value(reference);
                raw = value.ValueKind != JsonValueKind.Undefined ? value : raw;
            }
            var choosePath = Read<bool>("choosePath");
            if (exactSpaces || choosePath)
            {
                if (PickSpacePath(figure, optional || choosePath) is not { } pickedPath)
                    return;
                path = pickedPath;
            }
            else if (raw.ValueKind == JsonValueKind.Object && raw.TryGetProperty("kind", out _))
            {
                var reachable = MovementDestinations(figure, mode);
                var destination = Target("destination", item => item.Kind == "space" && reachable.ContainsKey(item.Point.Cell),
                    $"把{GroupDisplay.InSentence(rules.Room, Board, figure, Seat)}移到哪格？",
                    optional: optional || voluntarySpaces && EffectRuntime.Text(EffectRuntime.Field(raw, "kind")) == "playerChoice");
                if (destination is null)
                    return;
                path = [.. reachable[destination.Point.Cell].Path];
            }
            else
            {
                var points = MovementPoints(figure);
                // 效果移动一次只更新目标棋子，落点须能容纳完整底座。
                var movement = ActionEngine.Movement(rules.Room, Board, figure, allowMassivePush: false,
                    allowMovementLinks: !push, voluntary: !push);
                if (raw.ValueKind == JsonValueKind.Array)
                {
                    path = raw.EnumerateArray().Select(ReadCell).ToArray();
                    var validation = movement.ValidatePath(path, points, countSpaces: countSpaces);
                    if (validation.Reason is { } reason)
                        throw new OperationError(reason);
                }
                else
                {
                    var destination = ReadCell(raw);
                    var reachable = movement.Reach(points, countSpaces: countSpaces)
                        .FirstOrDefault(item => item.Cell == destination && item.CanEnd);
                    if (reachable is null)
                        throw new OperationError("效果移动无法到达目标格");
                    path = [.. reachable.Path];
                }
            }
        }
        if (storeAs is not null)
            state.Values[storeAs] = JsonSerializer.SerializeToElement(figure.Id);
        if (path.Length == 0)
            return;

        var resolveHooks = Arg("resolveMovementHooks").ValueKind != JsonValueKind.False;
        var start = rules.AppendedHookIndex;
        // 剧情入区条件按实际路线判定，互动或效果推动也可能把棋子送入区域。
        MoveAlongPath(figure, path, push, mobileTransit: Read<bool>("mobileTransit"),
            spendPoints: !countSpaces && !exactSpaces && direction is null && !Read<bool>("choosePath"));
        if (Read<EffectOp[]>("onMoved") is { } onMoved)
            Insert(onMoved);
        if (state.Steps.Count > 1 && (resolveHooks || rules.HasExitInterrupt(start)))
            WaitForAppendedHooks(start, EffectRuntime.MovementContinuationId);
    }

    private void MoveAlongPath(FigureView figure, Cell[] path, bool push, bool mobileTransit = false,
        MovementReach? regionExit = null, bool spendPoints = false)
    {
        if (!push && Board.Activation?.FigureId == figure.Id && Board.ActionState.BlockedActions.Contains("move"))
            throw new OperationError("本次激活不能执行移动");
        FigureConditionHooks.MoveAlongPath(rules, figure, path, push, mobileTransit,
            (end, report) => LogFigureResult(figure, FigureConditionHooks.ArrivalText(rules, push, end, report), movement: report),
            regionExit, spendPoints, Audience);
        state.Changed = true;
    }

    private static Cell ReadCell(JsonElement value)
    {
        if (EffectRuntime.Text(value) is { } id && TryCell(id, out var cell))
            return cell;
        var input = new OperationInput(value);
        return new(input.Int("x"), input.Int("y"));
    }

    private void ExtraMovement()
    {
        if (Target(legal: item => item.Figure is { } recipient && ActionEngine.CanGainMovementPoints(Board, recipient))
            is not { Figure: { } figure })
            return;
        var points = Number("points", 1);
        var stored = Board.Activation?.FigureId != figure.Id;
        var before = stored ? Board.StoredMovementPoints.GetValueOrDefault(figure.Id) : Board.ActionState.MovementPoints;
        if (!stored)
        {
            if (ActionEngine.StoppedByPush(Board, figure))
                return;
            Board.ActionState = Board.ActionState with
            {
                MovementPoints = checked(Board.ActionState.MovementPoints + points)
            };
        }
        else
        {
            if (figure.X is null || figure.Y is null || figure.Defeated || figure.Evacuated)
                return;
            if (Arg("immediateOutsideActivation").ValueKind == JsonValueKind.True)
            {
                SpendImmediateMovement(figure, points);
                return;
            }
            Board.StoredMovementPoints[figure.Id] = checked(Board.StoredMovementPoints.GetValueOrDefault(figure.Id) + points);
        }
        if (points != 0)
        {
            var summary = BattleReport.Points(GroupDisplay.InSentence(rules.Room, Board, figure), before, points, stored);
            rules.Log("effect.result", $"{EffectLabel}，{summary}。", StoryVisibility.Intersect(Audience, FigureDamage.Audience(Board, figure.Id)),
                summary: summary, resultOrder: ResultOrder(summary));
        }
        state.Changed = true;
    }

    private void SpendImmediateMovement(FigureView figure, int points)
    {
        if (figure.IsWithdrawn || ActionEngine.MoveBlocked(rules.Room, Board, figure) is not null)
            return;

        if (ActionEngine.IsMassive(rules.Room, figure))
        {
            // 借用插入移动的推离和续跑流程。单独花移动点不触发行动结束效果。
            rules.InsertAction(new(figure.Id, "move", points, null, MovementPointsOnly: true));
            state.Changed = true;
            WaitForInsertedActions();
            return;
        }

        // 这笔点数只够走本次路线。别改当前激活的余额，也别存给下一次激活。
        var reachable = ActionEngine.Movement(rules.Room, Board, figure, allowMassivePush: false).Reach(points)
            .Where(move => move.CanEnd && move.Path.Count > 0)
            .ToDictionary(move => $"cell:{move.Cell.X}:{move.Cell.Y}");
        var options = reachable.Select(item => new ChoiceOptionView(item.Key,
            $"移动到{CellLabel.For(item.Value.Cell.X, item.Value.Cell.Y)}") {
                Cell = item.Value.Cell, MoveCost = new(item.Value.Cost, item.Value.DifficultExtra, item.Value.EnemyExtra)
            }).ToArray();
        var destination = Pick("movement", options, $"把{GroupDisplay.InSentence(rules.Room, Board, figure, Seat)}移到哪格？",
            optional: true, choosingSeat: figure.Owner is "p1" or "p2" ? figure.Owner : Seat, figureId: figure.Id);
        if (destination is not null)
        {
            var start = rules.AppendedHookIndex;
            MoveAlongPath(figure, [.. reachable[destination].Path], push: false, spendPoints: true);
            if (state.Steps.Count > 1)
                WaitForAppendedHooks(start, EffectRuntime.MovementContinuationId);
        }
        else if (!rules.IsPaused && FigureDamage.Audience(Board, figure.Id) is null)
            completionSummary = GroupDisplay.InSentence(rules.Room, Board, figure) + "未移动";
    }

    internal bool HasRequiredMovementCandidate() => state.Steps.FirstOrDefault()?.Operation.Type switch
    {
        "move" when RequiresMovementCandidate => TargetCandidates(TargetSpecFor("target"), CanMoveFigure).Length > 0,
        "place" when Read<bool>("requireCandidate") => TargetCandidates(TargetSpecFor("target"), CanPlaceFigure).Length > 0,
        _ => true
    };

    private bool CanPlaceFigure(EffectTarget target) => target.Figure is { X: not null, Y: not null } figure
        && PlacementOptions(figure).Count > 0;

    private void Place()
    {
        var requireCandidate = Read<bool>("requireCandidate");
        if (Target(legal: requireCandidate ? CanPlaceFigure : null)?.Figure is not { X: not null, Y: not null } figure)
            return;
        var placements = PlacementOptions(figure);
        var prompt = $"把{GroupDisplay.InSentence(rules.Room, Board, figure, Seat)}放到哪格？";
        var destination = Target("destination", item => placements.ContainsKey(item.Id), prompt, optional: Read<bool>("optional"));
        if (destination is null)
            return;

        var footprints = placements[destination.Id];
        var options = footprints.Select((footprint, index) => new ChoiceOptionView(index.ToString(),
            string.Join("、", footprint.Cells().Select(cell => CellLabel.For(cell.X, cell.Y)))) { Cell = footprint.Cell, W = footprint.W, H = footprint.H }).ToArray();
        var selected = Pick("placementFootprint", options, "落地时占哪些格？");
        if (selected is null)
            return;
        var placed = footprints[int.Parse(selected)];
        var moved = figure with { X = placed.Cell.X, Y = placed.Cell.Y, W = placed.W, H = placed.H };
        ReplaceFigure(moved);
        LogFigureResult(figure, $"放置{LogLocation.To(rules.Room, Board, placed.Cell.X, placed.Cell.Y)}。",
            movement: MovementView.Place(figure, moved));
        state.Changed = true;
        Insert(Read<EffectOp[]>("onPlaced") ?? []);
    }

    private Dictionary<string, MovementFootprint[]> PlacementOptions(FigureView figure)
    {
        var movement = ActionEngine.Movement(rules.Room, Board, figure);
        var neutral = TableGeometry.NeutralCells(Board, rules.Room.Package);
        var fitAroundDestination = Read<bool>("fitAroundDestination");
        var current = MovementFootprint.Of(figure);
        var currentCells = current.Cells().ToHashSet();
        var footprints = new Dictionary<string, MovementFootprint[]>();
        return TargetCandidates(TargetSpecFor("destination"), item => item.Kind == "space"
                && (footprints[item.Id] = FootprintsAt(item.Point.Cell)).Length > 0)
            .ToDictionary(item => item.Id, item => footprints[item.Id]);

        MovementFootprint[] FootprintsAt(Cell destination)
        {
            if (!fitAroundDestination)
                return [.. current.Covering(destination).Where(fit => fit.Cell == destination
                    && movement.CanPlaceFootprint(fit, neutral))];
            if (currentCells.Contains(destination))
                return [];
            return [.. current.Covering(destination).Where(baseCells => movement.CanPlaceFootprint(baseCells, neutral))];
        }
    }

    private void PushOutsideRegion()
    {
        if (Target(legal: item => item.Figure is { X: not null, Y: not null } target
                && !ActionEngine.PushPrevented(Board, target))?.Figure is not { } figure)
            return;
        var regionId = ArgText("regionId");
        var region = StoryDeploymentCells.ResolveRegions(CurrentStage(), Board).FirstOrDefault(item => item.Id == regionId)
            ?? throw new OperationError("当前地图找不到推离区域");
        var excluded = region.Cells.Select(cell => new Cell(cell[0], cell[1])).ToHashSet();
        if (!MovementFootprint.Of(figure).Cells().Any(excluded.Contains))
            return;

        var blocked = FigureConditionHooks.MoveBlocked(rules.Room.Package, rules.Board, figure, voluntary: false);
        if (blocked is not null)
            throw new OperationError(blocked);
        var movement = ActionEngine.Movement(rules.Room, Board, figure, allowMassivePush: false, voluntary: false);
        var paths = rules.Room.Mode == "campaign"
            ? movement.RegionExitPaths(MovementFootprint.Of(figure), excluded) : movement.ClosestPushPaths(excluded);
        var moves = paths.ToDictionary(move => move.Footprints?[^1] is { } fit
                ? $"cell:{move.Cell.X}:{move.Cell.Y}:{fit.W}:{fit.H}" : $"cell:{move.Cell.X}:{move.Cell.Y}");
        if (moves.Count == 0)
            throw new OperationError("棋子没有可推离到区域外的合法格");

        var options = moves.Select(item => new ChoiceOptionView(item.Key, item.Value.Footprints?[^1] is { } fit
            ? string.Join("、", fit.Cells().Select(cell => CellLabel.For(cell.X, cell.Y)))
            : CellLabel.For(item.Value.Cell.X, item.Value.Cell.Y)) { Cell = item.Value.Cell }).ToArray();
        var id = Pick("pushCell", options, $"{GroupDisplay.InSentence(rules.Room, Board, figure, Seat)}移到区域外最近的哪个空格？",
            choosingSeat: figure.Owner is "p1" or "p2" ? figure.Owner : Seat, figureId: figure.Id);
        if (id is not null)
        {
            var start = rules.AppendedHookIndex;
            MoveAlongPath(figure, [.. moves[id].Path], push: true, regionExit: rules.Room.Mode == "campaign" ? moves[id] : null);
            if (state.Steps.Count > 1)
                WaitForAppendedHooks(start, EffectRuntime.MovementContinuationId);
        }
    }

    private void PushToken()
    {
        var spaces = Number("spaces");
        if (spaces == 0)
            return;

        var target = Target(legal: item => item.Kind == "token" && !Board.Interaction.Carriers.ContainsKey(item.Id));
        if (target is null)
            return;
        var token = Board.Tokens.Single(item => item.Id == target.Id);
        var placement = new StoryPlacementDef(Seat)
        {
            PushSpaces = spaces,
            IgnoreTerrain = Read<bool>("ignoreTerrain"),
            AllowOccupied = Read<bool>("allowOccupied")
        };
        // 同类标记只限制终点。按选择方可见的正面判断，避免从缺失的选项推断暗面内容。
        var blocked = Read<bool>("excludeSameDef") && target.TokenDefId is { } defId
            ? SpatialObjects("token").Where(item => item.TokenDefId == defId && item.Id != token.Id
                && !Board.Interaction.Carriers.ContainsKey(item.Id)).Select(item => item.Point.Cell).ToHashSet()
            : null;
        // 与剧情推动共用通行规则。跳过表示保持原格，后续效果照常结算。
        var cells = StoryPlacement.Candidates(rules.Room, Board, placement, null, [], null, movingToken: token,
                movementSeat: Read<string>("movementSeat"))
            .Where(cell => (cell.X != token.X || cell.Y != token.Y) && blocked?.Contains(cell) != true)
            .Select(cell => Space(cell.X, cell.Y)).ToArray();
        cells = PushDestinations(target, cells, out var canStay);
        if (cells.Length == 0)
            return;
        var label = Board.Story is { } story && !StoryVisibility.CanSeeTokenFace(story, token, Seat)
            ? "暗面标记" : target.Label;
        var selected = Pick("destination", cells.Select(TargetOption).ToArray(),
            $"把{label}推到哪格？", optional: canStay, movingTokenId: token.Id);
        if (selected is null)
            return;
        var cell = cells.Single(item => item.Id == selected).Point.Cell;
        Board.Tokens[Board.Tokens.IndexOf(token)] = token with { X = cell.X, Y = cell.Y };
        var audience = StoryVisibility.Intersect(Audience, Board.Story?.Tokens.GetValueOrDefault(token.Id)?.Audience);
        rules.Log("token.move", $"推动 {label}{LogLocation.To(rules.Room, Board, cell.X, cell.Y)}", audience);
        state.Changed = true;
        Insert(Read<EffectOp[]>("onMoved") ?? []);
    }

    // 公开在地的中立人物也占格，普通标记物可以共格。
    private HashSet<Cell> OccupiedFigureCells() => Board.Figures.Where(EffectRuntime.InPlay)
        .SelectMany(figure => MovementFootprint.Of(figure).Cells())
        .Concat(TableGeometry.GroundCells(Board, rules.Room.Package, def => def.CountsAsFigure) ?? []).ToHashSet();

    private void PlaceToken()
    {
        var definition = rules.Room.Package.Tokens.Single(token => token.Id == ArgText("tokenDefId"));
        var label = ContentName.Display(definition.Name, definition.NameZh);
        var destination = Read<TargetSpec>("destination")!;
        var count = Number("count", 1, 1);
        var optional = Read<bool>("optional");
        var occupied = Read<bool?>("allowOccupied") == false
            ? OccupiedFigureCells()
            : new HashSet<Cell>();
        var selected = Read<TargetSpec>("source") is { } source
            ? TokenPlacementFromSources(source, destination, count, optional, occupied, label)
            : TokenPlacementCells(TargetCandidates(destination).Where(item => !occupied.Contains(item.Point.Cell)).ToList(),
                count, optional, destination.Kind == "playerChoice", label, MayIncludePrivateTargets(destination));
        if (rules.IsPaused)
            return;
        // 数量对得上才算移动，否则仍分开写移除和放置。
        var lifted = state.LiftedTokens.Where(token => token.DefId == definition.Id).Select(token => token.From).ToArray();
        var moved = lifted.Length > 0 && lifted.Length == selected.Count;
        if (moved)
            state.LiftedTokens.RemoveAll(token => token.DefId == definition.Id);
        else
            LogLiftedAsRemoved(definition.Id);
        if (selected.Count == 0)
            return;

        var attackable = definition.Attackable;
        if (Arg("health").ValueKind != JsonValueKind.Undefined)
        {
            var health = Number("health", 1);
            attackable = attackable is null ? new(health) : attackable with { Health = health };
        }
        var placed = new List<string>();
        foreach (var target in selected)
        {
            var cell = target.Point.Cell;
            var token = new TokenView(RoomState.NewId(), definition.Id, label, definition.Color, cell.X, cell.Y, true, TokenOwner(ArgText("owner")))
            {
                BackImage = definition.BackImage,
                BackColor = definition.BackColor,
                Terrain = ArgText("terrain") ?? definition.Terrain
            };
            Board.Tokens.Add(AttackableOptions.Initialize(token, attackable));
            placed.Add(token.Id);
            if (Read<bool>("linkToCard") && Source.CardId is { } cardId)
                Board.Effects.CardTokens[cardId] = token.Id;
        }
        if (ArgText("storeAs") is { } key)
            state.Values[key] = JsonSerializer.SerializeToElement(placed);
        var location = LogLocation.To(rules.Room, Board, selected.Select(target => target.Point.Cell));
        var summary = BattleReport.Token(label, selected.Count, moved, location);
        if (moved)
            rules.Log("token.move", $"{EffectLabel}，{label} 移动{location}。", Audience,
                summary: summary, resultOrder: ResultOrder(summary));
        else
        {
            completionSummary = summary;
            state.Details.Add($"放置了 {selected.Count} 枚 {label}。");
        }
        state.Changed = true;
    }

    // 效果先移除一种标记、随后又放同一种，在桌上就是把它挪了位置。移除时先记下原位，放好后写成一句。
    // 暗面标记照旧分开写，免得从落点看出它原来是什么。
    private bool LiftForPlacement(TokenView token)
    {
        if (Board.Story is not null || !token.FaceUp || !state.Steps.Skip(1).Any(step => step.Operation.Type == "placeToken"
            && EffectRuntime.Text(step.Operation.Arguments?.GetValueOrDefault("tokenDefId") ?? default) == token.DefId))
            return false;
        state.LiftedTokens.Add(new(token.DefId!, token.Label, new(token.X, token.Y), token.Id));
        return true;
    }

    // 没有放回来的就是移除，补上那一行。
    private void LogLiftedAsRemoved(string? defId = null)
    {
        foreach (var token in state.LiftedTokens.Where(token => defId is null || token.DefId == defId))
            rules.Log("token.remove", $"移除标记物 {token.Label}", Audience,
                changes: token.Id is { } id ? [new("token.remove", TokenId: id)] : null);
        state.LiftedTokens.RemoveAll(token => defId is null || token.DefId == defId);
    }

    private List<EffectTarget> TokenPlacementCells(List<EffectTarget> candidates, int count, bool optional,
        bool alwaysChoose, string label, bool hideOptionCount)
    {
        var selected = new List<EffectTarget>();
        for (var index = 0; index < count && candidates.Count > 0; index++)
        {
            var id = Pick($"destination:{index}", candidates.Select(TargetOption).ToArray(),
                $"把{label}放到哪格？", always: alwaysChoose, optional: optional, hideOptionCount: hideOptionCount);
            if (rules.IsPaused)
                return [];
            if (id is null)
                break;

            var target = candidates.Single(item => item.Id == id);
            selected.Add(target);
            candidates.Remove(target);
        }
        return selected;
    }

    private List<EffectTarget> TokenPlacementFromSources(TargetSpec source, TargetSpec destination, int count,
        bool optional, HashSet<Cell> occupied, string label)
    {
        // 待选完成前棋盘不变。续跑时按保存的顺序重建来源与预留落点。
        var sources = Candidates(source, limit: false)
            .Where(item => !Board.Interaction.Carriers.ContainsKey(item.Id))
            .DistinctBy(item => item.Id)
            .Select(item => (Token: item, Cells: Candidates(destination, limit: false, spatialAnchor: item)
                .Where(cell => !occupied.Contains(cell.Point.Cell)).DistinctBy(cell => cell.Id).ToArray()))
            .Where(item => item.Cells.Length > 0)
            .Take(source.Limit ?? int.MaxValue)
            .ToList();
        var selected = new List<EffectTarget>();
        var reserved = new HashSet<Cell>();
        for (var index = 0; index < count && sources.Count > 0; index++)
        {
            var sourceOptions = sources.Where(item => item.Cells.Any(cell => !reserved.Contains(cell.Point.Cell)))
                .Select(item => new ChoiceOptionView(item.Token.Id,
                    $"{TargetChoiceLabel(item.Token, Seat)}（{CellLabel.For(item.Token.Point.Cell.X, item.Token.Point.Cell.Y)}）")
                {
                    Cell = item.Token.Point.Cell
                })
                .ToArray();
            var id = Pick($"source:{index}", sourceOptions, $"以哪枚标记为准放置{label}？",
                always: source.Kind == "playerChoice", optional: optional, hideOptionCount: true);
            if (rules.IsPaused)
                return [];
            if (id is null)
                break;

            var origin = sources.Single(item => item.Token.Id == id);
            var cells = origin.Cells.Where(cell => !reserved.Contains(cell.Point.Cell))
                .Take(destination.Limit ?? int.MaxValue).ToArray();
            var cellId = Pick($"destination:{index}", cells.Select(cell => new ChoiceOptionView(cell.Id, cell.Label)
                { Cell = cell.Point.Cell }).ToArray(), $"把{label}放到哪格？", always: destination.Kind == "playerChoice", hideOptionCount: true);
            if (rules.IsPaused)
                return [];

            var target = cells.Single(cell => cell.Id == cellId);
            selected.Add(target);
            reserved.Add(target.Point.Cell);
            sources.Remove(origin);
        }
        return selected;
    }

    private void SetActivationLimits(bool incapacitate)
    {
        if (Target(legal: item => item.Figure is not null)?.Figure is not { } figure)
            return;
        var actions = Number("actions", 1, incapacitate ? 1 : 2);
        ActionEngine.SetActivationLimits(Board, figure, new(actions,
            Read<string[]>("allowedKinds"), Read<Dictionary<string, int>>("limits"), Read<string[]>("allowedEffects"),
            Read<bool>("preventPush"), Read<bool>("movementPointsOnlyDuringActivation"),
            Read<bool>("movementPointsOnlyFromMove"), Read<bool>("priorityWhileDefeatDeferred")));
        if (incapacitate)
        {
            var flags = new Dictionary<string, bool>(figure.Flags) { ["incapacitated"] = true };
            FigureDamage.SetConditions(Board, figure with { Flags = flags }, []);
        }
        state.Changed = true;
    }

    private void LimitActivationActions()
    {
        if (Board.Activation is not { FigureId: not null } active || active.FigureId != state.Window.FigureId)
            return;

        var actions = Number("actions", 0);
        var actionState = Board.ActionState;
        if (actions >= actionState.BaseActions)
            return;

        // 只减少本次激活的基础额度，保留额外行动及以后激活的任务规则。
        var reduction = actionState.BaseActions - actions;
        Board.ActionState = actionState with { BaseActions = actions };
        Board.Activation = active with { ActionsLeft = Math.Max(actionState.RestrictedActions.Length, active.ActionsLeft - reduction) };
        state.Changed = true;
    }

    private void SetActivationActionAvailability()
    {
        if (Target(legal: item => item.Figure is not null)?.Figure is not { } figure
            || Board.Activation?.FigureId != figure.Id)
            return;
        if (SetAvailability(Board, Read<string[]>("actions")!, Read<bool>("available")))
            state.Changed = true;
    }

    internal static bool SetAvailability(BoardState board, string[] actions, bool available)
    {
        var blocked = board.ActionState.BlockedActions;
        var updated = available
            ? blocked.Where(action => !actions.Contains(action)).ToArray()
            : blocked.Concat(actions).Distinct(StringComparer.Ordinal).ToArray();
        if (blocked.SequenceEqual(updated))
            return false;
        board.ActionState = board.ActionState with { BlockedActions = updated };
        return true;
    }

    internal bool HasAbilityToSuppress() =>
        Step.Operation.Type != "suppressAbilities" || Read<DurationSpec>("duration")?.Type != "activation"
        || ActivationAbilities().Length > 0;

    private string[] ActivationAbilities()
    {
        if (Board.Activation is not { Id: not null, FigureId: { } id } || id != Source.FigureId
            || Board.Figures.Find(item => item.Id == id) is not { } actor)
            return [];

        // 同一项能力可在不同单位上有各自的定义。只询问并停用当前棋子实际持有的项。
        var ids = Read<string[]>("effectIds")!;
        return (rules.Room.Package.Effects ?? []).Where(effect => effect.Source.Kind == "unit"
            && effect.Source.Ref == actor.UnitDefId && ids.Contains(effect.Id)
            && EffectRuntime.HasUnitAbility(Board, actor, effect)
            && !EffectRuntime.IsAbilitySuppressed(Board, id, effect.Id)).Select(effect => effect.Id).ToArray();
    }

    private void SuppressAbilities()
    {
        var duration = Read<DurationSpec>("duration")?.Type;
        var attachment = duration == "attachment";
        var activation = duration == "activation";
        var cardId = attachment ? Source.CardId : null;
        var groupId = cardId is null ? null : Board.Zones.SelectMany(zone => zone.Cards)
            .FirstOrDefault(card => card.Id == cardId)?.AttachedToGroupId;
        var figure = attachment ? null : activation ? Board.Figures.Find(item => item.Id == Source.FigureId)
            : Target(legal: item => item.Figure is not null)?.Figure;
        if (attachment ? groupId is null || cardId is null : figure is null)
            return;

        var effectIds = activation ? ActivationAbilities() : Read<string[]>("effectIds")!;
        var added = 0;
        foreach (var effectId in effectIds)
        {
            var suppression = new SuppressedAbility(figure?.Id, effectId, attachment ? 0 : Board.Round)
            {
                GroupId = groupId,
                AttachmentCardId = cardId,
                ActivationId = activation ? Board.Activation?.Id : null
            };
            if (Board.Effects.SuppressedAbilities.Contains(suppression))
                continue;
            Board.Effects.SuppressedAbilities.Add(suppression);
            added++;
        }

        if (added == 0)
            return;
        state.Details.Add(figure is null ? $"附属牌停用本组 {added} 项能力。" : $"{GroupDisplay.InSentence(rules.Room, Board, figure)}{(activation ? "本次激活" : "本轮")}停用 {added} 项能力。");
        state.Changed = true;
    }

    private void AllowRepeatSpecialAction()
    {
        if (Source.FigureId is not { } id || Board.Activation?.FigureId != id)
            return;
        Board.ActionState = Board.ActionState with { RepeatSpecialActionAllowed = true };
        state.Changed = true;
    }

    private void AllowMultipleAttacks()
    {
        if (Target(legal: item => item.Figure is not null)?.Figure is not { } figure
            || Board.Activation?.FigureId != figure.Id)
            return;
        var current = Board.ActionState;
        Board.ActionState = Arg("minDamage").ValueKind == JsonValueKind.Undefined
            ? current with { MultipleAttacksAllowed = true }
            : current with
            {
                MultipleAttacksMinDamage = Math.Min(Number("minDamage", 1), current.MultipleAttacksMinDamage ?? int.MaxValue)
            };
        state.Changed = true;
    }

    private void ExtraAction()
    {
        if (Target() is not { Figure: { } figure })
            return;
        var active = RequireActive(figure);
        var action = Board.ActionState;
        if (Arg("perHostileDefeat").ValueKind == JsonValueKind.True)
        {
            Board.ActionState = action with { ActionsGrantedForDefeats = action.ActionsGrantedForDefeats ?? 0 };
            state.Changed = true;
            return;
        }
        var kind = ArgText("actionKind");
        Board.ActionState = action with
        {
            GrantedActions = checked(action.GrantedActions + 1),
            RestrictedActions = kind is null ? action.RestrictedActions : [.. action.RestrictedActions, kind]
        };
        Board.Activation = active with { ActionsLeft = checked(active.ActionsLeft + 1) };
        var summary = BattleReport.Action(GroupDisplay.InSentence(rules.Room, Board, figure), active.ActionsLeft, kind);
        if (summary is not null)
            rules.Log("effect.result", $"{EffectLabel}，{summary}。", StoryVisibility.Intersect(Audience, FigureDamage.Audience(Board, figure.Id)),
                summary: summary, resultOrder: ResultOrder(summary));
        state.Changed = true;
    }

    private ActivationView RequireActive(FigureView figure) =>
        Board.Activation is { } active && active.FigureId == figure.Id
            ? active : throw new OperationError("效果目标当前没有激活");

    private void ExtraActivation()
    {
        if (Target() is not { Figure: { } figure })
            return;
        var to = ActivationGroup(figure);
        if (ArgText("action") == "transfer")
        {
            if (Target("from") is not { Figure: { } donor })
                return;
            var from = ActivationGroup(donor);
            var group = Board.Groups[from];
            if (from == to || group.ActivationTokens <= Math.Max(1, group.ActivationsUsed))
                throw new OperationError("转出方没有可转交的额外激活标记");
            // 多出的独立标记优先转交。只有交出最后一枚额外标记时，轮末才向新持有人收回。
            if (Board.Story is { } story && story.RotatingExtraGroupId == group.Id && group.ActivationTokens == 2)
                story.RotatingExtraGroupId = Board.Groups[to].Id;
            Board.Groups[from] = group.WithActivations(group.ActivationTokens - 1, group.ActivationsUsed);
        }
        var recipient = Board.Groups[to];
        Board.Groups[to] = recipient.WithActivations(checked(recipient.ActivationTokens + 1), recipient.ActivationsUsed);
        if (ArgText("action") == "grant" && FigureDamage.Audience(Board, figure.Id) is null)
            completionSummary = BattleReport.Resource(GroupDisplay.InSentence(rules.Room, Board, figure) + "激活标记",
                recipient.ActivationTokens, Board.Groups[to].ActivationTokens);
        state.Changed = true;
    }

    private int ActivationGroup(FigureView figure)
    {
        var index = Board.Groups.FindIndex(group => group.Id == figure.GroupId && group.ActivationTokens > 0);
        return index >= 0 ? index : throw new OperationError("效果目标无法激活");
    }

    private void SetRoundInitiative()
    {
        var story = Board.Story ?? throw new OperationError("当前房间没有任务先手规则");
        var seat = ArgText("seat")!;
        story.RoundInitiative = seat;
        Board.Initiative = seat;
        state.Changed = true;
    }

    private void PrioritizeNextActivation()
    {
        var (story, groupId) = ActivationStoryGroup();
        story.PriorityActivation = new(groupId, checked(Board.Round + 1));
        state.Changed = true;
    }

    private void SetRegularActivation()
    {
        var (story, groupId) = ActivationStoryGroup();
        if (Read<bool>("enabled"))
            state.Changed |= story.InsertOnlyGroups.Remove(groupId);
        else
            state.Changed |= story.InsertOnlyGroups.Add(groupId);
    }

    private (StoryState Story, string GroupId) ActivationStoryGroup()
    {
        var story = Board.Story ?? throw new OperationError("当前房间没有剧本部署组");
        var reference = Reference(ArgText("groupRef"))!;
        var id = story.Groups.GetValueOrDefault(reference) ?? reference;
        if (!Board.Groups.Any(group => group.Id == id))
            throw new OperationError($"找不到剧本部署组「{reference}」");
        return (story, id);
    }

    private void Deploy()
    {
        if (rules.Story is null)
            throw new OperationError("当前房间没有剧本部署组");
        var reference = Reference(ArgText("groupRef")) ?? ArgText("groupRef")!;
        var result = rules.Story.DeployFromEffect(reference, ArgText("regionId"),
            (figure, fits) => PickFit($"deploy:{figure.Id}", figure.W, fits, "部署在哪格？", choosingSeat: figure.Owner,
                hideOptionCount: !StoryVisibility.CanSeeGroup(Board, figure.GroupId, null)));
        if (result is null)
            return;
        if (result.Audience is not null)
            rules.Log(result.Type, result.Text, result.Audience);
        state.Changed = true;
    }

    private void ReserveDeploymentGroup()
    {
        var story = rules.Story ?? throw new OperationError("当前房间没有剧本部署组");
        var reference = Reference(ArgText("groupRef")) ?? ArgText("groupRef")!;
        var result = story.ReserveDeploymentGroup(reference);
        rules.Log(result.Type, result.Text, result.Audience);
        state.Changed = true;
    }

    private void ReserveDeploymentGroups()
    {
        var story = rules.Story ?? throw new OperationError("当前房间没有剧本部署组");
        // 前一队选完才建立组。每次预留重算余量，队内仍逐组扣费。
        var remainingCopies = story.RemainingOpeningDeploymentCopies(
            Read<Dictionary<string, int>>("maxCopiesByUnitDefId") ?? []);
        var available = story.AvailableOpeningDeploymentUnits(Read<string[]>("unitDefIds")!, remainingCopies);
        var selected = ChooseOpeningDeploymentGroups(available, Number("maxTotalCost"), sharedSlot: remainingCopies);
        if (rules.IsPaused || selected.Count == 0)
            return;
        foreach (var entry in story.ReserveDeploymentGroups(ArgText("reservationId")!, selected,
            Arg("noReinforce").ValueKind == JsonValueKind.True, Arg("noRedeploy").ValueKind == JsonValueKind.True))
            rules.Log(entry.Type, entry.Text, entry.Audience);
        state.Changed = true;
    }

    private void SelectOpenDeploymentGroups()
    {
        var story = rules.Story ?? throw new OperationError("当前房间没有剧本部署组");
        var maxCopies = Number("maxCopies", minimum: 1, fallback: 256);
        var sharedSlot = (Read<string[]>("sharedSlotUnitDefIds") ?? [])
            .ToDictionary(id => id, _ => maxCopies);
        var remainingCopies = story.RemainingOpeningDeploymentCopies(
            Read<Dictionary<string, int>>("maxCopiesByUnitDefId") ?? []);
        foreach (var (id, copies) in remainingCopies)
            sharedSlot[id] = copies;

        var available = story.AvailableOpeningDeploymentUnits(Read<string[]>("unitDefIds")!, remainingCopies, openGroups: true);
        var count = Number("count", minimum: 1);
        var distinct = available.Count(unit => !unit.Unique && !sharedSlot.ContainsKey(unit.Id))
            + available.Where(unit => unit.Unique).Select(unit => unit.Name).Distinct().Count();
        if (available.Any(unit => sharedSlot.ContainsKey(unit.Id)))
            distinct++;
        if (distinct < count)
            throw new OperationError("自选部署组的可用候选不足");
        var selected = ChooseOpeningDeploymentGroups(available, budget: null, count, sharedSlot);
        if (rules.IsPaused)
            return;
        foreach (var entry in story.RegisterOpenDeploymentGroups(selected))
            rules.Log(entry.Type, entry.Text, entry.Audience);
        state.Changed = true;
    }

    private List<UnitDef> ChooseOpeningDeploymentGroups(List<UnitDef> available, int? budget, int? count = null,
        IReadOnlyDictionary<string, int>? sharedSlot = null)
    {
        var selected = new List<UnitDef>();
        var sharedSlotTaken = false;
        while (true)
        {
            var options = available.Where(unit => (budget is null || unit.Cost <= budget)
                    && (count != 0 || sharedSlotTaken && sharedSlot?.ContainsKey(unit.Id) == true))
                .Select(unit => new ChoiceOptionView($"unit:{unit.Id}",
                    $"{ContentName.Display(unit.Name, unit.NameZh)}（{unit.Cost}）")).ToArray();
            // 保留预留待选的键，旧房间可以恢复尚未完成的选择。
            var choice = Pick($"reserve:{selected.Count}", options, ArgText("prompt")!,
                always: true, optional: count == 0 || count is null && selected.Count > 0, hideOptionCount: true,
                choosingSeat: "p1");
            if (choice is null)
                break;
            var unit = available.Single(item => item.Id == choice[5..]);
            selected.Add(unit);
            budget -= unit.Cost;
            if (sharedSlot is not null && sharedSlot.TryGetValue(unit.Id, out var maxCopies))
            {
                if (!sharedSlotTaken)
                    count--;
                sharedSlotTaken = true;
                if (selected.Count(item => item.Id == unit.Id) == maxCopies)
                    available.Remove(unit);
            }
            else
            {
                count--;
                available.RemoveAll(item => item.Id == unit.Id || unit.Unique && item.Unique && item.Name == unit.Name);
            }
        }
        return selected;
    }

    private void AddOpenDeploymentGroup()
    {
        var story = rules.Story;
        if (story is null || story.IsEnded)
            return;
        var available = AdditionalOpenDeploymentUnits(story);
        var options = available.Select(unit => new ChoiceOptionView(unit.Id,
            $"{ContentName.Display(unit.Name, unit.NameZh)}（{unit.Cost}）")).ToArray();
        var choice = Pick("openDeploymentGroup", options, ArgText("prompt")!,
            optional: Arg("optional").ValueKind == JsonValueKind.True, choosingSeat: "p1", hideOptionCount: true);
        if (choice is null)
            return;
        var sharedUnits = Arg("shareFirstDeployDiscount").ValueKind == JsonValueKind.True
            ? Read<string[]>("unitDefIds") : null;
        var result = story.AddOpenDeploymentGroup(available.Single(unit => unit.Id == choice),
            Number("firstDeployDiscount", minimum: 0, fallback: 0), sharedUnits);
        rules.Log(result.Type, result.Text, result.Audience);
        state.Changed = true;
    }

    private void AddEarnedVillainOpenGroup()
    {
        var story = rules.Story;
        if (story?.TryActiveCampaign() is not { Story: not null } campaign || story.IsEnded)
            return;
        var earned = StoryEngine.EarnedDeploymentUnits(campaign);
        var factions = Read<string[]>("factions");
        var ids = rules.Room.Package.Units.Where(unit => earned.Contains(unit.Id)
            && (factions is null || factions.Contains(unit.Faction))).Select(unit => unit.Id).ToArray();
        var available = story.AvailableAdditionalOpenDeploymentUnits(ids, maxCopies: 1);
        var options = available.Select(unit => new ChoiceOptionView(unit.Id,
            $"{ContentName.Display(unit.Name, unit.NameZh)}（{unit.Cost}）")).ToArray();
        if (Pick("addEarnedVillainOpenGroup", options, ArgText("prompt")!, choosingSeat: "p1", hideOptionCount: true) is not { } choice)
            return;
        var result = story.AddOpenDeploymentGroup(available.Single(unit => unit.Id == choice), 0, null);
        rules.Log(result.Type, result.Text, result.Audience);
        state.Changed = true;
    }

    private UnitDef[] AdditionalOpenDeploymentUnits(StoryEngine story) =>
        story.AvailableAdditionalOpenDeploymentUnits(Read<string[]>("unitDefIds")!,
            Number("maxCopies", minimum: 1, fallback: 256));

    private bool HasSecretAgendaOpenDeploymentCandidate() =>
        !Definition.Source.SecretAgenda || state.Steps.FirstOrDefault()?.Operation.Type != "addOpenDeploymentGroup"
        || rules.Story is { IsEnded: false } story && AdditionalOpenDeploymentUnits(story).Length > 0;

    private void OpenDeploymentWindow()
    {
        var story = rules.Story ?? throw new OperationError("当前房间没有剧本部署组");
        var result = story.OpenDeploymentWindow(ArgText("regionId"), Read<string[]>("unitDefIds"),
            Read<string[]>("excludeUnitDefIds"), Arg("maxGroups").ValueKind == JsonValueKind.Undefined
                ? null : Number("maxGroups", minimum: 1),
            Arg("allowInactiveRegion").ValueKind == JsonValueKind.True,
            Arg("allowReinforcement").ValueKind == JsonValueKind.True,
            Arg("exhaustGroups").ValueKind == JsonValueKind.True,
            Arg("strictRegion").ValueKind == JsonValueKind.True,
            Arg("maxTotalCost").ValueKind == JsonValueKind.Undefined ? null : Number("maxTotalCost"),
            Arg("optionalDeployment").ValueKind == JsonValueKind.True,
            Read<StoryDeploymentDiscount>("deploymentDiscount"));
        rules.Log(result.Type, result.Text, "p1");
        state.Changed = true;
    }

    private void SetDeploymentGroupRestrictions()
    {
        var groupId = ArgText("groupRef") is { } groupRef
            ? Board.Story is { } story ? ResolveStoryGroup(story, groupRef).Id : Reference(groupRef)
            : null;
        if (groupId is not null && Board.Figures.Find(figure => figure.Id == groupId) is { } figure)
            groupId = figure.GroupId;
        if (groupId is null && Target() is { } target)
            groupId = target.Figure?.GroupId ?? (target.Kind == "deploymentGroup" ? target.Id : null);
        if (groupId is null || !Board.Groups.Any(group => group.Id == groupId))
            return;

        var duration = Read<DurationSpec>("duration")!;
        Board.Effects.DeploymentRestrictions.Add(new(groupId,
            Arg("noReinforce").ValueKind == JsonValueKind.True,
            Arg("noRedeploy").ValueKind == JsonValueKind.True,
            duration.Type, duration.Type == "attachment" ? Source.CardId! : Period(duration.Type)));
        state.Changed = true;
    }

    private void RevealOpenDeploymentGroups()
    {
        if (rules.Story is not { IsEnded: false } story)
            return;
        var groups = Board.Story!;
        var units = (groups.OpenDeploymentGroups ?? []).Concat(groups.AdditionalOpenDeploymentGroups)
            .Where(groups.UnrevealedReserveGroups.ContainsKey)
            .Select(id => Board.Groups.Find(group => group.Id == id)?.UnitDefId).OfType<string>().ToArray();
        story.RevealOpenDeploymentGroups();
        if (units.Length > 0)
            rules.Note(LogChange.Reveal(null, "stay", units));
        state.Changed = true;
    }

    private void SetOpenDeploymentEligibility()
    {
        var story = rules.Story;
        if (story is null || story.IsEnded)
            return;
        if (Arg("ignoreRosterExclusions").ValueKind == JsonValueKind.True)
            story.IgnoreOpenDeploymentRosterExclusions = true;
        foreach (var tag in Read<string[]>("ignoreTags") ?? [])
            story.OpenDeploymentIgnoredTags.Add(tag);
        foreach (var faction in Read<string[]>("ignoreFactions") ?? [])
            story.OpenDeploymentIgnoredFactions.Add(faction);
        state.Changed = true;
    }

    private void CreateDeploymentGroup()
    {
        var unit = rules.Room.Package.Units.FirstOrDefault(item => item.Id == ArgText("unitDefId"));
        if (unit is null)
            throw new OperationError("找不到效果使用的单位定义");
        var owner = ArgText("owner")!;
        if (unit.Mode is not null && unit.Mode != rules.Room.Mode)
            throw new OperationError($"当前模式不能加入 {ContentName.Display(unit.Name, unit.NameZh)}");
        if (rules.Board.Story is not null
            && rules.Room.Package.Scenarios.Single(scenario => scenario.Id == rules.Room.ScenarioId)
                .Script?.RosterExclusions?.GetValueOrDefault(owner)?.Contains(unit.Id) == true)
            throw new OperationError($"本任务的阵容不能加入 {ContentName.Display(unit.Name, unit.NameZh)}");

        var label = ArgText("label") ?? ContentName.Display(unit.Name, unit.NameZh);
        BoardActions.AddGroup(Board, unit, owner, label);
    }

    private bool InSurgeDeploymentWindow => state.Trigger.Timing is RuleTiming.AttackSurgeSpend or RuleTiming.AttackSurgeResolve
        && Board.Attack is { } attack && attack.Id == state.Window.AttackId;

    private int PaidSurges => state.Window.Values?.GetValueOrDefault("attack.surgeCost") is { ValueKind: JsonValueKind.Number } value
        ? value.GetInt32() : 0;

    private void DeployWithSurge()
    {
        if (!InSurgeDeploymentWindow)
            throw new OperationError("只能在当前攻击中花电时部署");
        var groupId = Reference(ArgText("groupRef")) ?? throw new OperationError("找不到部署组");
        var reinforce = ArgText("costKind") == "reinforce";
        var hidden = !StoryVisibility.CanSeeGroup(Board, groupId, null);
        Cell? deploymentPoint = null;
        if (Arg("chooseDeploymentPoint").ValueKind == JsonValueKind.True)
        {
            var points = BoardActions.EligibleSurgeDeploymentPoints(rules, groupId, reinforce, PaidSurges);
            if (points.Length == 0)
                throw new OperationError("这个组没有可用的电部署点");
            deploymentPoint = PickCell("surgeDeploymentPoint", points, "用哪个部署点？", choosingSeat: "p1", hideOptionCount: hidden);
            if (deploymentPoint is null)
                return;
        }

        var log = BoardActions.DeployUsingSurges(rules, groupId, reinforce, PaidSurges, deploymentPoint,
            (figure, fits) => PickFit($"surgeFit:{figure.Id}", figure.W, fits, "部署在哪格？", choosingSeat: "p1",
                hideOptionCount: hidden));
        if (log.Length == 0)
            return;
        state.Details.Add(log);
        state.Changed = true;
    }

    private void DeployCompanion()
    {
        if (Target("owner") is not { Figure: { X: not null, Y: not null } owner }
            || !EffectRuntime.InPlay(owner))
            return;
        var unit = rules.Room.Package.Units.FirstOrDefault(item => item.Id == ArgText("unitDefId"));
        if (unit is null || unit.Figures != 1 || unit.Mode is not null && unit.Mode != rules.Room.Mode
            || rules.Room.Mode == "campaign" && unit.Side is not null && unit.Side != owner.Owner)
            return;
        if (Board.Story is not null
            && rules.Room.Package.Scenarios.Single(scenario => scenario.Id == rules.Room.ScenarioId)
                .Script?.RosterExclusions?.GetValueOrDefault(owner.Owner)?.Contains(unit.Id) == true)
            return;
        var sharedWith = Read<string[]>("sharedActivationWith");
        var previous = Board.Groups.Find(group =>
            group.IsCompanion && group.UnitDefId == unit.Id
            && (rules.Room.Mode == "campaign" || group.Owner == owner.Owner));
        if (previous is { SeatCompanion: true } && (previous.SharedActivationWith is null || sharedWith is null))
            return;
        var previousFigure = previous is null ? null : Board.Figures.Find(figure => figure.GroupId == previous.Id);
        if (previousFigure is not null && EffectRuntime.InPlay(previousFigure)
            && (previous!.Owner != owner.Owner
                || sharedWith is null && previous.SharedActivationWith is null && previous.CompanionOfFigureId == owner.Id))
            return;

        var label = ContentName.Display(unit.Name, unit.NameZh);
        var cell = new Cell(owner.X.Value, owner.Y.Value);
        MovementFootprint? footprint = null;
        if (ArgText("placement") == "adjacent")
        {
            // 原同伴在待选时仍留在地图上，计算新落点时不占格。
            var prototype = new FigureView(previousFigure?.Id ?? "", "", owner.Owner, unit.Id, label, null, null,
                unit.Size.W, unit.Size.H, 0, 0, [], [], false);
            var geometry = Geometry(owner);
            var ownerTarget = MeasureTarget.ForFigure(owner.Id);
            var candidates = StoryPlacement.Fits(rules.Room, Board, new(owner.Owner), null, [], prototype)
                .Where(fit => fit.Cells()
                    .Any(point => geometry.IsAdjacent(ownerTarget, MeasureTarget.At(point)))).ToArray();
            if (PickFit("companionCell", prototype.W, candidates, $"把{label}部署在哪格？", choosingSeat: owner.Owner)
                is not { } selected)
                return;
            footprint = selected;
            cell = selected.Cell;
        }
        else if (ArgText("placement") == "heroSpace")
        {
            var cells = TargetCandidates(new("playerChoice") { ObjectKind = "hero" })
                .Where(item => item.Figure is { } hero && EffectRuntime.InPlay(hero)
                    && StoryVisibility.CanSeeGroup(Board, hero.GroupId, owner.Owner))
                .SelectMany(item => MovementFootprint.Of(item.Figure!).Cells()).Distinct().ToArray();
            if (PickCell("companionCell", cells, $"把{label}部署到英雄占的哪格？", choosingSeat: owner.Owner, deploymentCell: true)
                is not { } selected)
                return;
            cell = selected;
        }
        RemoveCompanion(previous);
        var group = BoardActions.AddGroup(Board, unit, owner.Owner, label, activationTokens: 0) with
        {
            CompanionOfFigureId = owner.Id,
            SharedActivationWith = sharedWith,
            Activated = sharedWith is not null
        };
        Board.Groups[Board.Groups.Count - 1] = group;
        var figureId = group.FigureIds[0];
        var figureIndex = Board.Figures.FindIndex(figure => figure.Id == figureId);
        var figure = Board.Figures[figureIndex] with { X = cell.X, Y = cell.Y };
        if (footprint is not null)
            figure = footprint.Orient(figure);
        Board.Figures[figureIndex] = figure;
        GroupAttachments.Deployed(rules, group);
        state.Changed = true;
    }

    private void RemoveCompanion(GroupView? previous)
    {
        if (previous is null)
            return;
        GroupAttachments.Return(Board, previous.Id);
        Board.Groups.Remove(previous);
        foreach (var oldFigure in Board.Figures.Where(figure => figure.GroupId == previous.Id).ToArray())
            BoardActions.DropCarriedTokens(Board, oldFigure);
        Board.Figures.RemoveAll(figure => figure.GroupId == previous.Id);
    }

    private void ReturnGroup()
    {
        var story = Board.Story ?? throw new OperationError("当前房间没有剧本部署组");
        var group = ResolveStoryGroup(story, ArgText("groupRef")!);
        for (var i = 0; i < Board.Figures.Count; i++)
        {
            var figure = Board.Figures[i];
            if (figure.GroupId == group.Id)
                Board.Figures[i] = figure with { X = null, Y = null };
        }
        GroupAttachments.ReturnSupply(Board, group.Id);
        state.Changed = true;
    }

    private void ReplaceFigure(FigureView figure) =>
        Board.Figures[Board.Figures.FindIndex(item => item.Id == figure.Id)] = figure;
}

internal static partial class EffectRuntime
{
    internal static int TrackerValue(BoardState board, string id) =>
        (int)Math.Clamp((long)(board.Trackers.Find(tracker => tracker.Id == id)?.Value ?? 0)
            + board.Effects.TrackerModifiers.Where(item => item.TrackerId == id).Sum(item => (long)item.Delta),
            int.MinValue, int.MaxValue);

    internal static string? Period(BoardState board, string scope, string? attackId = null) => scope switch
    {
        "attack" => attackId ?? board.Attack?.Id,
        // 激活间的插入攻击共用一段限次。下一枚棋子开始激活时，旧段随其他激活效果一起失效。
        "activation" => board.Activation?.Id ?? $"between:{board.Effects.Activations.LastOrDefault()?.ActivationId}",
        "round" => board.Round.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "task" => board.Story is { ResultId: not null } ? null : "task",
        _ => null
    };

    internal static bool IsAbilitySuppressed(BoardState board, string figureId, string effectId) =>
        board.Effects.SuppressedAbilities.Any(item => item.EffectId == effectId
            && (item.AttachmentCardId is { } cardId
                ? board.Figures.Any(figure => figure.Id == figureId && figure.GroupId == item.GroupId)
                    && IsAttachmentActive(board, cardId, item.GroupId)
                : item.FigureId == figureId && SuppressionActive(board, item)));

    private static bool SuppressionActive(BoardState board, SuppressedAbility item) =>
        item.ActivationId is { } id ? IsCurrentPeriod(board, "activation", id) : item.Round == board.Round;

    internal static int AdjustStat(BoardState board, string figureId, string stat, int value)
    {
        var basis = stat == "health" ? MissionValues.Health(board, figureId, value) : value;
        var adjusted = (long)basis + board.Effects.Stats.Where(item => item.FigureId == figureId && item.Stat == stat)
            .Sum(item => (long)item.Delta);
        return stat == "accuracy" ? (int)Math.Clamp(adjusted, int.MinValue, int.MaxValue)
            : (int)Math.Clamp(adjusted, 0, int.MaxValue);
    }

    internal static bool HasModifier(BoardState board, string figureId, string stat) =>
        board.Effects.Stats.Any(item => item.FigureId == figureId && item.Stat == stat && item.Delta > 0);

    internal static bool IsMobile(BoardState board, FigureView figure) =>
        board.Effects.Stats.Any(item => item.Stat == "mobile"
            && (item.FigureId == figure.Id || item.GroupId == figure.GroupId));

    // 暂扣的装备错过了开局时点。取回或换主时只重建常驻属性，不重放其他开局效果。
    internal static void SyncEquipment(RoomState room, BoardState board, ZoneState zone, CardView card)
    {
        if (board.Story is not { ResultId: null })
            return;
        var stats = board.Effects.Stats;
        var refresh = stats.Where(item => item.SourceCardId == card.Id && item.Stat == "health")
            .Select(item => item.FigureId).ToHashSet();
        stats.RemoveAll(item => item.SourceCardId == card.Id);
        foreach (var item in EquipmentStats(room, board, zone, card))
        {
            stats.Add(item);
            if (item.Stat == "health")
                refresh.Add(item.FigureId);
        }
        foreach (var id in refresh)
            RefreshHealth(room, board, id);
    }

    // 旧存档已经算过属性。按本局原牌和持有人逐笔认领已有加成，不补数值，不重放开局。
    internal static void RestoreEquipmentSources(RoomState room, BoardState board)
    {
        var stats = board.Effects.Stats;
        if (board.Story is null || !stats.Any(item => item is { SourceCardId: null, Scope: "task" }))
            return;
        foreach (var zone in board.Zones)
        foreach (var card in zone.Cards)
        {
            if (stats.Any(item => item.SourceCardId == card.Id))
                continue;
            foreach (var expected in EquipmentStats(room, board, zone, card))
            {
                var index = stats.IndexOf(expected with { SourceCardId = null });
                if (index >= 0)
                    stats[index] = expected;
            }
        }
    }

    private static IEnumerable<EffectStat> EquipmentStats(RoomState room, BoardState board, ZoneState zone, CardView card)
    {
        var story = board.Story!;
        const string prefix = "p2-hero-";
        if (card.FaceUp && !card.Disabled && !zone.Disabled && zone.Id.StartsWith(prefix, StringComparison.Ordinal)
            && board.Figures.Find(f => story.HeroIdsByGroup.GetValueOrDefault(f.GroupId) == zone.Id[prefix.Length..]) is { } hero)
        {
            foreach (var effect in room.Package.Effects ?? [])
            {
                if (effect.Source.Kind != "card" || effect.Source.Ref != card.DefId || effect.Mode != "passive"
                    || !effect.Timing.Contains(RuleTiming.MissionStart) || effect.Conditions is not null
                    || effect.Cost is not null || effect.Fallback == "manual")
                    continue;
                foreach (var operation in effect.Operations)
                {
                    if (operation.Type != "modifyStat" || operation.Arguments is not { } args
                        || Text(args.GetValueOrDefault("stat")) is not ("health" or "speed" or "strain")
                        || !args.TryGetValue("duration", out var duration) || duration.GetProperty("type").GetString() != "task"
                        || !args.TryGetValue("target", out var target) || target.GetProperty("kind").GetString() != "self"
                        || !args.TryGetValue("delta", out var delta) || delta.ValueKind != JsonValueKind.Number)
                        continue;
                    var stat = args["stat"].GetString()!;
                    yield return new(hero.Id, stat, delta.GetInt32(), "task", "task") { SourceCardId = card.Id };
                }
            }
        }
    }

    internal static void RefreshHealth(RoomState room, BoardState board, string id)
    {
        var i = board.Figures.FindIndex(item => item.Id == id);
        if (i < 0)
            return;
        var figure = board.Figures[i];
        var face = FigureRules.CurrentFace(ActionEngine.Unit(room, figure), figure.IsWounded);
        var effectiveBase = (figure.Health ?? face.Health) - figure.EffectHealthDelta;
        var adjusted = AdjustStat(board, id, "health", effectiveBase + SkirmishCarry.Health(room, board, id));
        var inherited = figure.Health is null || figure.EffectHealthInherited;
        board.Figures[i] = figure with
        {
            Health = adjusted == face.Health && inherited ? null : adjusted,
            EffectHealthDelta = adjusted - effectiveBase,
            EffectHealthInherited = adjusted != effectiveBase && inherited
        };
    }

    private static bool IsAttachmentActive(BoardState board, string cardId, string? groupId = null) =>
        board.Zones.Any(zone => zone.Kind == "play" && !zone.Disabled && zone.Cards.Any(card =>
            card.Id == cardId && card.AttachedToGroupId is not null && (groupId is null || card.AttachedToGroupId == groupId)
            && card.FaceUp && !card.Disabled));

    internal static bool IsCurrentPeriod(BoardState board, string scope, string? period)
    {
        // 选择记忆存的是实际激活编号。激活外的同一次攻击恢复后仍能沿用空编号。
        if (period == Period(board, scope) || scope == "activation" && period is null && board.Activation is null)
            return true;

        // 插入行动期间保留外层激活的定时效果，恢复时再清理本次行动的效果。
        if (scope == "activation")
        {
            for (var state = board.ActionState; state.IsInsertedAction && state.SuspendedActivation is { } suspended;
                state = suspended.ActionState)
                if (suspended.Activation?.Id == period)
                    return true;
        }
        return false;
    }

    internal static void Expire(RoomState room, BoardState board)
    {
        bool Ended(EffectStat stat) => stat.Scope == "attachment"
            ? !IsAttachmentActive(board, stat.Period)
            : !IsCurrentPeriod(board, stat.Scope, stat.Period);

        ExpireStats(room, board, Ended);
        board.Effects.RoundActions.RemoveAll(item => item.Round != board.Round);
        if (board.Effects.TrackerModifiers.RemoveAll(item => !IsCurrentPeriod(board, item.Scope, item.Period)) > 0)
            MissionValues.RefreshHealth(room, board, ModePreset.ThreatLevel);
        board.Effects.CostModifiers.RemoveAll(item => !IsCurrentPeriod(board, item.Scope, item.Period));
        board.Effects.DeploymentRestrictions.RemoveAll(item => item.Scope == "attachment"
            ? !IsAttachmentActive(board, item.Period, item.GroupId) : !IsCurrentPeriod(board, item.Scope, item.Period));
        board.Effects.SuppressedAbilities.RemoveAll(item => item.AttachmentCardId is { } cardId
            ? !IsAttachmentActive(board, cardId, item.GroupId) : !SuppressionActive(board, item));
        ExpireConditions(board);
        board.Effects.Choices.RemoveAll(choice => !choice.IsCurrent(board));
        board.Effects.Marks.RemoveAll(mark => !IsCurrentPeriod(board, mark.Scope, mark.Period));
    }

    internal static bool ExpireRoundHealth(RuleBatchContext rules)
    {
        static bool Ends(EffectStat stat) => stat.Scope == "round" && stat.Stat == "health";
        var board = rules.Board;
        var levelChanged = board.Effects.TrackerModifiers.RemoveAll(item => item.Scope == "round") > 0;
        var ids = board.Effects.Stats.Where(Ends).Select(stat => stat.FigureId).ToHashSet();
        if (!levelChanged && ids.Count == 0)
            return false;

        // 等级和直接加减的生命同时到期。按最终上限判击败，避免短暂降到致命值。
        board.Effects.Stats.RemoveAll(Ends);
        RefreshChangedHealth(rules, levelChanged, ids);
        return true;
    }

    internal static void RefreshChangedHealth(RuleBatchContext rules, bool levelChanged, HashSet<string>? ids = null)
    {
        var board = rules.Board;
        var affected = board.Figures.Where(f => ids?.Contains(f.Id) == true
            || levelChanged && MissionValues.HealthUsesTracker(board, f, ModePreset.ThreatLevel)).ToArray();
        foreach (var figure in affected)
            RefreshHealth(rules.Room, board, figure.Id);
        foreach (var before in affected.Where(InPlay))
            FigureDamage.RecheckHealthLoss(rules, before);
    }

    internal static void ExpireAttachmentStats(RoomState room, BoardState board, string cardId) =>
        ExpireStats(room, board, stat => stat.Scope == "attachment" && stat.Period == cardId);

    private static void ExpireStats(RoomState room, BoardState board, Func<EffectStat, bool> ended)
    {
        var expired = board.Effects.Stats.Where(ended).ToArray();
        if (expired.Length == 0)
            return;
        board.Effects.Stats.RemoveAll(stat => ended(stat));
        // 结局回看保留最后一刻的生命上限。下一关重新布置棋子。
        if (board.Story?.ResultId is not null)
            return;
        foreach (var id in expired.Where(stat => stat.Stat == "health").Select(stat => stat.FigureId).Distinct())
            RefreshHealth(room, board, id);
    }
}

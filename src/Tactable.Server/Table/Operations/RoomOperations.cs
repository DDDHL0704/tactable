using Tactable.Server.Table.Rules.Effects;
using System.Text.Json;
using Tactable.Server.Storage;
using Tactable.Server.Campaigns;
using Tactable.Server.Stories;
using Tactable.Server.Content;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

internal sealed partial class RoomService
{
    private const int UndoLimit = 50;

    public Task<TableResult> Do(string connectionId, JsonElement op) => Locked(() =>
    {
        if (!TryGetClient(connectionId, out var room, out var client))
            return new TableResult(false, "请先加入房间");
        var seat = room.SeatOf(client.PlayerId);
        if (seat is null)
            return new TableResult(false, "请先入座");

        var input = new OperationInput(op);
        string? requestId;
        try
        {
            requestId = input.OptionalText("requestId");
        }
        catch (OperationError exception)
        {
            return new TableResult(false, exception.Message);
        }
        if (requestId is { Length: 0 or > 100 })
            return new TableResult(false, "requestId 须为 1 到 100 个字符");
        if (requestId is not null && room.RequestReplays.LastOrDefault(replay =>
                replay.Id == requestId && replay.PlayerId == client.PlayerId) is { } replay)
            return replay.Result;

        var previous = room.Board;
        long? undoneSeq = null;
        long? undoneToSeq = null;
        int undoCount = 0;
        OwnedCard[]? restoredAgendas = null;
        UndoSnapshot? replaced = null;
        bool canReselect = false;
        string? kind = null;
        string type;
        string text;
        BoardState board;
        string? audience = null;
        AgendaChange? agenda = null;
        MovementView? movement = null;
        int? order = null;
        string? summary = null;
        ReportPrompt? prompt = null;
        List<RuleBatchContext.RevealResult>? reveals = null;
        LogChange[]? changes = null;
        IReadOnlyList<StoryLog>? storyActions = null;
        var batchId = RoomState.NewId();
        IReadOnlyList<PendingSupply> completedSupplies = [];
        RuleBatch? pending = null;
        try
        {
            type = input.Text("type");
            if (type == "choice.resolve")
                return ResolveChoice(room, seat, client.PlayerId, input, requestId);
            if (room.PendingBatch is not null && type is not ("undo" or "undo.answer" or "undo.cancel"))
                return Remember(room, client.PlayerId, requestId,
                    new TableResult(false, "还有待选，请先完成选择或撤销", Code: "choicePending"));
            if (input.OptionalLong("seq") is { } expectedSeq && expectedSeq != room.Seq)
                return Remember(room, client.PlayerId, requestId,
                    new TableResult(false, "桌面已更新，请重新操作", Code: "staleSeq"));
            if (type == "campaign.settle")
                return ExecuteSettle(room, seat, client.PlayerId, input, requestId);
            if (room.CampaignTaskStatus == RoomState.SettledTask)
                return Remember(room, client.PlayerId, requestId, new TableResult(false, "任务已结算"));
            if (type is "undo" or "undo.answer" or "undo.cancel")
            {
                var expected = input.OptionalText("undoTargetId");
                var request = room.UndoRequest;
                if (type != "undo")
                {
                    if (request is null || request.RequestId != input.Text("undoRequestId"))
                        throw new OperationError("撤销请求已失效");
                    // 答复只能执行发起时锁定的目标。
                    if (expected is not null && expected != request.TargetId)
                        throw new OperationError("撤销目标已变化，请重新确认");
                    expected = request.TargetId;
                }
                var steps = room.UndoSteps(seat).ToArray();
                var index = expected is null ? 0 : Array.FindIndex(steps, step => step.TargetId == expected);
                if (index < 0)
                    return Remember(room, client.PlayerId, requestId,
                        new TableResult(false, "撤销目标已变化，请重新确认", Code: "staleUndoTarget"));
                if (steps.Length == 0)
                    throw new OperationError("没有可撤销的操作");
                var step = steps[index];
                undoCount = index + 1;
                if (type == "undo")
                {
                    if (room.UndoRequest is not null)
                        throw new OperationError("已有撤销请求，请先处理");
                    // 看席位绑定，不能把断线当作离座。私有开场仍由本席自行撤回。
                    if (previous.SkirmishReadySeats is null && room.Seats.Values.All(s => s.PlayerId is not null))
                    {
                        var destination = $"回到第 {step.Seq} 步之前";
                        var description = undoCount == 1 ? $"{destination}，{UndoSummary(room, step)}"
                            : $"{destination}，共撤销 {undoCount} 步";
                        request = new(RoomState.NewId(), seat, step.TargetId, description, undoCount, step.Seq);
                        return NotifyUndo(room with { UndoRequest = request, UndoResult = null, UndoResultSeat = null },
                            client.PlayerId, requestId, "requested");
                    }
                }
                else
                {
                    if (request is null || request.Steps != undoCount)
                        throw new OperationError("撤销请求已失效");
                    if (type == "undo.cancel")
                    {
                        if (seat != request.Requester)
                            throw new OperationError("只有发起方可以收回请求");
                        return NotifyUndo(room.FinishUndoRequest("cancelled"), client.PlayerId, requestId, "cancelled");
                    }
                    if (seat == request.Requester)
                        throw new OperationError("请等对方答复");
                    if (!input.Bool("accept"))
                        return NotifyUndo(room.FinishUndoRequest("declined"), client.PlayerId, requestId, "declined");
                    seat = request.Requester;
                }
                undoneSeq = steps[0].Seq;
                undoneToSeq = undoCount > 1 ? step.Seq : null;
                restoredAgendas = steps.Take(undoCount).Select(s => s.DiscardedAgenda).OfType<OwnedCard>().ToArray();
                board = step.Board;
                pending = step.PendingBatch;
                audience = step.Audience;
                text = undoCount == 1 ? $"撤销第 {step.Seq} 步" : $"撤销 {undoCount} 步，回到第 {step.Seq} 步之前";
            }
            else
            {
                if (previous.SkirmishResult is not null)
                    throw new OperationError("遭遇战已结束，可撤销");
                if (previous.Story?.ResultId is not null)
                    throw new OperationError("任务已结束，可撤销");
                if (room.MissionId is not null && previous.Story is null)
                    throw new OperationError("请重新开启任务以载入开局布置");
                // 从独立副本执行，失败的操作不会改动当前桌面。
                SkirmishOpening.RequireRosterAction(previous, seat, type, input);
                replaced = ActivationReselection.Prepare(room, seat, ref type, ref input);
                if (replaced is not null)
                    previous = replaced.Board;
                board = CopyBoard(previous);
                if (type == "campaign.useAgenda")
                {
                    (agenda, text, changes) = UseAgenda(room, board, seat, client.PlayerId, input);
                    if (agenda.Action == "reveal")
                        kind = "agenda.reveal";
                }
                else
                {
                    var batch = new RuleBatch(batchId);
                    // 规则也要看到选人前的桌面。原房间留到整步成功后才替换。
                    var start = replaced is null ? room : room.WithBoard(previous);
                    var rules = CreateRules(start, board, seat, room.Seq + 1, batch);
                    var payOnSelection = new BoardActions(start, board, seat, input, rules).PaysInteractionOnSelection(type);
                    var action = ActionEngine.BeginAction(rules, type, input, payOnSelection);
                    (text, audience) = ApplyOperation(rules, client, type, input);
                    if (type == "round.end" && (room.Mode == "campaign" ||
                        previous.Phase != BoardState.StatusPhase && board.Phase == BoardState.StatusPhase))
                        kind = "round.status";
                    text = WithCorrection(rules, type, input, text, audience);
                    if (!payOnSelection && board.SkirmishReadySeats is null)
                        EffectRuntime.AfterOperation(rules, type, input, action);
                    ActionEngine.CompleteAction(rules, type, input, action);
                    ActionEngine.Drain(rules, () => batch.Choice is not null, type);
                    FilterDeploymentChoices(room, board, batch);
                    EffectRuntime.Expire(room, board);
                    OfferCounterattack(room, board, batch, room.Seq + 1);
                    pending = batch.Choice is null ? null : batch;
                    if (pending is null)
                        SkirmishScoring.Update(rules, previous);
                    storyActions = RuleLogs(rules);
                    canReselect = pending is null && ActivationReselection.IsSelection(type, rules, storyActions);
                    if (replaced is not null)
                    {
                        var groupId = previous.Activation?.GroupId ?? input.Text("groupId");
                        var group = previous.Groups.Single(g => g.Id == groupId);
                        var target = input.OptionalText("figureId")
                            ?? (board.Activation?.GroupId == groupId ? board.Activation.FigureId : null);
                        var name = previous.Figures.Find(f => f.Id == target) is { } figure
                            ? GroupDisplay.InSentence(start, previous, figure) : GroupDisplay.Group(previous, group);
                        text = $"改由{name}行动";
                        rules.RecordTurn("replace", TurnView.Of(room.Board.Activation, room.Board.ActionState),
                            TurnView.Of(board.Activation, board.ActionState, "重新选人"));
                    }
                    // 只有交棒或阶段切换时合为一行，真正的触发效果保留自己的受众和顺序。
                    else if (type == "activation.end" && input.OptionalBool("endRemaining") == true
                        && storyActions is [{ Type: "activation.turn" or "round.status" } transition])
                    {
                        text += $"，{transition.Text}";
                        kind = transition.Kind;
                        storyActions = [];
                    }
                    reveals = rules.RevealResults;
                    movement = rules.OperationMovement;
                    order = rules.OperationOrder;
                    changes = rules.TakeChanges();
                    summary = rules.CorrectionSummary ?? rules.MovementSummary ?? rules.PlacementSummary(text);
                    prompt = rules.Prompt;
                    if (type == "activation.figure" && rules.ActivationProgress is { Length: > 0 } progress)
                        summary = text + progress;
                    completedSupplies = rules.CompletedSupplies;
                }
            }
            if (board.SkirmishReadySeats is not null)
                audience = StoryVisibility.Only(seat);
            var recorded = RecordOperation(room.WithBoard(board) with { PendingBatch = pending }, seat,
                text, undoneSeq ?? replaced?.Seq, storyActions, audience, batchId, movement: movement,
                kind: replaced is null ? kind : "activation.reselect", changes: changes, order: order,
                summary: summary, undoneToSeq: undoneToSeq, operation: type, prompt: prompt);
            RuleBatchContext.CompleteReveals(recorded.Log, batchId, reveals);
            var snapshots = room.UndoSnapshots.ToList();
            if (undoCount > 0)
                snapshots.RemoveRange(snapshots.Count - undoCount, undoCount);
            else
            {
                if (replaced is not null)
                    snapshots.RemoveAt(snapshots.Count - 1);
                if (previous.SkirmishReadySeats is not null && board.SkirmishReadySeats is null)
                {
                    // 已经看过对方阵容。可撤销选区和部署，不能再退回编辑阵容。
                    snapshots.Clear();
                    previous = previous with { SkirmishReadySeats = ["p1", "p2"] };
                }
                snapshots.Add(new(batchId, recorded.Seq, previous, audience,
                    agenda is { Action: "discard" } ? agenda.Card : null) { Seat = seat, CanReselect = canReselect });
                if (snapshots.Count > UndoLimit)
                    snapshots.RemoveAt(0);
                KeepAgendasPublic(previous, board, snapshots, agenda);
            }
            CampaignSupply.AttachClaims(recorded.Log, batchId, completedSupplies);
            var result = new TableResult(true, Seq: recorded.Seq, UndoStatus: undoneSeq is null ? null : "undone");
            recorded = WithReplay(recorded with { UndoSnapshots = snapshots }, requestId, client.PlayerId, result);
            room = Save(recorded, type, restoredAgendas, storyActions: storyActions, agenda: agenda);
        }
        catch (NoChangeError exception)
        {
            return Remember(room, client.PlayerId, requestId, new TableResult(false, exception.Message, Code: "noChange"));
        }
        catch (OperationError exception)
        {
            return Remember(room, client.PlayerId, requestId, new TableResult(false, exception.Message));
        }
        catch (CampaignException exception)
        {
            return Remember(room, client.PlayerId, requestId, exception.Latest is { } campaign
                ? new TableResult(false, exception.Message, Code: CampaignException.VersionConflict, Campaign: campaign)
                : new TableResult(false, exception.Message));
        }
        catch (OverflowException)
        {
            return Remember(room, client.PlayerId, requestId, new TableResult(false, "数值超出范围"));
        }

        Log(room, seat, type);
        if (storyActions?.Any(action => action.Type == "map.switch") == true)
            Log(room, seat, "map.switch");
        Broadcast(room);
        return new TableResult(true, Seq: room.Seq, UndoStatus: undoneSeq is null ? null : "undone");
    });

    private static string UndoSummary(RoomState room, UndoSnapshot step)
    {
        const string hidden = "上一步操作";
        var entries = room.Log.Where(l => l.Seq == step.Seq && !l.Undone && l.BatchId == step.BatchId);
        if (step.Audience is not null || entries.FirstOrDefault() is not { Audience: null } summary)
            return hidden;

        // 只有单独留撤销点的待选才从这里恢复。用快照说明会退到哪，不抄私有选项。
        if (step.PendingBatch?.Choice is { } choice)
        {
            if (choice.HandlerId == OpeningAllies.ChooseAlly)
                return OpeningAllies.UndoSummary(room, step.Board);
            if (choice.HandlerId is OpeningHeroPlacement.ChooseHero or OpeningHeroPlacement.PlaceHero)
            {
                var placed = room.Board.Figures.Count(f => f.X is not null
                    && step.Board.Story?.HeroGroups.Contains(f.GroupId) == true
                    && step.Board.Figures.Any(old => old.Id == f.Id && old.X is null)
                    && StoryVisibility.CanSeeFigure(room.Board, f.Id, null));
                var action = placed == 0 ? "已选定要摆放的英雄" : $"已摆放 {placed} 枚英雄棋子";
                return choice.HandlerId == OpeningHeroPlacement.ChooseHero
                    ? $"{action}，撤销后重新选择先摆哪名英雄" : $"{action}，撤销后重选英雄落点";
            }
            if (choice.DeploymentCell)
                return "已选择部署位置，撤销后重选这枚棋子的落点";
        }

        // 逐格移动的摘要只记起步。路线在明细里，实际退回量还包括途中承受或恢复的疲劳。
        var walk = summary.Movement is null ? entries.FirstOrDefault(l => l.Movement?.Mode == "move") : summary;
        if (walk?.Movement is not { Mode: "move" } move)
            return summary.Text;
        if (walk.Audience is not null || !StoryVisibility.CanSeeFigure(step.Board, move.FigureId, null)
            || !StoryVisibility.CanSeeFigure(room.Board, move.FigureId, null))
            return hidden;

        var before = step.Board.Figures.Find(f => f.Id == move.FigureId);
        var after = room.Board.Figures.Find(f => f.Id == move.FigureId);
        var refund = after?.Strain - before?.Strain;
        return refund > 0 ? $"{walk.Text}，撤销退回 {refund} 点疲劳" : walk.Text;
    }

    private TableResult NotifyUndo(RoomState room, Guid player, string? requestId, string status)
    {
        var result = new TableResult(true, Seq: room.Seq, UndoStatus: status);
        room = Save(WithReplay(room, requestId, player, result), updateTime: false);
        Broadcast(room);
        return result;
    }

    private TableResult ResolveChoice(RoomState room, string seat, Guid player, OperationInput input, string? requestId)
    {
        if (room.PendingBatch is not { Choice: { } choice } pending || choice.Id != input.OptionalText("choiceId"))
            return Remember(room, player, requestId, new(false, "这个待选已过期，请刷新桌面", Code: "choiceExpired"));
        if (choice.Seat != seat)
            return Remember(room, player, requestId, new(false, "这个待选由另一方选择", Code: "choiceSeat"));
        if (input.OptionalLong("seq") != room.Seq)
            return Remember(room, player, requestId, new(false, "待选版本已过期，请刷新桌面", Code: "staleChoice"));
        if (requestId is null)
            return new(false, "提交待选须提供 requestId");
        var optionId = input.OptionalText("optionId");
        var combined = input.OptionalBool("combined") == true;
        var options = combined ? choice.Combined?.Options : choice.Options;
        if (options is null || !options.Any(option => option.Id == optionId))
        {
            var reason = choice.Kind == BoardActions.AttackDiceChoiceKind
                ? new BoardActions(room, room.Board, seat, input).InvalidAttackDie(optionId)
                : "这个待选没有该选项";
            return Remember(room, player, requestId, new(false, reason, Code: "choiceOption"));
        }

        // 开场待选没有发起操作。首问可能直接选格，后续英雄和选格共用首问快照。
        // 关部署窗口可能在同一批次交给另一席摆英雄，不能把两席的步骤并到一起。
        var last = room.UndoSnapshots.LastOrDefault();
        var startsDeployment = seat == "p1" && choice.DeploymentCell
            || choice.HandlerId == OpeningAllies.ChooseAlly
            || choice.HandlerId is (OpeningHeroPlacement.ChooseHero or OpeningHeroPlacement.PlaceHero)
                && (last?.BatchId != pending.Id || last.Seat != seat);
        var seq = startsDeployment ? room.Seq + 1 : room.Seq;
        var batch = pending.Copy();
        var board = CopyBoard(room.Board);
        var rules = CreateRules(room, board, seat, seq, batch);
        if (choice.OpenGroups is { } menu)
            rules.Story!.SelectOpeningGroups(menu, input.TextArray("unitDefIds") ?? []);
        var nextSurges = input.TextArray("nextSurgeIds");
        if (choice.HandlerId == BoardActions.SurgeChoice)
            BoardActions.ResumeAttack(rules).SetSurgeOrder(rules, choice, optionId!, nextSurges);
        else if (nextSurges is not null)
            throw new OperationError("只有花电时能提交电能力");
        var targetId = input.OptionalText("targetId");
        if (combined)
        {
            if (targetId is not null)
                throw new OperationError("合并选择不能另传目标");
            rules.ResolveCombined(optionId!);
        }
        else
            rules.Resolve(optionId!, targetId);
        ActionEngine.Drain(rules, () => batch.Choice is not null, "choice.resolve");
        FilterDeploymentChoices(room, board, batch);
        EffectRuntime.Expire(room, board);
        OfferCounterattack(room, board, batch, seq);
        if (batch.Choice is null && room.BatchStart(batch.Id) is { } start)
            SkirmishScoring.Update(rules, start);
        var storyActions = RuleLogs(rules);
        var result = new TableResult(true, Seq: seq);
        // 一枚棋子的落位单独记步。自动落位和一次提交整组仍随原操作撤回。
        var snapshots = room.UndoSnapshots.ToList();
        if (startsDeployment)
        {
            // 撤销后重选会沿用开场批次。旧的确认须与新步骤区分。
            snapshots.Add(new(batch.Id, seq, room.Board) { PendingBatch = pending, Seat = seat, UndoId = RoomState.NewId() });
            if (snapshots.Count > UndoLimit)
            {
                if (room.Mode == "skirmish" && snapshots[0].BatchId == batch.Id)
                    snapshots[1] = snapshots[1] with { ScoreBaseline = room.BatchStart(batch.Id) };
                snapshots.RemoveAt(0);
            }
        }
        KeepAgendasPublic(room.Board, board, snapshots);
        var resumed = room.WithBoard(board) with { PendingBatch = batch.Choice is null ? null : batch,
            UndoSnapshots = snapshots };
        // 选项文字只给作答席。公开花电结果取骰卡上实际入账的项目，其余结果由各自的明细报告。
        var summary = "";
        if (choice.HandlerId == BoardActions.SurgeChoice && room.Board.Attack is { } attack
            && board.Rolls.Find(r => r.Id == attack.Id) is { Steps: { } steps } roll
            && StoryVisibility.CanSeeRoll(board, roll, null)
            && steps.SurgesSpent.Skip(attack.Purchases.Length).ToArray() is { Length: > 0 } paid)
        {
            var before = room.Board.Rolls.Find(r => r.Id == attack.Id)?.Steps?.Surge.Spent ?? 0;
            summary = $"{room.Seats[seat].Label}花 {steps.Surge.Spent - before} 电选择了{string.Join("、", paid.Select(s => s.Label))}";
        }
        resumed = RecordOperation(resumed, seat, "完成规则选择", storyActions: storyActions, summary: summary,
            batchId: batch.Id, continuing: !startsDeployment, changes: rules.TakeChanges(),
            movement: rules.OperationMovement, order: rules.OperationOrder);
        CampaignSupply.AttachClaims(resumed.Log, batch.Id, rules.CompletedSupplies);
        RuleBatchContext.CompleteReveals(resumed.Log, batch.Id, rules.RevealResults);
        room = Save(WithReplay(resumed, requestId, player, result),
            startsDeployment ? choice.HandlerId : null, storyActions: storyActions);
        Log(room, seat, "choice.resolve");
        if (storyActions.Any(action => action.Type == "map.switch"))
            Log(room, seat, "map.switch");
        Broadcast(room);
        return result;
    }

    private static void KeepAgendasPublic(BoardState previous, BoardState board, List<UndoSnapshot> snapshots,
        AgendaChange? agenda = null)
    {
        var revealed = board.AgendaEffects.Skip(previous.AgendaEffects.Count)
            .Where(change => change.Action == "reveal").Select(change => change.Card).ToList();
        if (agenda is { Action: "reveal" })
            revealed.Add(agenda.Card);
        if (revealed.Count == 0)
            return;

        // 只改待保存的快照。写入失败后，内存中原有的秘密牌仍然保密。
        for (var index = 0; index < snapshots.Count; index++)
        {
            var snapshot = snapshots[index];
            var copy = CopyBoard(snapshot.Board);
            foreach (var card in revealed)
                CampaignCards.KeepPublicInCurrentZone(copy, card);
            snapshots[index] = snapshot with { Board = copy };
        }
    }

    private static BoardState CopyBoard(BoardState board) =>
        JsonSerializer.Deserialize<BoardState>(JsonSerializer.SerializeToUtf8Bytes(board, Database.Json), Database.Json)!;

    private TableView View(RoomState room, Guid player, HashSet<Guid> connected) =>
        room.View(player, connected, order => PreviewDeployment(room, order));

    private void FilterDeploymentChoices(RoomState room, BoardState board, RuleBatch batch)
    {
        if (batch.PendingDeployment is not { } order || batch.Choice is not { } choice)
            return;

        // 跳过前一道减费后，后面的方案可能付不起或放不下。逐项从当前待选继续试算，不动真实费用和牌。
        var preview = order with { PreviewWithoutPlacement = true };
        var options = choice.Options.Where(option =>
            PreviewDeployment(room, preview, board, batch, option.Id).Available).ToArray();
        if (options.Length == 0)
            throw new OperationError("没有可结算的部署费用方案");
        batch.Choice = choice with { Options = options };
    }

    private DeploymentPreview PreviewDeployment(RoomState room, StatusDeploymentOrder order,
        BoardState? current = null, RuleBatch? pending = null, string? selected = null)
    {
        var remainingOptions = 256;
        var start = pending?.Copy() ?? new RuleBatch("deployment-preview");
        if (pending is not null)
            start.PendingDeployment = order;
        return CanFinish(CopyBoard(current ?? room.Board), start, selected);

        DeploymentPreview CanFinish(BoardState board, RuleBatch batch, string? optionId)
        {
            RuleBatchContext? rules = null;
            try
            {
                rules = CreateRules(room, board, batch.Choice?.Seat ?? "p1", room.Seq + 1, batch, preview: true);
                if (optionId is null)
                    BoardActions.PreviewStatusDeployment(rules, order);
                else
                    rules.Resolve(optionId);
                rules.Drain();
                if (batch.Choice is not { } choice || batch.PendingDeployment is null)
                {
                    var placed = order.PreviewWithoutPlacement
                        ? batch.Choice is null && board.Story?.ResultId is null
                        : StatusDeployment.Placed(room.Board, board, order);
                    return placed ? new(rules.PreviewDeploymentCost, 0)
                        : DeploymentPreview.Blocked("本次不能完成部署或增援");
                }

                // 找到一条可行路径就够了。费用仍待选，不能把试选分支的价格当作报价。
                var allLackSpace = choice.Options.Length > 0;
                foreach (var option in choice.Options)
                {
                    if (remainingOptions-- <= 0)
                    {
                        allLackSpace = false;
                        break;
                    }
                    var result = CanFinish(CopyBoard(board), batch.Copy(), option.Id);
                    if (result.Available)
                        return new(CostPending: true);
                    allLackSpace &= result.ReasonCode == "noSpace";
                }
                return allLackSpace
                    ? new(CostPending: true, ReasonCode: "noSpace", Reason: "部署区放不下全部棋子")
                    : new(CostPending: true, ReasonCode: "restricted", Reason: "没有可结算的费用方案");
            }
            catch (DeploymentError error)
            {
                var cost = rules?.PreviewDeploymentCost;
                return new(cost, cost is null ? null : error.Shortfall ?? 0, ReasonCode: error.Code, Reason: error.Message);
            }
            catch (PreviewRequiresRoll)
            {
                return new(CostPending: true, ReasonCode: "restricted", Reason: "需要先结算费用窗口");
            }
            catch (Exception exception) when (exception is OperationError or OverflowException)
            {
                return DeploymentPreview.Blocked("本次不能完成部署或增援");
            }
        }
    }

    private RuleBatchContext CreateRules(RoomState room, BoardState board, string seat, long seq, RuleBatch batch,
        bool preview = false)
    {
        // 结局计算和议程效果按需读取最新战役存档。
        var story = board.Story is null ? null : new StoryEngine(room, board, seq, () => campaigns.CampaignForRoom(room));
        return new(room, board, seat, story, ruleHooks, batch, seq, preview);
    }

    private static StoryLog[] RuleLogs(RuleBatchContext rules) => [.. rules.Story?.Logs ?? [], .. rules.Logs];

    private static RoomState WithReplay(RoomState room, string? requestId, Guid player, TableResult result)
    {
        if (requestId is null)
            return room;
        var replays = room.RequestReplays.Where(item => item.Id != requestId || item.PlayerId != player)
            .Append(new(requestId, player, result)).TakeLast(256).ToList();
        return room with { RequestReplays = replays };
    }

    private TableResult Remember(RoomState room, Guid player, string? requestId, TableResult result)
    {
        if (requestId is not null)
            // 只保存失败回执，不能把旧房间排到大厅最前。
            Save(WithReplay(room, requestId, player, result), updateTime: false);
        return result;
    }

    private TableResult ExecuteSettle(RoomState room, string seat, Guid player, OperationInput input, string? requestId)
    {
        try
        {
            var result = Settle(room, seat, player, input, requestId);
            return result.Ok ? result : Remember(room, player, requestId, result);
        }
        catch (OperationError exception)
        {
            return Remember(room, player, requestId, new TableResult(false, exception.Message));
        }
        catch (CampaignException exception)
        {
            if (exception.Latest is not { } campaign)
                return Remember(room, player, requestId, new TableResult(false, exception.Message));

            var conflict = new TableResult(false, exception.Message, Code: CampaignException.VersionConflict, Campaign: campaign);
            if (room.CampaignTaskStatus == RoomState.ActiveTask && campaign.ActiveRoomId == room.RoomId
                && input.OptionalInt("campaignVersion") < campaign.Version
                && room.Board.Story?.Resolution?.RewardPreview.CampaignVersion < campaign.Version)
            {
                // 只保存拒绝回执和新预览，不能把刚才尝试结算的桌面或旧快照写回去。
                room = Save(WithReplay(room, requestId, player, conflict), updateTime: false, refreshRewards: true);
                Broadcast(room);
                return conflict;
            }
            return Remember(room, player, requestId, conflict);
        }
        catch (OverflowException)
        {
            return Remember(room, player, requestId, new TableResult(false, "数值超出范围"));
        }
    }

    private static string WithCorrection(RuleBatchContext rules, string type, OperationInput input,
        string text, string? audience)
    {
        var correction = type switch
        {
            "group.setActivated" or "activation.setActions" or "tracker.adjust" or "tracker.set"
                => input.OptionalText("reason"),
            // token.remove 的 reason 是剧本判定用的枚举。
            "token.move" or "token.flip" or "token.remove" or "door.toggle" or "door.destroy" or "object.adjust"
                => input.OptionalText("correction"),
            _ => null
        };
        if (correction?.Trim() is not { Length: > 0 } reason)
            return text;
        if (audience is null)
            return $"{text}，修正理由：{reason}";

        // 理由公开，私下的操作内容仍只给原来的席位看。
        rules.Log("manual.correction", $"{rules.Room.Seats[rules.Seat].Label} 手动修正，理由：{reason}");
        return text;
    }

    private (string Text, string? Audience) ApplyOperation(RuleBatchContext rules, Client client,
        string type, OperationInput input)
    {
        var room = rules.Room;
        var board = rules.Board;
        var seat = rules.Seat;
        var engine = rules.Story;
        if (type == "effect.activate")
            return (EffectRuntime.Activate(rules, input.Text("effectId"), targetId: input.OptionalText("targetId")), seat);

        if (type == "story.doorPlacement")
        {
            if (engine is null)
                throw new OperationError("当前任务未配置放门");
            return (engine.UseDoorPlacement(rules, input.OptionalText("edgeId"), input.OptionalText("doorId")), null);
        }

        if (type is "story.trigger" or "story.end")
        {
            if (engine is null || seat != "p1")
                throw new OperationError("仅指挥官可执行此操作");
            if (type == "story.trigger")
            {
                engine.Trigger(input.Text("eventId"), input.Property("mapMoves"));
                return ("手动触发剧情", "p1");
            }
            engine.End(input.Text("resultId"));
            return ("手动结束任务", null);
        }

        if (type == SkirmishOpening.Prepare)
        {
            return (SkirmishOpening.Begin(rules), null);
        }

        if (type == SkirmishOpening.Unready && board.SkirmishReadySeats?.Contains(seat) == true)
        {
            board.SkirmishReadySeats = [];
            return ("取消准备", null);
        }

        if (type == RuleTiming.SkirmishSetupComplete)
        {
            if (!SkirmishSetup.CanComplete(room, board) || seat != board.Initiative)
                throw new OperationError("请由先手方在开场布置结束后确认");
            SkirmishSetup.Complete(rules);
            return ("完成遭遇战开场布置", null);
        }

        if (type == "round.end")
        {
            if (board.Story?.PendingRoundEndGroups is not null)
                throw new OperationError("请先完成轮末激活");
            // 手动跳过首轮也要发起手牌并先结清开场效果，否则之后无法开启计分。
            if (SkirmishSetup.CanComplete(room, board) && SkirmishSetup.Complete(rules))
                return ("完成遭遇战开场布置，请在效果结算后结束回合", null);
            if (room.Mode != "campaign")
                return (ActionEngine.EndRound(rules), null);
            if (board.Phase == BoardState.StatusPhase)
                throw new OperationError("请先完成部署和增援");
            return (ActionEngine.StartStatus(rules), null);
        }

        if (type == "round.statusDone")
        {
            if (room.Mode == "skirmish" && board.Phase == BoardState.StatusPhase)
            {
                if (seat != board.Initiative)
                    throw new OperationError("请由本轮先手方确认进入下一回合");
                return (ActionEngine.EndRound(rules), null);
            }
            return (StatusConfirmation.Complete(rules, input.OptionalBool("askConfirmation") == true), null);
        }

        if (engine is not null)
        {
            if (type == "door.toggle" && input.OptionalText("doorId") is { } doorId)
                return (engine.ToggleDoor(doorId, seat), null);
            if (type == "token.interact")
            {
                var tokenId = input.Text("tokenId");
                var interaction = new BoardActions(room, board, seat, input, rules);
                if (interaction.HasMissionTokenInteraction(tokenId))
                    return (interaction.InteractWithMissionToken(tokenId, input.Text("figureId")),
                        board.Story!.Tokens.GetValueOrDefault(tokenId)?.Audience);
                var text = engine.Interact(tokenId, input.Text("figureId"), seat);
                return (text, board.Story!.Tokens.GetValueOrDefault(tokenId)?.Audience);
            }
        }

        var actions = new BoardActions(room, board, seat, input, rules);
        if (type == "plan.apply")
        {
            if (!Guid.TryParse(input.Text("planId"), out var planId) || Plans.Get(client.PlayerId, planId) is not { } plan)
                throw new OperationError("找不到方案");
            var text = actions.ApplyPlan(plan);
            engine?.AfterOperation(room.Board, seat, movement: rules.RegionMovement);
            return (text, actions.RosterAudience);
        }

        var audience = StoryTargetAudience(board, type, input, seat);
        string? tokenTarget = null;
        string? reason = null;
        if (board.Story is { } story && type is "token.move" or "token.flip" or "token.remove")
        {
            tokenTarget = input.Text("tokenId");
            var token = StoryVisibility.RequireToken(board, tokenTarget, seat);
            audience = token.FaceUp ? story.Tokens.GetValueOrDefault(tokenTarget)?.Audience : "p1";
            if (type == "token.remove")
            {
                reason = input.OptionalText("reason");
                if (!StoryValidation.ValidReason(reason))
                    throw new OperationError("移除原因无效");
            }
        }
        if (type is "tracker.set" or "tracker.adjust" or "tracker.remove"
            && board.Trackers.Find(item => item.Id == input.Text("trackerId")) is { } tracker
            && !StoryVisibility.CanSeeTracker(room with { Board = board }, tracker, "p2"))
        {
            // 手动改私下的计数器，日志也只给归属方看。
            if (!StoryVisibility.CanSeeTracker(room with { Board = board }, tracker, seat))
                throw new OperationError("找不到计数器");
            audience = tracker.Owner;
        }
        var description = actions.Apply(type);
        if (board.Story is not null && type == "token.place" && !board.Tokens[^1].FaceUp)
            audience = "p1";
        var destroyedDoor = type == "door.destroy" ? AttackTarget.Read(input).Id : null;
        engine?.AfterOperation(rules.BeforeUnrecordedChanges(room.Board), seat, tokenTarget, reason, destroyedDoor,
            rules.RegionMovement);
        return (description, actions.CardAudience ?? actions.RosterAudience ?? audience);
    }

    private static string? StoryTargetAudience(BoardState board, string type, OperationInput input, string seat)
    {
        string? audience = null;
        if (type is "group.remove" or "group.setActivated" or "group.setActivationTokens" or "activation.start" && !StoryVisibility.CanSeeGroup(board, input.Text("groupId"), null))
            audience = "p1";
        if (type is "figure.move" or "figure.adjust" or "figure.strain" or "figure.rest" or "figure.defeat" or "figure.defeatConfirm" or "figure.restore"
            && !StoryVisibility.CanSeeFigure(board, input.Text("figureId"), null))
            audience = "p1";
        if (type == "attack.roll")
        {
            var target = input.Property("target").ValueKind == JsonValueKind.Undefined
                ? new AttackTarget("figure", input.Text("targetFigureId")) : AttackTarget.Read(input);
            audience = BoardActions.ObjectAudience(board, target);
            if (!StoryVisibility.CanSeeFigure(board, input.Text("attackerFigureId"), null)
                || target.Kind == "figure" && !StoryVisibility.CanSeeFigure(board, target.Id, null))
                audience = "p1";
        }
        if (type == "object.adjust")
            audience = BoardActions.ObjectAudience(board, AttackTarget.Read(input));
        if (type.StartsWith("roll.", StringComparison.Ordinal) || type == "attack.apply")
        {
            var roll = board.Rolls.Find(roll => roll.Id == input.Text("rollId"));
            if (roll is not null)
            {
                audience = roll.TargetAudience;
                if (roll.AttackerFigureId is { } attacker && !StoryVisibility.CanSeeFigure(board, attacker, null)
                    || roll.TargetFigureId is { } target && !StoryVisibility.CanSeeFigure(board, target, null))
                    audience = "p1";
            }
        }

        if (!StoryVisibility.Allows(audience, seat))
            throw new OperationError("找不到操作目标");
        return audience;
    }

    internal static RoomState RecordOperation(RoomState room, string seat, string text, long? undoneSeq = null,
        IReadOnlyList<StoryLog>? storyActions = null, string? audience = null, string? batchId = null,
        bool continuing = false, MovementView? movement = null, string? kind = null, LogChange[]? changes = null,
        int? order = null, string? summary = null, long? undoneToSeq = null, string? operation = null,
        ReportPrompt? prompt = null)
    {
        var seq = continuing ? room.Seq : room.Seq + 1;
        batchId ??= RoomState.NewId();
        var entry = new LogEntry(seq, DateTimeOffset.UtcNow, seat, $"{room.Seats[seat].Label} {text}", false)
        {
            BatchId = batchId,
            Audience = audience,
            Kind = kind ?? (undoneSeq.HasValue ? "undo" : null),
            UndoneSeq = undoneSeq,
            UndoneToSeq = undoneToSeq,
            Prompt = prompt,
            Summary = summary,
            Order = order,
            Changes = changes,
            Movement = movement
        };
        var details = (storyActions ?? []).TakeLast(199).ToArray();
        // 检定可能排在互动结果前。只合并摘要引用的那条公开明细，保留检定和变化顺序。
        var duplicate = Array.FindIndex(details, detail => detail.Audience is null
            && detail.Type is "interact" or "token.pickup" or "token.claimSupply" && detail.Text == text);
        if (audience is null && duplicate >= 0)
        {
            if (details[duplicate].Changes is { } interaction)
                entry = entry with { Changes = [.. changes ?? [], .. interaction] };
            details = [.. details[..duplicate], .. details[(duplicate + 1)..]];
        }
        var log = room.Log.TakeLast(199 - details.Length).Select(item =>
            item.Seq >= (undoneToSeq ?? undoneSeq) && item.Seq <= undoneSeq ? item with { Undone = true } : item).ToList();
        log.Add(entry);
        BattleReport.Summarize(log, operation, details);
        log.AddRange(details.Select(detail => new LogEntry(seq, entry.At, seat, detail.Text, false)
        {
            BatchId = batchId,
            Audience = detail.Audience,
            CommanderText = detail.CommanderText,
            CommanderSummary = detail.CommanderSummary,
            Summary = detail.Summary,
            ResultOrder = detail.ResultOrder,
            Kind = detail.Kind,
            RollId = detail.RollId,
            Order = detail.Order,
            Changes = detail.Changes,
            Movement = detail.Movement
        }));
        BattleReport.OrderAttacks(log, details.Length);
        return room.FinishUndoRequest(entry.Kind == "undo" ? "accepted" : "expired") with { Seq = seq, Log = log };
    }

    private TableResult Settle(RoomState room, string seat, Guid player, OperationInput input, string? requestId)
    {
        if (room.CampaignId is null)
            return new TableResult(false, "房间未关联战役存档");
        var version = input.OptionalInt("campaignVersion");
        if (room.CampaignTaskStatus == RoomState.SettledTask)
        {
            if (version is not null && campaigns.CampaignForRoom(room) is { } current)
                CampaignStore.CheckVersion(current, version, player);
            return new TableResult(false, "任务已结算");
        }
        if (room.MissionId is not null && room.Board.Story?.ResultId is null)
            return new TableResult(false, "任务结束后才能结算");

        CampaignSides? sides;
        RewardRecipient[]? cardRecipients;
        RewardRecipient[]? resourceRecipients;
        ResourceAmountEdit[]? resourceAmounts;
        try
        {
            var value = input.Property("sides");
            sides = value.ValueKind == JsonValueKind.Object ? value.Deserialize<CampaignSides>(Database.Json) : null;
            cardRecipients = ReadRecipients("cardRecipients");
            resourceRecipients = ReadRecipients("resourceRecipients");
            var amounts = input.Property("resourceAmounts");
            resourceAmounts = amounts.ValueKind == JsonValueKind.Undefined ? null : amounts.Deserialize<ResourceAmountEdit[]>(Database.Json);
        }
        catch (JsonException)
        {
            return new TableResult(false, "请填写双方有效的数值和物品");
        }

        if (!CampaignValidation.ValidSides(sides))
            return new TableResult(false, "请填写双方有效的数值和物品");

        if (room.Board.Story is { ResultId: { } resultId, Resolution: null } story)
        {
            // 升级前已经结束的剧本房间也能继续确认结算。
            var board = room.Board with { Story = story with { } };
            board.Story!.Resolution = new StoryEngine(room, board, room.Seq, () => campaigns.CampaignForRoom(room)).Resolve(resultId);
            room = room with { Board = board };
        }

        if (resourceAmounts is { Length: > 0 })
        {
            if (room.Board.Story is not { Resolution: { } resolution } storyState
                || campaigns.CampaignForRoom(room) is not { } campaign)
                return new TableResult(false, "找不到可编辑的奖励");
            var preview = CampaignRewards.EditAmounts(campaign, resolution.RewardPreview, resourceAmounts);
            room = room with { Board = room.Board with
            {
                Story = storyState with { Resolution = resolution with { RewardPreview = preview } }
            } };
        }

        var returns = new List<LogChange>();
        if (room.Board.Story is { } task && room.Package.Storybooks.Single(book => book.Id == task.StorybookId)
                .Preparation?.Supply is { } supply)
            room = room with { Board = CampaignSupply.Collect(room.Board, supply, returns) };

        const string operation = "campaign.settle";
        room = RecordOperation(room with { CampaignTaskStatus = RoomState.SettledTask, UndoSnapshots = [] }, seat,
            returns.Count == 0 ? "结算战役任务" : $"结算战役任务，{returns.Count} 张没用的补给归还",
            batchId: RoomState.NewId(), changes: returns.Count == 0 ? null : [.. returns]);
        var result = new TableResult(true, Seq: room.Seq);
        room = WithReplay(room, requestId, player, result);
        room = Save(room, operation, settlement: new(sides!, input.OptionalText("notes"), version, player, cardRecipients, resourceRecipients));
        Log(room, seat, operation);
        Broadcast(room);
        return result;

        RewardRecipient[]? ReadRecipients(string field)
        {
            var value = input.Property(field);
            return value.ValueKind == JsonValueKind.Undefined ? null : value.Deserialize<RewardRecipient[]>(Database.Json);
        }
    }

    public Task Activity(string connectionId, string kind) => Locked(() =>
    {
        if (kind is not ("move" or "attack" or "none") || !TryGetClient(connectionId, out var room, out var client))
            return false;
        var board = room.Board;
        var seat = room.SeatOf(client.PlayerId);
        if (seat is null || board.Phase != BoardState.ActivationPhase || board.SkirmishReadySeats is not null
            || board.SkirmishResult is not null || board.Story?.ResultId is not null
            || room.CampaignTaskStatus == RoomState.SettledTask || board.Story?.DeploymentWindowOpen == true
            || room.PendingBatch?.Choice is not null || room.UndoRequest is not null
            || BoardActions.ActivationTurn(board) != seat
            || board.Activation is { } active && !StoryVisibility.CanSeeGroup(board, active.GroupId, null)
            || !client.Push.AcceptActivity(seat, room.Seq, kind))
            return false;

        var activity = new { seat, room.Seq, kind };
        foreach (var receiver in clients.Values.Where(other => other.RoomId == room.RoomId && other != client))
            receiver.Push.Send(room.RoomId, room.SeatOf(receiver.PlayerId), "ActivityChanged", activity);
        return true;
    });

    public Task Ping(string connectionId, int x, int y) => Locked(() =>
    {
        if (!TryGetClient(connectionId, out var room, out var client))
            throw Error("请先加入房间");
        var seat = room.SeatOf(client.PlayerId);
        if (seat is null)
            throw Error("请先入座");
        if (x < 0 || x >= room.Board.Map.Width || y < 0 || y >= room.Board.Map.Height)
            throw Error("坐标超出地图范围");

        var ping = new { seat, x, y };
        foreach (var receiver in clients.Values.Where(receiver => receiver.RoomId == room.RoomId))
            receiver.Push.Send(room.RoomId, room.SeatOf(receiver.PlayerId), "Pinged", ping);
        return true;
    });

    public Task Chat(string connectionId, string text) => Locked(() =>
    {
        if (!TryGetClient(connectionId, out var room, out var client))
            throw Error("请先加入房间");
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Length > 300)
            throw Error("聊天内容须为 1 到 300 字");

        var seat = room.SeatOf(client.PlayerId);
        var chat = room.Chat.TakeLast(49).ToList();
        chat.Add(new(DateTimeOffset.UtcNow, seat, client.Nickname, text.Trim()));
        room = Save(room with { Chat = chat });
        Log(room, seat, "chat");
        Broadcast(room);
        return true;
    });

    private (AgendaChange Change, string Text, LogChange[]? Changes) UseAgenda(RoomState room, BoardState board, string seat, Guid player,
        OperationInput input)
    {
        if (campaigns.CampaignForRoom(room) is not { Preparation: not null, Story: { } story } campaign)
            throw new OperationError("此房间没有可用的战役议程");
        var version = input.Int("campaignVersion");
        CampaignStore.CheckVersion(campaign, version, player);
        var card = PreparationRules.RequireOwned(campaign, seat, input.Text("ownedCardId"));
        var definition = story.Package.Cards.Single(item => item.Id == card.CardDefId);
        if (definition.Preparation?.AgendaKind is null)
            throw new OperationError("请选择本方持有的议程");

        var action = input.Text("action");
        var label = ContentName.Display(definition.Name, definition.NameZh);
        var change = new AgendaChange(player, card, action, version);
        switch (action)
        {
            case "reveal" when card.Visibility == "owner":
                CampaignCards.Reveal(board, card, placeIfMissing: true);
                // 手动公开独占一个批次，不经过效果队列。
                return (change, $"公开议程「{label}」",
                    [LogChange.Reveal(card.CardDefId, "stay") with { Order = 1, FromZoneId = "owned" }]);
            case "discard" when card.Visibility == "all":
                var removed = CampaignCards.Remove(board, card.Id, out var source);
                var move = removed is null ? null : RuleBatchContext.CardChange(board, source, null, removed, null, null, null);
                return (change, $"移除议程「{label}」", move is null ? null : [move with { Order = 1 }]);
            default:
                throw new OperationError("议程当前无法公开或移除");
        }
    }

}

using Tactable.Server.Table.Rules.Effects;
using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules;

internal sealed record AttackActionCharge(ActivationView Activation, string? TargetId, bool Inserted, bool LimitOnly = false);
internal sealed record MoveActionGrant(string? ActivationId, string FigureId, string Seat, int PreviousPoints, int Points);

internal static class ActionEngine
{
    internal const string CompleteFigureActivation = "activation.completeFigure";

    public static ActionContext Context(RuleBatchContext rules) =>
        ActionProjection.Create(rules.Room with { Board = rules.Board, PendingBatch = null }, rules.Seat);

    public static string? ActionType(string operation, OperationInput input) => operation switch
    {
        "action.move" => "move",
        "attack.declare" or "attack.roll" => "attack",
        "interact" or "token.interact" or "token.claimSupply" or "token.pickup" => "interact",
        "door.toggle" when input.OptionalText("figureId") is not null => "interact",
        "figure.rest" => "rest",
        "figure.conditionDiscard" => "special",
        _ => null
    };

    internal static void SetActivationLimits(BoardState board, FigureView figure, FigureActivationLimits? limits)
    {
        if (limits is null)
            board.Effects.ActivationLimits.Remove(figure.Id);
        else
            board.Effects.ActivationLimits[figure.Id] = limits;
        if (board.Activation is not { } active || active.FigureId != figure.Id)
            return;

        // 激活中解除失能也只补基础行动的差额，已花费的行动不退。
        var actions = limits?.Actions ?? 2;
        var previous = board.ActionState.BaseActions;
        board.ActionState = board.ActionState with { BaseActions = actions };
        board.Activation = active with { ActionsLeft = Math.Max(0, checked(active.ActionsLeft + actions - previous)) };
    }

    internal static void RecordDefeat(BoardState board, string owner)
    {
        var active = board.Activation;
        for (var state = board.ActionState; state.IsInsertedAction && state.SuspendedActivation is { } suspended;
            state = suspended.ActionState)
            active = suspended.Activation;
        if (active is { FigureId: not null } && owner == EffectRuntime.Opponent(active.Seat))
            board.ActionState = board.ActionState with { HostileDefeats = board.ActionState.HostileDefeats + 1 };
    }

    private static void GrantDefeatActions(BoardState board)
    {
        var state = board.ActionState;
        if (state.ActionsGrantedForDefeats is not { } granted || state.HostileDefeats <= granted
            || board.Activation is not { FigureId: not null } active)
            return;

        var added = state.HostileDefeats - granted;
        board.ActionState = state with
        {
            ActionsGrantedForDefeats = state.HostileDefeats,
            GrantedActions = checked(state.GrantedActions + added)
        };
        board.Activation = active with { ActionsLeft = checked(active.ActionsLeft + added) };
    }

    internal static ActivationView StartFigure(BoardState board, ActivationView activation, FigureView figure)
    {
        var actions = board.Effects.ActivationLimits.GetValueOrDefault(figure.Id)?.Actions ?? 2;
        var movementPoints = board.StoredMovementPoints.GetValueOrDefault(figure.Id);
        board.StoredMovementPoints.Remove(figure.Id);
        // 只在同组切换棋子时保留已完成的同伴激活。
        var usedCompanionLimits = board.Activation?.GroupId == activation.GroupId
            ? board.ActionState.UsedCompanionLimits : [];
        board.ActionState = new()
        {
            UsedCompanionLimits = usedCompanionLimits,
            InsertedGroup = board.Activation?.GroupId == activation.GroupId ? board.ActionState.InsertedGroup : null,
            BaseActions = actions,
            MovementPoints = movementPoints,
            StartingSpaces = MovementFootprint.Of(figure).Cells()
                .Select(cell => $"cell:{cell.X}:{cell.Y}").ToArray()
        };
        var started = activation with
        {
            Id = RoomState.NewId(),
            FigureId = figure.Id,
            ActionsLeft = actions
        };
        board.Activation = started;
        board.Effects.Activations.Add(new(board.Round, started.Id!, started.Seat, started.GroupId, figure.Id)
        {
            Completed = false, StartsGroup = started.DoneFigureIds.Length == 0
        });
        return started;
    }

    public static ActivationView? BeginAction(RuleBatchContext rules, string operation, OperationInput input, bool payOnSelection)
    {
        var manualInteraction = operation is "token.interact" or "token.claimSupply";
        if (manualInteraction && !rules.Room.FreeSetup && rules.Board.Activation?.FigureId is null)
            throw new OperationError("先让一个单位行动");

        if (rules.Board.Story?.DeploymentWindowOpen == true
            && !(rules.Seat == "p1" && (operation is "status.deploy" or "status.deployDone" or "plan.apply"
                || operation == "status.reinforce" && rules.Board.Story.DeploymentWindow?.AllowReinforcement == true
                || operation == "effect.activate" && EffectRuntime.InOptionalDeployment(rules)
                || operation == "group.create" && input.OptionalText("owner") == "p1")))
            throw new OperationError("请等待指挥官方完成剧本部署");

        var kind = ActionType(operation, input);
        if (kind is null)
            return null;

        if (kind == "interact" && input.OptionalText("figureId") is { } actorId
            && rules.Board.Figures.Find(item => item.Id == actorId && item.Owner == rules.Seat) is { } actor
            && EffectRuntime.InteractionBlocked(rules.Room, rules.Board, actor) is { } interactionBlocked)
            throw new OperationError(interactionBlocked);

        // 手动掷骰保留原入口。只有自由桌面允许在激活外互动。
        if (!payOnSelection && rules.Board.Activation is null
            && (operation == "attack.roll" || manualInteraction && rules.Room.FreeSetup))
        {
            if (operation == "attack.roll" && rules.Board.Figures.Find(figure =>
                    figure.Id == input.OptionalText("attackerFigureId")) is { } attacker
                && StoryVisibility.CanSeeFigure(rules.Board, attacker.Id, rules.Seat) && FigureConditionHooks.AttackBlocked(rules.Room.Package, rules.Board, attacker) is { } blocked)
                throw new OperationError(blocked);
            return null;
        }

        var figureKey = kind == "attack" ? "attackerFigureId" : "figureId";
        var figure = RequireFigure(rules.Board, rules.Seat, input.OptionalText(figureKey));
        var active = rules.Board.Activation!;
        if (payOnSelection)
            return null;
        if (ActionReason(rules.Room, rules.Board, active, figure, kind) is { } reason)
            throw new OperationError(reason);
        var blockedReason = kind switch
        {
            "attack" => FigureConditionHooks.AttackBlocked(rules.Room.Package, rules.Board, figure),
            "move" => MoveBlocked(rules.Room, rules.Board, figure),
            _ => null
        };
        if (blockedReason is not null)
            throw new OperationError(blockedReason);
        return active;
    }

    public static void CompleteAction(RuleBatchContext rules, string operation, OperationInput input, ActivationView? before)
    {
        if (operation == "attack.declare" && before is not null && rules.Board.Attack is { } attack
            && EffectRuntime.HasAttackTargeting(rules.Room))
        {
            // 预选目标可能依赖主动视线效果。等目标确认后才把它记为攻击行动。
            rules.Board.Attack = attack with
            {
                ActionCharge = new(before, ActionTarget(operation, input, before.FigureId!), Inserted: false)
            };
            return;
        }

        CompleteAction(rules, operation, ActionType(operation, input), before,
            before is null ? null : ActionTarget(operation, input, before.FigureId!), emitAfterAction: true);
    }

    internal static void CompleteInsertedAttack(RuleBatchContext rules, OperationInput input, ActivationView? before)
    {
        if (before is not null && rules.Board.Attack is { } attack && (attack.NeedsConfirmation || EffectRuntime.HasAttackTargeting(rules.Room)))
        {
            rules.Board.Attack = attack with
            {
                ActionCharge = new(before, ActionTarget("attack.declare", input, before.FigureId!), Inserted: true)
            };
        }
        else
            CompleteAction(rules, "attack.declare", input, before);
    }

    internal static void CompleteAttackDeclaration(RuleBatchContext rules, AttackActionCharge? charge)
    {
        if (charge is null)
            return;
        if (charge.LimitOnly)
        {
            if (rules.Board.Activation?.Id == charge.Activation.Id)
                RecordAction(rules.Board, charge.Activation, "attack", rules.Board.Attack?.Position?.Target.Id);
            return;
        }
        CompleteAction(rules, "attack.declare", "attack", charge.Activation, charge.TargetId,
            emitAfterAction: !charge.Inserted);
    }

    internal static void CompleteEffectAttackAction(RuleBatchContext rules, ActivationView active, int actions) =>
        CompleteAction(rules, "effect.activate", "attack", active, null, emitAfterAction: false, actions: actions);

    internal static void CompleteInteractionAction(RuleBatchContext rules, string operation, ActivationView active, string target) =>
        CompleteAction(rules, operation, "interact", active, target, emitAfterAction: true);

    private static void CompleteAction(RuleBatchContext rules, string operation, string? kind, ActivationView? before,
        string? target, bool emitAfterAction, int actions = 1)
    {
        if (before is null)
            return;

        var board = rules.Board;
        var remaining = before.ActionsLeft - actions;
        if (board.Activation is { } current && current.Id == before.Id)
        {
            board.Activation = current with { ActionsLeft = remaining };
            RecordAction(board, before, kind!, target);
            var restricted = board.ActionState.RestrictedActions;
            var index = Array.IndexOf(restricted, kind);
            if (index >= 0)
                board.ActionState = board.ActionState with { RestrictedActions = [.. restricted[..index], .. restricted[(index + 1)..]] };
        }

        // 当前休息入口有旧扣减，统一按调用前快照写回一次。C 包可直接移除旧扣减。
        if (remaining == 0)
            board.ActionState = board.ActionState with { ActionsSpent = true };

        if (!emitAfterAction)
            return;

        if (operation == "figure.conditionDiscard")
            EnqueueSpecialAfter(rules, before.FigureId);
        var triggerKey = $"action:{before.Id}:{RoomState.NewId()}";
        MoveActionGrant? moveGrant = null;
        if (operation == "action.move" && before.FigureId is { } mover)
        {
            var previousPoints = rules.Room.Board.ActionState.MovementPoints;
            moveGrant = new(before.Id, mover, before.Seat, previousPoints,
                board.ActionState.MovementPoints - previousPoints);
        }
        var data = JsonSerializer.SerializeToElement(new
        {
            before.Seat, before.GroupId, before.FigureId, kind, operation, moveGrant
        }, Storage.Database.Json);
        if (operation is "attack.declare" or "interact" or "token.claimSupply")
            rules.DeferAfterAction(triggerKey, data);
        else
            rules.Enqueue(RuleTiming.AfterAction, triggerKey, data);
    }

    internal static void EnqueueSpecialAfter(RuleBatchContext rules, string? actor)
    {
        if (rules.Room.Mode == "skirmish" && !rules.Board.ActionState.IsInsertedAction
            && rules.Board.Activation is { FigureId: not null } active && active.FigureId == actor)
            EffectRuntime.Enqueue(rules, RuleTiming.SpecialAfter, $"special:{active.Id}:{RoomState.NewId()}",
                new(active.Seat, actor));
    }

    private static void RecordAction(BoardState board, ActivationView active, string kind, string? target)
    {
        var counts = board.ActionState.ActionsByKind;
        counts[kind] = counts.GetValueOrDefault(kind) + 1;
        if (active.Id is { } activationId && active.FigureId is { } figureId)
            board.Effects.ActionHistory.Add(new(board.Round, activationId, active.Seat, active.GroupId, figureId, kind, target));
        if (kind == "attack")
            board.ActionState = board.ActionState with { AttackActionUsed = true };
    }

    private static string? ActionTarget(string operation, OperationInput input, string figureId) => operation switch
    {
        "attack.declare" or "attack.roll" => input.Property("target").ValueKind == System.Text.Json.JsonValueKind.Undefined
            ? null : AttackTarget.Read(input).Id,
        "action.move" => input.OptionalText("figureId") ?? figureId,
        "interact" or "token.interact" or "token.claimSupply" or "token.pickup"
            when input.Property("target").ValueKind is not (System.Text.Json.JsonValueKind.Undefined or System.Text.Json.JsonValueKind.Null) => AttackTarget.Read(input).Id,
        "interact" or "token.interact" or "token.claimSupply" or "token.pickup" => input.OptionalText("targetId"),
        _ => input.OptionalText("targetId")
    };

    internal static int UnrestrictedActions(BoardState board, ActivationView active) =>
        active.ActionsLeft - board.ActionState.RestrictedActions.Length;

    internal static string? ActionReason(RoomState room, BoardState board, ActivationView active, FigureView figure, string kind)
    {
        if (kind == "special" && FigureConditionHooks.PreventsSpecialActions(room.Package, figure))
            return "当前状态不能使用特殊行动";
        if (board.ActionState.BlockedActions.Contains(kind))
            return "本次激活不能执行该行动";
        if (active.ActionsLeft <= 0)
            return "本次激活的行动已用完";
        if (UnrestrictedActions(board, active) <= 0 && !board.ActionState.RestrictedActions.Contains(kind))
            return "剩余行动不能用于此操作";
        if (ActionKindLimitReason(board, figure, kind) is { } limit)
            return limit;
        if (kind == "attack" && AttackLimitReason(room, board, figure) is { } attackLimit)
            return attackLimit;
        if (kind == "rest" && RestCost(room, board) is { } cost)
        {
            var tracker = board.Trackers.Find(item => item.Id == cost.TrackerId);
            if (tracker is null || tracker.Value < cost.Amount)
                return tracker is not null && StoryVisibility.CanSeeTracker(room, tracker, null)
                    ? $"休息还差{cost.Amount - tracker.Value}点{tracker.Name}" : "休息所需的计数器余额不足";
        }
        return null;
    }

    private static string? ActionKindLimitReason(BoardState board, FigureView figure, string kind)
    {
        if (board.Effects.ActivationLimits.GetValueOrDefault(figure.Id) is { } limits)
        {
            if (limits.AllowedKinds is { } allowed && !allowed.Contains(kind))
                return "任务规则限制了这枚棋子可用的行动类型";
            if (limits.Limits?.TryGetValue(kind, out var maximum) == true &&
                board.ActionState.ActionsByKind.GetValueOrDefault(kind) >= maximum)
                return "本次激活中这种行动已达任务规定的次数上限";
        }
        return null;
    }

    internal static string? PaidAttackReason(RoomState room, BoardState board, FigureView figure)
    {
        if (board.Activation is not { } active || active.FigureId != figure.Id || active.Seat != figure.Owner)
            return "当前未激活这枚棋子";
        if (board.ActionState.BlockedActions.Contains("attack"))
            return "本次激活不能执行该行动";
        return ActionKindLimitReason(board, figure, "attack") ?? AttackLimitReason(room, board, figure);
    }

    private static string? AttackLimitReason(RoomState room, BoardState board, FigureView figure)
    {
        var action = board.ActionState;
        return action.AttackActionUsed && !FigureDamage.IsHero(room, board, figure) && !action.MultipleAttacksAllowed
            && (action.MultipleAttacksMinDamage is not { } damage || figure.Damage < damage)
            ? "非英雄每次激活只能花一个行动攻击" : null;
    }

    internal static StoryRestCost? RestCost(RoomState room, BoardState board) => board.Story is null ? null
        : room.Package.Scenarios.Single(scenario => scenario.Id == room.ScenarioId).Script?.RestCost;

    public static void Drain(RuleBatchContext rules, Func<bool> isPaused, string operation)
    {
        var board = rules.Board;
        var previous = operation == "round.end" || rules.Room.Board.ActionState.IsInsertedAction
            ? null : rules.Room.Board.Activation;
        if (operation == "activation.start" && board.Activation is { FigureId: not null } started)
            EnqueueActivation(rules, RuleTiming.ActivationStart, started);

        var close = (operation is "activation.end" or "activation.figure") && board.Activation?.FigureId is not null;
        var round = rules.Room.Board.Round;
        while (true)
        {
            if (round != board.Round)
            {
                round = board.Round;
                EffectRuntime.Expire(rules.Room, board);
                rules.BeginRoundWindow(RuleTiming.RoundStart, $"round-start:{round}");
            }

            var active = board.ActionState.IsInsertedAction ? null : board.Activation ?? previous;
            var forced = active is { FigureId: not null }
                && (CurrentFigure(board) is not { } figure || BecameWounded(rules, figure));
            if (active is not null && (close || forced))
                EndActivation(rules, active);
            close = false;
            var wasInserted = board.ActionState.IsInsertedAction;
            previous = wasInserted ? null : board.Activation;

            rules.Drain();
            if (board.SkirmishResult is not null)
                return;
            if (board.ActionState.IsInsertedAction)
                return;
            if (wasInserted)
                previous = board.Activation;
            // 部署窗口不产生待选。留守要等关窗后再继续，下一枚才能按部署后的站位结算。
            if (isPaused() || board.ActionState.EndRemaining && board.Story?.DeploymentWindowOpen == true)
            {
                // 击败或负伤可能发生在提出待选的同一个钩子里。
                if (previous is { FigureId: not null } && (CurrentFigure(board) is not { } current || BecameWounded(rules, current)))
                    EndActivation(rules, previous);
                return;
            }

            // 攻击按行动前快照扣费，等结算完成再补差额，避免最后一次行动直接结束激活。
            GrantDefeatActions(board);
            if (rules.PendingRoundStartGroupActivation is { } roundStartPending)
            {
                rules.PendingRoundStartGroupActivation = null;
                if (board.Groups.Find(group => group.Id == roundStartPending.GroupId) is { } roundStartGroup
                    && CanInsertGroup(board, roundStartGroup, roundStartPending.Seat))
                {
                    if (DeferGroupActivation(rules, roundStartPending))
                    {
                        previous = null;
                        continue;
                    }
                    previous = StartQueuedGroup(rules, roundStartGroup, roundStartPending.Inserted!);
                    continue;
                }
                if (SkipRoundStartActivation(board, roundStartPending.GroupId))
                    continue;
            }

            if (board.PendingGroupActivation is { } pending)
            {
                if (board.Story?.DeploymentWindowOpen == true)
                    return;
                board.PendingGroupActivation = null;
                previous = pending.ChoosingTurn && DeferGroupActivation(rules, pending)
                    ? null : ResumeGroupActivation(rules, pending);
                continue;
            }

            if (board.ActionState.QueuedCompanionActivation is { ResumeActivation: true } queuedCompanion
                && board.Activation is not null)
            {
                previous = StartQueuedCompanion(rules, queuedCompanion) ?? board.Activation;
                continue;
            }

            if (previous is { FigureId: not null } && (CurrentFigure(board) is not { } remaining || BecameWounded(rules, remaining)))
            {
                EndActivation(rules, previous);
                previous = null;
                continue;
            }

            // 开始和结束钩子都可能提问，等队列排空再处理下一枚，不花行动。
            if (board.ActionState.EndRemaining && board.Activation is { FigureId: not null } staying)
            {
                EndActivation(rules, staying);
                previous = null;
                continue;
            }

            if (board.Activation is { ActionsLeft: 0 } spent && board.ActionState.ActionsSpent
                && board.ActionState.MovementPoints == 0
                && !CanUseFreeInteraction(rules.Room, board, spent.Seat)
                && !CanMoveWithoutPoints(rules.Room, board)
                // 激活期间随时能付疲劳换移动点、用不花行动的能力，这时由玩家自己结束激活。
                && StrainMoveReason(rules.Room, board, CurrentFigure(board)!) is not null
                && !EffectRuntime.HasPublicActivation(rules.Room, board, spent.Seat))
            {
                EndActivation(rules, spent);
                previous = null;
                continue;
            }

            // 轮末待选及其后续钩子都在旧轮执行，跑完才进入新轮。
            if (rules.RoundEndPending)
            {
                // 临时生命到期可能打开击败替代窗口。待选结束后再计分、换轮。
                if (board.Story?.ResultId is null && EffectRuntime.ExpireRoundHealth(rules))
                    continue;
                rules.RoundEndPending = false;
                if (board.Story?.ResultId is not null)
                    return;
                if (rules.Room.Mode == "skirmish")
                {
                    rules.SettleScore();
                    if (board.SkirmishResult is not null)
                        return;
                }
                var text = rules.Room.Mode == "campaign"
                    ? ModePreset.AdvanceCampaignRound(board)
                    : FinishSkirmishStatus(rules);
                rules.Log("round.end", text, kind: "round.start");
                previous = null;
                continue;
            }

            if (board.Activation is { FigureId: null } waiting && board.Phase == BoardState.ActivationPhase
                && board.Story?.ResultId is null)
            {
                var remainingFigures = BoardActions.RemainingActivationFigures(board, waiting).ToArray();
                if (remainingFigures.Length == 0)
                {
                    EndActivation(rules, waiting);
                    previous = null;
                    continue;
                }

                var stay = board.ActionState.EndRemaining;
                var nextFigureId = stay ? remainingFigures[0].Id : board.ActionState.NextFigureId;
                board.ActionState = new()
                {
                    UsedCompanionLimits = board.ActionState.UsedCompanionLimits,
                    InsertedGroup = board.ActionState.InsertedGroup
                };
                if (remainingFigures.FirstOrDefault(figure => figure.Id == nextFigureId) is not { } nextFigure)
                    return;
                var startedFigure = StartFigure(board, waiting, nextFigure);
                if (stay)
                    board.ActionState = board.ActionState with { EndRemaining = true };
                EnqueueActivation(rules, RuleTiming.ActivationStart, startedFigure);
                if (!stay)
                {
                    var done = startedFigure.DoneFigureIds.Length;
                    var total = done + remainingFigures.Length;
                    rules.ActivationProgress = BoardActions.FigureProgress(done + 1, total);
                    rules.Log("activation.figure", BoardActions.StartFigureLog(rules.Room, board, nextFigure, done + 1, total));
                }
                previous = startedFigure;
                continue;
            }

            // 最后一组也可能在激活前的响应中离场。直接接回轮末，不再加威胁或复位。
            if (board.Story is { PendingRoundEndGroups: not null, DeploymentWindowOpen: false } story
                && board.Activation is null && board.ActionState.SuspendedActivation is null
                && board.ActionState.QueuedCompanionActivation is null && BoardActions.ActivationTurn(board) is null)
            {
                story.PendingRoundEndGroups = null;
                board.Phase = BoardState.StatusPhase;
                board.NextActivationSeat = null;
                board.ActionState = new();
                rules.Log("round.statusDone", rules.Story!.FinishStatus());
                continue;
            }

            // 关窗后再交棒或进入状态阶段。新部署的小组也可能改变交棒结果。
            if (board.Story?.DeploymentWindowOpen == true || board.ActionState.EndingSeat is not { } endedSeat)
                return;

            if (board.ActionState.SuspendedActivation is { } suspended)
            {
                board.Activation = suspended.Activation;
                board.ActionState = suspended.ActionState;
                rules.ReturnTurn(suspended.Acting);
                previous = suspended.Activation;
                continue;
            }

            if (board.Story?.ResultId is null
                && board.ActionState.QueuedCompanionActivation is { } endingQueuedCompanion)
            {
                previous = StartQueuedCompanion(rules, endingQueuedCompanion);
                continue;
            }
            var queued = board.ActionState.QueuedGroupActivation;
            board.ActionState = new();
            if (board.Story?.ResultId is not null)
                return;
            if (queued is not null && board.Groups.Find(group => group.Id == queued.GroupId) is { } queuedGroup
                && CanInsertGroup(board, queuedGroup, endedSeat))
            {
                if (DeferGroupActivation(rules, new(queued.GroupId, endedSeat, null, queued)))
                {
                    previous = null;
                    continue;
                }
                previous = StartQueuedGroup(rules, queuedGroup, queued);
                continue;
            }
            board.NextActivationSeat = endedSeat == "p1" ? "p2" : "p1";
            var next = board.NextActivationSeat = BoardActions.ActivationTurn(board);
            if (next is not null)
            {
                rules.Log("activation.turn", $"轮到{rules.Room.Seats[next].Label}激活");
                return;
            }

            rules.Log("round.status", StartStatus(rules), kind: "round.status");
        }
    }

    internal static bool CanInsertGroup(BoardState board, GroupView group, string seat) =>
        group.Owner == seat && BoardActions.CanActivateThisRound(board, group)
        && !group.Activated && !group.IsCompanion && group.SharedActivationWith is null && board.Story?.ResultId is null
        && board.Story?.PendingRoundEndGroups is null && board.Story?.RoundEndGroups.Contains(group.Id) != true
        && board.Story?.InsertOnlyGroups.Contains(group.Id) != true
        && !BoardActions.UsesAnotherGroupsActivation(board, group.Id)
        && StoryVisibility.CanSeeGroup(board, group.Id, null)
        && BoardActions.DeployedActivationFigures(board, group.Id).Any();

    internal static bool DeferGroupActivation(RuleBatchContext rules, PendingGroupActivation pending)
    {
        // 交棒在激活前响应之前决定，不能先拿到本次激活带来的收益再让过。
        if (pending.Inserted is null && !pending.ChoosingTurn && rules.Board.Story?.PendingRoundEndGroups is null
            && rules.Room.Package.Effects?.Any(effect => effect.Timing.Contains(RuleTiming.ActivationTurn)) == true
            && BoardActions.AvailableActivationGroups(rules.Board).Any(group => group.Owner != pending.Seat)
            && rules.Enqueue(RuleTiming.ActivationTurn, RoomState.NewId(), JsonSerializer.SerializeToElement(
                new { pending.GroupId, pending.Seat }, Storage.Database.Json)))
        {
            rules.Board.PendingGroupActivation = pending with { ChoosingTurn = true };
            return true;
        }
        if (!rules.Enqueue(RuleTiming.ActivationBeforeStart, RoomState.NewId(), JsonSerializer.SerializeToElement(
                new { pending.GroupId, pending.Seat, ActingGroupId = BoardActions.ActingGroupId(rules.Board, pending.GroupId) },
                Storage.Database.Json)))
            return false;
        rules.Board.PendingGroupActivation = pending with { ChoosingTurn = false };
        return true;
    }

    private static ActivationView? ResumeGroupActivation(RuleBatchContext rules, PendingGroupActivation pending)
    {
        var board = rules.Board;
        if (board.Story?.ResultId is not null)
            return null;
        var group = board.Groups.Find(group => group.Id == pending.GroupId);
        if (pending.Inserted is { } queued)
        {
            if (group is not null && CanInsertGroup(board, group, pending.Seat))
                return StartQueuedGroup(rules, group, queued);
            SkipRoundStartActivation(board, pending.GroupId);
            board.ActionState = new() { EndingSeat = pending.Seat };
            return null;
        }
        if (group is null || !BoardActions.AvailableActivationGroups(board).Contains(group)
            || BoardActions.ActivationTurn(board) != pending.Seat)
        {
            rules.Log("activation.start", "所选部署组当前不能激活");
            return null;
        }
        // 免费部署可能改变在场棋子。完成响应后才决定实际可以行动的棋子。
        var (activation, figures) = BoardActions.PrepareGroupActivation(board, group);
        var figure = pending.FigureId is { } figureId
            ? figures.FirstOrDefault(item => item.Id == figureId)
            : activation.CompanionFigureIds is null ? figures[0] : null;
        if (pending.FigureId is not null && figure is null)
        {
            rules.Log("activation.start", "所选棋子当前不能激活");
            return null;
        }
        rules.Log("activation.start", BoardActions.BeginRegularActivation(rules.Room, board, group, activation, figures, figure, rules.Story));
        if (board.Activation is { FigureId: not null } active)
            EnqueueActivation(rules, RuleTiming.ActivationStart, active);
        return board.Activation;
    }

    private static bool SkipRoundStartActivation(BoardState board, string groupId)
    {
        if (board.RoundStartActivation is not { Stage: RoundStartActivationStage.Queued } continuation
            || continuation.GroupId != groupId)
            return false;
        board.RoundStartActivation = continuation with { Stage = RoundStartActivationStage.Skipped };
        return true;
    }

    private static ActivationView StartQueuedGroup(RuleBatchContext rules, GroupView group, QueuedGroupActivation queued)
    {
        var board = rules.Board;
        board.Effects.FirstGroupsThisRound.Remove(group.Owner);
        // 整组结束钩子都跑完才交接。后续棋子和行动沿用普通激活入口。
        var (activation, figures) = BoardActions.PrepareGroupActivation(board, group);
        if (board.RoundStartActivation is { Stage: RoundStartActivationStage.Queued } continuation
            && continuation.GroupId == group.Id)
            board.RoundStartActivation = continuation with { Stage = RoundStartActivationStage.Active };
        var period = EffectRuntime.Period(board, "round")!;
        if (queued.OncePerRoundKey is { } sharedKey)
            board.Effects.Marks.Add(new("insertGroupActivation:" + group.Owner, sharedKey, "round", period));
        if (queued.SuppressGroupKey is { } groupKey)
            board.Effects.Marks.Add(new("insertGroupActivation", groupKey, "round", period, group.Id));
        // 整组插入发生在交棒或换轮时，没有要恢复的原激活。组内换人仍属这次插入。
        void Started(ActivationView current)
        {
            var actor = TurnView.Of(current, board.ActionState, queued.SourceLabel);
            board.ActionState = board.ActionState with { InsertedGroup = actor };
            rules.RecordTurn("insert", null, actor);
        }
        if (figures.Length > 1)
        {
            board.Activation = activation;
            Started(activation);
            rules.Log("activation.start", $"{GroupDisplay.Group(board, group)} 开始激活，选择先行动的棋子");
            return activation;
        }
        var active = StartFigure(board, activation, figures[0]);
        Started(active);
        rules.Log("activation.start", BoardActions.StartFigureLog(rules.Room, board, figures[0], 1, figures.Length));
        EnqueueActivation(rules, RuleTiming.ActivationStart, active);
        return active;
    }

    private static ActivationView? StartQueuedCompanion(RuleBatchContext rules, QueuedCompanionActivation queued)
    {
        var board = rules.Board;
        board.ActionState = board.ActionState with
        {
            QueuedCompanionActivation = queued.Following is [var next, .. var rest] ? next with { Following = rest } : null
        };
        if (board.Groups.Find(group => group.Id == queued.GroupId) is not { } group
            || BoardActions.DeployedActivationFigures(board, group.Id).FirstOrDefault() is not { } figure)
            return null;

        // 保存当前棋子、组内换棋子或整组交棒的进度。
        var limits = board.ActionState.UsedCompanionLimits;
        if (queued.LimitOwnerId is { } ownerId)
            limits = [.. limits, $"{ownerId}:{group.UnitDefId}"];
        var suspended = new SuspendedActivation(board.Activation,
            board.ActionState with { UsedCompanionLimits = limits });

        var activation = new ActivationView(group.Id, group.Owner, null, 0, []);
        var started = StartFigure(board, activation, figure);
        var actor = TurnView.Of(started, board.ActionState, "随行激活");
        board.ActionState = board.ActionState with { SuspendedActivation = suspended with { Acting = actor } };
        rules.RecordTurn("insert", TurnView.Of(suspended.Activation, suspended.ActionState), actor);
        rules.Log("activation.start", $"{GroupDisplay.Group(board, group)} 开始独立激活");
        EnqueueActivation(rules, RuleTiming.ActivationStart, started);
        return started;
    }

    private static bool BecameWounded(RuleBatchContext rules, FigureView figure) =>
        figure.IsWounded && rules.Room.Board.Figures.Find(item => item.Id == figure.Id) is { IsWounded: false };

    public static void EndActivation(RuleBatchContext rules, ActivationView active)
    {
        var board = rules.Board;
        if (board.ActionState.EndingSeat is not null || board.Phase != BoardState.ActivationPhase)
            return;
        // 击败响应可以先结束单枚棋子的激活，再把原棋子放回地图。
        if (active.FigureId is { } endedFigure && board.Activation?.DoneFigureIds.Contains(endedFigure) == true)
            return;
        var hasAttacked = board.ActionState.HasAttacked;
        var wasActive = board.Activation is not null;
        var index = board.Groups.FindIndex(group => group.Id == active.GroupId);
        if (wasActive && index >= 0)
        {
            if (active.FigureId is { } figureId && BoardActions.RemainingActivationFigures(board, active).Any())
            {
                board.Activation = active with
                {
                    Id = null, FigureId = null, ActionsLeft = 0,
                    DoneFigureIds = [.. active.DoneFigureIds, figureId]
                };
                // 等这枚棋子的结束钩子完成后，再开始下一枚。
                board.ActionState = new()
                {
                    EndRemaining = board.ActionState.EndRemaining,
                    NextFigureId = board.ActionState.NextFigureId,
                    UsedCompanionLimits = board.ActionState.UsedCompanionLimits,
                    InsertedGroup = board.ActionState.InsertedGroup
                };
                EnqueueActivation(rules, RuleTiming.ActivationEnd, active, hasAttacked);
                if (!board.ActionState.EndRemaining)
                {
                    var name = StoryVisibility.CanSeeFigure(board, figureId, null)
                        && board.Figures.Find(f => f.Id == figureId) is { } ended
                        ? GroupDisplay.InSentence(rules.Room, board, ended) : null;
                    rules.Log("activation.figure.end", "当前棋子的激活结束",
                        summary: name is null ? null : $"{name}结束激活");
                }
                return;
            }

            var group = board.Groups[index];
            board.Story?.PendingRoundEndGroups?.Remove(group.Id);
            BoardActions.UpdateActivations(board, index, group.ActivationTokens, group.ActivationsUsed + 1);
        }
        var stay = board.ActionState.EndRemaining;
        if (board.ActionState.InsertedGroup is { } inserted && inserted.GroupId == active.GroupId)
            rules.RecordTurn("end", TurnView.Of(active, board.ActionState, inserted.SourceLabel), null);
        var suspended = board.ActionState.SuspendedActivation;
        if (suspended?.Acting is { } actor)
            suspended = suspended with { Acting = TurnView.Of(active, board.ActionState, actor.SourceLabel) };
        board.Activation = null;
        board.ActionState = new()
        {
            EndingSeat = active.Seat,
            UsedCompanionLimits = board.ActionState.UsedCompanionLimits,
            SuspendedActivation = suspended
        };
        if (active.FigureId is not null)
            EnqueueActivation(rules, RuleTiming.ActivationEnd, active, hasAttacked);
        if (!stay)
        {
            var count = index < 0 ? null : board.Groups[index].ActivationCount(board);
            rules.Log("activation.end", count is null ? "本次激活结束" : $"本次激活结束，{count}");
        }
        EnqueueActivation(rules, RuleTiming.ActivationGroupEnd, active with { FigureId = null });
        if (index >= 0)
            SkirmishOpening.AfterGroup(rules, board.Groups[index]);
        if (board.RoundStartActivation is { Stage: RoundStartActivationStage.Active } continuation
            && continuation.GroupId == active.GroupId && board.ActionState.SuspendedActivation is null)
            board.RoundStartActivation = continuation with
            {
                Stage = wasActive && index >= 0 ? RoundStartActivationStage.Completed : RoundStartActivationStage.Skipped
            };
    }

    private static void EnqueueActivation(RuleBatchContext rules, string timing, ActivationView active, bool? hasAttacked = null)
    {
        if (timing == RuleTiming.ActivationStart)
            EffectRuntime.CaptureStartingSight(rules.Room, rules.Board);
        var key = $"{timing}:{active.Id ?? active.GroupId}";
        var data = JsonSerializer.SerializeToElement(
            new { active.Id, active.Seat, active.GroupId, active.FigureId, active.ActingGroupId,
                FirstFigure = active.DoneFigureIds.Length == 0, HasAttacked = hasAttacked }, Storage.Database.Json);
        var continuation = timing == RuleTiming.ActivationEnd ? CompleteFigureActivation : null;
        if (!rules.Enqueue(timing, key, data, continuation) && continuation is not null)
            FinishFigureActivation(rules, new(timing, key, data));
    }

    internal static void FinishFigureActivation(RuleBatchContext rules, RuleTrigger trigger)
    {
        var activationId = EffectRuntime.Text(EffectRuntime.Field(trigger.Data, "id"));
        var activations = rules.Board.Effects.Activations;
        var index = activations.FindIndex(item => item.ActivationId == activationId && item.Completed != true);
        if (index < 0)
            return;
        var activation = activations[index];
        activations[index] = activation with { Completed = true };
        FigureDamage.RecheckDeferredDefeat(rules, activation.FigureId);
    }

    public static string StartStatus(RuleBatchContext rules)
    {
        var board = rules.Board;
        board.ActionState = new();
        var text = rules.Room.Mode == "campaign"
            ? rules.Story?.StartStatus() ?? ModePreset.StartStatus(rules)
            : $"第 {board.Round} 回合进入状态阶段";
        if (rules.Room.Mode != "campaign")
        {
            board.Phase = BoardState.StatusPhase;
            CommandPlay.QueueWindow(rules, RuleTiming.RoundStatus);
            rules.Enqueue(RuleTiming.RoundStatus, $"round:{board.Round}");
        }
        return text;
    }

    public static string EndRound(RuleBatchContext rules)
    {
        // 即使跳过了全部激活，回合开始时的限制也不能带到回合结束。
        rules.Board.ActionState = rules.Board.ActionState with { DisplacingFigures = [] };
        if (rules.Story is { } story)
        {
            var board = rules.Board;
            // 部署完成后固定本轮名单。激活过程中新增的组留到下轮。
            if (board.Story is { RoundEndGroups.Count: > 0 } state
                && BoardActions.ReadyGroups(board, roundEnd: true) is { Length: > 0 } groups)
            {
                state.PendingRoundEndGroups = groups.Select(group => group.Id).ToHashSet();
                board.Phase = BoardState.ActivationPhase;
                return "部署和增援已结束，轮末激活哪组？";
            }
            rules.Prompt = new("round.statusDone");
            return story.FinishStatus();
        }

        if (rules.Room.Mode == "skirmish")
        {
            // 直接结束回合也要让状态阶段的响应先于自动抽牌。
            if (rules.Board.Phase != BoardState.StatusPhase && CommandPlay.QueueWindow(rules, RuleTiming.RoundStatus))
            {
                rules.Board.Phase = BoardState.StatusPhase;
                rules.EnqueueContinuation(CommandPlay.EndAfterStatus, JsonSerializer.SerializeToElement(true));
                return $"第 {rules.Board.Round} 回合进入状态阶段";
            }
            // 复位、抽牌、轮末效果、交接先手。轮末效果新横置的牌不能再复位一次。
            ModePreset.ReadySkirmish(rules.Board);
            if (rules.Board.SkirmishSetupCompleted && SkirmishCommandCards.Draw(rules, opening: false))
                return $"第 {rules.Board.Round} 回合抽取指令牌";
        }
        QueueRoundEnd(rules);
        return $"确认结束第 {rules.Board.Round} 回合";
    }

    internal static void QueueRoundEnd(RuleBatchContext rules)
    {
        rules.RoundEndPending = true;
        rules.BeginRoundWindow(RuleTiming.RoundEnd, $"round-end:{rules.Board.Round}");
    }

    private static string FinishSkirmishStatus(RuleBatchContext rules)
    {
        rules.Board.Phase = BoardState.ActivationPhase;
        rules.Board.ActionState = new();
        return ModePreset.EndSkirmishRound(rules.Board, rules.Room.Seats);
    }

    private static bool CanMoveWithoutPoints(RoomState room, BoardState board)
    {
        if (!TokenEntryCosts.CanMoveFree(board) || CurrentFigure(board) is not { } actor
            || MoveBlocked(room, board, actor) is not null)
            return false;
        var movement = Movement(room, board, actor);
        return movement.Reach(0).Any(step => step.CanEnd && step.Path.Count > 0)
            || movement.RotationOptions(MovementFootprint.Of(actor), 0).Length > 0;
    }

    private static bool CanUseFreeInteraction(RoomState room, BoardState board, string seat) =>
        CurrentFigure(board) is { } figure
        && new BoardActions(room, board, seat, default).HasFreeInteraction(figure);

    public static FigureView RequireFigure(BoardState board, string seat, string? figureId = null)
    {
        var activation = board.Activation ?? throw new OperationError("请先开始激活");
        if (activation.Seat != seat)
            throw new OperationError("当前轮到对方");
        if (figureId is not null && figureId != activation.FigureId)
            throw new OperationError("只能操作当前激活的棋子");
        return CurrentFigure(board) ?? throw new OperationError("当前没有可行动的棋子");
    }

    internal static FigureView? CurrentFigure(BoardState board) => board.Activation is { } activation
        ? BoardActions.ActiveGroupFigures(board, activation).FirstOrDefault(figure => figure.Id == activation.FigureId)
        : null;

    internal static UnitDef Unit(RoomState room, FigureView figure) =>
        room.Package.Units.First(unit => unit.Id == figure.UnitDefId);

    internal static int? Endurance(RoomState room, BoardState board, FigureView figure) =>
        FigureDamage.Endurance(room, board, figure);

    internal static int Speed(RoomState room, BoardState board, FigureView figure) =>
        Speed(room, board, figure, Unit(room, figure));

    internal static int Speed(RoomState room, BoardState board, FigureView figure, UnitDef unit)
    {
        var printed = FigureRules.CurrentFace(unit, figure.IsWounded).Speed;
        long speed = MissionValues.Speed(room, board, figure, printed);
        speed -= SkirmishControl.DeliveryPenalty(room, board, figure);
        speed += SkirmishCarry.Speed(room, board, figure);
        if (figure.IsWounded)
            speed += CampaignSupply.Bonuses(room, board, figure).Sum(bonus => (long)bonus.WoundedSpeed);
        // 插入移动不经过本人的激活开始。按来源定义现查，在场多份也只加一次。
        foreach (var source in room.Package.Units)
        {
            if (source.AllySpeedBonus is { } bonus
                && board.Figures.Any(f => f.UnitDefId == source.Id && f.Owner == figure.Owner && f.Id != figure.Id
                    && EffectRuntime.InPlay(f) && !f.IsIncapacitated)
                && EffectRuntime.FigureTags(room, board, figure).Contains(bonus.Tag))
                speed += bonus.Amount;
        }
        // 按当前组和牌区计算，增援与退还附属牌不需要另外同步修正。
        foreach (var definition in room.Package.Cards)
        {
            if (definition.FigureSpeedBonus is not { } bonus || bonus.Seat is not null && bonus.Seat != figure.Owner)
                continue;
            if (!HasPublicSource(board, definition.Id))
                continue;
            if (bonus.RequiresAttachment && !GroupAttachments.HasAttachment(board, figure.GroupId)
                || bonus.Tag is not null && !EffectRuntime.FigureTags(room, board, figure).Contains(bonus.Tag))
                continue;
            speed += bonus.Amount;
        }
        return EffectRuntime.AdjustStat(board, figure.Id, "speed", (int)Math.Min(int.MaxValue, speed));
    }

    private static bool HasPublicSource(BoardState board, string definitionId) =>
        board.Zones.Any(zone => !zone.Disabled && zone.Kind == "play" && zone.Visibility == "all"
            && zone.Cards.Any(card => card.DefId == definitionId && !card.Disabled && card.FaceUp
                && card.SecretOwner is null && !board.Interaction.ExhaustedCardIds.Contains(card.Id)));

    public static string GrantMovement(RoomState room, BoardState board, string seat, RuleBatchContext? rules = null)
    {
        var figure = RequireFigure(board, seat);
        var speed = Speed(room, board, figure);
        var name = GroupDisplay.InSentence(room, board, figure);
        if (rules is not null)
            rules.MovementSummary = BattleReport.Points(name, board.ActionState.MovementPoints, speed, false);
        board.ActionState = board.ActionState with { MovementPoints = board.ActionState.MovementPoints + speed };
        return $"{name}获得 {speed} 点移动";
    }

    public static string BuyMovement(RuleBatchContext rules, string seat, int count = 1)
    {
        var board = rules.Board;
        var figure = RequireFigure(board, seat);
        // 每点单独支付，保留两次换移动点各自的疲劳响应。
        for (var i = 0; i < count; i++)
        {
            if (StrainMoveReason(rules.Room, board, figure) is { } error)
                throw new OperationError(error);
            var state = board.ActionState;
            figure = FigureDamage.ChangeStrain(rules, figure.Id, StrainMode.Pay, 1);
            board.ActionState = state with { MovementPoints = state.MovementPoints + 1, StrainMoveUses = state.StrainMoveUses + 1 };
        }
        var name = GroupDisplay.InSentence(rules.Room, board, figure);
        rules.MovementSummary = BattleReport.BuyPoints(name, count, board.ActionState.MovementPoints);
        return $"{name}支付 {count} 点疲劳，获得 {count} 点移动";
    }

    internal static bool StoppedByPush(BoardState board, FigureView figure) =>
        board.ActionState.DisplacingFigures.Contains(figure.Id)
        || board.ActionState.MovementStoppedByPush && board.Activation?.FigureId == figure.Id;

    internal static string? MoveBlocked(RoomState room, BoardState board, FigureView figure) =>
        StoppedByPush(board, figure)
            ? board.Activation is null ? "推离棋子后，本时段不能再移动" : "推离棋子后，本次激活不能再移动"
            // 例如攻击后不能再移动的单位，手里没花完的移动点也不能用。
            : board.Activation?.FigureId == figure.Id && board.ActionState.BlockedActions.Contains("move")
                ? "本次激活不能执行移动"
            : FigureConditionHooks.MoveBlocked(room.Package, board, figure, voluntary: true);

    internal static string? StrainMoveReason(RoomState room, BoardState board, FigureView figure) =>
        MoveBlocked(room, board, figure)
        ?? (figure.IsIncapacitated ? "失去行动能力时不能用疲劳换移动点"
        : !CanGainMovementPoints(board, figure) ? "任务限制了移动点来源，不能用疲劳换移动点"
        : Endurance(room, board, figure) is not { } limit ? "只有英雄可以用疲劳换移动点"
        : board.ActionState.StrainMoveUses >= 2 ? "本次激活已用过两次疲劳换移动点"
        : figure.Strain >= limit ? "疲劳已满，先恢复疲劳再换移动点"
        : null);

    public static (int[] Costs, IReadOnlyList<Cell> Path, MovementFootprint[]? Footprints) PlanMovement(
        RoomState room, BoardState board, string seat, FigureView figure, Cell destination, JsonElement path,
        MovementEngine? preview = null)
    {
        RequireFigure(board, seat, figure.Id);
        if (MoveBlocked(room, board, figure) is { } blocked)
            throw new OperationError(blocked);
        var points = board.ActionState.MovementPoints;
        var movement = preview ?? Movement(room, board, figure);
        if (path.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            var reachable = movement.Reach(points, destination: preview is null ? null : destination)
                .FirstOrDefault(cell => cell.Cell == destination && cell.CanEnd);
            if (reachable is null)
                throw new OperationError("移动点不足或无法到达目标格");
            return PlanPath(reachable.Path);
        }

        var route = OperationInput.Elements(path, "path").Select(element =>
        {
            var cell = new OperationInput(element);
            return (Cell: new Cell(cell.Int("x"), cell.Int("y")), Rotate: cell.OptionalBool("rotate") == true);
        }).ToArray();
        if (route.Length == 0 || route[^1].Cell != destination)
            throw new OperationError("路径必须以目标格结束");
        var steps = route.Select(step => step.Cell).ToArray();
        if (!route.Any(step => step.Rotate))
        {
            return PlanPath(steps);
        }

        var current = MovementFootprint.Of(figure);
        var footprints = new MovementFootprint[route.Length];
        var costs = new int[route.Length];
        var remaining = points;
        for (var index = 0; index < route.Length; index++)
        {
            var (cell, rotate) = route[index];
            var pointsBeforeStep = remaining;
            var engine = Movement(room, board, figure with { X = current.Cell.X, Y = current.Cell.Y, W = current.W, H = current.H });
            if (rotate)
            {
                if (current.W == current.H)
                    throw new OperationError("此底座不需要转向");
                current = new(cell, current.H, current.W);
                var rotation = engine.ValidateRotation(current.Cells(), remaining, allowPush: index == route.Length - 1,
                    requireEnd: index == route.Length - 1);
                if (rotation.Reason is { } reason)
                    throw new OperationError(reason);
                remaining -= (int)rotation.Cost!.Value;
            }
            else
            {
                var move = engine.ValidatePath([cell], remaining, requireEnd: index == route.Length - 1);
                if (move.Reason is { } reason)
                    throw new OperationError(reason);
                remaining -= (int)move.Cost!.Value;
                current = current with { Cell = cell };
            }

            footprints[index] = current;
            costs[index] = pointsBeforeStep - remaining;
        }

        return (costs, steps, footprints);

        (int[], IReadOnlyList<Cell>, MovementFootprint[]?) PlanPath(IReadOnlyList<Cell> positions)
        {
            var stepCosts = new int[positions.Count];
            var result = movement.ValidatePath(positions, points, stepCosts: stepCosts);
            if (result.Reason is { } reason)
                throw new OperationError(reason);
            return (stepCosts, positions, null);
        }
    }

    internal static bool IsMassive(RoomState room, FigureView figure) =>
        room.Package.Units.Any(unit => unit.Id == figure.UnitDefId && unit.Massive);

    internal static bool HasMassiveInteriorPermission(BoardState board, FigureView figure) =>
        board.Story?.GroupStats.GetValueOrDefault(figure.GroupId)?.AllowMassiveInterior == true;

    internal static HashSet<Cell>? ForbiddenInterior(RoomState room, BoardState board, FigureView? figure) =>
        room.Mode == "campaign" && board.Map.InteriorCells is { Length: > 0 } cells
            && figure is not null && IsMassive(room, figure) && !HasMassiveInteriorPermission(board, figure)
            ? cells.Select(cell => new Cell(cell[0], cell[1])).ToHashSet() : null;

    internal static bool PushPrevented(BoardState board, FigureView figure) =>
        board.Effects.ActivationLimits.GetValueOrDefault(figure.Id)?.PreventPush == true;

    internal static bool CanGainMovementPoints(BoardState board, FigureView figure, bool moveAction = false)
    {
        var limits = board.Effects.ActivationLimits.GetValueOrDefault(figure.Id);
        if (limits?.MovementPointsOnlyFromMove == true)
            return moveAction && InOwnActivation(board, figure.Id);
        return limits?.MovementPointsOnlyDuringActivation != true || InOwnActivation(board, figure.Id);
    }

    internal static bool InOwnActivation(BoardState board, string figureId) =>
        ActivatingFigureId(board) == figureId;

    internal static string? ActivatingFigureId(BoardState board)
    {
        // 插入普通行动借用激活状态，不会让行动者开始一次自己的激活。
        var active = board.Activation;
        for (var state = board.ActionState; state.IsInsertedAction && state.SuspendedActivation is { } suspended;
            state = suspended.ActionState)
            active = suspended.Activation;
        return active?.FigureId;
    }

    internal static bool CanBePushed(RoomState room, BoardState board, FigureView figure) =>
        !IsMassive(room, figure) && !PushPrevented(board, figure);

    internal static MovementEngine Movement(RoomState room, BoardState board, FigureView figure, string? visibleTo = null,
        bool allowMassivePush = true, bool allowMovementLinks = true, bool voluntary = true,
        Func<string, IReadOnlyList<Cell>, bool>? extraTraversal = null, HashSet<string>? allowEndOnFigureIds = null,
        bool mobileTransit = false)
    {
        var canPush = allowMassivePush && IsMassive(room, figure);
        var figures = board.Figures.Where(other => StatusDeployment.IsOnMap(other)
            && (visibleTo is null || StoryVisibility.CanSeeGroup(board, other.GroupId, visibleTo)))
            .Select(other => other.Id == figure.Id ? figure : other)
            .Select(other => new Figure(other.Id, other.Owner, MovementFootprint.Of(other).Cells())
            { Incapacitated = other.IsIncapacitated }).ToArray();
        var pushableIds = canPush ? board.Figures.Where(other => CanBePushed(room, board, other))
            .Select(other => other.Id).ToHashSet() : [];
        if (allowEndOnFigureIds is not null)
            pushableIds.UnionWith(allowEndOnFigureIds);
        return MovementFor(room, board, figure, figures, pushableIds, allowMovementLinks, voluntary, extraTraversal, mobileTransit);
    }

    internal static MovementEngine MovementFor(RoomState room, BoardState board, FigureView figure, Figure[] figures,
        HashSet<string>? pushableIds = null, bool allowMovementLinks = true, bool voluntary = true,
        Func<string, IReadOnlyList<Cell>, bool>? extraTraversal = null, bool mobileTransit = false)
    {
        var map = board.Map;
        var settings = room.Package.Settings?.Geometry;
        var unit = room.Package.Units.FirstOrDefault(item => item.Id == figure.UnitDefId);
        var exemptions = unit?.MovementCostExemptions;
        var massive = unit?.Massive == true;
        var mobile = mobileTransit || massive || EffectRuntime.IsMobile(board, figure);
        HashSet<Cell>? forbidden = null;
        if (massive)
        {
            // 只用本次测算可见的棋子，避免预览暴露隐藏的部署组。
            var otherIds = board.Figures.Where(other => other.Id != figure.Id && IsMassive(room, other))
                .Select(other => other.Id).ToHashSet();
            forbidden = figures.Where(other => otherIds.Contains(other.Id)).SelectMany(other => other.Cells).ToHashSet();
        }
        bool IgnoresCost(string cost) => exemptions?.Contains(cost) == true
            || EffectRuntime.HasModifier(board, figure.Id, $"ignoreMovementCost:{cost}");

        var regions = StoryDeploymentCells.CurrentStage(room, board)?.Regions ?? [];
        var noExitRegions = regions
            .Where(region => region.PreventMovementExit)
            .Select(region => region.Cells.Select(cell => new Cell(cell[0], cell[1])).ToHashSet()).ToArray();
        if (regions.Where(region => region.ConfinedUnitDefIds?.Contains(figure.UnitDefId) == true)
            .SelectMany(region => region.Cells).Select(cell => new Cell(cell[0], cell[1])).ToHashSet() is { Count: > 0 } confined)
        {
            forbidden ??= [];
            forbidden.UnionWith(from x in Enumerable.Range(0, map.Width)
                from y in Enumerable.Range(0, map.Height)
                where !confined.Contains(new Cell(x, y))
                select new Cell(x, y));
        }
        var directionRegions = voluntary && MissionAffiliation.Seat(room.Package, figure) is { } missionSeat
            ? (from region in regions
               where region.VoluntaryMovementDirections?.GetValueOrDefault(missionSeat) is not null
               select (Cells: region.Cells.Select(cell => new Cell(cell[0], cell[1])).ToHashSet(),
                   Steps: region.VoluntaryMovementDirections![missionSeat]
                       .Select(step => new Cell(step[0], step[1])).ToHashSet())).ToArray()
            : [];

        // 标记代表的单位也限制推动落点。穿过敌人的费用由移动规则统一计算。
        var noStopCells = TableGeometry.GroundCells(board, room.Package,
            def => def.CountsAsFigure || voluntary && def.PreventVoluntaryStop)?.ToHashSet();
        var blocksExit = voluntary ? ExitRestriction(room, board, figure, figures, mobile) : null;
        var traversal = TableGeometry.TraversalOverride(board, figure, moving: true);
        // 仅在自愿移动的路径图中放行。门仍阻挡视线、计距和推动。
        var throughDoors = voluntary && board.Story?.GroupStats.GetValueOrDefault(figure.GroupId)?.MoveThroughDoors == true;
        return new(map.Width, map.Height, TableGeometry.Terrain(board, room.Package, figure, moving: true),
            map.Edges.Select(edge => new MapEdge(edge.Id, edge.Kind, edge.Open || throughDoors && edge.Kind == "door")),
            figures.Single(item => item.Id == figure.Id), figures,
            new(settings?.Diagonal == "bothRoutes" ? "bothRoutes" : "oneRoute",
                settings?.BlockLosCorners ?? true, settings?.AllowLosGrazing ?? true),
            difficultTerrainCost: IgnoresCost("difficultTerrain") ? 1 : 2,
            ignoreEdge: extraTraversal is null ? traversal
                : (id, footprint) => extraTraversal(id, footprint) || traversal?.Invoke(id, footprint) == true,
            pushableIds: pushableIds,
            ignoreHostileMovementCost: IgnoresCost("hostileFigure"),
            mobile: mobile, forbiddenCells: forbidden,
            massiveInterior: massive ? ForbiddenInterior(room, board, figure) : null,
            movementLinks: allowMovementLinks ? StoryMovementLinks.Resolve(room, board, figure.Owner) : null,
            noExitRegions: noExitRegions, directionRegions: directionRegions, noStopCells: noStopCells,
            blocksExit: blocksExit, restrictTerrainEnd: mobileTransit,
            hostileCells: TableGeometry.GroundCells(board, room.Package, def => def.HostileFigure),
            entryCosts: voluntary ? TokenEntryCosts.Costs(room, board, figure) : null,
            companionIds: board.Groups.Where(group => group.IsCompanion).SelectMany(group => group.FigureIds).ToHashSet())
        {
            HideCost = board.Tokens.Any(token => !token.FaceUp)
                || board.Story is { } story && (story.Tokens.Values.Any(t => t.Audience is not (null or "all"))
                    || board.Groups.Any(group => !StoryVisibility.CanSeeGroup(board, group.Id, null)))
        };
    }

    private static Func<Cell, bool>? ExitRestriction(RoomState room, BoardState board, FigureView mover,
        Figure[] figures, bool mobile)
    {
        var conditions = room.Package.Conditions;
        if (mover.Conditions.Length > 0 && conditions.Any(c => c.PreventVoluntaryExit && mover.Conditions.Contains(c.Id)))
            return _ => true;

        var seat = board.Story?.GroupStats.GetValueOrDefault(mover.GroupId)?.PreventExitAdjacentTo;
        var small = mover.W == 1 && mover.H == 1 && mover.Owner is "p1" or "p2";
        if (seat is null && !(small && conditions.Any(c => c.PreventAdjacentSmallEnemyExit)))
            return null;

        // 预览只用当前可见棋子。按每一步的出发格检查，走进相邻格后不能继续穿过。
        var targets = figures.Where(other => other.Id != mover.Id
            && board.Figures.Find(item => item.Id == other.Id) is { } target
            && (seat is not null && other.Owner == seat && MissionAffiliation.Seat(room.Package, target) == seat
                || small && other.Owner == EffectRuntime.Opponent(mover.Owner) && EffectRuntime.InPlay(target)
                    && conditions.Any(c => c.PreventAdjacentSmallEnemyExit && target.Conditions.Contains(c.Id)))).ToArray();
        if (targets.Length == 0)
            return null;
        var geometry = TableGeometry.For(board, room.Package);
        return cell => targets.Any(target =>
            target.Cells.Any(other => Math.Abs(other.X - cell.X) <= 1 && Math.Abs(other.Y - cell.Y) <= 1)
            && geometry.IsAdjacent(mobile ? MeasureTarget.ForMobileObject(cell) : MeasureTarget.At(cell),
                MeasureTarget.ForFigure(target.Id)));
    }
}

using System.Text.Json;
using System.Text.Json.Serialization;
using Tactable.Server.Content;
using Tactable.Geometry;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal sealed record InsertedAttackModifiers(int Accuracy = 0, int Damage = 0, int Pierce = 0,
    string[]? AttackDice = null, string[]? DefenseDice = null, SurgeDef[]? Surges = null,
    bool RemoveAttackDie = false, bool SuppressAbilities = false, int Surge = 0, int Blast = 0,
    bool ClearDefenseDice = false, bool IgnoreFigureBlockers = false, bool SuppressAttackerAbilities = false,
    int? FixedAccuracy = null, string? FigureSightRegionId = null)
{
    public string? SourceLabel { get; init; }
    public ChoiceSource? Origin { get; init; }
}

internal sealed record FollowingWork(InsertedAction[] Actions, QueuedRuleHook[]? Effects);

internal sealed record InsertedActionFrame(SuspendedActivation PreviousActivation, InsertedActionFrame? Parent,
    InsertedAction[] FollowingActions, QueuedRuleHook[]? FollowingEffects, PendingMovement? OuterMovement = null);

internal sealed record InsertedAction(string FigureId, string? ActionKind, int? Points, AttackTarget? Target,
    AttackDef? Attack = null, SurgeDef[]? Surges = null, bool CountsAsAction = false, bool FollowUpAttack = false,
    string? Weapon = null, string? WeaponAttackType = null, InsertedAttackModifiers? Modifiers = null,
    bool CountsAsAttack = false, string? SourceEffectId = null, string? ChooseSeat = null, bool MovementPointsOnly = false,
    bool CountSpaces = false)
{
    internal const string HandlerId = "action.inserted";
    private const string Pass = "pass";
    private const string EffectPrefix = "effect:";
    private const string ConditionPrefix = "condition:";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ChoiceSource? Source { get; init; }

    // 本人特殊行动内的移动或攻击仍发行动后响应，流血由整项行动统一结算。
    public bool PartOfPaidAction { get; init; }

    // 效果直接发动的追加攻击已挂起外层流程，不另计一次插入行动。
    public bool ExtraAttack { get; init; }
    public string[]? ExcludedTargets { get; init; }
    public string? ExcludedWeapon { get; init; }
    public AttackWeapon[]? BorrowedWeapons { get; init; }

    internal string? PublicSource => Source?.For(null) is { } source ? source.Ability ?? source.Label : null;

    // 仅提示紧随其后的公开攻击，不合并队列，移动和攻击仍可分别跳过。
    internal InsertedAction? AttackAfterMove(RoomState? room, string seat)
    {
        if (ActionKind == "moveThenAttack")
            return this;
        if (ActionKind != "move" || SourceEffectId is null || Source?.For(null) is null
            || room?.PendingBatch?.InsertedActions.FirstOrDefault() is not { ActionKind: "attack" } next)
            return null;
        return next.SourceEffectId == SourceEffectId && next.Source == Source && next.FigureId == FigureId
            && (next.ChooseSeat ?? room.Board.Figures.Find(f => f.Id == FigureId)?.Owner) == seat ? next : null;
    }

    private bool Unrestricted => ActionKind is "general" or "additional";
    internal bool UsesActionWindow => Unrestricted || ActionKind is "moveAttackSpecial" or "attackSpecial";

    private FigureView? FindFigure(RuleBatchContext rules) =>
        rules.Board.Figures.Find(figure => figure.Id == FigureId && !figure.IsWithdrawn && StatusDeployment.IsOnMap(figure));

    internal void Offer(RuleBatchContext rules)
    {
        if (FindFigure(rules) is not { } figure)
            return;
        if (UsesActionWindow)
        {
            if (!figure.Defeated && (ActionKind != "additional"
                || !rules.Board.ActionState.IsInsertedAction && rules.Board.Activation?.FigureId == figure.Id))
            {
                var previous = OpenAction(rules.Board, figure);
                try
                {
                    Ask(rules, figure, GeneralOptions(rules, figure).ToList());
                }
                finally
                {
                    RestoreAction(rules.Board, previous);
                }
            }
            return;
        }

        var options = new List<ChoiceOptionView>();
        var canAttack = ActionKind != "move" && CommandPlay.CanDeclareAttack(rules, figure, this);
        if (FollowUpAttack)
        {
            if (canAttack)
                CommandPlay.DeclareAttack(rules, figure, this);
            return;
        }
        if (canAttack)
            options.Add(new("attack", ActionKind == "moveThenAttack" ? "原地攻击" : "攻击"));
        options.AddRange(Reach(rules, figure).Select(move =>
            new ChoiceOptionView(CellId(move.Cell), $"移动到{CellLabel.For(move.Cell.X, move.Cell.Y)}") { Cell = move.Cell, MoveCost = CountSpaces ? null : new(move.Cost, move.DifficultExtra, move.EnemyExtra) }));
        Ask(rules, figure, options);
    }

    internal bool CanAttack(RuleBatchContext rules, FigureView figure) => AttackTargets(rules, figure).Length > 0;

    internal string[] AttackTargets(RuleBatchContext rules, FigureView figure, IReadOnlySet<string>? excluded = null)
    {
        if ((CountsAsAttack || CountsAsAction) && ActionEngine.PaidAttackReason(rules.Room, rules.Board, figure) is not null
            || CountsAsAction && ActionEngine.ActionReason(rules.Room, rules.Board, rules.Board.Activation!, figure, "attack") is not null
            || FigureConditionHooks.AttackBlocked(rules.Room.Package, rules.Board, figure) is not null)
            return [];
        return new BoardActions(rules.Room, rules.Board, ChooseSeat ?? figure.Owner, default, attackSourceEffectId: SourceEffectId)
            .AttackOptions(figure, Target, Attack, weaponSelector: Weapon,
                weaponAttackType: WeaponAttackType, modifiers: Modifiers, excludedTargetIds: excluded ?? ExcludedTargets?.ToHashSet(),
                excludedWeaponCardId: ExcludedWeapon, borrowedWeapons: BorrowedWeapons).Targets;
    }

    private void Ask(RuleBatchContext rules, FigureView figure, List<ChoiceOptionView> options)
    {
        if (options.Count == 0)
            return;
        options.Add(new(Pass, "跳过"));
        rules.Ask(ChooseSeat ?? figure.Owner, HandlerId, $"{GroupDisplay.InSentence(rules.Room, rules.Board, figure, ChooseSeat ?? figure.Owner)}可以插入行动，要怎么做？", options.ToArray(),
            HandlerId, JsonSerializer.SerializeToElement(this, Database.Json), source: Source, figureId: figure.Id);
    }

    internal static void Resolve(RuleBatchContext rules, string option, JsonElement? data) =>
        Resolve(rules, option, data, null);

    internal static void Resolve(RuleBatchContext rules, string option, JsonElement? data, string? targetId)
    {
        if (option == Pass)
            return;
        var order = data!.Value.Deserialize<InsertedAction>(Database.Json)!;
        var figure = order.FindFigure(rules) ?? throw new OperationError("插入行动的棋子已离场");
        if (order.UsesActionWindow)
        {
            if (figure.Defeated)
                throw new OperationError("插入行动的棋子已被击败");
            rules.BeginGeneralAction(figure, order);
            // 选项已在待选中核过。能力发动会重查资格和目标，不再为它枚举移动格和所有能力。
            if (option.StartsWith(EffectPrefix, StringComparison.Ordinal))
            {
                EffectRuntime.Activate(rules, option[EffectPrefix.Length..], inserted: true, targetId: targetId);
                return;
            }
            if (!order.GeneralOptions(rules, figure).Any(candidate => candidate.Id == option))
                throw new OperationError("这项插入行动已不可用");
            if (ResolveGeneral(rules, figure, option))
                return;
        }

        if (option == "attack")
        {
            var attack = order.UsesActionWindow ? order with { CountsAsAction = true } : order;
            CommandPlay.DeclareAttack(rules, figure, attack);
            return;
        }

        var move = order.Reach(rules, figure).FirstOrDefault(item => CellId(item.Cell) == option)
            ?? throw new OperationError("插入行动的目标格不可达");
        if (!order.UsesActionWindow)
            rules.StartInsertedTurn(figure, order, order.MoveBudget(rules, figure));
        var end = MovementFootprint.Of(figure) with { Cell = move.Cell };
        var report = MovementView.Travel(figure, move.Path, null, false,
            order.CountSpaces ? null : ActionEngine.Movement(rules.Room, rules.Board, figure));
        if (FigureConditionHooks.InterruptPath(rules, figure, move.Path, push: false, order, report: report)
            || BoardActions.StartMassivePush(rules, figure, end, move.Path, null, order, report: report))
            return;
        var board = rules.Board;
        board.Figures[board.Figures.FindIndex(item => item.Id == figure.Id)] = figure with { X = move.Cell.X, Y = move.Cell.Y };
        FigureConditionHooks.NotifyMovementPath(rules, figure, move.Path);
        rules.RegionMovement = new(board.Map.Id, figure.Id, new(figure.X!.Value, figure.Y!.Value), move.Path.ToArray());
        order.CompleteMove(rules, figure, report);
    }

    internal void CompleteMove(RuleBatchContext rules, FigureView figure, MovementView? report = null)
    {
        LogMove(rules, figure, report);
        AfterMove(rules, figure);
    }

    internal void LogMove(RuleBatchContext rules, FigureView figure, MovementView? report)
    {
        var board = rules.Board;
        var end = MovementFootprint.Of(board.Figures.Single(item => item.Id == figure.Id)).Cell;
        var audience = StoryVisibility.CanSeeFigure(board, figure.Id, null) ? null : figure.Owner;
        var name = GroupDisplay.InSentence(rules.Room, board, figure);
        // 有的插入移动按格数走，不花移动点。
        var summary = report is null ? null : CountSpaces ? BattleReport.Move(name, report) : BattleReport.Walk(name, report);
        rules.Log(HandlerId, $"移动 {name}{report?.RouteText() ?? LogLocation.To(rules.Room, board, end.X, end.Y)}{report?.CostText()}",
            audience, report, summary: summary);
    }

    internal void AfterMove(RuleBatchContext rules, FigureView figure)
    {
        var board = rules.Board;
        if (MovementPointsOnly)
            return;
        if (UsesActionWindow)
            ActionEngine.CompleteAction(rules, "action.move", default, board.Activation);
        else
            rules.Enqueue(RuleTiming.AfterAction, $"inserted-action:{RoomState.NewId()}", ActionEvent(figure, "move"));
        // 推离和移动钩子都可能改变攻击候选，结算后再继续插入行动。
        if (ActionKind == "moveThenAttack")
            rules.InsertAction(this with { ActionKind = "attack", FollowUpAttack = true }, next: true);
    }

    internal SuspendedActivation OpenAction(BoardState board, FigureView figure)
    {
        var previous = new SuspendedActivation(board.Activation, board.ActionState);
        if (ActionKind == "additional" && board.Activation is { } active && active.FigureId == figure.Id)
        {
            // 追加行动仍属原激活。只隔离行动余额，沿用本次激活的攻击和能力限次。
            board.Activation = active with { ActionsLeft = 1 };
            board.ActionState = board.ActionState with
            {
                IsInsertedAction = true, SuspendedActivation = previous, ActionsSpent = false, RestrictedActions = []
            };
            return previous;
        }
        board.Activation = new(figure.GroupId, figure.Owner, figure.Id, 1, []) { Id = RoomState.NewId() };
        board.ActionState = new()
        {
            IsInsertedAction = true,
            DisplacingFigures = previous.ActionState.DisplacingFigures,
            MovementStoppedByPush = previous.Activation?.FigureId == figure.Id && previous.ActionState.MovementStoppedByPush,
            SuspendedActivation = previous,
            BaseActions = 1,
            StartingSpaces = MovementFootprint.Of(figure).Cells().Select(CellId).ToArray()
        };
        return previous;
    }

    internal static void RestoreAction(BoardState board, SuspendedActivation previous, bool missionEnded = false)
    {
        if (!missionEnded && previous.Activation is { Id: not null } active && board.Activation?.Id == active.Id)
        {
            board.Activation = active;
            board.ActionState = board.ActionState with
            {
                IsInsertedAction = previous.ActionState.IsInsertedAction,
                SuspendedActivation = previous.ActionState.SuspendedActivation,
                ActionsSpent = previous.ActionState.ActionsSpent,
                RestrictedActions = previous.ActionState.RestrictedActions
            };
            return;
        }
        board.Activation = missionEnded && !previous.ActionState.IsInsertedAction ? null : previous.Activation;
        var stopped = board.ActionState.DisplacingFigures;
        board.ActionState = missionEnded && !previous.ActionState.IsInsertedAction ? new() : previous.ActionState with
        {
            // 插入期间的击败归外层激活，插入行动本身不能花这些行动。
            HostileDefeats = previous.ActionState.HostileDefeats + board.ActionState.HostileDefeats,
            DisplacingFigures = stopped,
            MovementPoints = previous.Activation?.FigureId is { } id && stopped.Contains(id)
                ? 0 : previous.ActionState.MovementPoints
        };
    }

    private IEnumerable<ChoiceOptionView> GeneralOptions(RuleBatchContext rules, FigureView figure)
    {
        var board = rules.Board;
        var room = rules.Room;
        var active = board.Activation!;
        var actions = new BoardActions(room, board, figure.Owner, default, attackSourceEffectId: SourceEffectId);
        bool CanDo(string kind) => ActionEngine.ActionReason(room, board, active, figure, kind) is null;

        if (CanDo("attack") && CommandPlay.CanDeclareAttack(rules, figure, this))
            yield return new("attack", "攻击");
        if (ActionKind != "attackSpecial" && CanDo("move"))
            foreach (var move in Reach(rules, figure))
                yield return new(CellId(move.Cell), $"移动到{CellLabel.For(move.Cell.X, move.Cell.Y)}") { Cell = move.Cell, MoveCost = CountSpaces ? null : new(move.Cost, move.DifficultExtra, move.EnemyExtra) };
        if (Unrestricted && CanDo("interact") && EffectRuntime.InteractionBlocked(room, board, figure) is null
            && actions.InteractionTargetIds(figure).Length > 0)
            yield return new("interact", "互动");
        if (Unrestricted && CanDo("rest") && FigureDamage.IsHero(room, board, figure) && ActionEngine.Endurance(room, board, figure) is not null)
            yield return new("rest", "休息");
        if (CanDo("special"))
            foreach (var id in FigureConditionHooks.Discardable(board, room.Package, figure))
                yield return new(ConditionPrefix + id, $"弃置{FigureConditionHooks.ConditionName(room.Package, id)}");
        foreach (var (effect, targets) in EffectRuntime.AvailableInsertedActivations(rules, figure.Owner))
            yield return new(EffectPrefix + effect.Id, effect.PromptLabel)
            {
                Source = ChoiceSource.Of(rules, effect, ChooseSeat ?? figure.Owner),
                TargetIds = ChooseSeat is null || ChooseSeat == figure.Owner ? targets : null
            };
    }

    private static bool ResolveGeneral(RuleBatchContext rules, FigureView figure, string option)
    {
        var operation = option switch
        {
            "interact" => "interact",
            "rest" => "figure.rest",
            _ when option.StartsWith(ConditionPrefix, StringComparison.Ordinal) => "figure.conditionDiscard",
            _ => null
        };
        if (operation is null)
            return false;

        var input = new OperationInput(JsonSerializer.SerializeToElement(new
        {
            type = operation,
            figureId = figure.Id,
            conditionId = operation == "figure.conditionDiscard" ? option[ConditionPrefix.Length..] : null
        }, Database.Json));
        var actions = new BoardActions(rules.Room, rules.Board, figure.Owner, input, rules);
        var payOnSelection = actions.PaysInteractionOnSelection(operation);
        var before = ActionEngine.BeginAction(rules, operation, input, payOnSelection);
        var text = actions.Apply(operation);
        if (!payOnSelection)
            EffectRuntime.AfterOperation(rules, operation, input, before);
        ActionEngine.CompleteAction(rules, operation, input, before);
        rules.Log(HandlerId, text, actions.CardAudience ?? FigureDamage.Audience(rules.Board, figure.Id));
        return true;
    }

    internal void Declare(RuleBatchContext rules, FigureView figure)
    {
        if (ExtraAttack)
        {
            BoardActions.DeclareInsertedAttack(rules, figure, Target, Attack, Surges, Weapon, WeaponAttackType,
                Modifiers, ExcludedTargets?.ToHashSet(), ExcludedWeapon, ChooseSeat, sourceEffectId: SourceEffectId,
                borrowedWeapons: BorrowedWeapons);
            return;
        }
        var triggerKey = $"inserted-action:{RoomState.NewId()}";
        var trigger = ActionEvent(figure, "attack");
        var inputData = new Dictionary<string, object?> { ["attackerFigureId"] = figure.Id };
        if (Target is { } target)
            inputData["target"] = target;
        var input = new OperationInput(JsonSerializer.SerializeToElement(inputData, Database.Json));
        var action = CountsAsAction ? ActionEngine.BeginAction(rules, "attack.declare", input, payOnSelection: false) : null;
        AttackActionCharge? charge = null;
        if (CountsAsAttack)
        {
            if (ActionEngine.PaidAttackReason(rules.Room, rules.Board, figure) is { } reason)
                throw new OperationError(reason);
            charge = new(rules.Board.Activation!, Target?.Id, Inserted: true, LimitOnly: true);
        }
        BoardActions.DeclareInsertedAttack(rules, figure, Target, Attack, Surges, Weapon, WeaponAttackType,
            Modifiers, actionCharge: charge, sourceEffectId: SourceEffectId);
        if (CountsAsAction)
            ActionEngine.CompleteInsertedAttack(rules, input, action);
        rules.DeferAfterAction(triggerKey, trigger, insertedAttack: true);
    }

    private JsonElement ActionEvent(FigureView figure, string kind) => JsonSerializer.SerializeToElement(new
    {
        seat = figure.Owner, figure.GroupId, figureId = figure.Id, kind, operation = HandlerId, PartOfPaidAction
    }, Database.Json);

    internal IEnumerable<MovementReach> Reach(RuleBatchContext rules, FigureView figure)
    {
        if (ActionKind == "attack" || !ActionEngine.CanGainMovementPoints(rules.Board, figure, moveAction: !MovementPointsOnly)
            || ActionEngine.MoveBlocked(rules.Room, rules.Board, figure) is not null)
            return [];
        return ActionEngine.Movement(rules.Room, rules.Board, figure).Reach(MoveBudget(rules, figure), countSpaces: CountSpaces)
            .Where(move => move.CanEnd && (move.Cell.X != figure.X || move.Cell.Y != figure.Y));
    }

    internal int MoveBudget(RuleBatchContext rules, FigureView figure)
    {
        var points = Points ?? ActionEngine.Speed(rules.Room, rules.Board, figure);
        return MovementPointsOnly ? points : SkirmishAttachments.MoveBudget(rules.Room, rules.Board, figure, points);
    }

    private static string CellId(Cell cell) => $"cell:{cell.X}:{cell.Y}";
}

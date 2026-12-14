using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Geometry;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal sealed record InsertedAttackModifiers(int Accuracy = 0, int Damage = 0, int Pierce = 0,
    string[]? AttackDice = null, string[]? DefenseDice = null, SurgeDef[]? Surges = null,
    bool RemoveAttackDie = false, bool SuppressAbilities = false, int Surge = 0, int Blast = 0,
    bool ClearDefenseDice = false, bool IgnoreFigureBlockers = false);

internal sealed record InsertedAction(string FigureId, string? ActionKind, int? Points, AttackTarget? Target,
    AttackDef? Attack = null, SurgeDef[]? Surges = null, bool CountsAsAction = false, bool FollowUpAttack = false,
    string? Weapon = null, string? WeaponAttackType = null, InsertedAttackModifiers? Modifiers = null,
    bool CountsAsAttack = false)
{
    internal const string HandlerId = "action.inserted";
    private const string Pass = "pass";

    private FigureView? FindFigure(RuleBatchContext rules) =>
        rules.Board.Figures.Find(figure => figure.Id == FigureId && !figure.IsWithdrawn && StatusDeployment.IsOnMap(figure));

    internal void Offer(RuleBatchContext rules)
    {
        if (FindFigure(rules) is not { } figure)
            return;
        var options = new List<ChoiceOptionView>();
        var canAttack = ActionKind != "move"
            && (!CountsAsAttack || ActionEngine.PaidAttackReason(rules.Room, rules.Board, figure) is null)
            && FigureConditionHooks.AttackBlocked(rules.Room.Package, figure) is null
            && new BoardActions(rules.Room, rules.Board, figure.Owner, default)
                .AttackOptions(figure, Target, Attack, weaponSelector: Weapon,
                    weaponAttackType: WeaponAttackType, modifiers: Modifiers)
                .Targets.Length > 0;
        if (FollowUpAttack)
        {
            if (canAttack)
                StartAttack(rules, figure, $"inserted-action:{RoomState.NewId()}", ActionEvent(figure, "attack"));
            return;
        }
        if (canAttack)
            options.Add(new("attack", ActionKind == "moveThenAttack" ? "原地攻击" : "攻击"));
        options.AddRange(Reach(rules, figure).Select(move =>
            new ChoiceOptionView(CellId(move.Cell), $"移动到{CellLabel.For(move.Cell.X, move.Cell.Y)}")));
        if (options.Count == 0)
            return;
        options.Add(new(Pass, "跳过"));
        rules.Ask(figure.Owner, HandlerId, $"{GroupDisplay.Figure(rules.Board, figure)} 可以插入行动", options.ToArray(),
            HandlerId, JsonSerializer.SerializeToElement(this, Database.Json));
    }

    internal static void Resolve(RuleBatchContext rules, string option, JsonElement? data)
    {
        if (option == Pass)
            return;
        var order = data!.Value.Deserialize<InsertedAction>(Database.Json)!;
        var figure = order.FindFigure(rules) ?? throw new OperationError("插入行动的棋子已离场");
        var triggerKey = $"inserted-action:{RoomState.NewId()}";
        if (option == "attack")
        {
            order.StartAttack(rules, figure, triggerKey, ActionEvent(figure, "attack"));
            return;
        }

        var move = order.Reach(rules, figure).FirstOrDefault(item => CellId(item.Cell) == option)
            ?? throw new OperationError("插入行动的目标格不可达");
        var board = rules.Board;
        board.Figures[board.Figures.FindIndex(item => item.Id == figure.Id)] = figure with { X = move.Cell.X, Y = move.Cell.Y };
        FigureConditionHooks.NotifyMovementPath(rules, figure, move.Path);
        rules.RegionMovement = new(board.Map.Id, figure.Id, new(figure.X!.Value, figure.Y!.Value), move.Path.ToArray());
        var audience = StoryVisibility.CanSeeFigure(board, figure.Id, null) ? null : figure.Owner;
        rules.Log(HandlerId, $"移动 {GroupDisplay.Figure(board, figure)} 到 {CellLabel.For(move.Cell.X, move.Cell.Y)}", audience);
        rules.Enqueue(RuleTiming.AfterAction, triggerKey, ActionEvent(figure, "move"));
        // 移动钩子可能改变攻击候选。等它们结算，再继续同一次插入行动。
        if (order.ActionKind == "moveThenAttack")
            rules.InsertAction(order with { ActionKind = "attack", FollowUpAttack = true }, next: true);
    }

    private void StartAttack(RuleBatchContext rules, FigureView figure, string triggerKey, JsonElement trigger)
    {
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
            Modifiers, actionCharge: charge);
        if (CountsAsAction)
            ActionEngine.CompleteInsertedAttack(rules, input, action);
        rules.DeferAfterAction(triggerKey, trigger, insertedAttack: true);
    }

    private static JsonElement ActionEvent(FigureView figure, string kind) => JsonSerializer.SerializeToElement(new
    {
        seat = figure.Owner, figure.GroupId, figureId = figure.Id, kind, operation = HandlerId
    }, Database.Json);

    private IEnumerable<MovementReach> Reach(RuleBatchContext rules, FigureView figure)
    {
        if (ActionKind == "attack" || FigureConditionHooks.MoveBlocked(rules.Room.Package, figure, voluntary: true) is not null)
            return [];
        var points = Points ?? EffectRuntime.AdjustStat(rules.Board, figure.Id, "speed",
            FigureRules.CurrentFace(ActionEngine.Unit(rules.Room, figure), figure.IsWounded).Speed);
        return ActionEngine.Movement(rules.Room, rules.Board, figure).Reach(points)
            .Where(move => move.CanEnd && (move.Cell.X != figure.X || move.Cell.Y != figure.Y));
    }

    private static string CellId(Cell cell) => $"cell:{cell.X}:{cell.Y}";
}

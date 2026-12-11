using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Geometry;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal sealed record InsertedAction(string FigureId, string? ActionKind, int? Points, AttackTarget? Target,
    AttackDef? Attack = null, SurgeDef[]? Surges = null, bool CountsAsAction = false)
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
        if (ActionKind != "move" && FigureConditionHooks.AttackBlocked(rules.Room.Package, figure) is null
            && new BoardActions(rules.Room, rules.Board, figure.Owner, default)
                .AttackOptions(figure, Target, Attack).Targets.Length > 0)
            options.Add(new("attack", "攻击"));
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
        var kind = option == "attack" ? "attack" : "move";
        var triggerKey = $"inserted-action:{RoomState.NewId()}";
        var trigger = JsonSerializer.SerializeToElement(new
        {
            seat = figure.Owner, figure.GroupId, figureId = figure.Id, kind,
            operation = HandlerId
        }, Database.Json);
        if (kind == "attack")
        {
            var inputData = new Dictionary<string, object?> { ["attackerFigureId"] = figure.Id };
            if (order.Target is { } target)
                inputData["target"] = target;
            var input = new OperationInput(JsonSerializer.SerializeToElement(inputData, Database.Json));
            var action = order.CountsAsAction
                ? ActionEngine.BeginAction(rules, "attack.declare", input, payOnSelection: false)
                : null;
            BoardActions.DeclareInsertedAttack(rules, figure, order.Target, order.Attack, order.Surges);
            if (order.CountsAsAction)
                ActionEngine.CompleteAction(rules, "attack.declare", input, action);
            rules.DeferAfterAction(triggerKey, trigger, insertedAttack: true);
            return;
        }

        var move = order.Reach(rules, figure).FirstOrDefault(item => CellId(item.Cell) == option)
            ?? throw new OperationError("插入行动的目标格不可达");
        var board = rules.Board;
        board.Figures[board.Figures.FindIndex(item => item.Id == figure.Id)] = figure with { X = move.Cell.X, Y = move.Cell.Y };
        FigureConditionHooks.NotifyMovementPath(rules, figure, new(figure.X!.Value, figure.Y!.Value), move.Path);
        rules.RegionMovement = new(board.Map.Id, figure.Id, new(figure.X!.Value, figure.Y!.Value), move.Path.ToArray());
        var audience = StoryVisibility.CanSeeFigure(board, figure.Id, null) ? null : figure.Owner;
        rules.Log(HandlerId, $"移动 {GroupDisplay.Figure(board, figure)} 到 {CellLabel.For(move.Cell.X, move.Cell.Y)}", audience);
        rules.Enqueue(RuleTiming.AfterAction, triggerKey, trigger);
    }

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

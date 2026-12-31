using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    // 只合并明置牌的固定费用和紧接的公开选择。效果文字可能仅持有者可见。
    private bool PublicMovementCard => Definition.Source.Kind == "card" && Source.PublicRollValue(Board)
        && !Definition.Source.SecretAgenda && Definition.Source.CommandResponse is null && state.StepsRun == 0;

    private static int ImmediatePoints(EffectOp op) =>
        op.Arguments is { } args && args.GetValueOrDefault("immediateOutsideActivation").ValueKind == JsonValueKind.True
            && args.GetValueOrDefault("points") is { ValueKind: JsonValueKind.Number } points
            && points.TryGetInt32(out var value) ? value : 0;

    // null 表示不是这种能力，空数组表示本次无人能收点，连发动也不问。
    internal ChoiceOptionView[]? GiftOptions()
    {
        if (state.Trigger.Timing != RuleTiming.ActivationStart
            || state.Steps is not [{ Operation.Type: "choose" }, { Operation: { Type: "extraMovement" } move }]
            || Definition.Cost != new CostSpec { Exhaust = true } || !PublicMovementCard
            || Arg("required").ValueKind != JsonValueKind.True || ArgText("chooseSeat") is not null
            || ArgText("remember") is not null || Arg("source").ValueKind != JsonValueKind.Object
            || Read<TargetSpec>("source") is not { Kind: "range", Relation: "ally", ObjectKind: "figure",
                IncludeSelf: true, Range: not null } source || MayIncludePrivateTargets(source)
            || ImmediatePoints(move) <= 0
            || EffectRuntime.Text(EffectRuntime.Field(move.Arguments!.GetValueOrDefault("target"), "selector"))
                != "choice." + ArgText("choiceId"))
            return null;

        return ChooseTargetOptions(source, id => Board.Figures.Find(f => f.Id == id) is { } f
            && ActionEngine.CanGainMovementPoints(Board, f) && !ActionEngine.StoppedByPush(Board, f), Seat);
    }

    internal CombinedChoiceView? GiftChoice()
    {
        if (GiftOptions() is not { Length: > 0 } targets
            || targets.Any(o => o.Id == EffectRuntime.Skip || !StoryVisibility.CanSeeFigure(Board, o.Id, null)))
            return null;
        var points = ImmediatePoints(state.Steps[1].Operation);
        var names = targets.Select(o => o with { Target = new("figure", o.Id) });
        return new("giveMovement", $"横置此牌，给谁 {points} 移动点？",
            [.. names, new(EffectRuntime.Skip, "跳过")]) { FigureId = Source.FigureId };
    }

    private CombinedChoiceView? ImmediateMoveChoice()
    {
        if (state.Trigger.Timing != RuleTiming.FigureEnterSpace
            || state.Steps is not [{ Operation: { Type: "extraMovement" } move }]
            || !PublicMovementCard || Definition.Cost is not { Strain: { } strain } cost
            || cost != new CostSpec { Exhaust = true, Strain = strain, Optional = true }
            || EffectRuntime.Text(EffectRuntime.Field(Arg("target"), "kind")) != "self" || ImmediatePoints(move) is not > 0
            || FigurePayer(cost) is not { X: not null, Y: not null } figure || figure.Owner != Seat
            || figure.Id != Source.FigureId || Board.Activation?.FigureId == figure.Id
            || FigureDamage.Endurance(rules.Room, Board, figure) is null
            || !ActionEngine.CanGainMovementPoints(Board, figure) || ActionEngine.IsMassive(rules.Room, figure)
            || ActionEngine.MoveBlocked(rules.Room, Board, figure) is not null)
            return null;
        var points = ImmediatePoints(move);
        var options = ImmediateDestinations(figure, points).Select(DestinationOption);
        return new("moveNow", $"横置并花 {strain} 疲劳，得 {points} 移动点，去哪？",
            [.. options, new("stay", "付费不走"), new(EffectRuntime.Skip, "跳过")]) { FigureId = figure.Id };
    }

    private Dictionary<string, MovementReach> ImmediateDestinations(FigureView figure, int points) =>
        ActionEngine.Movement(rules.Room, Board, figure, allowMassivePush: false).Reach(points)
            .Where(move => move.CanEnd && move.Path.Count > 0)
            .ToDictionary(move => $"cell:{move.Cell.X}:{move.Cell.Y}");

    private static ChoiceOptionView DestinationOption(KeyValuePair<string, MovementReach> item) =>
        new(item.Key, $"移动到{CellLabel.For(item.Value.Cell.X, item.Value.Cell.Y)}")
        {
            Cell = item.Value.Cell, MoveCost = new(item.Value.Cost, item.Value.DifficultExtra, item.Value.EnemyExtra)
        };
}

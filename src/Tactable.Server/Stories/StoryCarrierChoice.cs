using System.Text.Json;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    internal const string CarrierChoiceKind = "story.chooseCarrier";
    internal const string FigureAdjustmentChoiceKind = "story.adjustFigure";

    private sealed record CarrierChoice(PlacementFrame[] Frames, ChoiceContinuation Signals);
    private sealed record FigureAdjustmentChoice(PlacementFrame[] Frames, ChoiceContinuation Signals);

    private StoryLog? StartFigureAdjustmentChoice(StoryAction action, string? audience, string? timing)
    {
        var seat = action.ChooseSeat!;
        var figures = board.Figures.Where(figure => IsDeployed(figure) && !figure.IsIncapacitated
            && SelectsFigure(action.Selector!, figure)
            && StoryVisibility.CanSeeFigure(board, figure.Id, seat)).ToArray();
        if (figures.Length == 0)
            return new(action.Type, "没有符合条件的棋子");
        if (figures.Length == 1)
            return AdjustFigure(action, figures[0], audience);

        var options = figures.Select(figure => new ChoiceOptionView(figure.Id,
            GroupDisplay.Figure(board, figure))).ToArray();
        var data = new FigureAdjustmentChoice([.. placementFrames],
            SaveChoiceSignals(timing));
        batch!.Ask(seat, FigureAdjustmentChoiceKind, "选择一枚棋子", options,
            FigureAdjustmentChoiceKind, JsonSerializer.SerializeToElement(data, Database.Json), source: ChoiceSource.Mission(room));
        return null;
    }

    public void ResumeFigureAdjustmentChoice(string option, JsonElement data)
    {
        var pending = data.Deserialize<FigureAdjustmentChoice>(Database.Json)!;
        RestoreChoiceSignals(pending.Signals);
        placementFrames.AddRange(pending.Frames);
        var frame = placementFrames[^1];
        var item = frame.EventId is { } id ? script.Events.Single(entry => entry.Id == id) : null;
        var actions = item is null ? script.Setup?.Actions : item.Actions;
        var action = actions![frame.NextAction - 1];
        var figure = board.Figures.Find(candidate => candidate.Id == option
            && IsDeployed(candidate) && !candidate.IsIncapacitated && SelectsFigure(action.Selector!, candidate));
        if (figure is null || !StoryVisibility.CanSeeFigure(board, option, action.ChooseSeat))
            throw new OperationError("该棋子当前不能选择");
        RecordAction(frame, AdjustFigure(action, figure, item?.Audience));
        CheckResult(frame.Timing);
        ResumeActionFrames(pending.Signals.Timing);
    }

    private StoryLog AdjustFigure(StoryAction action, FigureView figure, string? audience = null)
    {
        var damage = action.DamageDice is { } dice ? RollFigureDamage(dice, figure, audience) : action.Damage ?? 0;
        FigureDamage.AdjustFromStory(batch!, figure, damage, action.Strain ?? 0,
            action.ConditionsAdd ?? [], action.ConditionsRemove ?? [], audience);
        if (action.MovementPoints.ValueKind != JsonValueKind.Undefined
            && board.Figures.Find(item => item.Id == figure.Id) is { } updated)
            AddMovementPoints(updated, action.MovementPoints);
        var visibility = StoryVisibility.CanSeeFigure(board, figure.Id, "p2") ? audience : "p1";
        return new(action.Type, $"调整 {figure.Label} 的伤害、体力、状态或移动点", visibility);
    }

    private StoryLog? StartCarrierChoice(StoryAction action, string? timing)
    {
        var seat = action.ChooseSeat!;
        var options = board.Figures.Where(figure => IsDeployed(figure) && StoryVisibility.CanSeeFigure(board, figure.Id, seat)
                && FindCarriedToken(action.Refs!, action.Selector, figure.Id, seat).Token is not null)
            .Select(figure => new ChoiceOptionView(figure.Id, GroupDisplay.Figure(board, figure))).ToArray();
        if (options.Length == 0)
            return new(action.Type, "当前没有符合条件的携带标记", seat);
        if (options.Length == 1)
            return ConsumeToken(action, options[0].Id, seat);

        var data = new CarrierChoice([.. placementFrames], SaveChoiceSignals(timing));
        batch!.Ask(seat, CarrierChoiceKind, "选择一名携带者", options, CarrierChoiceKind,
            JsonSerializer.SerializeToElement(data, Database.Json), source: ChoiceSource.Mission(room));
        return null;
    }

    public void ResumeCarrierChoice(string option, JsonElement data)
    {
        var pending = data.Deserialize<CarrierChoice>(Database.Json)!;
        RestoreChoiceSignals(pending.Signals);
        placementFrames.AddRange(pending.Frames);
        var frame = placementFrames[^1];
        var actions = frame.EventId is { } id ? script.Events.Single(item => item.Id == id).Actions : script.Setup?.Actions;
        var action = actions![frame.NextAction - 1];
        RecordAction(frame, ConsumeToken(action, option, action.ChooseSeat));
        CheckResult(frame.Timing);
        ResumeActionFrames(pending.Signals.Timing);
    }
}

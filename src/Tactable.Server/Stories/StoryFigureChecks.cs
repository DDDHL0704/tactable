using System.Security.Cryptography;
using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    private sealed record FigureTestTarget(Cell Cell, TokenView[] Tokens, string Option, long Count);

    internal const string FigureTestTargetChoiceKind = "story.figureTestTarget";

    private sealed record FigureTestTargetChoice(PlacementFrame[] Frames, ChoiceContinuation Signals,
        string FigureId, string[] RemainingFigureIds);

    private int RollFigureDamage(string[] pool, FigureView target, string? audience)
    {
        var definitions = room.Package.Dice.ToDictionary(die => die.Id);
        var dice = pool.Select(id => new RollDie(id, "free", room.Next(board, "free:" + id, definitions[id].Faces.Length)))
            .ToArray();
        var damage = dice.Sum(die => definitions[die.DieId].Faces[die.Face].Damage);
        board.RecordRoll(new(RoomState.NewId(), seq, target.Owner, "dice", "剧本伤害掷骰", null, target.Id,
            null, dice, new(0, 0, 0, 0, 0, 0, 0, []), null, true) { TargetAudience = audience }, batch);
        return damage;
    }

    private StoryLog TestFigure(StoryAction action, string? timing, StoryEventDef? item)
    {
        var selector = action.Selector!;
        var test = action.Test!;
        var cells = selector.Match == "entered" ? PositionCells(action.RegionId, action.Refs, action.Within ?? 0) : null;
        var figures = board.Figures.Where(figure => IsDeployed(figure) && SelectsFigure(selector, figure)
                && (cells is null || EnteredPosition(figure, candidate => IsAtPosition(candidate, cells))))
            .Take(2).ToArray();
        if (figures.Length != 1)
            return new("figure.test", "检定需要恰好一枚符合条件的在场棋子", "p1");

        var figure = figures[0];
        var result = RollFigureTest(figure, test, item?.Audience, item?.Id ?? "figure.test");
        var followUp = result.Passed switch
        {
            true => test.OnSuccessEventId,
            false => test.OnFailureEventId,
            null => null
        };
        if (followUp is not null)
            FollowEvent(followUp, "event.run", timing);
        return result.Log;
    }

    private (StoryLog Log, bool? Passed) RollFigureTest(FigureView figure, StoryFigureTest test,
        string? audience, string testId)
    {
        var unit = FigureRules.CurrentFace(ActionEngine.Unit(room, figure), figure.IsWounded);
        var attributes = unit.Attributes?.GetValueOrDefault(test.Attribute);
        var automatic = attributes is null ? unit.FixedAttributeSuccesses : null;
        if (attributes is null && automatic is null)
            return (new("figure.test", "当前单位面缺少剧本检定所需的属性骰池", "p1"), null);

        audience = StoryVisibility.Intersect(figure.Owner, audience);
        var conditions = automatic is null ? FigureConditionHooks.CaptureRoll(batch!, figure.Id, ConditionRollRole.Test) : null;
        string[] pool = [.. attributes ?? [], .. conditions?.Modifier.AddedDice ?? []];
        var definitions = room.Package.Dice.ToDictionary(die => die.Id);
        var dice = pool.Select(id => new RollDie(id, "test", room.Next(board, "test:" + id, definitions[id].Faces.Length)))
            .ToArray();
        var result = InteractionEngine.ResolveCheck(pool, dice, definitions, test.RequiredSuccesses, "figure.test",
            automaticSuccesses: automatic ?? 0);
        var rollId = RoomState.NewId();
        board.RecordRoll(new(rollId, seq, figure.Owner, "test", test.Attribute, figure.Id,
            null, null, dice, new(0, 0, 0, 0, 0, 0, 0, []), null, true)
        {
            TargetAudience = audience,
            Test = new(testId, test.RequiredSuccesses, result.RolledSuccesses, result.TotalSuccesses, 0, result.Passed)
            {
                AutomaticSuccesses = automatic
            }
        }, batch);
        if (conditions is not null)
            FigureConditionHooks.ResolveRoll(batch!, figure.Id, conditions, audience);

        var outcome = result.Passed ? "成功" : "失败";
        return (new("figure.test", $"{GroupDisplay.InSentence(room, board, figure)}检定「{AttributeNames.Display(test.Attribute)}」得到 {result.TotalSuccesses}/{test.RequiredSuccesses} 点，{outcome}",
            audience, Kind: "check.result", RollId: rollId), result.Passed);
    }

    private StoryLog? StartFigureTestTargets(StoryAction action, string? timing)
    {
        var figures = board.Figures.Where(figure => CanChooseTestTarget(action, figure))
            .Select(figure => figure.Id).ToArray();
        return OfferFigureTestTarget(action, timing, figures)
            ? null : new("figure.testTargets", "没有符合条件的检定目标");
    }

    private bool OfferFigureTestTarget(StoryAction action, string? timing, string[] figureIds)
    {
        for (var index = 0; index < figureIds.Length; index++)
        {
            var figure = board.Figures.Find(candidate => candidate.Id == figureIds[index]
                && CanChooseTestTarget(action, candidate));
            if (figure is null)
                continue;

            // 前一枚棋子的检定可能已使一格低于数量门槛。
            var targets = FigureTestTargets(action, figure);
            if (targets.Length == 0)
                continue;

            var options = targets.Select(target =>
            {
                var cell = CellLabel.For(target.Cell.X, target.Cell.Y);
                var token = action.TargetTrackers is not null ? target.Tokens[0] : null;
                var label = token is null
                    ? $"{cell}（{target.Count} 枚）"
                    : $"{cell} {TokenFaces.ChoiceLabel(board, figure.Owner, token.Id, token.Label)}（{target.Count}）";
                return new ChoiceOptionView(target.Option, label)
                {
                    Cell = target.Cell,
                    TokenId = token?.Id
                };
            }).Append(new ChoiceOptionView(SkipChoiceOption, "跳过")).ToArray();
            var data = new FigureTestTargetChoice([.. placementFrames], SaveChoiceSignals(timing),
                figure.Id, figureIds[(index + 1)..]);
            batch!.Ask(figure.Owner, FigureTestTargetChoiceKind, $"{GroupDisplay.InSentence(room, board, figure, figure.Owner)}要对哪处进行检定？也可跳过", options,
                FigureTestTargetChoiceKind, JsonSerializer.SerializeToElement(data, Database.Json), source: ChoiceSource.Mission(room),
                figureId: figure.Id, hideOptionCount: true);
            return true;
        }

        return false;
    }

    public void ResumeFigureTestTargetChoice(string option, JsonElement data)
    {
        var pending = data.Deserialize<FigureTestTargetChoice>(Database.Json)!;
        RestoreChoiceSignals(pending.Signals);
        placementFrames.AddRange(pending.Frames);
        var frame = placementFrames[^1];
        var item = frame.EventId is { } id ? script.Events.Single(candidate => candidate.Id == id) : null;
        var actions = item is null ? script.Setup?.Actions : item.Actions;
        var action = actions![frame.NextAction - 1];
        var figure = board.Figures.Find(candidate => candidate.Id == pending.FigureId
            && CanChooseTestTarget(action, candidate));
        if (figure is null)
            throw new OperationError("该棋子当前不能检定");

        if (option == SkipChoiceOption)
        {
            RecordAction(frame, new("figure.testTargets", $"{GroupDisplay.InSentence(room, board, figure, figure.Owner)}跳过检定", figure.Owner));
        }
        else
        {
            var target = FigureTestTargets(action, figure).SingleOrDefault(candidate => candidate.Option == option)
                ?? throw new OperationError("所选检定目标已经不可及");
            var result = RollFigureTest(figure, action.Test!, item?.Audience, item?.Id ?? "figure.testTargets");
            RecordAction(frame, result.Log);
            if (result.Passed == true)
            {
                var selectedToken = target.Tokens[0];
                var selectedTokenRef = state.Tokens.GetValueOrDefault(selectedToken.Id)?.Ref;
                var targetTracker = action.TargetTrackers?.SingleOrDefault(candidate => candidate.TokenRef == selectedTokenRef);
                if (targetTracker is not null)
                {
                    RecordAction(frame, SetTracker(targetTracker.TrackerId, targetTracker.SuccessDelta, true, frame.Timing));
                }
                else
                {
                    RemoveStoryToken(selectedToken, "removed", figure.Owner);
                    var audience = state.Tokens.GetValueOrDefault(selectedToken.Id)?.Audience;
                    RecordAction(frame, new("token.remove", $"{GroupDisplay.InSentence(room, board, figure)}移除所选位置的一枚标记物", audience));
                }
            }
        }

        CheckResult(frame.Timing);
        if (!IsEnded && !StoryActionsPaused && !OfferFigureTestTarget(action, frame.Timing, pending.RemainingFigureIds))
            ResumeActionFrames(pending.Signals.Timing);
    }

    private bool CanChooseTestTarget(StoryAction action, FigureView figure)
    {
        if (!IsDeployed(figure) || figure.IsIncapacitated || figure.Owner is not ("p1" or "p2")
            || !SelectsFigure(action.Selector!, figure)
            || !StoryVisibility.CanSeeFigure(board, figure.Id, figure.Owner))
            return false;

        var unit = FigureRules.CurrentFace(ActionEngine.Unit(room, figure), figure.IsWounded);
        return unit.Attributes?.ContainsKey(action.Test!.Attribute) == true || unit.FixedAttributeSuccesses is not null;
    }

    private FigureTestTarget[] FigureTestTargets(StoryAction action, FigureView figure)
    {
        var geometry = TableGeometry.For(board, room.Package);
        var origin = MeasureTarget.ForFigure(figure.Id);
        var trackers = action.TargetTrackers?.ToDictionary(target => target.TokenRef, StringComparer.Ordinal);
        var tokens = board.Tokens.Where(token => !board.Interaction.Carriers.ContainsKey(token.Id)
                && (trackers is null
                    ? action.TargetDefIds!.Contains(token.DefId, StringComparer.Ordinal)
                    : state.Tokens.GetValueOrDefault(token.Id)?.Ref is { } reference
                        && trackers.TryGetValue(reference, out var targetTracker)
                        && Tracker(targetTracker.TrackerId).Value >= targetTracker.MinimumValue)
                && StoryVisibility.CanSeeToken(state, token.Id, figure.Owner)
                && StoryVisibility.CanSeeTokenFace(state, token, figure.Owner)
                && geometry.IsWithin(origin, MeasureTarget.At(new(token.X, token.Y)), action.TargetWithin!.Value)).ToArray();
        if (trackers is not null)
            return tokens.Select(token => new FigureTestTarget(new(token.X, token.Y), [token],
                    $"token:{state.Tokens[token.Id].Ref}",
                    Tracker(trackers[state.Tokens[token.Id].Ref!].TrackerId).Value))
                .OrderBy(target => target.Cell.Y).ThenBy(target => target.Cell.X).ToArray();

        return tokens.GroupBy(token => new Cell(token.X, token.Y))
            .Where(group => group.Count() >= action.MinimumTargetCount!.Value)
            .OrderBy(group => group.Key.Y).ThenBy(group => group.Key.X)
            .Select(group => new FigureTestTarget(group.Key, group.ToArray(), TargetCellOption(group.Key), group.Count())).ToArray();
    }

    private static string TargetCellOption(Cell cell) => $"cell:{cell.X}:{cell.Y}";
}

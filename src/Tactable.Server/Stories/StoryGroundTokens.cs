using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    internal const string GroundTokenChoiceKind = "story.chooseToken";

    private sealed record GroundTokenChoice(PlacementFrame[] Frames, ChoiceContinuation Signals,
        string[] Moved, string? Selected = null);

    private IEnumerable<TokenView> GroundOptions(StoryAction action, string[] moved)
    {
        foreach (var option in action.TokenOptions!)
        {
            if (ObjectToken(option.Ref) is { FaceUp: true } token
                && StoryVisibility.CanSeeToken(state, token.Id, action.ChooseSeat)
                && !board.Interaction.Carriers.ContainsKey(token.Id) && !moved.Contains(token.Id)
                && (option.When is null || Matches(option.When, null, includeSignals: false)))
                yield return token;
        }
    }

    private StoryLog? ChooseGroundToken(StoryAction action, PlacementFrame frame, string[] moved)
    {
        var tokens = GroundOptions(action, moved).ToArray();
        if (tokens.Length == 0)
            return null;
        var claim = action.Type == "token.claim";
        if (claim && tokens.Length == 1)
            return ClaimGroundToken(action, tokens[0]);

        var choices = tokens.Select(t => new ChoiceOptionView(t.Id,
            $"{TokenFaces.ChoiceLabel(board, action.ChooseSeat, t.Id, t.Label)} {CellLabel.For(t.X, t.Y)}")
            { Cell = new(t.X, t.Y) }).ToList();
        if (!claim)
            choices.Add(new("done", "结束移动"));
        var pending = new GroundTokenChoice([.. placementFrames], SaveChoiceSignals(frame.Timing), moved);
        batch!.Ask(action.ChooseSeat!, GroundTokenChoiceKind, claim ? "拿走哪枚标记？" : "接着移动哪枚标记？",
            [.. choices], GroundTokenChoiceKind, JsonSerializer.SerializeToElement(pending, Database.Json), source: ChoiceSource.Mission(room), hideOptionCount: true);
        return null;
    }

    private StoryLog ClaimGroundToken(StoryAction action, TokenView token)
    {
        var audience = state.Tokens[token.Id].Audience;
        RemoveStoryToken(token, "claimed", action.ChooseSeat);
        return new(action.Type, $"{room.Seats[action.ChooseSeat!].Label} 拿取{token.Label} {CellLabel.For(token.X, token.Y)}", audience);
    }

    private Cell[] GroundDestinations(StoryAction action, TokenView moving)
    {
        // 仍被条件排除或已经移动过的标记也占用终点，途中可以经过。
        var occupied = action.TokenOptions!.Select(option => ObjectToken(option.Ref))
            .OfType<TokenView>().Where(t => t.Id != moving.Id && !board.Interaction.Carriers.ContainsKey(t.Id)
                && StoryVisibility.CanSeeToken(state, t.Id, action.ChooseSeat))
            .Select(t => new Cell(t.X, t.Y)).ToHashSet();
        var placement = new StoryPlacementDef(action.ChooseSeat!) { PushSpaces = action.Spaces, AllowOccupied = true };
        return StoryPlacement.Candidates(room, board, placement, null, [], null, moving)
            .Where(cell => !occupied.Contains(cell)).ToArray();
    }

    public void ResumeGroundToken(string option, JsonElement data)
    {
        var pending = data.Deserialize<GroundTokenChoice>(Database.Json)!;
        RestoreChoiceSignals(pending.Signals);
        placementFrames.AddRange(pending.Frames);
        var frame = placementFrames[^1];
        var actions = frame.EventId is { } id ? script.Events.Single(item => item.Id == id).Actions : script.Setup?.Actions;
        var action = actions![frame.NextAction - 1];
        if (option != "done")
        {
            var token = GroundOptions(action, pending.Moved).SingleOrDefault(t => t.Id == (pending.Selected ?? option))
                ?? throw new OperationError("标记物已不能选择");
            if (action.Type == "token.claim")
            {
                RecordAction(frame, ClaimGroundToken(action, token));
                CheckResult(frame.Timing);
            }
            else
            {
                var cells = GroundDestinations(action, token);
                if (pending.Selected is null && cells.Length > 0)
                {
                    var choices = cells.Select(c => new ChoiceOptionView(PlacementOptionId(c), CellLabel.For(c.X, c.Y)) { Cell = c }).ToArray();
                    batch!.Ask(action.ChooseSeat!, PlacementChoiceKind, $"把{token.Label}移到哪格？", choices,
                        GroundTokenChoiceKind, JsonSerializer.SerializeToElement(pending with { Selected = token.Id }, Database.Json), source: ChoiceSource.Mission(room), hideOptionCount: true);
                    return;
                }
                if (pending.Selected is not null)
                {
                    var cell = cells.Single(c => PlacementOptionId(c) == option);
                    RecordAction(frame, MoveStoryToken(token, state.Tokens[token.Id].Ref!, cell));
                }
                CheckResult(frame.Timing);
                if (!IsEnded)
                    ChooseGroundToken(action, frame, [.. pending.Moved, token.Id]);
            }
        }
        ResumeActionFrames(pending.Signals.Timing);
    }
}

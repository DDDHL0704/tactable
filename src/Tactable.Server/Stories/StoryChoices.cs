using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    internal const string ChoiceKind = "story.event";

    private sealed record ChoiceContinuation(string? Timing, HashSet<string> Opened,
        Dictionary<string, int> FirstOpenCounts, Dictionary<string, string?> Flipped,
        IReadOnlyList<FigureView>? PreviousFigures, string? Interacted, string? InteractionSeat,
        string? InteractingFigureId, string? PickedUp);

    private bool IsChoiceOption(string id) => script.Events.Any(item => item.Choice?.Options.Contains(id) == true);

    private void OfferStoryChoice(StoryEventDef parent, StoryChoiceDef choice, string? timing)
    {
        var options = choice.Options.Select(id => script.Events.Single(item => item.Id == id))
            .Where(item => CanUseChoiceOption(item) && Matches(item.When, timing, manual: true))
            .Select(item => new ChoiceOptionView(item.Id, ContentName.Display(item.Name, item.NameZh))).ToArray();
        if (options.Length == 0)
            return;

        // 同一时点的其余剧情还会用到开门、互动和进区域等本批次信号。
        var continuation = new ChoiceContinuation(timing, opened, firstOpenCounts, flipped,
            previousFigures, interacted, interactionSeat, interactingFigureId, pickedUp);
        batch!.Ask(choice.Seat, ChoiceKind, ContentName.Display(parent.Name, parent.NameZh), options, ChoiceKind,
            JsonSerializer.SerializeToElement(continuation, Database.Json));
    }

    public void ResumeStoryChoice(string option, JsonElement data)
    {
        var continuation = data.Deserialize<ChoiceContinuation>(Database.Json)!;
        RestoreChoiceSignals(continuation);

        // 批次已校验选择者、版本和可用选项。按提出待选时的时点继续检查剧情。
        var item = script.Events.Single(item => item.Id == option);
        if (!CanUseChoiceOption(item))
            throw new OperationError("该剧情选项已不可用");
        if (item.MaxUses.HasValue)
            state.ChoiceUses[option] = state.ChoiceUses.GetValueOrDefault(option) + 1;
        RunEvent(item, timing: continuation.Timing);
        if (continuation.Timing is { } timing)
            RunStoryTiming(timing);
        else
            Check();
    }

    private bool CanUseChoiceOption(StoryEventDef item) =>
        (item.MaxUses is not { } limit || state.ChoiceUses.GetValueOrDefault(item.Id) < limit)
        && CanRun(item, item.MaxUses.HasValue ? "eachMatch" : "once");

    private void RestoreChoiceSignals(ChoiceContinuation continuation)
    {
        opened.UnionWith(continuation.Opened);
        foreach (var (id, count) in continuation.FirstOpenCounts)
            firstOpenCounts.Add(id, count);
        foreach (var (id, seat) in continuation.Flipped)
            flipped.Add(id, seat);
        previousFigures = continuation.PreviousFigures;
        interacted = continuation.Interacted;
        interactionSeat = continuation.InteractionSeat;
        interactingFigureId = continuation.InteractingFigureId;
        pickedUp = continuation.PickedUp;
    }
}

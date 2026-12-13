using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    internal const string SkipChoiceOption = "$skip";
    internal const string ChoiceKind = "story.event";

    private sealed record ChoiceContinuation(string? Timing, HashSet<string> Opened,
        Dictionary<string, int> FirstOpenCounts, Dictionary<string, string?> Flipped,
        IReadOnlyList<FigureView>? PreviousFigures, string? Interacted, string? InteractionSeat,
        string? InteractingFigureId, string? PickedUp, TokenCheckSignal? TokenCheck,
        string? ParentId = null, bool Extra = false, string? InteractedDoorId = null, MoveActionGrant? MoveGrant = null,
        StorySignal? StorySignal = null, int SignalEventStart = 0);

    private ChoiceContinuation SaveChoiceSignals(string? timing, string? parentId = null, bool extra = false) =>
        new(timing, opened, firstOpenCounts, flipped, previousFigures, interacted, interactionSeat,
            interactingFigureId, pickedUp, tokenCheck, parentId, extra, interactedDoorId, moveGrant, storySignal, signalEventStart);

    private bool IsChoiceOption(string id) => script.Events.Any(item => item.Choice?.Options.Contains(id) == true);

    private void OfferStoryChoice(StoryEventDef parent, StoryChoiceDef choice, string? timing, bool extra = false)
    {
        var surcharge = extra ? choice.ExtraThreatCost!.Value : 0;
        var options = choice.Options.Select(id => script.Events.Single(item => item.Id == id))
            .Where(item => CanUseChoiceOption(item, timing) && Matches(item.When, timing, manual: true)
                && CanPayChoiceCost(ChoiceCost(item, surcharge)))
            .Select(item => new ChoiceOptionView(item.Id, ChoiceLabel(item, ChoiceCost(item, surcharge)))).ToList();
        if (options.Count == 0)
            return;
        if (choice.Optional || extra)
            options.Add(new(SkipChoiceOption, "跳过"));

        // 同一时点的其余剧情还会用到开门、互动和进区域等本批次信号。
        var continuation = SaveChoiceSignals(timing, parent.Id, extra);
        var prompt = ContentName.Display(parent.Name, parent.NameZh);
        if (extra)
            prompt = $"{prompt}（再选一项）";
        batch!.Ask(choice.Seat, ChoiceKind, prompt, options.ToArray(), ChoiceKind,
            JsonSerializer.SerializeToElement(continuation, Database.Json));
    }

    public void ResumeStoryChoice(string option, JsonElement data)
    {
        var continuation = data.Deserialize<ChoiceContinuation>(Database.Json)!;
        RestoreChoiceSignals(continuation);
        if (option != SkipChoiceOption)
            RunStoryChoiceOption(option, continuation);
        if (batch!.IsPaused)
            return;
        if (continuation.Timing is { } timing)
            RunStoryTiming(timing);
        else
            Check();
    }

    private void RunStoryChoiceOption(string option, ChoiceContinuation continuation)
    {
        var choice = script.Events.SingleOrDefault(item => item.Id == continuation.ParentId)?.Choice;
        var item = script.Events.Single(item => item.Id == option);
        var cost = ChoiceCost(item, continuation.Extra ? choice!.ExtraThreatCost!.Value : 0);
        if (!CanUseChoiceOption(item, continuation.Timing) || !Matches(item.When, continuation.Timing, manual: true) || !CanPayChoiceCost(cost))
            throw new OperationError("该剧情选项已不可用");
        if (cost > 0)
            logs.Add(SetTracker(ModePreset.Threat, -cost, true));
        if (item.MaxUses.HasValue)
            state.ChoiceUses[option] = state.ChoiceUses.GetValueOrDefault(option) + 1;
        var followUp = !continuation.Extra && choice?.ExtraThreatCost is not null ? continuation.ParentId : null;
        RunEvent(item, timing: continuation.Timing, followUpChoiceId: followUp);
    }

    private static long ChoiceCost(StoryEventDef item, int surcharge) => (long)(item.ThreatCost ?? 0) + surcharge;

    private bool CanPayChoiceCost(long cost) => cost == 0
        || board.Trackers.Any(tracker => tracker.Id == ModePreset.Threat && tracker.Value >= cost);

    private static string ChoiceLabel(StoryEventDef item, long cost)
    {
        var name = ContentName.Display(item.Name, item.NameZh);
        return cost == 0 ? name : $"{name}（花费 {cost} 威胁）";
    }

    private bool CanUseChoiceOption(StoryEventDef item, string? timing) =>
        (item.MaxUses is not { } limit || state.ChoiceUses.GetValueOrDefault(item.Id) < limit)
        && CanRun(item, item.MaxUses.HasValue ? "eachMatch" : "once", timing);

    private void RestoreChoiceSignals(ChoiceContinuation continuation)
    {
        opened.UnionWith(continuation.Opened);
        foreach (var (id, count) in continuation.FirstOpenCounts)
            firstOpenCounts.TryAdd(id, count);
        foreach (var (id, seat) in continuation.Flipped)
            flipped.TryAdd(id, seat);
        previousFigures ??= continuation.PreviousFigures;
        interacted = continuation.Interacted;
        interactionSeat = continuation.InteractionSeat;
        interactingFigureId = continuation.InteractingFigureId;
        pickedUp = continuation.PickedUp;
        tokenCheck = continuation.TokenCheck;
        interactedDoorId = continuation.InteractedDoorId;
        moveGrant = continuation.MoveGrant;
        storySignal = continuation.StorySignal;
        signalEventStart = continuation.SignalEventStart;
    }
}

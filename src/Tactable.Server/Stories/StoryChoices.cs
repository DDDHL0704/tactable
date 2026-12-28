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
        StorySignal? StorySignal = null, int SignalEventStart = 0,
        string? TokenInteractionId = null, TokenStep[]? TokenSteps = null);

    private ChoiceContinuation SaveChoiceSignals(string? timing, string? parentId = null, bool extra = false) =>
        new(timing, opened, firstOpenCounts, flipped, previousFigures, interacted, interactionSeat,
            interactingFigureId, pickedUp, tokenCheck, parentId, extra, interactedDoorId, moveGrant, storySignal, signalEventStart,
            TokenInteractionId, tokenSteps.Count == 0 ? null : [.. tokenSteps]);

    internal static bool PublicChoice(RoomState room, PendingChoice choice)
    {
        // 任务来源公开不代表引出选择的事件也已公开。旧待选缺少父事件时不提示。
        if (choice.Data is not { ValueKind: JsonValueKind.Object } data
            || !data.TryGetProperty("parentId", out var parent) || parent.GetString() is not { } id
            || room.Board.Story?.Events.LastOrDefault(item => item.Id == id) is not { } entry)
            return false;
        var script = room.Package.Scenarios.Single(item => item.Id == room.ScenarioId).Script;
        return script?.Events.SingleOrDefault(item => item.Id == id) is { } definition
            && StoryVisibility.CanSeeEvent(definition, entry.Actions, "p1")
            && StoryVisibility.CanSeeEvent(definition, entry.Actions, "p2");
    }

    private bool IsChoiceOption(string id) => script.Events.Any(item => item.Choice?.Options.Contains(id) == true);

    private ChoiceOptionView StoryOption(StoryEventDef item, StoryChoiceDef choice, int surcharge)
    {
        var option = new ChoiceOptionView(item.Id, ChoiceLabel(item, choice, surcharge));
        // 按操作本身找目标，不从标题、触发条件或多个分配动作中猜一个。
        if (item.Actions is not [var action])
            return option;
        if (action.Type == "token.carry" && CarryRecipient(action) is { } figure
            && StoryVisibility.CanSeeFigure(board, figure.Id, choice.Seat))
            return option with { Cell = new(figure.X!.Value, figure.Y!.Value) };
        if (action.Type is "token.flip" or "token.remove" or "token.reveal"
            && action.Ref is { } reference && ObjectToken(reference) is { } token
            && StoryVisibility.CanSeeToken(state, token.Id, choice.Seat)
            && !board.Interaction.Carriers.ContainsKey(token.Id))
            return option with { Cell = new(token.X, token.Y), TokenId = token.Id };
        return option;
    }

    private void OfferStoryChoice(StoryEventDef parent, StoryChoiceDef choice, string? timing, bool extra = false)
    {
        var surcharge = extra ? choice.ExtraThreatCost ?? 0 : 0;
        var options = choice.Options.Select(id => script.Events.Single(item => item.Id == id))
            .Where(item => CanUseChoiceOption(item, timing, repeatResource: extra && choice.RepeatResourceId is not null)
                && Matches(item.When, timing, manual: true)
                && CanPayChoiceCost(item, choice, surcharge))
            .Select(item => StoryOption(item, choice, surcharge)).ToList();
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
            JsonSerializer.SerializeToElement(continuation, Database.Json), source: ChoiceSource.Mission(room));
    }

    public void ResumeStoryChoice(string option, JsonElement data)
    {
        var continuation = data.Deserialize<ChoiceContinuation>(Database.Json)!;
        RestoreChoiceSignals(continuation);
        if (option != SkipChoiceOption)
            RunStoryChoiceOption(option, continuation);
        if (batch!.IsPaused)
            return;
        if (state.OpeningRulesPending && script.Setup?.BeforeHeroPlacementEventId is { } opening
            && continuation.ParentId == opening)
        {
            BeginOpeningHeroes(batch);
            return;
        }
        if (continuation.Timing is { } timing)
            RunStoryTiming(timing);
        else
            Check();
    }

    private void RunStoryChoiceOption(string option, ChoiceContinuation continuation)
    {
        var choice = script.Events.SingleOrDefault(item => item.Id == continuation.ParentId)?.Choice;
        var item = script.Events.Single(item => item.Id == option);
        var surcharge = continuation.Extra ? choice!.ExtraThreatCost ?? 0 : 0;
        if (!CanUseChoiceOption(item, continuation.Timing,
                repeatResource: continuation.Extra && choice?.RepeatResourceId is not null)
            || !Matches(item.When, continuation.Timing, manual: true)
            || !CanPayChoiceCost(item, choice!, surcharge))
            throw new OperationError("该剧情选项已不可用");
        var threatCost = ChoiceCost(item, surcharge);
        if (threatCost > 0)
            logs.Add(SetTracker(ModePreset.Threat, -threatCost, true) with { Audience = null });
        if (item.ResourceCost is { } resourceCost)
        {
            var tracker = board.Trackers.Single(tracker => tracker.Id == choice!.RepeatResourceId);
            var updated = ModePreset.SetTracker(room, board, board.Trackers.IndexOf(tracker), tracker.Value - resourceCost);
            logs.Add(new("tracker.adjust", $"剧情支付 {resourceCost} 点{updated.Name}，剩余 {updated.Value}。",
                StoryVisibility.PaymentAudience(room, tracker)));
        }
        if (item.MaxUses.HasValue)
            state.ChoiceUses[option] = state.ChoiceUses.GetValueOrDefault(option) + 1;
        var canRepeat = choice?.RepeatResourceId is not null && choice.Options
            .Select(id => script.Events.Single(candidate => candidate.Id == id))
            .Any(candidate => CanUseChoiceOption(candidate, continuation.Timing, repeatResource: true)
                && Matches(candidate.When, continuation.Timing, manual: true)
                && CanPayChoiceCost(candidate, choice, choice.ExtraThreatCost ?? 0));
        var followUp = choice is not null && (!continuation.Extra && choice.ExtraThreatCost is not null || canRepeat)
            ? continuation.ParentId : null;
        RunEvent(item, timing: continuation.Timing, followUpChoiceId: followUp,
            reason: "剧情选择", choiceSeat: choice?.Seat);
    }

    private static long ChoiceCost(StoryEventDef item, int surcharge) => (long)(item.ThreatCost ?? 0) + surcharge;

    private bool CanPayChoiceCost(StoryEventDef item, StoryChoiceDef choice, int surcharge) =>
        (ChoiceCost(item, surcharge) == 0 || board.Trackers.Any(tracker => tracker.Id == ModePreset.Threat
            && tracker.Value >= ChoiceCost(item, surcharge)))
        && (item.ResourceCost is not { } cost || board.Trackers.Any(tracker =>
            tracker.Id == choice.RepeatResourceId && tracker.Owner == choice.Seat && tracker.Value >= cost));

    private static string ChoiceLabel(StoryEventDef item, long cost)
    {
        var name = ContentName.Display(item.Name, item.NameZh);
        return cost == 0 ? name : $"{name}（花费 {cost} 威胁）";
    }

    private static string ChoiceLabel(StoryEventDef item, StoryChoiceDef choice, int surcharge)
    {
        var label = ChoiceLabel(item, ChoiceCost(item, surcharge));
        return item.ResourceCost is { } cost
            ? $"{label}（花费 {cost} 点{choice.RepeatResourceId}）"
            : label;
    }

    private bool CanUseChoiceOption(StoryEventDef item, string? timing, bool repeatResource = false) =>
        (item.MaxUses is not { } limit || state.ChoiceUses.GetValueOrDefault(item.Id) < limit)
        && (repeatResource || CanRun(item, item.MaxUses.HasValue ? "eachMatch" : "once", timing));

    private void RestoreChoiceSignals(ChoiceContinuation continuation)
    {
        opened.UnionWith(continuation.Opened);
        foreach (var (id, count) in continuation.FirstOpenCounts)
            firstOpenCounts.TryAdd(id, count);
        foreach (var (id, seat) in continuation.Flipped)
            flipped.TryAdd(id, seat);
        previousFigures ??= continuation.PreviousFigures;
        interacted = continuation.Interacted;
        TokenInteractionId = continuation.TokenInteractionId;
        tokenSteps.Clear();
        if (continuation.TokenSteps is { } steps)
            tokenSteps.AddRange(steps);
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

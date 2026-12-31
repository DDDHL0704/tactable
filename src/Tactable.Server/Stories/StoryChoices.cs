using System.Text.Json;
using Tactable.Geometry;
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

    internal static bool PublicChoice(RoomState room, PendingChoice choice, string? viewer)
    {
        // 任务来源公开不代表引出选择的事件也已公开。旧待选缺少父事件时不提示。
        if (choice.Data is not { ValueKind: JsonValueKind.Object } data
            || !data.TryGetProperty("parentId", out var parent) || parent.GetString() is not { } id
            || room.Board.Story?.Events.LastOrDefault(item => item.Id == id) is not { } entry)
            return false;
        var script = room.Package.Scenarios.Single(item => item.Id == room.ScenarioId).Script;
        return script?.Events.SingleOrDefault(item => item.Id == id) is { } definition
            && StoryVisibility.CanSeeEvent(definition, entry.Actions, "p1")
            && StoryVisibility.CanSeeEvent(definition, entry.Actions, "p2")
            && (viewer is not null || StoryVisibility.CanSeeEvent(definition, entry.Actions, null));
    }

    private bool IsChoiceOption(string id) => script.Events.Any(item => item.Choice?.Options.Contains(id) == true);

    private ChoiceOptionView StoryOption(StoryEventDef item, StoryChoiceDef choice, int surcharge)
    {
        var option = new ChoiceOptionView(item.Id, ChoiceLabel(item, choice, surcharge));
        if (!StoryVisibility.Allows(item.Audience, choice.Seat) || item.Actions is not { Length: > 0 } actions
            || actions.Any(action => !StoryVisibility.Allows(action.Audience, choice.Seat)))
            return option;

        // 收支不另指地图位置。关门、上锁可能分两步，只有指向同一扇门才标。
        var targets = actions.Where(a => a.Type is not ("tracker.adjust" or "tracker.set" or "event.skip")).ToArray();
        if (targets.Length == 0)
            return option;
        if (targets.Select(ChoiceDoor).FirstOrDefault(id => id is not null) is { } doorId
            && DoorObjects.Find(board, DoorObjects.Groups(room, board), doorId) is { } door)
        {
            var cells = DoorObjects.Cells(board, door);
            if (cells.Length > 0 && targets.All(a => ChoiceDoor(a) == doorId))
                return option with { Cell = cells[0], Target = new("door", door.Id) };
            // 门边放标记并修改同一扇门时，指向标记落格，不任取门的一侧。
            if (targets.Length == 2 && targets.FirstOrDefault(a => a.Type == "token.place") is { } placement
                && ChoiceOrigin(placement, choice.Seat) is { } cell && cells.Contains(cell))
                return option with { Cell = cell };
        }
        // 几组共用一个部署起点时也能定位，实际落点仍由玩家选。
        if (ChoiceOrigin(targets[0], choice.Seat) is { } origin
            && targets.Skip(1).All(a => ChoiceOrigin(a, choice.Seat) == origin)
            && PackageValidation.IsPlayableCell(board.Map, origin.X, origin.Y))
            return option with { Cell = origin };
        if (targets is not [var action])
            return option;

        var reference = action.Type switch
        {
            "token.flip" or "token.remove" or "token.reveal" or "token.move" => action.Ref,
            "object.set" when action.Target?.Kind == "token" => action.Target.Ref,
            "token.place" when action.Placement?.Seat == choice.Seat && action.Placement.Origin?.Kind == "token"
                => action.Placement.Origin.Ref,
            _ => null
        };
        if (reference is not null && ObjectToken(reference) is { } token
            && StoryVisibility.CanSeeToken(state, token.Id, choice.Seat)
            && !board.Interaction.Carriers.ContainsKey(token.Id))
            return option with { Cell = new(token.X, token.Y), TokenId = token.Id };

        if (ChoiceFigure(action) is { } figure && StoryVisibility.CanSeeFigure(board, figure.Id, choice.Seat))
            return option with { Cell = new(figure.X!.Value, figure.Y!.Value) };

        return option;
    }

    private Cell? ChoiceOrigin(StoryAction action, string seat)
    {
        if (action is { Type: "token.place", X: { } x, Y: { } y, FaceUp: not false })
            return new(x, y);
        if ((action.Type is "region.setActive" or "deploy.openWindow") && seat == "p1"
            && Regions.FirstOrDefault(r => r.Id == action.RegionId)?.Cells is [[var col, var row]])
            return new(col, row);
        if (action.Type is not ("deploy" or "deploy.reserved") || action.Placement?.Seat != seat)
            return null;
        var origin = action.Placement.Origin;
        if (origin is { Kind: "cell", Cell: [var cx, var cy] })
            return new(cx, cy);
        if (origin is { Kind: "deploymentRegions", RegionIds: [var id] }
            && Regions.FirstOrDefault(r => r.Id == id && r.Deployment?.Seat == seat)?.Cells is [[var dx, var dy], ..])
            return new(dx, dy);
        return null;
    }

    private static string? ChoiceDoor(StoryAction action) => action.Type switch
    {
        "door.set" => action.DoorId,
        "object.set" when action.Target?.Kind == "door" => action.Target.DoorId,
        _ => null
    };

    private FigureView? ChoiceFigure(StoryAction action)
    {
        if (action.Type == "token.carry")
            return CarryRecipient(action);
        if (action.Type == "moveAction.reducePoints" && moveGrant is { } grant
            && board.Activation?.Id == grant.ActivationId)
            return board.Figures.Find(f => f.Id == grant.FigureId && IsDeployed(f));
        if (action.Type is not ("figure.adjust" or "group.setOwner"))
            return null;
        if (action.ByActor)
            return board.Figures.Find(f => f.Id == (tokenCheck?.FigureId ?? interactingFigureId) && IsDeployed(f));
        if (action.GroupRef is not { } reference || !state.Groups.TryGetValue(reference, out var groupId))
            return null;
        if (action.Index is not null)
            return CarryRecipient(action);
        return board.Figures.Where(f => f.GroupId == groupId && IsDeployed(f)).Take(2).ToArray()
            is [var only] ? only : null;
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
            options.Add(new(SkipChoiceOption, choice.RepeatResourceId is not null || choice.ExtraThreatCost is not null
                ? "不再选其他项" : "跳过"));

        // 同一时点的其余剧情还会用到开门、互动和进区域等本批次信号。
        var continuation = SaveChoiceSignals(timing, parent.Id, extra);
        var prompt = ContentName.Display(parent.Name, parent.NameZh);
        if (extra)
            prompt = $"{prompt}，再选一项";
        batch!.Ask(choice.Seat, ChoiceKind, prompt, options.ToArray(), ChoiceKind,
            JsonSerializer.SerializeToElement(continuation, Database.Json), source: ChoiceSource.Mission(room),
            hideOptionCount: choice.RepeatResourceId is { } resource && board.Trackers.Any(tracker =>
                tracker.Id == resource && !StoryVisibility.CanSeeTracker(room, tracker, null)));
    }

    public void ResumeStoryChoice(string option, JsonElement data)
    {
        var continuation = data.Deserialize<ChoiceContinuation>(Database.Json)!;
        RestoreChoiceSignals(continuation);
        if (option != SkipChoiceOption)
            RunStoryChoiceOption(option, continuation);
        else if (script.Events.SingleOrDefault(item => item.Id == continuation.ParentId)?.Choice?.Seat == "p2")
            logs.Add(new("event", "已跳过本次选择", StoryVisibility.Only("p2")));
        if (batch!.IsPaused)
            return;
        if (state.OpeningRulesPending && script.Setup?.BeforeHeroPlacementEventId is { } opening
            && continuation.ParentId == opening)
        {
            BeginOpeningSetup(batch);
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
        // 作答不代表可以读后续剧情。只回执给答题席，不抄主持人提示、事件名或选项内容。
        if (choice?.Seat == "p2" && !StoryVisibility.Allows(item.Audience, "p2"))
            logs.Add(new("event", "你的选择已记录", StoryVisibility.Only("p2")));
        var threatCost = ChoiceCost(item, surcharge);
        if (threatCost > 0)
            RecordLog(SetTracker(ModePreset.Threat, -threatCost, true) with { Audience = null });
        if (item.ResourceCost is { } resourceCost)
        {
            var tracker = board.Trackers.Single(tracker => tracker.Id == choice!.RepeatResourceId);
            var updated = ModePreset.SetTracker(room, board, board.Trackers.IndexOf(tracker), tracker.Value - resourceCost);
            RecordLog(new("tracker.adjust", $"剧情支付 {resourceCost} 点{updated.Name}，剩余 {updated.Value}。",
                StoryVisibility.PaymentAudience(room, tracker),
                Changes: LogChange.TrackerBalance(room, tracker, updated, "剧情支付") is { } payment ? [payment] : null));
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
            ? $"花{cost}点{choice.RepeatResourceId}，{label}"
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

using System.Globalization;
using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed record EffectStep(EffectOp Operation, string? DefaultTarget, TargetSpec? TargetOverride = null,
    int AbilityDepth = 0, int? AttacksLeft = null, string? Seat = null, EffectSeatLoop? SeatLoop = null,
    string? AbilityId = null, EffectCompletion? FinishAbility = null, int? DamageStep = null,
    int? DamageHookStart = null, bool CanStopTransfer = false);
internal sealed record EffectContinuation(ActiveEffect Source, RuleTrigger Trigger, EffectWindow Window)
{
    public List<EffectStep> Steps { get; init; } = [];
    public Dictionary<string, JsonElement> Values { get; init; } = [];
    public Dictionary<string, string> Selections { get; init; } = [];
    public Dictionary<string, HashSet<string>> UsedChoiceOptions { get; init; } = [];
    public string? Awaiting { get; set; }
    // 随待选一起存。只标识一次亮牌，绝不把手牌实例编号发给对席。
    public string? PendingRevealId { get; set; }
    public string? AgendaRevealId { get; set; }
    public string? SkipOption { get; set; }
    public List<string> Details { get; init; } = [];
    public string? LoopActor { get; set; }
    public bool UseActualThreat { get; set; }
    public bool LoggedPublicAttackModifier { get; set; }
    public bool LoggedAttachment { get; set; }
    public int? ResultOrder { get; set; }
    public bool LoggedUnitRecovery { get; set; }
    public bool HasAutomaticTarget { get; set; }
    public int StepsRun { get; set; }
    public bool Changed { get; set; }
    public bool CostPaid { get; set; }
    public string? ActionPayerId { get; set; }
    public bool UseRecorded { get; set; }
    public List<LiftedToken> LiftedTokens { get; init; } = [];
}
internal sealed record LiftedToken(string DefId, string Label, Cell From, string? Id = null);

internal static partial class EffectRuntime
{
    internal const string ChoiceHandlerId = "content.effect.resume";
    internal const string AttackContinuationId = "content.effect.resumeAfterAttack";
    internal const string RerollContinuationId = "content.effect.resumeAfterReroll";
    internal const string MovementContinuationId = "content.effect.resumeAfterMovement";
    internal const string AbilityContinuationId = "content.effect.resumeAfterAbility";
    internal const string DamageContinuationId = "content.effect.resumeAfterDamage";
    internal const string Skip = "@skip";
    private static readonly string[] AttackResultFields = ["hit", "netDamage", "damageSuffered", "defeated", "target", "targetCell", "weaponCardId", "chosenDice"];

    internal static Dictionary<string, JsonElement> Fields(params (string Key, object? Value)[] values) =>
        values.ToDictionary(item => item.Key, item => JsonSerializer.SerializeToElement(item.Value, Database.Json));

    internal static JsonElement Field(JsonElement? value, string key) =>
        value is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty(key, out var field) ? field : default;

    internal static string? Text(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    internal static EffectWindow ReadWindow(RuleBatchContext rules, RuleTrigger trigger)
    {
        var data = trigger.Data;
        var raw = data?.Deserialize<EffectWindow>(Database.Json) ?? new();
        var figure = raw.FigureId ?? Text(Field(data, "attackerFigureId"));
        var attackId = raw.AttackId ?? Text(Field(data, "rollId"));
        var values = raw.Values is null ? new Dictionary<string, JsonElement>() : new(raw.Values);
        values["window.timing"] = JsonSerializer.SerializeToElement(trigger.Timing);
        if (trigger.Timing == RuleTiming.ResourceBeforeIncrease)
            ResourceIncrease.ReadWindow(rules, trigger, values);
        if (figure is not null && trigger.Timing is RuleTiming.ActivationStart or RuleTiming.ActivationEnd)
            values.TryAdd("activation.figure", JsonSerializer.SerializeToElement(figure));
        if (trigger.Timing == RuleTiming.DiceRoll)
        {
            var roll = rules.Board.Rolls.Find(item => item.Id == attackId);
            values.TryAdd("roll.figure", JsonSerializer.SerializeToElement(figure));
            values.TryAdd("roll.audience", JsonSerializer.SerializeToElement(roll?.TargetAudience));
            raw = raw with { RollSeed = raw.RollSeed ?? Text(Field(data, "seed")) };
        }
        if (trigger.Timing == RuleTiming.ActivationEnd && Field(data, "hasAttacked") is
            { ValueKind: JsonValueKind.True or JsonValueKind.False } hasAttacked)
            values["activation.hasAttacked"] = hasAttacked;
        if (figure is not null && trigger.Timing is RuleTiming.InteractBefore or RuleTiming.InteractAfter)
            values.TryAdd("interact.figure", JsonSerializer.SerializeToElement(figure));
        if (trigger.Timing is RuleTiming.TestBeforeRoll or RuleTiming.TestRoll or RuleTiming.TestResolve)
        {
            var roll = rules.Board.Rolls.Find(item => item.Id == attackId);
            if (roll?.Label is { } attribute)
                values.TryAdd("test.attribute", JsonSerializer.SerializeToElement(attribute));
            if (figure is not null)
                values.TryAdd("test.figure", JsonSerializer.SerializeToElement(figure));
            if (EffectExecution.IsEffectTest(trigger))
            {
                values.TryAdd("test.audience", JsonSerializer.SerializeToElement(roll?.TargetAudience));
                if (Field(data, "guard").ValueKind == JsonValueKind.Object)
                {
                    values.TryAdd("test.kind", JsonSerializer.SerializeToElement("effect"));
                    values.TryAdd("test.source", JsonSerializer.SerializeToElement(BoardActions.GuardObject));
                }
                else if (Text(Field(Field(Field(Field(data, "effect"), "source"), "definition"), "id")) is { } effectId)
                {
                    values.TryAdd("test.kind", JsonSerializer.SerializeToElement("effect"));
                    values.TryAdd("test.source", JsonSerializer.SerializeToElement(effectId));
                }
            }
            else if (Text(Field(Field(Field(data, "candidate"), "rule"), "id")) is { } interactionId)
            {
                values.TryAdd("test.kind", JsonSerializer.SerializeToElement("interaction"));
                values.TryAdd("test.source", JsonSerializer.SerializeToElement(interactionId));
            }
            raw = raw with { TestSeed = raw.TestSeed ?? Text(Field(data, "seed")) };
        }
        if (trigger.Timing is RuleTiming.ActivationTurn or RuleTiming.ActivationBeforeStart or RuleTiming.ActivationStart or RuleTiming.ActivationEnd or RuleTiming.ActivationGroupEnd
            && Text(Field(data, "groupId")) is { } groupId)
        {
            var story = rules.Board.Story;
            var activationGroup = rules.Board.Groups.Find(group => group.Id == groupId);
            values["activation.groupId"] = JsonSerializer.SerializeToElement(groupId);
            values["activation.seat"] = JsonSerializer.SerializeToElement(raw.Seat);
            if (trigger.Timing == RuleTiming.ActivationStart)
            {
                values["activation.firstFigure"] = JsonSerializer.SerializeToElement(
                    Field(data, "firstFigure").ValueKind == JsonValueKind.True);
                // 第二次激活同一组也算新的一次，不能只比较组编号。
                values["activation.firstGroup"] = JsonSerializer.SerializeToElement(
                    rules.Board.Effects.Activations.Count(item => item.Round == rules.Board.Round
                        && item.Seat == raw.Seat && item.StartsGroup) == 1);
            }
            values["activation.hero"] = JsonSerializer.SerializeToElement(
                story?.HeroGroups.Contains(groupId) == true || activationGroup?.HeroId is not null);
            if (story?.Groups.FirstOrDefault(pair => pair.Value == groupId).Key is { } groupRef)
                values["activation.groupRef"] = JsonSerializer.SerializeToElement(groupRef);
        }
        if (attackId is not null && (trigger.Timing.StartsWith("attack.", StringComparison.Ordinal)
            || trigger.Timing == RuleTiming.DefenseResolve))
        {
            if (figure is not null)
                values.TryAdd("attack.attacker", JsonSerializer.SerializeToElement(figure, Database.Json));
            if (figure is not null && rules.Board.Figures.Find(item => item.Id == figure) is { } attacker)
                values.TryAdd("attack.attacker.owner", JsonSerializer.SerializeToElement(attacker.Owner));
            values.TryAdd("attack.seat", JsonSerializer.SerializeToElement(raw.Seat ?? trigger.Seat ?? rules.Seat));
            values.TryAdd("attack.attacker.seat", values["attack.seat"]);
            var roll = rules.Board.Rolls.FindLast(item => item.Id == attackId);
            if (rules.Board.Attack is { Position: { } position } current && current.Id == attackId)
                values["attack.distance"] = JsonSerializer.SerializeToElement(position.Distance);
            else if (roll?.Measure?.Distance is { } distance)
                values.TryAdd("attack.distance", JsonSerializer.SerializeToElement(distance));
            if (roll is { Tally.Hit: { } hit } && (roll.Applied || trigger.Timing == RuleTiming.AttackDamage))
            {
                values.TryAdd("attack.hit", JsonSerializer.SerializeToElement(hit));
                values.TryAdd("attack.netDamage", JsonSerializer.SerializeToElement(roll.Tally.NetDamage));
                values.TryAdd("attack.damage", JsonSerializer.SerializeToElement(roll.Tally.Damage));
                values.TryAdd("attack.surge", JsonSerializer.SerializeToElement(roll.Tally.Surge));
                values.TryAdd("attack.accuracy", JsonSerializer.SerializeToElement(roll.Tally.Accuracy));
                values.TryAdd("attack.block", JsonSerializer.SerializeToElement(roll.Tally.Block));
                values.TryAdd("attack.evade", JsonSerializer.SerializeToElement(roll.Tally.Evade));
                values.TryAdd("attack.dodge", JsonSerializer.SerializeToElement(roll.Tally.Dodge));
                values.TryAdd("attack.netSurge", JsonSerializer.SerializeToElement(roll.Tally.NetSurge));
            }
            var target = Field(data, "target");
            var targetId = Text(Field(target, "id")) ?? Text(Field(target, "figureId")) ?? Text(Field(target, "tokenId")) ?? Text(Field(target, "doorId"));
            targetId ??= roll?.Target?.Id ?? Text(values.GetValueOrDefault("attack.target"));
            if (targetId is not null)
                values.TryAdd("attack.target", JsonSerializer.SerializeToElement(targetId, Database.Json));
            var targetKind = Text(Field(target, "kind")) ?? roll?.Target?.Kind
                ?? (rules.Board.Attack is { } attack && attack.Id == attackId ? attack.Position?.Target.Kind : null);
            targetKind ??= Text(values.GetValueOrDefault("attack.targetKind"));
            if (targetKind is not null)
                values.TryAdd("attack.targetKind", JsonSerializer.SerializeToElement(targetKind));
            if (targetKind == "figure" && targetId is not null
                && rules.Board.Figures.Find(item => item.Id == targetId) is { } defenderFigure)
            {
                values.TryAdd("attack.target.owner", JsonSerializer.SerializeToElement(defenderFigure.Owner));
                values.TryAdd("attack.target.unitDefId", JsonSerializer.SerializeToElement(defenderFigure.UnitDefId));
            }
            if (trigger.Timing is RuleTiming.AttackAfter or RuleTiming.AttackSurgeAfter && targetKind == "figure"
                && Text(values.GetValueOrDefault("attack.target")) is { } defender)
                values.TryAdd("attack.defeated", JsonSerializer.SerializeToElement(
                    !rules.Board.Figures.Any(item => item.Id == defender && InPlay(item))));
        }
        // 目标预检也提供攻击者编号，此时尚未创建攻击实例。
        if (Text(values.GetValueOrDefault("attack.attacker")) is { } attackerId
            && rules.Board.Figures.Find(item => item.Id == attackerId) is { } attackingFigure
            && rules.Room.Package.Units.FirstOrDefault(unit => unit.Id == attackingFigure.UnitDefId)?.Faction is { } faction)
            values.TryAdd("attack.attacker.faction", JsonSerializer.SerializeToElement(faction));
        if (figure is not null && (RuleTiming.IsDefeatReplacement(trigger.Timing) || trigger.Timing == RuleTiming.FigureDefeated))
            values.TryAdd("defeat.figure", JsonSerializer.SerializeToElement(figure, Database.Json));
        if (trigger.Timing == RuleTiming.FigureDefeated && data?.Deserialize<FigureDefeatEvent>(Database.Json) is { } defeat)
        {
            var audience = StoryVisibility.Intersect(defeat.Audience, FigureDamage.Audience(rules.Board, defeat.FigureId));
            values.TryAdd("defeat.audience", JsonSerializer.SerializeToElement(audience, Database.Json));
            values.TryAdd("defeat.figure.owner", JsonSerializer.SerializeToElement(defeat.Seat));
            if (defeat.SourceFigureId is { } sourceFigureId)
            {
                values.TryAdd("defeat.source", JsonSerializer.SerializeToElement(sourceFigureId));
                if (rules.Board.Figures.Find(item => item.Id == sourceFigureId) is { } sourceFigure)
                    values.TryAdd("defeat.source.owner", JsonSerializer.SerializeToElement(sourceFigure.Owner));
            }
            values.TryAdd("defeat.groupId", JsonSerializer.SerializeToElement(defeat.GroupId));
            values.TryAdd("defeat.lastInGroup", JsonSerializer.SerializeToElement(defeat.LastInGroup));
            // 剧本指定的是部署组实例。同一种单位也可能另行部署。
            var storyGroupRef = rules.Board.Story?.Groups.FirstOrDefault(group => group.Value == defeat.GroupId).Key;
            if (storyGroupRef is not null)
                values.TryAdd("defeat.groupRef", JsonSerializer.SerializeToElement(storyGroupRef));

            values.TryAdd("defeat.hasAttack", JsonSerializer.SerializeToElement(defeat.Attack is not null));
            values.TryAdd("defeat.kind", JsonSerializer.SerializeToElement(defeat.Kind switch
            {
                FigureDefeatKind.Wounded => "wounded",
                FigureDefeatKind.Withdrawn => "withdrawn",
                _ => "defeated"
            }));
            if (defeat.ActivationTokens is { } tokens)
                values.TryAdd("defeat.activationTokens", JsonSerializer.SerializeToElement(tokens));
            foreach (var carried in (defeat.Carried ?? []).GroupBy(id => id))
                values.TryAdd($"defeat.carried.{carried.Key}", JsonSerializer.SerializeToElement(carried.Count()));
            if (defeat.Observers is { } observers)
                values.TryAdd("defeat.observers", JsonSerializer.SerializeToElement(observers));
            if (defeat.Cells is { Length: > 0 } cells)
                values.TryAdd("defeat.origin", JsonSerializer.SerializeToElement(CellRefs(cells)));
        }
        // 攻击、休息、击败这些窗口也要能判断“在你的激活期间”。插入行动不改变正在激活的棋子。
        if (rules.Board.Activation?.FigureId is { } activeFigureId)
            values.TryAdd("activation.figure", JsonSerializer.SerializeToElement(activeFigureId));
        return raw with { Seat = raw.Seat ?? trigger.Seat ?? rules.Seat, FigureId = figure, AttackId = attackId, Values = values };
    }

    // 仅把开头的单项可选确认并入排序。选目标、选费用等仍由原处理器询问。
    internal static bool HasOptionalStart(EffectContinuation state) =>
        state.Source.Definition.Cost is null && state.Steps is [{ Operation.Type: "choose" } first, ..]
        && first.Operation.Arguments is { } args && !args.ContainsKey("chooseSeat")
        && args.GetValueOrDefault("required").ValueKind == JsonValueKind.False
        && args.GetValueOrDefault("source") is { ValueKind: JsonValueKind.Array } options
        && options.GetArrayLength() == 1 && options[0].ValueKind == JsonValueKind.String;

    internal static void Run(RuleBatchContext rules, QueuedRuleHook hook, bool onlyRecordDefeat = false)
    {
        var state = Prepare(rules, hook, onlyRecordDefeat);
        if (state is null)
            return;
        // 只在条件命中后记录。仅扫描到响应牌不能影响换人资格。
        rules.ActivationInterrupted = true;
        var source = state.Source;
        var effect = source.Definition;
        if (effect.Fallback == "manual")
        {
            var text = $"需手动处理：{effect.TextZh ?? effect.Text ?? source.Label}";
            var notices = rules.Board.Effects.Notices;
            notices.Add(new(source.Seat, RoomState.NewId(), text));
            if (notices.Count(notice => notice.Seat == source.Seat) > 32)
                notices.RemoveAt(notices.FindIndex(notice => notice.Seat == source.Seat));
            rules.Log("effect.manual", text, source.Hidden ? StoryVisibility.Only(source.Seat) : source.Seat);
            return;
        }

        if (hook.Chosen)
        {
            if (state.Awaiting == "$response")
                state.Awaiting = null;
            else if (HasOptionalStart(state))
                state.Selections["choose"] = state.Steps[0].Operation.Arguments!["source"][0].GetString()!;
        }
        if (state.Awaiting == "$response")
        {
            var execution = new EffectExecution(rules, state);
            var option = BoardActions.WithAttackHint(rules, state, new("activate", "发动"));
            rules.Ask(source.Seat, "effect", execution.BlastPrompt(source.PromptLabel, option),
                [option, new(Skip, "跳过")], ChoiceHandlerId,
                JsonSerializer.SerializeToElement(state, Database.Json), rollId: state.Window.AttackId,
                source: execution.ChoiceSourceFor(source.Seat), combined: execution.GiftChoice());
            return;
        }
        new EffectExecution(rules, state).Continue();
    }

    // 排序只预检来源、条件和费用，实际执行仍重新检查，前一个效果可能让余项失效。
    internal static EffectContinuation? Prepare(RuleBatchContext rules, QueuedRuleHook hook, bool onlyRecordDefeat = false,
        ActiveEffect? source = null)
    {
        if (hook.Trigger.Timing == RuleTiming.ActivationTurn && rules.Board.PendingGroupActivation?.ChoosingTurn != true)
            return null;
        if (hook.Trigger.Timing == RuleTiming.AttackReplaceTarget && rules.Board.Attack?.TargetReplaced == true)
            return null;
        // 入队后可能先执行弃牌或移除棋子的效果。
        var attackWindow = hook.Trigger.Timing.StartsWith("attack.", StringComparison.Ordinal)
            || hook.Trigger.Timing == RuleTiming.DefenseResolve;
        var testWindow = hook.Trigger.Timing is RuleTiming.TestBeforeRoll or RuleTiming.TestRoll or RuleTiming.TestResolve;
        var activationStart = hook.Trigger.Timing == RuleTiming.ActivationStart;
        var otherResponse = hook.Trigger.Timing == RuleTiming.DiceRoll || RuleTiming.IsInteractionResponse(hook.Trigger.Timing)
            || RuleTiming.IsResourceResponse(hook.Trigger.Timing) || hook.Trigger.Timing == RuleTiming.ConditionApplied;
        source ??= Discover(rules, hook.Trigger, offerActivated: attackWindow || testWindow || otherResponse,
                offerActivationChoices: activationStart)
            .FirstOrDefault(item => item.Id == hook.EffectId
                && (!onlyRecordDefeat || item.Definition.RecordDefeatAtMissionEnd));
        if (source is null)
            return null;
        var window = ReadWindow(rules, hook.Trigger);
        var trigger = hook.Trigger;
        var activationChoice = activationStart && source.Definition.Mode == "activated";
        var responseWindow = attackWindow || testWindow || otherResponse || activationChoice;
        if (source.Definition.Mode == "activated" && responseWindow
            && source.Definition.Cost?.Type != "surge"
            && !OffersOnDeclaration(source.Definition, hook.Trigger.Timing))
        {
            window = window with { EffectId = source.Id };
            trigger = trigger with { Data = JsonSerializer.SerializeToElement(window, Database.Json) };
        }
        var state = new EffectContinuation(source, trigger, window);
        var execution = new EffectExecution(rules, state);
        var effect = source.Definition;
        var audience = EventAudience(state.Window);
        if (audience is "p1" or "p2" && audience != source.Seat
            || !StoryVisibility.Allows(audience, source.Seat)
            || RuleTiming.IsDefeatReplacement(hook.Trigger.Timing)
                && (effect.Mode == "replacement" || effect.Source.CommandResponse is not null)
                && rules.EffectOutputs.Any(output => output.TriggerKey == hook.Trigger.Key && output.Type == "replaceDefeat"))
            return null;
        if (!execution.Matches(effect.Conditions) || LimitReached(rules.Board, source, trigger)
            || effect.Limits is { OncePerAttackChain: true } && window.AttackId is { } attackId
                && rules.UsedInAttackChain(attackId, source.Id))
            return null;
        if (effect.Fallback == "manual")
            return state;

        state.Steps.AddRange((effect.Choices ?? []).Select(choice => new EffectStep(new("choose")
        {
            Arguments = Fields(("choiceId", choice.Id), ("source", choice.OptionIds), ("required", true), ("prompt", choice.Prompt))
        }, null)));
        state.Steps.AddRange(effect.Operations.Select(operation => new EffectStep(operation,
            RuleTiming.IsDefeatReplacement(hook.Trigger.Timing) ? Text(state.Window.Values!.GetValueOrDefault("defeat.figure")) : null)));
        if (effect.Mode == "activated" && responseWindow && effect.Cost?.Type != "surge"
            && !OffersOnDeclaration(effect, hook.Trigger.Timing))
        {
            var hasAttackTargetOption = hook.Trigger.Timing != RuleTiming.AttackTargeting
                || effect.Operations[0].Type switch
                {
                    "modifyAttackSight" => BoardActions.AttackSightOptions(rules, window.AttackId,
                        AttackSightChange.Read(effect.Operations[0])).Length > 0,
                    "modifyAttack" => BoardActions.AttackModifierOptions(rules, window.AttackId,
                        effect.Operations[0]).Length > 0,
                    _ => false
                };
            if (execution.OnlyChangesLockedAttackResults() || !execution.CanPayPreviewCosts()
                || !execution.HasRequiredAttackCandidate() || !execution.HasRequiredMovementCandidate() || !execution.HasRequiredInteractionCandidate()
                || !execution.HasRequiredPowerRecipient() || !execution.HasOpeningCardCandidate() || !execution.HasSharedAttackMarkCapacity()
                || state.Steps[0].Operation.Type == "allowPowerMarker" && !execution.HasPowerMarkerDonors()
                || state.Steps[0].Operation.Type == "replaceAppliedCondition" && execution.ConditionReplacement() is null
                || !execution.HasAbilityToSuppress()
                || !hasAttackTargetOption)
                return null;
            // 可选费用本身就是一次带价格的发动确认。
            if (effect.Cost?.Optional != true)
            {
                state.Awaiting = "$response";
                if (execution.GiftOptions() is { Length: 0 })
                    return null;
            }
        }
        return state;
    }

    internal static string? EventAudience(EffectWindow window) => window.Values is not { } values ? null :
        Text(values.GetValueOrDefault("effect.audience"))
        ?? Text(values.GetValueOrDefault("defeat.audience"))
        ?? Text(values.GetValueOrDefault("test.audience"))
        ?? Text(values.GetValueOrDefault("roll.audience"))
        ?? Text(values.GetValueOrDefault("interact.audience"))
        ?? Text(values.GetValueOrDefault("strain.audience"))
        ?? Text(values.GetValueOrDefault("damage.audience"))
        ?? Text(values.GetValueOrDefault("marker.audience"))
        ?? Text(values.GetValueOrDefault("mission.eventAudience"));

    internal static void Resume(RuleBatchContext rules, string option, JsonElement? data)
    {
        var state = data?.Deserialize<EffectContinuation>(Database.Json) ?? throw new OperationError("找不到待续跑的内容效果");
        if (state.Awaiting == "$response")
        {
            state.Awaiting = null;
            if (option == Skip)
                return;
            new EffectExecution(rules, state).Continue();
            return;
        }
        state.Selections[state.Awaiting!] = option;
        state.Awaiting = null;
        new EffectExecution(rules, state).Continue();
    }

    internal static void CaptureNestedAttackResult(RuleBatchContext rules, AttackState attack, EffectWindow window, string? audience)
    {
        if (!rules.HasInterruptedAttack)
            return;
        var values = ReadWindow(rules, new(RuleTiming.AttackAfter, attack.Id,
            JsonSerializer.SerializeToElement(window, Database.Json))).Values!;
        var result = AttackResultFields.Where(field => values.ContainsKey($"attack.{field}"))
            .ToDictionary(field => field, field => values[$"attack.{field}"]);
        result["chosenDice"] = JsonSerializer.SerializeToElement(attack.ChosenDice);
        rules.RecordInterruptedAttackResult(result, audience);
    }

    internal static void StoreNestedAttackResult(EffectContinuation state, string? storeAs,
        Dictionary<string, JsonElement>? result = null)
    {
        if (storeAs is null)
            return;
        state.Values[$"{storeAs}.performed"] = JsonSerializer.SerializeToElement(
            result?.GetValueOrDefault("target").ValueKind == JsonValueKind.String);
        foreach (var field in AttackResultFields)
        {
            state.Values[$"{storeAs}.{field}"] = result?.GetValueOrDefault(field) is { ValueKind: not JsonValueKind.Undefined } value
                ? value : field switch
                {
                    "target" or "targetCell" or "weaponCardId" => JsonSerializer.SerializeToElement<string?>(null),
                    "hit" or "defeated" => JsonSerializer.SerializeToElement(false),
                    "chosenDice" => JsonSerializer.SerializeToElement(Array.Empty<string>()),
                    _ => JsonSerializer.SerializeToElement(0)
                };
        }
    }

    internal static void ResumeAfterAttack(RuleBatchContext rules, RuleTrigger trigger)
    {
        var continuation = trigger.Data!.Value.Deserialize<NestedAttackContinuation>(Database.Json)!;
        var state = continuation.Effect.Deserialize<EffectContinuation>(Database.Json)!;
        StoreNestedAttackResult(state, continuation.StoreAs,
            StoryVisibility.Allows(continuation.ResultAudience, state.Source.Seat) ? continuation.Result : null);
        new EffectExecution(rules, state).Continue();
    }

    internal static void ResumeAfterHooks(RuleBatchContext rules, RuleTrigger trigger)
    {
        var state = trigger.Data!.Value.Deserialize<EffectContinuation>(Database.Json)!;
        new EffectExecution(rules, state).Continue();
    }

    internal static IEnumerable<(ActiveEffect Source, Func<int, int?> ExtraCost)> AttackSurgeOptions(
        RuleBatchContext rules, RuleTrigger trigger)
    {
        var window = ReadWindow(rules, trigger);
        foreach (var source in Discover(rules, trigger, offerActivated: true))
        {
            if (source.Definition.Cost is not { Type: "surge", Amount: > 0 }
                || source.Definition.Fallback == "manual"
                || source.Seat != window.Seat || source.FigureId is not null && source.FigureId != window.FigureId
                || LimitReached(rules.Board, source))
                continue;

            var execution = new EffectExecution(rules, new(source, trigger, window));
            if (execution.Matches(source.Definition.Conditions) && !execution.OnlyChangesLockedAttackResults()
                && execution.HasRequiredCardChoiceCandidates())
                yield return (source, execution.RequiredSurgeExtra);
        }
    }

    internal static int? ActivationTokens(BoardState board, ActiveEffect source) =>
        board.Figures.Find(figure => figure.Id == source.FigureId) is { } figure
            ? board.Groups.Find(group => group.Id == figure.GroupId)?.ActivationTokens : null;

    internal static GroupView? ActivationGroup(BoardState board, string? figureId) =>
        board.Figures.Find(figure => figure.Id == figureId) is { } figure
            ? board.Groups.Find(group => group.Id == figure.GroupId) : null;

    // 规则参考手册第 2、3 页。只限制牌面特殊行动。任务本身的互动或检定可以重试。
    internal static bool IsSpecialAction(EffectDef definition) =>
        (definition.SpecialAction || definition.Source.Kind is "unit" or "card" or "condition")
        && definition.Mode == "activated"
        && definition.Timing.Contains(RuleTiming.EffectActivate) && EffectExecution.ActionCost(definition.Cost) > 0;

    internal static EffectLimits? EffectiveLimits(EffectDef definition)
    {
        var limits = definition.Limits;
        // 整组每轮限一次已覆盖单次激活，不额外登记一条个人使用记录。
        if (limits?.PerActivation is null && limits?.PerRoundPerGroup != 1 && IsSpecialAction(definition))
            return (limits ?? new EffectLimits()) with { PerActivation = 1 };
        return limits;
    }

    // 结束响应入队前已清空桌面当前激活。待选续跑也沿用触发时的编号。
    internal static string? UsageActivation(BoardState board, RuleTrigger? trigger) =>
        trigger?.Timing is RuleTiming.ActivationEnd or RuleTiming.ActivationGroupEnd
            ? Text(Field(trigger.Data, "id")) : board.Activation?.Id;

    private static bool LimitReached(BoardState board, ActiveEffect source, RuleTrigger? trigger = null)
    {
        if (EffectiveLimits(source.Definition) is not { } limit)
            return false;
        // 仅放宽当前棋子的特殊行动。轮次、整组及任务限次仍单独检查。
        if (board.ActionState.RepeatSpecialActionAllowed && limit.PerActivation == 1
            && board.Activation is { FigureId: not null } active && active.FigureId == source.FigureId
            && IsSpecialAction(source.Definition))
            limit = limit with { PerActivation = 2 };
        if (limit.PerRoundPerGroup is { } groupLimit)
        {
            var group = ActivationGroup(board, source.FigureId);
            if (group is null || board.Effects.Uses.Count(use => use.GroupId == group.Id
                && use.EffectId == source.Definition.Id && use.Round == board.Round) >= groupLimit)
                return true;
        }
        var uses = board.Effects.Uses.Where(use => use.GroupId is null && use.EffectId == source.Id).ToArray();
        var roundLimit = limit.PerRoundByActivationTokens ? ActivationTokens(board, source) ?? 0 : limit.PerRound;
        return uses.Length >= limit.PerTask || limit.Once == true && uses.Length > 0
            || uses.Count(use => use.Round == board.Round) >= roundLimit
            || UsageActivation(board, trigger) is { } id && uses.Count(use => use.Activation == id) >= limit.PerActivation;
    }
}

internal sealed partial class EffectExecution(RuleBatchContext rules, EffectContinuation state,
    int? surgeDeploymentBudget = null)
{
    private BoardState Board => rules.Board;
    private ActiveEffect Source => state.Source;
    private EffectDef Definition => Source.Definition;
    // 任务效果可以替双方轮流结算。步骤写了座位时，由那一方选择和计分。
    private string Seat => state.Steps.FirstOrDefault()?.Seat ?? Source.Seat;
    private string AttackOrigin => state.Steps.FirstOrDefault()?.AbilityId ?? Definition.Id;
    private EffectStep Step => state.Steps[0];
    private bool attackStarted;
    private bool waitingForHooks;
    private string EffectLabel => DescribeEffect(forPrompt: false);
    // 不沿用日志里无名称时的内部编号。
    private string? BalanceLabel => Source.AbilityName ?? Definition.NameZh
        ?? (Source.Hidden && !Revealed || Source.Label == Definition.Id ? null : Source.Label);
    private string? BalanceAudience => EffectRuntime.EventAudience(state.Window);
    private string? BalanceSourceAudience => Definition.Visibility == "owner" ? StoryVisibility.Only(Seat)
        : StoryVisibility.Intersect(Audience, Source.FigureId is { } id ? FigureDamage.Audience(Board, id) : null);
    // 按发动时的来源判断，不能等牌离场后再从当前牌区推断。
    private DamageCause DamageOrigin
    {
        get
        {
            var audience = BalanceSourceAudience;
            if (Definition.Source.Kind == "card" && !Source.PublicRollValue(Board))
                audience = StoryVisibility.Intersect(audience, StoryVisibility.Only(Seat));
            return Definition.Source.Kind switch
            {
                "condition" => new("condition", Definition.Source.Ref, audience),
                "unit" or "card" => new("ability", Audience: audience),
                "scenario" or "mission" or "storybook" => new(
                    state.Trigger.Timing is RuleTiming.FigureEnterSpace or RuleTiming.FigureLeaveSpace
                        ? "terrain" : "rule", Audience: audience),
                _ => default
            };
        }
    }

    private string PromptEffectLabel => DescribeEffect(forPrompt: true);

    private string DescribeEffect(bool forPrompt)
    {
        var figure = Board.Figures.Find(figure => figure.Id == Source.FigureId);
        // 战役任务自己的效果不算哪一方的，只写效果名。遭遇战双方轮流用任务效果得分，照旧写明是谁。
        var fromMission = rules.Room.Mode == "campaign" && Definition.Source.Kind is "scenario" or "mission" or "storybook";
        // 循环结束后步骤已出队。汇总用实际执行席，多席共同结算只署任务名。
        var seat = state.Steps.Count == 0 && Source.Scope == RuleHookScope.Mission ? state.LoopActor ?? Seat : Seat;
        var actor = figure is not null
            ? GroupDisplay.InSentence(rules.Room, Board, figure, forPrompt ? Seat : Audience)
            : fromMission || seat == "" ? null : rules.Room.Seats.GetValueOrDefault(seat)?.Label;
        var label = Source.AbilityName ?? (Definition.Source.Kind switch
        {
            "condition" => FigureConditionHooks.ConditionName(rules.Room.Package, Definition.Source.Ref),
            "unit" => $"效果 {Definition.Id}",
            _ => Source.Label
        });
        return actor is null || actor == label ? $"「{label}」" : $"「{actor}」的「{label}」";
    }

    internal int? RequiredSurgeExtra(int remainingSurges)
    {
        var cost = Definition.Cost!.Amount;
        if (remainingSurges < cost)
            return null;
        if (!Definition.Operations.Any(op => op.Type is "choose" or "extraAttack" or "sequence" or "if"))
            return 0;

        // 不执行横置、扣费等操作。部署按已付首笔后的余额选组，其他必选对象复用正式待选的过滤。
        var values = new Dictionary<string, JsonElement>(state.Window.Values!)
        {
            ["attack.surgeCost"] = JsonSerializer.SerializeToElement(cost)
        };
        var pending = state with
        {
            Window = state.Window with { Values = values },
            Steps = [.. Definition.Operations.Select(op => new EffectStep(op, null))]
        };
        return MinimumExtra(pending, remainingSurges - cost);
    }

    internal bool HasRequiredCandidate(EffectContinuation start, bool requireAttack = false) =>
        MinimumExtra(start, null, requireAttack) is not null;

    // null 表示没有完整的合法选择。已有的候选过滤负责检查费用、落点及后续必选对象。
    private int? MinimumExtra(EffectContinuation pending, int? budget, bool requireAttack = false)
    {
        var preview = new EffectExecution(rules, pending, surgeDeploymentBudget: budget);
        while (pending.Steps.Count > 0)
        {
            var op = pending.Steps[0].Operation;
            if (op.Type == "sequence")
                preview.Insert(preview.Read<EffectOp[]>("operations")!);
            else if (op.Type == "if")
                preview.Branch();
            else if (op.Type == "extraAttack" && !preview.HasRequiredAttackCandidate(requireAttack))
                return null;
            else if (op.Type == "choose" && preview.Arg("required").ValueKind == JsonValueKind.True
                && preview.Arg("source").ValueKind == JsonValueKind.Object)
            {
                if (preview.ResolveChoiceSeat() is not { } chooser)
                    return null;
                var excluded = preview.ExcludedChoiceOption();
                var target = preview.Read<TargetSpec>("source")!;
                var options = preview.ChooseTargetOptions(target, id => id != excluded, chooser);
                if (options.Length == 0)
                    return null;
                // 部署费已含本项标价。选贵组可能使余单失效，预检只保留不可避免的补费。
                int Extra(ChoiceOptionView option) => option.Deployment is { Cost: { } cost, Prepaid: { } paid }
                    ? cost - paid : 0;
                if (!pending.Steps.Skip(1).Any(s => s.Operation.Type is "choose" or "extraAttack" or "sequence" or "if"))
                    return options.Min(Extra);
                var key = "choice." + preview.ArgText("choiceId");
                int? best = null;
                foreach (var option in options)
                {
                    var extra = Extra(option);
                    var tail = MinimumExtra(pending with
                    {
                        Values = new(pending.Values) { [key] = JsonSerializer.SerializeToElement(option.Id) },
                        Steps = [.. pending.Steps.Skip(1)]
                    }, budget - extra, requireAttack);
                    if (tail is { } rest && (best is null || rest + extra < best))
                        best = rest + extra;
                    if (best == 0)
                        break;
                }
                return best;
            }
            pending.Steps.RemoveAt(0);
        }
        return 0;
    }

    private bool Revealed => state.CostPaid && (Definition.Source.SecretAgenda || Definition.Source.CommandResponse is not null);

    private string? Audience => Stories.StoryVisibility.Intersect(
        EffectRuntime.EventAudience(state.Window),
        Source.Hidden && !Revealed ? StoryVisibility.Only(Seat) : Definition.Visibility switch
        {
            "owner" => Seat,
            "p1" or "p2" => Definition.Visibility,
            _ => null
        });

    // 费用或发动意愿尚未确认时，即使只有一项也不能替玩家决定。
    private bool PublicEffectStarted => state.CostPaid && PublicSource;

    internal bool PublicSource => !Source.Hidden && Audience is null or "all"
        && (Source.FigureId is null || StoryVisibility.CanSeeFigure(Board, Source.FigureId, null));

    private bool AttackResultChangeBlocked(string operation) =>
        Board.Attack is { ResultsLocked: true } attack && attack.Id == state.Window.AttackId
        && operation is "modifyRoll" or "convertRoll" or "pierce" or "reducePierce" or "rerollDie"
            or "chooseDieFace" or "chooseReplacementFace" or "removeDefenseDieResult" or "lockAttackResults"
            or "spendMarkerForRoll";

    internal ChoiceSource ChoiceSource => ChoiceSourceFor(Audience);
    internal ChoiceSource ChoiceSourceFor(string? seat) =>
        new(Rules.ChoiceSource.Of(rules, Source, seat), Audience, Source.FigureId);

    internal bool OnlyChangesLockedAttackResults() =>
        state.Steps.Count > 0 && state.Steps.All(step => AttackResultChangeBlocked(step.Operation.Type));

    // 排序和实际执行共用首步候选检查。预览不扣费，也不公开秘密牌。
    internal bool CanStart() =>
        !OnlyChangesLockedAttackResults() && HasGroupResponseCandidate() && HasRequiredMovementCandidate() && HasRequiredFreeDeploymentCandidate()
        && HasTemporaryDeploymentCandidate() && HasAdjacentReinforcementCandidate()
        && HasDefeatedFigureDeploymentCandidate() && HasSeatCompanionDeploymentCandidate()
        && HasSecretAgendaOpenDeploymentCandidate() && HasRequiredInteractionCandidate()
        && (state.Steps is not [{ Operation.Type: "payOpponentScore" }, ..] || ScorePaymentLimit() > 0)
        && HasRequiredPowerRecipient() && HasOpeningCardCandidate()
        && (!(RequiresAttackCandidate || Definition.Cost is not null || Definition.Source.SecretAgenda)
            || HasRequiredAttackCandidate());

    internal void ResolveCommand()
    {
        // 只有未被取消的牌才能在本次攻击的后续窗口继续结算。
        if (Source.FigureId is not null && Board.Attack is { } attack && state.Window.AttackId == attack.Id)
            Board.Attack = attack with
            {
                Commands = [.. attack.Commands, new(Definition.Source.Ref, Source.CardId!, Seat, Source.FigureId!)]
            };
        state.CostPaid = true;
        Continue();
    }

    internal void Continue()
    {
        if (!state.CostPaid && !CanStart())
            return;
        if (!state.CostPaid && Definition.Source.CommandResponse is not null)
        {
            var options = CommandPlay.ResponseOffer(rules, Source).Choices.ToArray();
            if (Pick("playCommand", options, $"要不要打出指令牌「{Source.Label}」？", optional: true) is not { } selected)
                return;
            if (Source.CommandUsers is not null)
                state = state with { Source = Source with { FigureId = selected } };
            state.Selections.Clear();
            state.SkipOption = null;
            CommandPlay.Respond(rules, state);
            return;
        }
        if (!(Definition.Source.SecretAgenda ? PlaySecretAgenda() : PayCost()))
            return;
        var exchangeStart = Definition.Completion?.TargetRef == "exchange.payment" ? rules.AppendedHookIndex : -1;
        while (state.Steps.Count > 0)
        {
            if (state.StepsRun >= 4096)
                throw new OperationError("效果操作次数超过上限");
            var step = Step;
            if (!Operations.TryGetValue(step.Operation.Type, out var execute))
                throw new OperationError($"效果操作「{step.Operation.Type}」尚未接线");
            if (!AttackResultChangeBlocked(step.Operation.Type))
            {
                // 同一步里的范围伤害同时结算，随后单独击败来源则是下一步。
                if (rules.Room.Mode == "skirmish")
                    rules.RunDamageStep(step.DamageStep, () => execute(this));
                else
                    execute(this);
            }
            if (rules.IsPaused || attackStarted || rollStarted || testStarted || resourceStarted || waitingForHooks)
                return;
            CompleteStep();
            if (step.Operation.Type == "rerollDie" && state.Trigger.Timing == RuleTiming.AttackRoll && state.Steps.Count > 0)
            {
                // 先排好续步，选骰和重掷响应会插在它之前，不能提前看见后续抽牌。
                RecordUse();
                rules.ContinueAfterAppendedHooks(rules.AppendedHookIndex, EffectRuntime.RerollContinuationId,
                    JsonSerializer.SerializeToElement(state, Database.Json));
                BoardActions.ApplyRollWindowRerolls(rules, state.Window.AttackId);
                return;
            }
        }
        // 插入行动先排队，等移动、攻击和待选都结束才结算付费者的行动。
        if (state.ActionPayerId is not null && rules.HasPendingInsertedActions)
        {
            RecordUse();
            rules.DeferAfterInsertedActions(InsertedActionsContinuationId, JsonSerializer.SerializeToElement(state, Database.Json));
            return;
        }
        // 限次用完会清掉后面的步骤，本来要放回的标记就不放了。
        LogLiftedAsRemoved();
        if (!state.Changed)
        {
            // 选择本身要留痕，但不能消耗次数或触发生效后的操作。
            if (state.HasAutomaticTarget)
                rules.Log("effect.execute", string.Concat(state.Details) + "没有变化。", Audience);
            return;
        }
        RecordUse();
        LogCompletion();
        // 本效果先重掷，再让下一效果判断剩余骰子并询问费用。
        if (state.Trigger.Timing == RuleTiming.AttackRoll)
            BoardActions.ApplyRollWindowRerolls(rules, state.Window.AttackId);
        if (Definition.Completion is { } completion)
            EnqueueCompletion(completion);
        // 等整项能力的攻击、移动和待选完成。指令牌被取消时不会走到这里。
        if (EffectRuntime.IsSpecialAction(Definition)
            || state.Trigger.Timing == RuleTiming.CommandCardPlay && Definition.Source.Kind == "card"
                && Source.CardId == state.Window.CardId && ActionCost(Definition.Cost) > 0)
            ActionEngine.EnqueueSpecialAfter(rules, Source.FigureId);
        if (state.ActionPayerId is { } payer && Board.Figures.Find(f => f.Id == payer) is { } actor)
            rules.Enqueue(RuleTiming.AfterAction, $"action:{RoomState.NewId()}", JsonSerializer.SerializeToElement(new
            {
                seat = actor.Owner, actor.GroupId, figureId = payer, kind = "special", operation = state.Trigger.Timing
            }, Database.Json));
        if (rules.Room.Mode == "skirmish")
            rules.RequestScoreCheck();
        // 两次弃牌事件和完成响应按原顺序先结算，再询问剩余电。
        if (exchangeStart >= 0)
            rules.PrioritizeAppendedHooks(exchangeStart);
    }

    // 只用于当前这次执行的完成行。跨待选的独立明细随各自行一起保存。
    private string? completionSummary;
    private bool SingleReadiness => Definition.Operations is [{ Type: "exhaust" or "readyCard" }]
        && string.IsNullOrWhiteSpace(Definition.LogZh);
    private bool OnlyModifiers => Definition.Operations.All(step => step.Type is "modifyRoll" or "pierce");

    private bool GenericLog(string? text) => BattleReport.Generic(text, Definition.NameZh)
        || BattleReport.Generic(text, Source.AbilityName) || BattleReport.Generic(text, Source.Label)
        || Definition.Operations is [{ Type: "grantMobile" }] && text is "此组单位拥有机动" or "此单位拥有机动";

    // 选一个目标再移动仍只有一个结果。没有走或该席看不到路线时保留原文。
    private bool SingleResult => Definition.Operations.Length == 1
        || Definition.Operations is [{ Type: "choose" }, { Type: "extraMovement" }];

    private int? ResultOrder(string? summary)
    {
        if (summary is null || !SingleResult || !GenericLog(Definition.LogZh?.Trim().TrimEnd('。', '.')))
            return null;
        return state.ResultOrder ??= rules.NextOrder();
    }

    private void LogCompletion()
    {
        var summary = state.UseActualThreat ? null : Definition.LogZh?.Trim().TrimEnd('。', '.');
        // 恢复明细已写明能力和实际变化。另有规则说明或受众不同的，仍保留原记录。
        if (state.LoggedUnitRecovery && state.Details.Count == 0
            && (string.IsNullOrEmpty(summary) || summary == $"结算「{Source.AbilityName}」"))
            return;
        // 附牌或公开修正已单列。附属牌还有其他结算说明时仍按原受众保留。
        if ((state.LoggedPublicAttackModifier || state.LoggedAttachment) && state.Details.Count == 0
            && (string.IsNullOrEmpty(summary) || summary == $"结算「{Source.Label}」"))
            return;
        if (Source.Scope == RuleHookScope.Mission && Source.AbilityName is null && state.Details.Count == 0)
        {
            // 得分、伤害等已有独立记录，不另报一句空泛的任务生效。
            if (string.IsNullOrEmpty(summary))
                return;
            // 对全场逐枚结算的规则由当前席触发，不能把全场说明写成该席的能力。
            if (Definition.Operations is [{ Type: "forEachTarget", Arguments: { } args }]
                && EffectRuntime.Text(EffectRuntime.Field(args.GetValueOrDefault("target"), "kind")) == "all")
            {
                rules.Log("effect.execute", summary + "。", Audience);
                return;
            }
        }
        var generic = GenericLog(summary);
        // 只有每项都实际记下修正，才用合并短句替代占位。忽略减值等例外仍展示原说明。
        var complete = OnlyModifiers
            ? state.Details.Count == Definition.Operations.Length && state.Details.All(detail => detail.StartsWith("本次", StringComparison.Ordinal))
            : SingleResult || Definition.Operations is [{ Type: "modifyStat" }, { Type: "extraActivation" }];
        var brief = (generic || SingleReadiness || state.UseActualThreat) && complete ? completionSummary : null;
        if (generic && state.Details.Count == 0 && state.ResultOrder.HasValue)
            brief = "";
        // 剧本房把动作写在剧情流水里。只收起紧跟公开结果的占位，未选落点或尚未附上时保留。
        if (generic && SingleResult && state.Details.Count == 0
            && (rules.Story?.Logs ?? rules.Logs).LastOrDefault() is { Audience: null } last)
        {
            if (state.LoggedAttachment && last.Type == "group.attached" && Definition.Operations is [{ Type: "attachToGroup" }]
                || last is { Type: InsertedAction.HandlerId, Movement: not null, Summary.Length: > 0 }
                    && Definition.Operations[^1].Type == "extraMovement")
                brief = "";
        }
        if (generic && addedBlast > 0)
            brief = $"本次攻击爆炸+{addedBlast}";
        if (generic && (addedBlast > 0 || Definition.Operations is [{ Type: "if" }])
            && state.Details.Count > 0 && state.Details.All(line => line.StartsWith("本次攻击", StringComparison.Ordinal)))
            brief = (brief is null ? "" : brief + "，") + string.Join("，", state.Details.Select(line => line.TrimEnd('。')));
        var description = string.IsNullOrEmpty(summary) ? $"{EffectLabel}生效。" : $"{EffectLabel}生效，{summary}。";
        // 私有结算只公开用过哪张补给，不公开其候选或效果细节。
        if (Source.CardId is { } id && Board.Zones.SelectMany(zone => zone.Cards)
            .FirstOrDefault(card => card.Id == id && card.Supply == true && card.FaceUp && card.SecretOwner is null) is { } supply)
        {
            var name = CampaignSupply.Name(rules.Room, supply);
            if (Audience is not (null or "all") || !description.Contains(name, StringComparison.Ordinal))
                rules.Log("supply.use", $"使用补给牌「{name}」。");
        }
        rules.Log("effect.execute", description + string.Concat(state.Details), Audience,
            summary: brief, resultOrder: brief == "" ? state.ResultOrder : null);
    }

    private void EnqueueCompletion(EffectCompletion completion, string? borrowed = null)
    {
        var target = EffectRuntime.Text(Value(completion.TargetRef));
        if (completion.TargetRef is not null && target is null)
            return;
        // 只传显式导出的目标。其他待选和本地变量仍留在原效果里。
        var values = new Dictionary<string, JsonElement>(state.Window.Values!)
        {
            ["effect.id"] = JsonSerializer.SerializeToElement(borrowed ?? Definition.Id),
            ["effect.figure"] = JsonSerializer.SerializeToElement(Source.FigureId),
            ["effect.seat"] = JsonSerializer.SerializeToElement(Seat),
            ["effect.target"] = JsonSerializer.SerializeToElement(target),
            ["effect.audience"] = JsonSerializer.SerializeToElement(Audience),
        };
        if (borrowed is not null)
            values["effect.caller"] = JsonSerializer.SerializeToElement(Source.Id);
        var key = $"effect-after:{state.Trigger.Key}:{Source.Id}";
        EffectRuntime.Enqueue(rules, RuleTiming.EffectAfter, borrowed is null ? key : $"{key}:{borrowed}:{state.StepsRun}",
            new(Seat, state.Window.FigureId, AttackId: state.Window.AttackId, Values: values));
    }

    internal const string InsertedActionsContinuationId = "content.effect.resumeAfterInsertedActions";

    private void WaitForInsertedActions()
    {
        if (!rules.HasPendingInsertedActions)
            return;
        RecordUse();
        CompleteStep();
        waitingForHooks = true;
        rules.DeferAfterInsertedActions(InsertedActionsContinuationId, JsonSerializer.SerializeToElement(state, Database.Json));
    }

    private void WaitForAppendedHooks(int start, string continuation)
    {
        if (rules.AppendedHookIndex == start)
            return;
        RecordUse();
        CompleteStep();
        waitingForHooks = true;
        rules.ContinueAfterAppendedHooks(start, continuation, JsonSerializer.SerializeToElement(state, Database.Json));
    }

    private void CompleteStep()
    {
        state.Steps.RemoveAt(0);
        state.Selections.Clear();
        state.SkipOption = null;
        state.StepsRun++;
    }

    private void RecordUse()
    {
        if (state.UseRecorded || EffectRuntime.EffectiveLimits(Definition) is not { } limits)
            return;
        if (limits.OncePerAttackChain && state.Window.AttackId is { } attackId)
            rules.RecordAttackChainUse(attackId, Source.Id);
        if (limits is { Once: true } or { PerTask: not null } or { PerRound: not null }
            or { PerRoundByActivationTokens: true } or { PerActivation: not null })
            Board.Effects.Uses.Add(new(Source.Id, Board.Round, EffectRuntime.UsageActivation(Board, state.Trigger)));
        if (limits.PerRoundPerGroup is not null && EffectRuntime.ActivationGroup(Board, Source.FigureId) is { } group)
            Board.Effects.Uses.Add(new(Definition.Id, Board.Round, null, group.Id));
        state.UseRecorded = true;
    }

    private JsonElement Arg(string key) => Step.Operation.Arguments?.GetValueOrDefault(key) ?? default;
    private string? ArgText(string key) => EffectRuntime.Text(Arg(key));
    private T? Read<T>(string key) => Arg(key) is { ValueKind: not (JsonValueKind.Undefined or JsonValueKind.Null) } value
        ? value.Deserialize<T>(Database.Json) : default;

    private int Number(string key, int minimum = 0, int? fallback = null)
    {
        var value = Arg(key);
        if (value.ValueKind == JsonValueKind.Undefined && fallback is { } defaultValue)
            return defaultValue;
        var result = NumberValue(value, 0);
        if (result >= minimum && result <= int.MaxValue)
            return (int)result;
        throw new OperationError($"效果的「{key}」缺少有效数值");
    }

    private long NumberValue(JsonElement value, int depth)
    {
        if (depth > 16)
            throw new OperationError("效果数值表达式嵌套过深");
        if (IntegerValue(value) is { } number)
            return number;
        if (value.ValueKind != JsonValueKind.Object)
            throw new OperationError("效果数值表达式缺少有效数值");

        if (value.TryGetProperty("ref", out var reference))
        {
            var referenced = Value(EffectRuntime.Text(reference));
            var factor = value.TryGetProperty("multiplier", out var multiplier) ? multiplier.GetInt32() : 1;
            if (IntegerValue(referenced) is not { } referencedNumber)
                throw new OperationError("效果数值引用缺少有效上下文值");
            return CheckNumber((long)referencedNumber * factor);
        }
        if (value.TryGetProperty("sum", out var sum))
        {
            long total = 0;
            foreach (var item in sum.EnumerateArray())
                total = CheckNumber(total + NumberValue(item, depth + 1));
            return total;
        }
        if (value.TryGetProperty("min", out var minimum))
            return minimum.EnumerateArray().Min(item => NumberValue(item, depth + 1));
        if (value.TryGetProperty("subtract", out var subtract))
        {
            var operands = subtract.EnumerateArray().ToArray();
            var result = NumberValue(operands[0], depth + 1) - NumberValue(operands[1], depth + 1);
            return CheckNumber(result);
        }
        throw new OperationError("效果数值表达式缺少有效数值");
    }

    private int TaskInfluenceGained()
    {
        var campaign = rules.Story?.TryActiveCampaign();
        if (campaign?.Preparation is null)
            return 0;

        // 房间保留整关的变更，撤销也会回退这份记录。已同步和本批新增的收入都只算一次。
        var granted = Board.AgendaEffects
            .Where(change => change.Action == "grantInfluence")
            .Sum(change => -change.Influence);
        var pending = Board.Story?.EffectRewards
            .Where(reward => reward.Seat == "p1" && reward.Resource == "influence")
            .Sum(reward => reward.Amount ?? 0) ?? 0;
        var gained = (long)granted + pending + rules.Story!.PendingScriptInfluence();
        return gained is >= int.MinValue and <= int.MaxValue ? (int)gained : throw new OperationError("任务期影响力累计值超出整数范围");
    }

    private static int? IntegerValue(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
            return number;
        if (value.ValueKind == JsonValueKind.String
            && int.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out number))
            return number;
        return null;
    }

    private static long CheckNumber(long value) => value is >= int.MinValue and <= int.MaxValue
        ? value : throw new OperationError("效果数值表达式超出整数范围");

    private bool TargetHasHighestEnemyCost()
    {
        var attacker = Reference("attack.seat");
        if (rules.Room.Mode != "skirmish" || Reference("attack.targetKind") != "figure" || attacker is not ("p1" or "p2"))
            return false;
        var enemy = EffectRuntime.Opponent(attacker);
        var targetId = Reference("attack.target");
        var target = Board.Figures.Find(f => f.Id == targetId && f.Owner == enemy && EffectRuntime.InPlay(f));
        if (target is null || EffectRuntime.FigureCost(rules.Room, Board, target) is not { } cost)
            return false;

        // 并列最高也满足条件。费用缺失时不能把该棋子当作零费用。
        return Board.Figures.Where(f => f.Owner == enemy && EffectRuntime.InPlay(f))
            .All(f => EffectRuntime.FigureCost(rules.Room, Board, f) <= cost);
    }

    private JsonElement Value(string? key)
    {
        if (key is null)
            return default;
        if (key == "board.round")
            return JsonSerializer.SerializeToElement(Board.Round);
        const string discardTag = "source.discardCommandTag.";
        if (key.StartsWith(discardTag, StringComparison.Ordinal) && rules.Room.Mode == "skirmish" && Definition.Source.Kind == "card")
        {
            var tag = key[discardTag.Length..];
            var discard = Board.Zones.Find(zone => zone.Id == $"{Seat}-discard" && zone.Visibility == "all");
            return JsonSerializer.SerializeToElement(discard?.Cards.Count(card => card.FaceUp && card.Id != Source.CardId
                && rules.Room.Package.Cards.Any(c => c.Id == card.DefId && c.Deck == "command" && c.CommandUser is { } user
                    && (user.Tags?.Contains(tag) == true || user.TagsAny?.Contains(tag) == true))) ?? 0);
        }
        if (key == "source.discardCopies" && rules.Room.Mode == "skirmish" && Definition.Source.Kind == "card")
        {
            var discard = Board.Zones.Find(zone => zone.Id == $"{Seat}-discard" && zone.Visibility == "all");
            return JsonSerializer.SerializeToElement(discard?.Cards.Count(card => card.FaceUp
                && card.Id != Source.CardId && card.DefId == Definition.Source.Ref) ?? 0);
        }
        if (key == "room.mode")
            return JsonSerializer.SerializeToElement(rules.Room.Mode);
        // 同一场景在不同故事书中可以承担不同任务，按当前登记的任务判断。
        if (key == "mission.kind" && Board.Story is { } story)
        {
            var book = rules.Room.Package.Storybooks.FirstOrDefault(item => item.Id == story.StorybookId);
            return JsonSerializer.SerializeToElement(book?.Missions.FirstOrDefault(item => item.Id == story.MissionId)?.Kind);
        }
        if (key == "mission.influence")
            return JsonSerializer.SerializeToElement(TaskInfluenceGained());
        if (key == "attack.blast" && state.Trigger.Timing == RuleTiming.AttackDamage
            && Board.Attack is { RemainingBlast: { } blast } current && current.Id == state.Window.AttackId)
            return JsonSerializer.SerializeToElement(blast);
        if (state.Values.TryGetValue(key, out var local) || state.Window.Values!.TryGetValue(key, out local))
            return local;
        // 剧情事件自带任务编号。激活、攻击、击败等时点没带，按当前登记的任务取，否则只限某一关的效果永远不成立。
        if (key == "mission.id" && Board.Story is { } mission)
            return JsonSerializer.SerializeToElement(mission.MissionId);
        if (key == "source.isDrawnSupply" && state.Trigger.Timing == RuleTiming.SupplyDraw
            && Source.CardId is { } supplyId)
            return JsonSerializer.SerializeToElement(supplyId == state.Window.CardId);
        if (key == "source.card" && Source.CardId is { } cardId)
            return JsonSerializer.SerializeToElement(cardId);
        const string heroCardPrefix = "source.hasHeroCard.";
        if (key.StartsWith(heroCardPrefix, StringComparison.Ordinal))
        {
            // 只检查来源英雄自己的正面场上牌，同阵营其他英雄的能力不能借用。
            var present = Source.FigureId is { } ownerId
                && Board.Figures.Find(item => item.Id == ownerId && item.Owner == Seat) is { } owner
                && HeroPlayZone(Board, owner.GroupId) is { } zoneId
                && Board.Zones.Find(item => item.Id == zoneId && item.Kind == "play" && item.Owner == Seat) is { } zone
                && zone.Cards.Any(card => card.DefId == key[heroCardPrefix.Length..] && card.FaceUp
                    && CanSeeCard(zone, card) && CardLifecycle.UnavailableReason(
                        CampaignCards.Lifecycle(Board, zone, card), allowExhausted: true) is null);
            return JsonSerializer.SerializeToElement(present);
        }
        if (key == "source.cardZone" && CardZoneReference(key) is { } sourceZone)
            return JsonSerializer.SerializeToElement(sourceZone);
        if (key == "activation.heroPlayZone" && state.Trigger.Timing == RuleTiming.ActivationStart
            && EffectRuntime.Text(state.Window.Values!.GetValueOrDefault("activation.groupId")) is { } groupId
            && HeroPlayZone(Board, groupId) is { } heroZone)
            return JsonSerializer.SerializeToElement(heroZone);
        if (key == "source.deploymentLink" && Source.CardId is { } sourceCard
            && Board.Story?.TemporaryDeployments.Values.LastOrDefault(item => item.SourceCardId == sourceCard)
                ?.LinkedFigureId is { } linkedFigure)
            return JsonSerializer.SerializeToElement(linkedFigure);
        if (key == "source.attachedGroup" && FindCard(null)?.Card.AttachedToGroupId is { } attachedGroup
            && StoryVisibility.CanSeeGroup(Board, attachedGroup, Seat))
            return JsonSerializer.SerializeToElement(attachedGroup);
        if (key == "source.placedToken" && Source.CardId is { } tokenCard
            && Board.Effects.CardTokens.TryGetValue(tokenCard, out var tokenId)
            && Board.Tokens.Any(token => token.Id == tokenId && token.CarrierFigureId is null
                && !Board.Interaction.Carriers.ContainsKey(tokenId)
                && (Board.Story is null || StoryVisibility.CanSeeToken(Board.Story, tokenId, Seat))))
            return JsonSerializer.SerializeToElement(tokenId);
        if (key == "defeat.canRedeploy" && state.Trigger.Timing == RuleTiming.FigureDefeated)
            return JsonSerializer.SerializeToElement(CanReturnDefeatedFigure());
        if (key is "defeat.figure.reinforceCost" or "defeat.figure.cost" or "defeat.figure.unique" or "defeat.figure.unitDefId" && state.Trigger.Timing == RuleTiming.FigureDefeated
            && Board.Figures.Find(item => item.Id == state.Window.FigureId
                && StoryVisibility.CanSeeGroup(Board, item.GroupId, Seat)) is { } defeated)
        {
            var unit = FigureDamage.Unit(rules.Room.Package, defeated);
            if (key == "defeat.figure.cost")
                return JsonSerializer.SerializeToElement(EffectRuntime.FigureCost(rules.Room, Board, defeated));
            if (key == "defeat.figure.unitDefId")
                return JsonSerializer.SerializeToElement(defeated.UnitDefId);
            return key == "defeat.figure.unique"
                ? JsonSerializer.SerializeToElement(unit.Unique)
                : JsonSerializer.SerializeToElement(unit.ReinforceCost);
        }
        const string attackFlagPrefix = "attack.flag.";
        if (key.StartsWith(attackFlagPrefix, StringComparison.Ordinal) && state.Window.AttackId is { } flagAttackId)
        {
            var flags = Board.Attack is { } attack && attack.Id == flagAttackId
                ? attack.Flags : state.Window.AttackFlags;
            return JsonSerializer.SerializeToElement(flags?.Contains(Source.Flag(key[attackFlagPrefix.Length..])) == true);
        }
        const string appliedConditionPrefix = "attack.target.conditionApplied.";
        if (key.StartsWith(appliedConditionPrefix, StringComparison.Ordinal)
            && state.Window.Values!.TryGetValue("attack.target.conditionsApplied", out var appliedConditions))
            return JsonSerializer.SerializeToElement(appliedConditions.EnumerateArray()
                .Any(condition => condition.GetString() == key[appliedConditionPrefix.Length..]));
        if (key == "source.figure" && Source.FigureId is { } figureId)
            return JsonSerializer.SerializeToElement(figureId);
        if (key == "source.inOwnActivation" && Source.FigureId is { } actorId)
            return JsonSerializer.SerializeToElement(ActionEngine.InOwnActivation(Board, actorId));
        if (key == "source.groupReady")
        {
            var sourceGroupId = Board.Figures.Find(f => f.Id == Source.FigureId)?.GroupId;
            return JsonSerializer.SerializeToElement(sourceGroupId is not null && ReadyDeploymentGroups().Any(g => g.Id == sourceGroupId));
        }
        if (key is "source.groupId" or "source.unitDefId" && Source.FigureId is { } memberId
            && Board.Figures.Find(item => item.Id == memberId) is { } member)
            return JsonSerializer.SerializeToElement(key == "source.groupId" ? member.GroupId : member.UnitDefId);
        if (key is "activation.strain" or "activation.conditionCount"
            && EffectRuntime.Text(state.Window.Values!.GetValueOrDefault("activation.figure")) is { } activeId
            && Board.Figures.Find(figure => figure.Id == activeId && Stories.StoryVisibility.CanSeeFigure(Board, figure.Id, Seat)) is { } active)
            return JsonSerializer.SerializeToElement(key == "activation.strain"
                ? active.Strain : FigureDamage.Conditions(Board, active).Length);
        if (key is "source.speed" or "source.attackType"
            && Board.Figures.Find(figure => figure.Id == Source.FigureId) is { } actor)
            return key == "source.speed"
                ? JsonSerializer.SerializeToElement(ActionEngine.Speed(rules.Room, Board, actor))
                : JsonSerializer.SerializeToElement(FigureRules.CurrentFace(ActionEngine.Unit(rules.Room, actor), actor.IsWounded).Attack.Type);
        if (key == "source.damage")
            return Source.FigureId is { } damageSourceId
                && Board.Figures.Find(figure => figure.Id == damageSourceId) is { } damageSource
                ? JsonSerializer.SerializeToElement(damageSource.Damage)
                : default;
        const string companionPrefix = "source.companion.";
        const string companionGroupPrefix = "source.companionGroup.";
        var groupReference = key.StartsWith(companionGroupPrefix, StringComparison.Ordinal);
        if (key == "source.companion" || key.StartsWith(companionPrefix, StringComparison.Ordinal) || groupReference)
        {
            var unitDefId = key == "source.companion" ? null
                : key[(groupReference ? companionGroupPrefix.Length : companionPrefix.Length)..];
            var owner = Board.Figures.Find(figure => figure.Id == Source.FigureId);
            var groups = Board.Groups.Where(group => unitDefId is null || group.UnitDefId == unitDefId);
            var bound = groups.Where(group => owner is not null && (group.SharedActivationWith is null
                ? group.CompanionOfFigureId == owner.Id
                : group.Owner == owner.Owner && group.SharedActivationWith.Contains(owner.UnitDefId)));
            // 明确指定定义时，公开牌与附属牌都能引用己方的同伴。
            var seatCompanions = groups.Where(group => unitDefId is not null && group.Owner == Seat
                && (group.SeatCompanion || state.Trigger.Timing == RuleTiming.MissionEvent && group.SharedActivationWith is not null));
            var companion = bound.Concat(seatCompanions).SelectMany(group => group.FigureIds)
                .Select(id => Board.Figures.Find(figure => figure.Id == id && EffectRuntime.InPlay(figure)))
                .FirstOrDefault(figure => figure is not null);
            return JsonSerializer.SerializeToElement(groupReference ? companion?.GroupId : companion?.Id);
        }
        if (key == "attack.sourceDistance" && Source.FigureId is { } sourceId
            && EffectRuntime.Text(state.Window.Values!.GetValueOrDefault("attack.attacker")) is { } attackerId
            && Board.Figures.Find(figure => figure.Id == sourceId) is { } source
            && Board.Figures.Find(figure => figure.Id == attackerId) is { } attacker
            && Geometry(source).Distance(MeasureTarget.ForFigure(sourceId), MeasureTarget.ForFigure(attackerId)) is { } distance)
            return JsonSerializer.SerializeToElement(distance);
        if (key == "source.activationTokens" && EffectRuntime.ActivationTokens(Board, Source) is { } tokens)
            return JsonSerializer.SerializeToElement(tokens);
        if (key is "heroActivationsUsed.p1" or "heroActivationsUsed.p2")
        {
            var seat = key[^2..];
            var heroes = Board.Story?.HeroGroups;
            var used = Board.Groups.Where(group => group.Owner == seat
                    && (heroes?.Contains(group.Id) == true || group.HeroId is not null)
                    && StoryVisibility.CanSeeGroup(Board, group.Id, Seat))
                .Sum(group => group.ActivationsUsed);
            return JsonSerializer.SerializeToElement(used);
        }
        if (key is "source.activationsUsed" or "source.availableActivationTokens"
            && EffectRuntime.ActivationGroup(Board, Source.FigureId) is { } sourceGroup)
            return JsonSerializer.SerializeToElement(key == "source.activationsUsed"
                ? sourceGroup.ActivationsUsed
                : Math.Max(0, sourceGroup.ActivationTokens - sourceGroup.ActivationsUsed));
        if (key == "iteration.target" && DefaultTarget is { } iterationId)
            return JsonSerializer.SerializeToElement(iterationId);
        if (key == "iteration.target.endurance" && FindTarget(DefaultTarget)?.Figure is { } iterationFigure
            && FigureDamage.Endurance(rules.Room, Board, iterationFigure) is { } endurance)
            return JsonSerializer.SerializeToElement(endurance);
        if (key == "iteration.target.remainingHealth" && FindTarget(DefaultTarget)?.Figure is { } healthTarget)
        {
            var health = FigureRules.CurrentHealth(healthTarget, FigureDamage.Unit(rules.Room.Package, healthTarget));
            return JsonSerializer.SerializeToElement(Math.Max(0, health - healthTarget.Damage));
        }
        if (key is "iteration.target.activationTokens" or "iteration.target.activationsUsed"
            or "iteration.target.availableActivationTokens"
            && EffectRuntime.ActivationGroup(Board, Step.DefaultTarget) is { } iterationGroup)
            return JsonSerializer.SerializeToElement(key switch
            {
                "iteration.target.activationTokens" => iterationGroup.ActivationTokens,
                "iteration.target.activationsUsed" => iterationGroup.ActivationsUsed,
                _ => Math.Max(0, iterationGroup.ActivationTokens - iterationGroup.ActivationsUsed)
            });
        const string figureStrainPrefix = "figure.strain.";
        if (key.StartsWith(figureStrainPrefix, StringComparison.Ordinal)
            && Reference(key[figureStrainPrefix.Length..]) is { } referencedFigureId
            && Board.Figures.Find(figure => figure.Id == referencedFigureId && state.Window.Participates(figure)
                && StoryVisibility.CanSeeFigure(Board, figure.Id, Seat)) is { } strainFigure)
            return JsonSerializer.SerializeToElement(strainFigure.Strain);
        if (key is "source.figureCost" or "attack.target.figureCost")
        {
            if (rules.Room.Mode != "skirmish" || key == "attack.target.figureCost" && Reference("attack.targetKind") != "figure")
                return default;
            var id = key == "source.figureCost" ? Source.FigureId : Reference("attack.target");
            // 多人组没有增援费时，不能把未知费用当作零参与比较。
            return Board.Figures.Find(f => f.Id == id && EffectRuntime.InPlay(f)
                    && StoryVisibility.CanSeeFigure(Board, f.Id, Seat)) is { } priced
                && EffectRuntime.FigureCost(rules.Room, Board, priced) is { } cost
                ? JsonSerializer.SerializeToElement(cost) : default;
        }
        if (key == "attack.target.isHighestCostEnemy")
            return JsonSerializer.SerializeToElement(TargetHasHighestEnemyCost());
        if (key == "attack.target.strain"
            && EffectRuntime.Text(state.Window.Values!.GetValueOrDefault("attack.targetKind")) == "figure"
            && EffectRuntime.Text(state.Window.Values.GetValueOrDefault("attack.target")) is { } strainTarget
            && Board.Figures.Find(figure => figure.Id == strainTarget
                && Stories.StoryVisibility.CanSeeFigure(Board, figure.Id, Seat)) is { } strained)
            return JsonSerializer.SerializeToElement(strained.Strain);
        if (key is "attack.attacker.groupId" or "attack.target.groupId")
        {
            if (key == "attack.target.groupId" && Reference("attack.targetKind") != "figure")
                return default;
            var participant = Reference(key == "attack.target.groupId" ? "attack.target" : "attack.attacker");
            return Board.Figures.Find(item => item.Id == participant) is { } figure
                && StoryVisibility.CanSeeGroup(Board, figure.GroupId, Seat)
                ? JsonSerializer.SerializeToElement(figure.GroupId) : default;
        }
        if (key is "attack.targetGroup.inPlayCount" or "attack.targetGroup.initialCount"
            && EffectRuntime.Text(state.Window.Values!.GetValueOrDefault("attack.target")) is { } targetId
            && Board.Figures.Find(figure => figure.Id == targetId) is { } targetFigure
            && Board.Groups.Find(group => group.Id == targetFigure.GroupId) is { } targetGroup)
        {
            var count = key.EndsWith("inPlayCount", StringComparison.Ordinal)
                ? Board.Figures.Count(figure => figure.GroupId == targetGroup.Id && EffectRuntime.InPlay(figure))
                : targetGroup.FigureIds.Length;
            return JsonSerializer.SerializeToElement(count);
        }
        if (key == "source.seat")
            return JsonSerializer.SerializeToElement(Seat);
        if (key == "source.deck")
            return JsonSerializer.SerializeToElement(SourceDeckId);
        if (key == "source.hasCommandTop")
            return JsonSerializer.SerializeToElement(CommandTop() is not null);
        if (key == "source.canDrawCommand")
            return JsonSerializer.SerializeToElement(CommandDrawZones() is { } zones
                && zones.Deck.Cards.FirstOrDefault() is { } top && UsableCommand(top, Seat));
        if (key == "source.drawableCards")
            return JsonSerializer.SerializeToElement(FindDeck(SourceDeckId)?.Cards.TakeWhile(card => !card.Disabled).Count() ?? 0);
        const string cardChoicePrefix = "source.cardChoice.";
        if (key.StartsWith(cardChoicePrefix, StringComparison.Ordinal) && Source.CardId is { } choiceCardId
            && CardChoice(choiceCardId, "choice." + key[cardChoicePrefix.Length..]) is { } cardChoice)
            return JsonSerializer.SerializeToElement(cardChoice.Value);
        if (key.StartsWith("choice.", StringComparison.Ordinal) && PreviousChoice(key) is { } choice)
            return JsonSerializer.SerializeToElement(choice);
        if (key.StartsWith("attack.dicePool.", StringComparison.Ordinal))
        {
            var parts = key.Split('.', 4);
            var available = parts[2] switch
            {
                "attack" => state.Trigger.Timing == RuleTiming.AttackDicePool,
                "defense" => state.Trigger.Timing is RuleTiming.AttackDeclare
                    or RuleTiming.AttackPowerMarker or RuleTiming.AttackDicePool,
                _ => false
            };
            if (available && (parts.Length == 3 || parts[3].Length > 0))
            {
                var dice = PreviewAttackDicePool(parts[2]);
                return JsonSerializer.SerializeToElement(parts.Length == 3 ? dice.Length : dice.Count(id => id == parts[3]));
            }
        }
        const string resultPrefix = "attack.result.";
        if (state.Trigger.Timing == RuleTiming.AttackBeforeSurges && key.StartsWith(resultPrefix, StringComparison.Ordinal))
        {
            var field = key[resultPrefix.Length..];
            var separator = field.IndexOf('.');
            var pool = separator < 0 ? null : field[..separator];
            field = field[(separator + 1)..];
            if (pool is null or "attack" or "defense" && field is "accuracy" or "damage" or "surge" or "block" or "evade" or "dodge")
                return JsonSerializer.SerializeToElement(BoardActions.ReadAttackResultIcon(rules, state.Window.AttackId, field, pool));
        }
        if (key == "attack.remainingDefenseDice" && state.Trigger.Timing == RuleTiming.AttackBeforeSurges)
            return JsonSerializer.SerializeToElement(new BoardActions(rules.Room, Board, Seat, default, rules)
                .DefenseResultOptions().Length);
        const string rolledPrefix = "attack.rolled.";
        if ((state.Trigger.Timing is RuleTiming.AttackBeforeSurges or RuleTiming.AttackSurgeSpend or RuleTiming.AttackSurgeResolve
                || state.Trigger.Timing == RuleTiming.AttackSurgeAfter
                    && state.Window.AttackId is not null && Board.Attack?.Id == state.Window.AttackId)
            && key.StartsWith(rolledPrefix, StringComparison.Ordinal)
            && key.LastIndexOf('.') is var rolledSeparator && rolledSeparator > rolledPrefix.Length)
        {
            var pool = key[rolledPrefix.Length..rolledSeparator];
            var icon = key[(rolledSeparator + 1)..];
            if (pool is "attack" or "defense" && icon is "accuracy" or "damage" or "surge" or "block" or "evade" or "dodge")
                return JsonSerializer.SerializeToElement(BoardActions.CountAttackDieIcons(rules, state.Window.AttackId, pool, icon));
        }
        var rerollPool = key switch
        {
            "attack.rerollable.attack" when state.Trigger.Timing == RuleTiming.AttackRoll => "attack",
            "attack.rerollable.defense" when state.Trigger.Timing == RuleTiming.AttackRoll => "defense",
            "test.rerollable" when state.Trigger.Timing == RuleTiming.TestRoll => "test",
            "roll.rerollable" when state.Trigger.Timing == RuleTiming.DiceRoll => "free",
            _ => null
        };
        if (state.Trigger.Timing == RuleTiming.AttackRoll && key.StartsWith("attack.rerollable.", StringComparison.Ordinal)
            && key.Split('.', 5) is [_, _, "attack" or "defense", "die", { Length: > 0 } rerollDieId] rerollParts)
            return JsonSerializer.SerializeToElement(BoardActions.CountRerollableDice(rules, state.Window.AttackId,
                rerollParts[2], dieId: rerollDieId));
        const string rerollAttackIconsPrefix = "attack.rerollable.attack.attackIcons.";
        if (state.Trigger.Timing == RuleTiming.AttackRoll && key.StartsWith(rerollAttackIconsPrefix, StringComparison.Ordinal)
            && int.TryParse(key.AsSpan(rerollAttackIconsPrefix.Length), out var attackIcons) && attackIcons >= 0)
            return JsonSerializer.SerializeToElement(BoardActions.CountRerollableDice(rules, state.Window.AttackId, "attack", attackIcons));
        if (rerollPool is not null)
            return JsonSerializer.SerializeToElement(BoardActions.CountRerollableDice(rules, state.Window.AttackId, rerollPool));
        if (state.Trigger.Timing is RuleTiming.AttackRoll or RuleTiming.AttackBeforeSurges or RuleTiming.DefenseResolve or RuleTiming.AttackResolve
            && key is "attack.blankDice.attack" or "attack.blankDice.defense")
        {
            var pool = key == "attack.blankDice.attack" ? "attack" : "defense";
            return JsonSerializer.SerializeToElement(BoardActions.CountBlankAttackDice(rules, state.Window.AttackId, pool));
        }
        const string defenseDiePrefix = "attack.defenseDie.";
        if (state.Trigger.Timing is RuleTiming.AttackRoll or RuleTiming.AttackBeforeSurges or RuleTiming.DefenseResolve or RuleTiming.AttackResolve
            && key.StartsWith(defenseDiePrefix, StringComparison.Ordinal)
            && key.LastIndexOf('.') is var iconSeparator && iconSeparator > defenseDiePrefix.Length)
        {
            var dieId = key[defenseDiePrefix.Length..iconSeparator];
            var icon = key[(iconSeparator + 1)..];
            return JsonSerializer.SerializeToElement(BoardActions.CountAttackDieIcons(rules, state.Window.AttackId, "defense", icon, dieId));
        }
        if (key is "hand.p1.commandCount" or "hand.p2.commandCount")
        {
            var handSeat = key == "hand.p1.commandCount" ? "p1" : "p2";
            var commandIds = rules.Room.Package.Cards.Where(card => card.Deck == "command")
                .Select(card => card.Id).ToHashSet();
            return JsonSerializer.SerializeToElement(Board.Zones
                .Where(zone => zone.Kind == "hand" && zone.Owner == handSeat && !zone.Disabled)
                .Sum(zone => zone.Cards.Count(card => !card.Disabled && card.DefId is { } id && commandIds.Contains(id))));
        }
        var tracker = Board.Trackers.Find(item => item.Id == key
            && (item.Owner is null || item.Owner == Seat || ModePreset.IsScoreTracker(key) || key == ModePreset.ThreatLevel))
            ?? Board.Trackers.Find(item => item.Id == $"{key}-{Seat}");
        return tracker is null ? default : JsonSerializer.SerializeToElement(EffectRuntime.TrackerValue(Board, tracker.Id));
    }

    private string? Reference(string? key)
    {
        var value = Value(key);
        if (value.ValueKind == JsonValueKind.Null)
            return null;
        return EffectRuntime.Text(value) ?? (key switch
        {
            "self" or "source" or "source.figure" => Source.FigureId,
            "source.card" => Source.CardId,
            "iteration.target" => DefaultTarget,
            _ => key
        });
    }

    private string? ResolveChoiceSeat()
    {
        var selector = ArgText("chooseSeat");
        var seat = selector switch
        {
            null => Seat,
            "p1" or "p2" => selector,
            "mission" => rules.MissionChooser,
            "opponent" => EffectRuntime.Opponent(Seat),
            { } reference when reference.StartsWith("choice.", StringComparison.Ordinal)
                && reference.EndsWith(".owner", StringComparison.Ordinal) =>
                Board.Figures.Find(figure => figure.Id == EffectRuntime.Text(Value(reference[..^6]))
                    && state.Window.Participates(figure) && StoryVisibility.CanSeeFigure(Board, figure.Id, Seat))?.Owner,
            _ => EffectRuntime.Text(Value(selector))
        };
        return seat is "p1" or "p2" && (seat == Seat || StoryVisibility.Allows(Audience, seat)) ? seat : null;
    }

    private string? Pick(string key, ChoiceOptionView[] options, string prompt, PlacementChoiceView? placement = null, bool always = false,
        bool optional = false, string? choosingSeat = null, string? movingTokenId = null, string? figureId = null,
        bool hideOptionCount = false, string? purpose = null, bool deploymentCell = false, string skipLabel = "跳过")
    {
        if (state.Selections.TryGetValue(key, out var selected))
            return selected == state.SkipOption ? null : options.FirstOrDefault(option => option.Id == selected)?.Id
                ?? throw new OperationError("效果选项已失效");
        if (options.Length == 0)
            return null;
        if (options.Length == 1 && !always && !optional)
        {
            state.Selections[key] = options[0].Id;
            return options[0].Id;
        }
        if (optional && key is "use" or "pay" or "playCommand")
        {
            options = options.Select(o => BoardActions.WithAttackHint(rules, state, o)).ToArray();
            if (options.Length == 1 && (choosingSeat ?? Seat) == Seat)
                prompt = BlastPrompt(prompt, options[0]);
        }
        else if (optional && key is "choose" or "poolDie"
            && BoardActions.ChoiceMaxDamage(rules, state, choosingSeat ?? Seat) is { } maxDamage)
            options = options.Select(o => o with { MaxDamage = maxDamage }).ToArray();
        if (optional)
        {
            var skip = EffectRuntime.Skip;
            while (options.Any(option => option.Id == skip))
                skip += "_";
            options = [.. options, new(skip, skipLabel)];
            state.SkipOption = skip;
        }
        state.Awaiting = key;
        rules.Ask(choosingSeat ?? Seat, "effect", prompt, options, EffectRuntime.ChoiceHandlerId,
            JsonSerializer.SerializeToElement(state, Database.Json), placement, rollId: state.Window.AttackId, movingTokenId: movingTokenId,
            source: ChoiceSourceFor(choosingSeat ?? Seat), figureId: figureId, hideOptionCount: hideOptionCount, purpose: purpose,
            deploymentCell: deploymentCell, combined: key == "pay" ? ImmediateMoveChoice() : null);
        return null;
    }

    internal string BlastPrompt(string prompt, ChoiceOptionView option)
    {
        // 只列已按询问席过滤的对象。只计算本次新增的爆炸，不把原攻击已有的算进来。
        if (option.BlastTargets is not { } targets)
            return prompt;
        if (targets.Length == 0)
            return $"{prompt} 当前看不到会受爆炸波及的对象";
        static int? Amount(EffectOp op) => op.Arguments?.GetValueOrDefault("amount") switch
        {
            { ValueKind: JsonValueKind.Number } value => value.GetInt32(),
            null or { ValueKind: JsonValueKind.Undefined } => 1,
            _ => null
        };
        int? amount = 0;
        foreach (var op in Definition.Operations)
        {
            if (op.Type == "addBlast")
                amount += Amount(op);
            else if (op.Type == "if" && op.Arguments is { } args
                && args["then"].Deserialize<EffectOp[]>(Database.Json) is [{ Type: "addBlast" } bonus])
            {
                var condition = args["condition"].Deserialize<ConditionExpr>(Database.Json)!;
                if (condition.Ref?.StartsWith("source.hasHeroCard.", StringComparison.Ordinal) != true)
                    amount = null;
                else if (Matches(condition))
                    amount += Amount(bonus);
            }
        }
        if (amount is null or 0)
            return $"{prompt} {Definition.TextZh}".TrimEnd();
        var names = targets.Select(t => t.Kind == "figure" && Board.Figures.Find(f => f.Id == t.Id) is { } f
            ? GroupDisplay.InSentence(rules.Room, Board, f, Seat) : t.Kind == "door" ? "门" : "标记");
        return $"{prompt} 爆炸将波及{string.Join("、", names)}，各增加{amount}点伤害";
    }

    private void Insert(IEnumerable<EffectOp> operations, string? target = null) =>
        state.Steps.InsertRange(1, operations.Select(operation => new EffectStep(operation,
            target ?? Step.DefaultTarget, Step.TargetOverride, Step.AbilityDepth, Seat: Step.Seat, AbilityId: Step.AbilityId)).ToArray());
}

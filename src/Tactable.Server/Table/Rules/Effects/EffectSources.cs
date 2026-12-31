using System.Runtime.CompilerServices;
using System.Text.Json;
using Tactable.Server.Campaigns;
using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Storage;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed record ActiveEffect(string Id, RuleHookScope Scope, int Order, EffectDef Definition,
    string Label, string Seat, string? FigureId = null, string? CardId = null, bool Hidden = false)
{
    public string? CommandTile { get; init; }
    public string[]? CommandUsers { get; init; }

    // 牌正面和触发条件已公开时，即使来源文字只给持有者，修正也属于公开骰面。
    internal bool PublicRollValue(BoardState board)
    {
        if (FigureId is not null && !StoryVisibility.CanSeeFigure(board, FigureId, null))
            return false;
        if (Definition.Source.Kind == "card")
            return CardId is not null && !Definition.Source.SecretAgenda
                && board.Zones.Any(z => z.Kind == "play" && z.Cards.Any(c => c.Id == CardId
                    && c.FaceUp && c.SecretOwner is null
                    && (c.AttachedToGroupId is null || StoryVisibility.CanSeeGroup(board, c.AttachedToGroupId, null))));
        return !Hidden && (Definition.Source.Kind is "unit" or "condition" || Definition.Visibility is null or "all");
    }

    internal AttackFlag Flag(string key) => new(Definition.Source.Kind, Definition.Source.Ref, CardId,
        CardId is null || Definition.Source.GroupAttachment == "attached" ? FigureId : null, key);

    internal string? AbilityName => Named(Definition.NameZh) ?? Named(Definition.Name)
        ?? Heading(Definition.TextZh) ?? Heading(Definition.Text);
    internal string PromptLabel => Named(Definition.Hint?.TextZh) ?? Named(Definition.Hint?.Text) ?? AbilityName ?? Label;

    private static string? Named(string? name) => string.IsNullOrWhiteSpace(name) ? null : name.Trim();

    private static string? Heading(string? text)
    {
        if (text is null)
            return null;
        // 旧内容常用「能力名：说明」。只有一个标题时才沿用，整张单位牌可能有好几个能力。
        var headings = text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(line =>
            {
                var colon = line.IndexOfAny(['：', ':']);
                return colon > 0 ? line[..colon].Trim() : null;
            }).OfType<string>().Distinct().ToArray();
        return headings.Length == 1 ? headings[0] : null;
    }
}

internal static partial class EffectRuntime
{
    internal const string IdPrefix = "content:";

    internal static string InstanceId(string packageId, string effectId, string instance) =>
        IdPrefix + JsonSerializer.Serialize(new[] { packageId, effectId, instance });

    internal static bool IsCommandResponse(PackageDef package, string instanceId) =>
        instanceId.StartsWith(IdPrefix, StringComparison.Ordinal)
        && JsonSerializer.Deserialize<string[]>(instanceId[IdPrefix.Length..]) is [_, var effectId, ..]
        && package.Effects?.Any(e => e.Id == effectId && e.Source.CommandResponse is not null) == true;

    internal static bool OffersOnDeclaration(EffectDef effect, string timing) =>
        timing == RuleTiming.AttackDeclare && effect.Source.Kind == "card" && effect.Mode == "activated"
        && effect.Fallback != "manual" && effect.Cost?.Type != "surge";

    // 只放行必须凭本次结算记录生效的续步。普通条件求值仍会核对牌实例。
    private static bool RequiresUseRecord(string timing, ConditionExpr? condition)
    {
        if (condition is { Type: "all", All: { } terms })
            return terms.Any(term => RequiresUseRecord(timing, term));
        if (condition is not { Type: "compare", Value: { } value })
            return false;
        return timing switch
        {
            RuleTiming.AttackAfter => condition.Ref?.StartsWith("attack.flag.", StringComparison.Ordinal) == true
                && condition.Operator == "eq" && value.ValueKind == JsonValueKind.True,
            RuleTiming.DeployAfter => condition.Ref == "source.card" && condition.Operator == "in"
                && value.ValueKind == JsonValueKind.Object && value.TryGetProperty("ref", out var list)
                && list.ValueEquals("deploy.costCards"),
            _ => false
        };
    }

    // 同一包的定义不会原地改写。保留包内序号，用于同时触发时排序；换包后旧索引随数组释放。
    private static readonly ConditionalWeakTable<EffectDef[], Dictionary<string, (EffectDef Effect, int Order)[]>> Timings = new();

    private static (EffectDef Effect, int Order)[] EffectsAt(PackageDef package, string timing) =>
        package.Effects is not { Length: > 0 } effects ? [] : Timings.GetValue(effects, static definitions =>
            definitions.SelectMany((effect, order) => effect.Timing.Distinct().Select(time => (time, effect, order)))
                .GroupBy(item => item.time)
                .ToDictionary(group => group.Key, group => group.Select(item => (item.effect, item.order)).ToArray()))
            .GetValueOrDefault(timing) ?? [];

    internal static IEnumerable<ActiveEffect> Discover(RuleBatchContext rules, RuleTrigger trigger,
        bool offerActivated = false, bool offerActivationChoices = false)
    {
        var board = rules.Board;
        var package = rules.Room.Package;
        var definitions = EffectsAt(package, trigger.Timing);
        if (definitions.Length == 0)
            yield break;
        var window = ReadWindow(rules, trigger);
        var departingFigure = trigger.Timing == RuleTiming.FigureDefeated ? window.FigureId : null;
        var figures = board.Figures.Where(figure => window.Participates(figure) || figure.Id == departingFigure)
            .ToLookup(figure => figure.UnitDefId);
        var selectingSight = trigger.Timing == RuleTiming.AttackTargeting;
        var checkingTarget = trigger.Timing == RuleTiming.AttackTargetCheck;
        var attackWindow = RuleTiming.IsAttackWindow(trigger.Timing);
        var testWindow = trigger.Timing is RuleTiming.TestBeforeRoll or RuleTiming.TestRoll or RuleTiming.TestResolve;
        var diceWindow = trigger.Timing == RuleTiming.DiceRoll;
        var diceRoll = diceWindow ? board.Rolls.Find(item => item.Id == window.AttackId) : null;
        var interactionBefore = trigger.Timing == RuleTiming.InteractBefore;
        if (attackWindow && board.Attack?.SuppressAbilities == true)
            yield break;
        var values = window.Values!;
        var attackerId = Text(values.GetValueOrDefault("attack.attacker"));
        var weaponCardId = Text(values.GetValueOrDefault("attack.weaponCardId"));
        var weaponOwnedCardId = Text(values.GetValueOrDefault("attack.weaponOwnedCardId"));
        var targetId = Text(values.GetValueOrDefault("attack.target"));
        var targetKind = Text(values.GetValueOrDefault("attack.targetKind"));
        var participants = attackWindow ? board.Figures.Where(figure => figure.Id == attackerId
            || (targetKind is null or "figure" && figure.Id == targetId)).ToArray() : [];
        var attacker = participants.FirstOrDefault(figure => figure.Id == attackerId);
        var controlled = values.GetValueOrDefault("attack.controlled").ValueKind == JsonValueKind.True;
        var attackSeat = Text(values.GetValueOrDefault("attack.seat"));
        var surgeProvider = !controlled && attacker is not null && trigger.Timing is (RuleTiming.AttackSurgeSpend
            or RuleTiming.AttackSurgeResolve or RuleTiming.AttackSurgeAfter)
            ? BoardActions.CompanionSurgeProvider(board, attacker) : null;
        var includeCopies = rules.Room.Mode == "skirmish" && definitions.Any(e => e.Effect.Source.CommandResponse is not null);
        // 弃牌区只提供本次刚弃的实例，不能唤醒之前弃掉的同名牌。
        var cards = board.Zones.Where(zone => !zone.Disabled && (zone.Kind is "play" or "hand"
                || zone.Kind == "discard" && trigger.Timing == RuleTiming.CardDiscard))
            .SelectMany(zone => (includeCopies && zone.Kind == "hand"
                ? CommandPlay.WithCopies(rules, CommandPlay.PlayableCards(rules, zone)) : CommandPlay.PlayableCards(rules, zone))
                .Where(card => !card.Disabled && card.DefId is not null
                    && (zone.Kind != "discard" || card.Id == window.CardId))
                .Select(card => (Zone: zone, Card: card))).ToLookup(item => item.Card.DefId);
        IReadOnlyList<OwnedCard>? ownedCards = null;
        HashSet<(string Seat, string Name)>? responses = null;

        foreach (var (effect, order) in definitions)
        {
            var onDeclaration = OffersOnDeclaration(effect, trigger.Timing);
            if (window.EffectId is { } selected && selected != effect.Id && !selected.StartsWith(IdPrefix, StringComparison.Ordinal) ||
                effect.Mode == "activated" && window.EffectId is null && window.PurchasedEffectId is null
                    && !offerActivated && !offerActivationChoices && !onDeclaration && effect.Fallback != "manual")
                continue;

            var manual = effect.Fallback == "manual";
            foreach (var source in Sources(effect))
            {
                if ((rules.PreviewAttack?.Seat ?? rules.PreviewCheck?.Seat) is { } previewSeat && source.Seat != previewSeat
                    && (source.Hidden || effect.Visibility is not (null or "all")
                        || source.FigureId is { } holderId && !StoryVisibility.CanSeeFigure(board, holderId, previewSeat)))
                    continue;
                // 借用能力结束后，不能再由刚才的调用者重复触发自己。
                if (trigger.Timing == RuleTiming.EffectAfter && Text(values.GetValueOrDefault("effect.caller")) == source.Id)
                    continue;
                if (attackWindow && board.Attack is { SuppressAttackerAbilities: true } limited
                    && limited.AttackerId == attackerId && source.FigureId == attackerId
                    && effect.Source.Kind is "unit" or "card")
                    continue;
                if (trigger.Timing == RuleTiming.ActivationTurn && source.Seat != window.Seat)
                    continue;
                if (source.FigureId is { } sourceFigureId && IsAbilitySuppressed(board, sourceFigureId, effect.Id))
                    continue;
                var activationChoice = offerActivationChoices && trigger.Timing == RuleTiming.ActivationStart
                    && effect.Mode == "activated";
                if (window.EffectId is { } id && id != effect.Id && id != source.Id)
                    continue;
                if (effect.Cost?.Type == "surge" && !offerActivated && effect.Fallback != "manual"
                    && window.PurchasedEffectId != source.Id)
                    continue;
                if (selectingSight && (source.Seat != window.Seat
                    || source.FigureId is { } holder && holder != attackerId))
                    continue;
                if (interactionBefore && source.Scope != RuleHookScope.Mission
                    && (source.Seat != window.Seat
                        || source.FigureId is { } interactingHolder && interactingHolder != window.FigureId))
                    continue;
                if (diceWindow && (diceRoll is null || !StoryVisibility.CanSeeRoll(board, diceRoll, source.Seat)))
                    continue;
                // 默认只有掷骰棋子及其持牌方响应。显式范围可匹配其他掷骰棋子。
                if ((testWindow || diceWindow) && source.Scope != RuleHookScope.Mission && effect.Source.CommandResponse != "support")
                {
                    var scope = diceWindow ? effect.Source.RollScope : effect.Source.TestScope;
                    if (scope is not null)
                    {
                        if (window.FigureId is not { } roller
                            || !new EffectExecution(rules, new(source, trigger, window)).MatchesFigureScope(scope, roller))
                            continue;
                    }
                    else if (!(source.FigureId is { } roller
                        ? roller == window.FigureId : source.Seat == window.Seat))
                        continue;
                }
                if (attackWindow && effect.Source.AttackScope is { } attackScope)
                {
                    if (!new EffectExecution(rules, new(source, trigger, window))
                        .MatchesAttackScope(attackScope, participants))
                        continue;
                }
                else if (attackWindow && effect.Source.AttackScopes is { } attackScopes
                    && !attackScopes.Any(attackScope => new EffectExecution(rules, new(source, trigger, window))
                        .MatchesAttackScope(attackScope, participants)))
                    continue;
                else if (manual && attackWindow)
                {
                    if (!MatchesManualAttackSource(source))
                        continue;
                }
                else if (effect.Mode == "activated" && !onDeclaration
                    && !(attackWindow || testWindow || diceWindow) && !offerActivated && !activationChoice)
                {
                    if (window.EffectId is null && !offerActivated && window.PurchasedEffectId != source.Id
                        || source.Seat != window.Seat
                        || !effect.Source.DuringAnyActivation && window.FigureId is not null
                            && source.FigureId is not null && source.FigureId != window.FigureId)
                        continue;
                }
                else if (effect.Mode == "activated" && attackWindow && offerActivated
                    && !(source.FigureId is { } figureId
                        ? participants.Any(figure => figure.Id == figureId)
                        : participants.Any(figure => (controlled && figure.Id == attackerId ? attackSeat : figure.Owner) == source.Seat)))
                    continue;
                yield return source;
            }

            bool MatchesManualAttackSource(ActiveEffect source)
            {
                if (source.Scope == RuleHookScope.Mission)
                    return true;
                // 单位来源按参战实例匹配。同一部署组的其他棋子不会各提示一次。
                return source.FigureId is { } figureId
                    ? participants.Any(figure => figure.Id == figureId)
                    : participants.Any(figure => (controlled && figure.Id == attackerId ? attackSeat : figure.Owner) == source.Seat);
            }

            IEnumerable<ActiveEffect> Sources(EffectDef definition)
            {
                var source = definition.Source;
                switch (source.Kind)
                {
                    case "unit":
                        if (definition.Cost?.Type == "surge" && attacker is not null && attacker.UnitDefId != source.Ref
                            && surgeProvider is not null && surgeProvider.UnitDefId == source.Ref && CanUseUnitEffect(surgeProvider))
                        {
                            // 借用的是单位定义。效果和次数都记在实际攻击的同伴上。
                            yield return Entry(attacker.Id, GroupDisplay.InSentence(rules.Room, board, attacker), attacker.Owner, attacker.Id, hidden:
                                !StoryVisibility.CanSeeGroup(board, attacker.GroupId, Opponent(attacker.Owner)));
                        }
                        // 开场收起棋子和转交激活的剧本仍由原英雄触发。普通能力只认在场棋子。
                        var unitMembers = figures[source.Ref];
                        if (trigger.Timing == RuleTiming.MissionStart && definition.Mode == "script"
                            && definition.Operations.Any(op => op.Type is "returnGroup" or "replaceActivation"))
                            unitMembers = unitMembers.Concat(board.Figures.Where(f => f.UnitDefId == source.Ref
                                && board.Story?.HeroGroups.Contains(f.GroupId) == true
                                && f.X is null && !f.Defeated && !f.IsWithdrawn));
                        foreach (var figure in unitMembers.Where(CanUseUnitEffect))
                            yield return Entry(figure.Id, GroupDisplay.InSentence(rules.Room, board, figure), figure.Owner, figure.Id, hidden:
                                !StoryVisibility.CanSeeGroup(board, figure.GroupId, Opponent(figure.Owner)));
                        break;

                        bool CanUseUnitEffect(FigureView figure) => HasUnitAbility(board, figure, definition);
                    case "condition":
                        foreach (var figure in board.Figures.Where(figure => window.Participates(figure) && figure.Conditions.Contains(source.Ref)))
                            yield return Entry(figure.Id, GroupDisplay.InSentence(rules.Room, board, figure), figure.Owner, figure.Id, hidden:
                                !StoryVisibility.CanSeeGroup(board, figure.GroupId, Opponent(figure.Owner)));
                        break;
                    case "card":
                        if (source.CommandAction && values.GetValueOrDefault("card.asAction").ValueKind != JsonValueKind.True)
                            break;
                        if (source.CommandDiscardFor is not null || source.CommandRedrawOnDefeat is not null)
                        {
                            if (rules.Room.Mode != "skirmish" || CommandPlay.DrawBlocked(board))
                                break;
                            string owner;
                            if (source.CommandRedrawOnDefeat is { } tags)
                            {
                                // 击败时棋子可能已清除状态，按离场前的特性和所属座位判断。
                                if (Text(values.GetValueOrDefault("defeat.kind")) != "defeated"
                                    || window.Seat is not ("p1" or "p2")
                                    || Field(trigger.Data, "tags") is not { ValueKind: JsonValueKind.Array } traits
                                    || !traits.EnumerateArray().Any(t => tags.Contains(t.GetString())))
                                    break;
                                owner = window.Seat;
                            }
                            else
                            {
                                if (attacker is null || controlled
                                    || !FigureTags(rules.Room, board, attacker, includeNotes: false).Contains(source.CommandDiscardFor))
                                    break;
                                owner = attacker.Owner;
                            }
                            var discard = board.Zones.Find(z => z.Id == $"{owner}-discard" && !z.Disabled);
                            if (discard is null || !board.Zones.Any(z => z.Id == $"{owner}-hand" && !z.Disabled))
                                break;
                            var command = package.Cards.Single(item => item.Id == source.Ref);
                            foreach (var copy in discard.Cards.Where(card => card.DefId == source.Ref && !card.Disabled
                                && card.FaceUp && card.SecretOwner is null))
                                yield return Entry(copy.Id, ContentName.Display(command.Name, command.NameZh),
                                    owner, source.CommandDiscardFor is null ? null : attackerId, copy.Id);
                            break;
                        }
                        if (source.CommandFollowUp || source.CommandThisRound)
                        {
                            IEnumerable<PlayedCommand> commands = source.CommandThisRound
                                ? board.Effects.RoundCommands : window.Commands ?? [];
                            foreach (var played in commands)
                            {
                                if (played.DefId != source.Ref)
                                    continue;
                                var command = package.Cards.Single(item => item.Id == played.DefId);
                                yield return Entry(played.CardId, ContentName.Display(command.Name, command.NameZh),
                                    played.Seat, played.FigureId, played.CardId) with { CommandTile = played.Tile };
                            }
                            break;
                        }
                        if (source.RoundGrant || source.ActivationGrant)
                        {
                            if (window.FigureId is not { } actorId
                                || board.Figures.Find(item => item.Id == actorId && window.Participates(item)
                                    && !item.IsIncapacitated) is not { } actor)
                                break;

                            var cardDef = package.Cards.Single(item => item.Id == source.Ref);
                            var cardLabel = ContentName.Display(cardDef.Name, cardDef.NameZh);
                            foreach (var grant in board.Effects.RoundActions.Where(item =>
                                         item.EffectId == effect.Id && item.Round == board.Round && item.Seat == actor.Owner))
                            {
                                if (source.ActivationGrant)
                                {
                                    if (grant.ActivationId is null || grant.ActivationId != board.Activation?.Id
                                        || grant.FigureId != actor.Id)
                                        continue;
                                }
                                else
                                {
                                    var holder = Entry(grant.CardId, cardLabel, grant.Seat, cardId: grant.CardId);
                                    if (grant.ActivationId is not null
                                        || !new EffectExecution(rules, new(holder, trigger, window with { FigureId = null }))
                                            .MatchesFigureScope(source.GrantTo!, actor.Id))
                                        continue;
                                }

                                yield return Entry($"{grant.CardId}:{actor.Id}", cardLabel, grant.Seat, actor.Id, grant.CardId,
                                    hidden: !StoryVisibility.CanSeeGroup(board, actor.GroupId, Opponent(actor.Owner)));
                            }
                            break;
                        }
                        foreach (var (zone, card) in cards[source.Ref])
                        {
                            if (zone.Kind == "hand" && card.CommandOriginalDefId is not null && source.CommandResponse is null)
                                continue;
                            if (source.CommandAction && window.CardId != card.Id)
                                continue;
                            var seat = card.SecretOwner ?? (card.OwnedCardId is { } ownedId
                                ? (ownedCards ??= rules.Story?.TryActiveCampaign()?.OwnedCards ?? [])
                                    .FirstOrDefault(item => item.Id == ownedId)?.Seat ?? zone.Owner
                                : zone.Owner);
                            if (seat is not ("p1" or "p2") || window.CardId is { } selectedCard && window.EffectId is not null && selectedCard != card.Id)
                                continue;
                            var def = package.Cards.FirstOrDefault(item => item.Id == card.DefId);
                            // 规则参考手册第 10 页。本关耗尽后不再提供新效果。已付费的效果仍按原续步结清。
                            if (zone.Kind == "play" && (board.Interaction.ExhaustedCardIds.Contains(card.Id)
                                && !(definition.Mode == "triggered" && definition.Cost is null
                                    && RequiresUseRecord(trigger.Timing, definition.Conditions))
                                || def?.SkirmishUpgrade is not null && !card.FaceUp))
                                continue;
                            var label = def is null ? "场上牌" : CommandPlay.PlayLabel(rules, card, def);
                            var hidden = card.SecretOwner is not null || zone.Visibility != "all" || !card.FaceUp;
                            if (source.CommandResponse is { } role)
                            {
                                if (role == "groupEnd")
                                {
                                    if (board.SkirmishSetupCompleted && window.Seat == seat && def is not null
                                        && Text(values.GetValueOrDefault("activation.groupId")) is { } endingId
                                        && board.Groups.Any(g => g.Id == endingId && g.Owner == seat && !g.IsCompanion)
                                        && CommandPlay.CanRespond(rules, zone, card, def, seat, null)
                                        && (responses ??= []).Add((seat, def.Name)))
                                        yield return Entry(card.Id, label, seat, cardId: card.Id, hidden: true);
                                    continue;
                                }
                                if (role == "nonUniqueGroupDefeated")
                                {
                                    // 全组离场后由持牌方响应，不要求场上仍有可用棋子。
                                    if (board.SkirmishSetupCompleted && def is not null
                                        && values.GetValueOrDefault("defeat.lastInGroup").ValueKind == JsonValueKind.True
                                        && Text(values.GetValueOrDefault("defeat.groupId")) is { } lostId
                                        && board.Groups.Find(g => g.Id == lostId && g.Owner == seat && !g.IsCompanion) is { } lost
                                        && !package.Units.Single(u => u.Id == lost.UnitDefId).Unique
                                        && CommandPlay.CanRespond(rules, zone, card, def, seat, null)
                                        && (responses ??= []).Add((seat, def.Name)))
                                        yield return Entry(card.Id, label, seat, cardId: card.Id, hidden: true);
                                    continue;
                                }
                                if (role == "support")
                                {
                                    if (trigger.Timing == RuleTiming.FigureBeforeDefeat
                                        && (values.GetValueOrDefault("defeat.fromDamage").ValueKind != JsonValueKind.True
                                            || !board.Figures.Any(f => f.Id == window.FigureId && f.Owner == seat)))
                                        continue;
                                    RerollWindow? replacement = null;
                                    if (trigger.Timing == RuleTiming.DiceReroll)
                                    {
                                        var changesFace = effect.Operations is [{ Type: "chooseReplacementFace" }];
                                        if (changesFace != (seat == window.Seat))
                                            continue;
                                        if (changesFace)
                                            replacement = trigger.Data!.Value.Deserialize<RerollWindow>(Database.Json);
                                    }
                                    if (trigger.Timing == RuleTiming.ActivationStart
                                        && (board.ActionState.IsInsertedAction || board.Activation is not { } starting
                                            || starting.Id != Text(Field(trigger.Data, "id")) || starting.FigureId != window.FigureId))
                                        continue;
                                    if (trigger.Timing is RuleTiming.ActivationStart or RuleTiming.FigureEnterSpace or RuleTiming.FigureBeforeLeaveSpace
                                        && (window.Seat != Opponent(seat) || window.FigureId is null
                                            || !StoryVisibility.CanSeeFigure(board, window.FigureId, seat)))
                                        continue;
                                    if (def is null || zone.Kind != "hand"
                                        || (testWindow || diceWindow) && !board.Figures.Any(f => f.Id == window.FigureId && f.Owner == seat))
                                        continue;
                                    // 同一张手牌只询问一次。以各候选棋子为来源分别检查距离、视线等条件。
                                    bool MatchesUser(FigureView user)
                                    {
                                        var candidate = new EffectContinuation(Entry(card.Id, label, seat, user.Id, card.Id, hidden: true),
                                            trigger, window);
                                        var execution = new EffectExecution(rules, candidate);
                                        if (!execution.Matches(effect.Conditions))
                                            return false;
                                        // 先按每个使用者检查指定目标能否被攻击，避免第一枚受限的棋子挡住其他人。
                                        if (trigger.Timing is not (RuleTiming.FigureBeforeLeaveSpace or RuleTiming.ActivationStart)
                                            || effect.Operations.FirstOrDefault() is not { Type: "extraAttack" } attack)
                                            return true;
                                        candidate.Steps.Add(new(attack, null));
                                        return execution.HasRequiredAttackCandidate();
                                    }
                                    var users = board.Figures.Where(f => f.Owner == seat && !(controlled && f.Id == attackerId)
                                        && !IsAbilitySuppressed(board, f.Id, effect.Id)
                                        && CommandPlay.CanRespond(rules, zone, card, def, seat, f.Id)
                                        && (replacement is null || new BoardActions(rules.Room, board, seat, default, rules)
                                            .ReplacementDice(replacement, f.Id).Length > 0)
                                        && MatchesUser(f)).Select(f => f.Id).ToArray();
                                    if (users.Length > 0 && (responses ??= []).Add((seat, def.Name)))
                                        yield return Entry(card.Id, label, seat, users[0], card.Id, hidden: true) with { CommandUsers = users };
                                    continue;
                                }
                                var user = role switch
                                {
                                    // 整项主动能力完成后由原使用者响应，不沿用最后一次攻击的参战者。
                                    "afterSpecial" when window.Seat == seat
                                        => board.Figures.Find(f => f.Id == window.FigureId),
                                    "effectUser" when window.Seat == seat
                                        && package.Effects!.Any(d => d.Id == Text(values.GetValueOrDefault("effect.id"))
                                            && d.Source.Kind == "unit" && d.Mode == "activated")
                                        => board.Figures.Find(f => f.Id == Text(values.GetValueOrDefault("effect.figure"))),
                                    "exchange" when window.Seat == seat
                                        && Text(values.GetValueOrDefault("effect.target")) is { } payment
                                        && board.Zones.Any(z => z.Id == $"{seat}-discard" && !z.Disabled
                                            && z.Cards.Any(c => c.Id == payment && c.FaceUp && !c.Disabled && c.SecretOwner is null))
                                        && package.Effects!.Any(d => d.Id == Text(values.GetValueOrDefault("effect.id"))
                                            && d.Completion?.TargetRef == "exchange.payment")
                                        => board.Figures.Find(f => f.Id == Text(values.GetValueOrDefault("effect.figure"))),
                                    // 部署也可能触发推离，只有移动落点允许移动者响应。
                                    "mover" when board.SkirmishSetupCompleted && Text(values.GetValueOrDefault("movement.mode")) == "voluntary"
                                        => board.Figures.Find(f => f.Id == window.FigureId),
                                    "ending" when window.Seat == seat
                                        => board.Figures.Find(f => f.Id == window.FigureId),
                                    "active" when !board.ActionState.IsInsertedAction
                                        && board.Activation is { FigureId: not null } active
                                        && active.Id == Text(Field(trigger.Data, "id")) && active.FigureId == window.FigureId
                                        => board.Figures.Find(f => f.Id == active.FigureId),
                                    "attacker" => attacker,
                                    "defender" => participants.FirstOrDefault(f => f.Id == targetId),
                                    _ => null
                                };
                                if (role == "attacker" && controlled)
                                    continue;
                                // 规则参考手册第 8 页。同名手牌在本窗口只排入一次。
                                if (user is not null && user.Owner == seat && def is not null
                                    && CommandPlay.CanRespond(rules, zone, card, def, seat, user.Id)
                                    && (responses ??= []).Add((seat, def.Name)))
                                    yield return Entry(card.Id, label, seat, user.Id, card.Id, hidden: true);
                                continue;
                            }
                            if (source.SecretAgenda)
                            {
                                if (board.Story is { ResultId: null } && seat == "p1"
                                    && CampaignCards.CanPlaySecretAgenda(board, zone, card))
                                    yield return Entry(card.Id, label, seat, cardId: card.Id, hidden: true);
                                continue;
                            }
                            if (source.GroupAttachment == "available")
                            {
                                if (trigger.Timing is RuleTiming.EffectActivate or RuleTiming.FigureDefeated
                                    && (seat != "p1" || window.FigureId is null || zone.Kind != "hand"
                                        || card.OwnedCardId is null))
                                    continue;
                                if (card.AttachedToGroupId is null && !board.Interaction.ExhaustedCardIds.Contains(card.Id)
                                    && zone.Owner == seat
                                    && (source.GroupAttachmentSeat == "source" || seat == window.Seat)
                                    && (zone.Kind == "play" && card.FaceUp || zone.Kind == "hand"))
                                    yield return Entry(card.Id, label, seat, cardId: card.Id, hidden: hidden);
                                continue;
                            }
                            if (source.GroupAttachment == "attached")
                            {
                                if (zone.Kind != "play" || !card.FaceUp || card.AttachedToGroupId is not { } groupId
                                    || trigger.Timing == RuleTiming.GroupAttached && window.CardId != card.Id
                                    || (manual || selectingSight || onDeclaration || effect.Cost?.Type == "surge"
                                        || interactionBefore && effect.Mode == "activated")
                                        && CardLifecycle.UnavailableReason(CampaignCards.Lifecycle(board, zone, card),
                                            source.AllowExhausted) is not null)
                                    continue;

                                var groupOwner = board.Groups.Find(item => item.Id == groupId)?.Owner;
                                var members = board.Figures.Where(item => item.GroupId == groupId
                                    && (groupOwner is null || item.Owner == groupOwner)
                                    && (window.Participates(item) || item.Id == departingFigure));
                                if (attackWindow)
                                {
                                    // 显式范围由外层按每枚来源棋子检查，允许未参战的组员支援友军。
                                    if (source.AttackScope is null && source.AttackScopes is null)
                                        members = members.Where(item => participants.Any(figure => figure.Id == item.Id));
                                }
                                else if (trigger.Timing == RuleTiming.ActivationGroupEnd)
                                {
                                    var actingGroup = Text(Field(trigger.Data, "actingGroupId"))
                                        ?? Text(values.GetValueOrDefault("activation.groupId"));
                                    members = members.Where(item => item.GroupId == actingGroup).Take(1);
                                }
                                else if (window.FigureId is { } actor && trigger.Timing != RuleTiming.GroupAttached
                                    && (source.GrantTo is null || trigger.Timing == RuleTiming.MoveAction))
                                    members = members.Where(item => item.Id == actor);

                                if (source.GrantTo is { } grantTarget)
                                {
                                    var recipients = new HashSet<string>(StringComparer.Ordinal);
                                    foreach (var member in members)
                                    {
                                        var holder = Entry($"{card.Id}:{member.Id}", label, seat, member.Id, card.Id,
                                            hidden || !StoryVisibility.CanSeeGroup(board, groupId, Opponent(seat)));
                                        var grantWindow = window with { FigureId = member.Id };
                                        var execution = new EffectExecution(rules, new(holder, trigger, grantWindow));
                                        foreach (var recipient in board.Figures.Where(item => item.Owner == seat && window.Participates(item)
                                                     && !item.IsIncapacitated
                                                     && CanUseGrant(board, package, definition, card, def, item, grantTarget)
                                                     && execution.MatchesFigureScope(grantTarget, item.Id)))
                                            if (recipients.Add(recipient.Id))
                                                yield return Entry($"{card.Id}:{recipient.Id}", label, seat, recipient.Id, card.Id,
                                                    holder.Hidden || !StoryVisibility.CanSeeGroup(board, recipient.GroupId, Opponent(seat)));
                                    }
                                    continue;
                                }

                                foreach (var member in members)
                                {
                                    // 附属可以由另一方选择。特殊行动仍由实际激活的棋子支付。
                                    var effectSeat = trigger.Timing == RuleTiming.EffectActivate && effect.Mode == "activated"
                                        ? member.Owner : seat;
                                    if (effectSeat != seat && hidden)
                                        continue;
                                    yield return Entry($"{card.Id}:{member.Id}", label, effectSeat, member.Id, card.Id, hidden:
                                        hidden || !StoryVisibility.CanSeeGroup(board, groupId, Opponent(effectSeat)));
                                }
                                continue;
                            }
                            if (zone.Kind is "hand" or "discard" &&
                                (trigger.Timing is not (RuleTiming.CardDraw or RuleTiming.CardDiscard) || card.Id != window.CardId))
                                continue;
                            // 留场的指令牌不能在打出下一张时再次支付附属费用。
                            if (window.CardId != card.Id && (trigger.Timing == RuleTiming.CommandCardPlay && def?.CommandStayInPlay == true
                                || effect.Operations is [{ Type: "attachCommandToEnemyGroup" or "borrowCommand" or "searchCommandByFigureName" }]))
                                continue;
                            if (trigger.Timing == RuleTiming.CommandCardPlay && window.CardId == card.Id
                                && window.FigureId is { } userId)
                            {
                                yield return Entry(card.Id, label, seat, userId, card.Id, hidden);
                                continue;
                            }
                            var holderWeapon = source.WeaponScope is not null;
                            var activeModification = def?.Modification is not null
                                && effect.Mode == "activated" && trigger.Timing == RuleTiming.EffectActivate;
                            var grantAttackDice = source.GrantTo is not null && trigger.Timing == RuleTiming.AttackDicePool;
                            var grantsImmunity = trigger.Timing == RuleTiming.ConditionApplyCheck;
                            var passiveSight = checkingTarget || trigger.Timing == RuleTiming.VisibilityCheck;
                            var checkCard = grantsImmunity || activeModification || holderWeapon || manual || selectingSight || passiveSight
                                || source.GrantTo is not null && trigger.Timing == RuleTiming.ActivationStart
                                || grantAttackDice || onDeclaration || effect.Cost?.Type == "surge"
                                || interactionBefore && effect.Mode == "activated";
                            // 补给和旧快照中的牌可能只靠英雄牌区关联持有者。
                            const string heroZonePrefix = "p2-hero-";
                            var heroId = card.HeroId;
                            var openingCard = trigger.Timing == RuleTiming.MissionStart && effect.Mode == "passive"
                                && zone.Kind == "play" && card.FaceUp && source.GrantTo is null;
                            if ((openingCard || testWindow || diceWindow || interactionBefore || checkCard || source.GrantTo is not null
                                    || attackWindow && (source.AttackScope is not null || source.AttackScopes is not null))
                                && zone.Id.StartsWith(heroZonePrefix, StringComparison.Ordinal))
                                heroId ??= zone.Id[heroZonePrefix.Length..];
                            if (checkCard)
                            {
                                if (zone.Kind != "play" || zone.Owner != seat || !card.FaceUp
                                    || (holderWeapon || !passiveSight)
                                        && CardLifecycle.UnavailableReason(CampaignCards.Lifecycle(board, zone, card),
                                            grantsImmunity || source.AllowExhausted) is not null)
                                    continue;

                                if (heroId is not null && zone.Id != heroZonePrefix + heroId)
                                    continue;
                            }
                            var hero = heroId is null ? null : board.Groups.Find(group =>
                                (group.HeroId ?? board.Story?.HeroIdsByGroup.GetValueOrDefault(group.Id)) == heroId);
                            // 开场常驻牌跟随持有人。棋子不部署时仍结算一次，不把它加入普通能力的在场名单。
                            var figure = hero is null ? null : board.Figures.Find(item => item.GroupId == hero.Id
                                && (window.Participates(item) || openingCard && board.Story?.HeroGroups.Contains(item.GroupId) == true
                                    && item.X is null && !item.Defeated && !item.IsWithdrawn));
                            if (source.GrantTo is { } grant)
                            {
                                if (zone.Kind != "play" || !card.FaceUp || card.SecretOwner is not null
                                    || grantAttackDice && (attackSeat != seat || attackerId != window.FigureId)
                                    || window.FigureId is not { } recipientId || heroId is not null && figure is null
                                    || board.Figures.Find(item => item.Id == recipientId && window.Participates(item)
                                        && (item.Owner == seat || source.GrantToAnySeat && !hidden && item.Owner == window.Seat)
                                        && !item.IsIncapacitated) is not { } recipient)
                                    continue;
                                var holder = Entry(card.Id, label, seat, figure?.Id, card.Id, hidden);
                                // 公共牌没有持有棋子，不能把待判断的发动者当成持有者。
                                var grantWindow = window with { FigureId = figure?.Id };
                                if (CanUseGrant(board, package, definition, card, def, recipient, grant)
                                    && new EffectExecution(rules, new(holder, trigger, grantWindow)).MatchesFigureScope(grant, recipient.Id))
                                {
                                    // 费用与效果次数都跟实际发动的棋子走。
                                    yield return Entry($"{card.Id}:{recipient.Id}", label, recipient.Owner, recipient.Id, card.Id,
                                        hidden || !StoryVisibility.CanSeeGroup(board, recipient.GroupId, Opponent(recipient.Owner)));
                                }
                                continue;
                            }
                            if (figure is null && (hero is not null
                                || (testWindow || diceWindow || interactionBefore || manual || selectingSight || passiveSight || onDeclaration)
                                    && heroId is not null))
                                continue;
                            if (holderWeapon && (!attackWindow || figure is null || !MatchesHolderRole(figure))
                                || !holderWeapon && def?.Weapon is not null && attackWindow && card.Id != weaponCardId
                                || def?.Modification is not null && !MatchesModification())
                                continue;
                            yield return Entry(card.Id, label, seat, figure?.Id, card.Id, hidden);

                            bool MatchesModification()
                            {
                                if (figure is null || card.AttachedToOwnedCardId is not { } attachedWeapon)
                                    return false;
                                if (attackWindow && !holderWeapon)
                                    return participants.Any(participant => participant.Id == figure.Id)
                                        && (figure.Id != attackerId || attachedWeapon == weaponOwnedCardId);

                                // 跨武器响应和主动行动都要求改装所附武器实际带进本关。
                                return (holderWeapon || activeModification && figure.Id == window.FigureId)
                                    && new BoardActions(rules.Room, board, seat, default).CarriedWeapons(figure)
                                        .Any(weapon => weapon.OwnedCardId == attachedWeapon);
                            }

                            bool MatchesHolderRole(FigureView holder) => source.WeaponScope == "holderAttack"
                                ? holder.Id == attackerId
                                : targetKind == "figure" && holder.Id == targetId;
                        }
                        break;
                    case "scenario" when source.Ref == rules.Room.ScenarioId:
                    case "mission" when source.Ref == (board.Story?.MissionId ?? rules.Room.MissionId):
                    case "storybook" when source.Ref == board.Story?.StorybookId:
                        if (!source.ActivationActor)
                            yield return Entry(source.Ref, "任务", window.Seat ?? rules.Seat, mission: true);
                        else if (ActionEngine.CurrentFigure(board) is { IsIncapacitated: false } actor
                            && actor.Id == window.FigureId && actor.Owner == window.Seat)
                        {
                            // 仍按任务规则调度。发动、付款和次数沿用当前棋子实例。
                            yield return Entry(actor.Id, "任务", actor.Owner, actor.Id, mission: true);
                        }
                        break;
                }
            }

            ActiveEffect Entry(string instance, string label, string seat, string? figureId = null,
                string? cardId = null, bool hidden = false, bool mission = false)
            {
                if (attackWindow && controlled && figureId is not null && figureId == attackerId && attackSeat is not null)
                    seat = attackSeat;
                return new(InstanceId(package.Id, effect.Id, instance),
                    mission ? RuleHookScope.Mission : seat == "p1" ? RuleHookScope.P1 : RuleHookScope.P2,
                    order, effect, label, seat, figureId, cardId, hidden);
            }
        }
    }

    // 只限制实际使用者。被动保护、友军选中同伴以及点名同伴的授权照常生效。
    private static bool CanUseGrant(BoardState board, PackageDef package, EffectDef effect, CardView card,
        CardDef? definition, FigureView actor, TargetSpec grant)
    {
        if (effect.Mode == "passive" || grant.Selector == "source.companion"
            || grant.Selector?.StartsWith("source.companion.", StringComparison.Ordinal) == true
            || !board.Groups.Any(group => group.Id == actor.GroupId && group.IsCompanion))
            return true;
        if (card.Supply == true || card.SupplyAttachment || definition?.ItemCategory is not null)
            return false;
        var preparation = package.Storybooks.FirstOrDefault(book => book.Id == board.Story?.StorybookId)?.Preparation;
        return preparation?.Decks.Any(deck => (deck.Kind is "heroClass" or "commanderClass" or "shop")
            && deck.CardIds.Contains(card.DefId!)) != true;
    }

    internal static bool HasUnitAbility(BoardState board, FigureView figure, EffectDef definition)
    {
        var face = definition.Source.Face ?? (definition.Fallback == "manual" ? LegacyUnitFace(definition) : null);
        return (face is null || figure.IsWounded == (face == "wounded"))
            && board.Story?.GroupStats.GetValueOrDefault(figure.GroupId)?.SuppressedEffectIds?.Contains(definition.Id) != true;
    }

    private static string? LegacyUnitFace(EffectDef effect)
    {
        // 旧内容导出用 draft-序号-单位编号，负伤面编号多一个 -wounded 后缀。
        const string prefix = "draft-";
        if (!effect.Id.StartsWith(prefix, StringComparison.Ordinal))
            return null;
        var index = effect.Id.IndexOf('-', prefix.Length);
        if (index < 0 || !int.TryParse(effect.Id.AsSpan(prefix.Length, index - prefix.Length), out _))
            return null;
        var suffix = effect.Id[(index + 1)..];
        if (suffix == effect.Source.Ref + "-wounded")
            return "wounded";
        return suffix == effect.Source.Ref ? "healthy" : null;
    }

    internal static bool InPlay(FigureView figure) => !figure.Defeated && !figure.IsWithdrawn
        && figure.X.HasValue && figure.Y.HasValue;

    internal static string[] FigureTags(RoomState room, BoardState board, FigureView figure, bool includeNotes = true) =>
        SkirmishAttachments.GroupTags(room, board, figure.Owner, figure.GroupId, FigureTags(room.Package, figure, includeNotes));

    // 实例上的临时特性不改部署组或其他同名棋子。指令牌使用资格仍不解析旧备注。
    internal static string[] FigureTags(PackageDef package, FigureView figure, bool includeNotes = true)
    {
        var printed = includeNotes ? UnitTags(package, figure.UnitDefId)
            : package.Units.Single(unit => unit.Id == figure.UnitDefId).Tags ?? [];
        if (figure.Conditions.Length == 0)
            return printed;
        return printed.Union(package.Conditions.Where(c => c.GrantedTags is not null && figure.Conditions.Contains(c.Id))
            .SelectMany(c => c.GrantedTags!)).ToArray();
    }

    internal static string[] UnitTags(PackageDef package, string unitDefId)
    {
        var unit = package.Units.FirstOrDefault(unit => unit.Id == unitDefId);
        // 旧内容包把特性写在备注中，效果仍可以引用这些标签。
        var notes = (unit?.Notes ?? "")
            .Split([',', '，', ';', '；'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return unit?.Tags is { } tags ? notes.Union(tags).ToArray() : notes;
    }

    internal static string Opponent(string seat) => seat == "p1" ? "p2" : "p1";
}

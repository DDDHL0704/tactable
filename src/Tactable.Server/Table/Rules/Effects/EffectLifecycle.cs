using System.Text.Json;
using Tactable.Server.Storage;

namespace Tactable.Server.Table.Rules.Effects;

internal static partial class EffectRuntime
{
    internal static void AfterOperation(RuleBatchContext rules, string operation, OperationInput input, ActivationView? action)
    {
        // 剧本也可监听休息完成，即使内容包没有结构化效果。
        if (operation != "card.move" && rules.Room.Package.Effects is not { Length: > 0 } && (operation != "figure.rest" || rules.Story is null))
            return;
        var actor = action?.FigureId;
        if (actor is null && (operation is "figure.rest" or "door.toggle"
            || operation == "token.interact" && rules.Room.FreeSetup))
            actor = input.OptionalText("figureId");
        switch (operation)
        {
            case "activation.setActions":
                rules.Board.ActionState = rules.Board.ActionState with { GrantedActions = 0, RestrictedActions = [] };
                break;
            case "action.move" when actor is not null:
                Enqueue(rules, RuleTiming.MoveAction, $"move:{rules.Sequence}",
                    new(rules.Seat, actor, Values: Fields(("movement.figure", actor))));
                break;
            case "figure.rest":
                Enqueue(rules, RuleTiming.RestAfter, $"rest:{rules.Sequence}",
                    new(rules.Seat, actor, Values: Fields(("rest.figure", actor))));
                break;
            case "token.interact" when actor is not null:
            case "door.toggle" when actor is not null:
                Enqueue(rules, RuleTiming.InteractAfter, $"interact:{rules.Sequence}", new(rules.Seat, actor,
                    Values: Fields(("interact.target", input.OptionalText("tokenId") ?? input.OptionalText("doorId")))));
                break;
            case "card.draw":
                var from = rules.Room.Board.Zones.Single(zone => zone.Id == input.Text("fromZoneId"));
                var to = rules.Board.Zones.Single(zone => zone.Id == input.Text("toZoneId"));
                // 抽牌替换尚未确认时不发抽牌事件，实际入手后由替换流程发出。
                var drawn = from.Cards.Take(input.Int("count")).Where(c => to.Cards.Any(t => t.Id == c.Id)).ToArray();
                for (var i = 0; i < drawn.Length; i++)
                {
                    var card = drawn[i];
                    rules.Board.Effects.CardOrigins.TryAdd(card.Id, new(from.Id, i, card.SecretOwner));
                    EnqueueDraw(rules, $"draw:{rules.Sequence}:{i}", to.Owner ?? rules.Seat, card.Id, from.Id);
                }
                break;
            case "card.move":
                var cardId = input.Text("cardId");
                var previousZone = rules.Room.Board.Zones.Single(zone => zone.Cards.Any(card => card.Id == cardId));
                var destination = rules.Board.Zones.Single(zone => zone.Id == input.Text("toZoneId"));
                var moved = destination.Cards.Single(card => card.Id == cardId);
                if (moved.Supply == true && destination.Kind == "discard")
                    EnqueueDiscard(rules, "p2", moved, previousZone.Id, logSupply: false);
                else if (EnqueueCardMove(rules, previousZone, destination, moved))
                    CommandPlay.OfferCancel(rules, destination.Owner!, moved);
                break;
        }
    }

    internal static void EnqueueDraw(RuleBatchContext rules, string drawEvent, string seat, string cardId, string deckId)
    {
        // 同一次抽牌及其替代抽牌中，同一张牌实例只触发一次。
        var window = new EffectWindow(seat, CardId: cardId, Values: Fields(("card.id", cardId), ("card.deck", deckId)), DrawEvent: drawEvent);
        var key = $"{drawEvent}:{cardId}";
        if (deckId != CampaignSupply.ZoneId || rules.Board.Zones.Find(zone => zone.Kind == "play"
            && zone.Cards.Any(c => c.Id == cardId && c.Supply == true)) is not { } hero)
        {
            Enqueue(rules, RuleTiming.CardDraw, key, window);
            return;
        }

        // 直接抽牌的替换窗口结束前，第一张也可能被放回牌底。
        var index = hero.Cards.FindIndex(card => card.Id == cardId);
        var card = hero.Cards[index];
        var data = JsonSerializer.SerializeToElement(window, Database.Json);
        var mayReplace = Discover(rules, new(RuleTiming.CardDraw, key, data, rules.Seat)).Any(source =>
            source.Definition.Operations.Any(op => op.Type == "chooseSupplyPair"
                || op.Arguments?.Values.Any(ContainsSupplyPair) == true));
        if (rules.Enqueue(RuleTiming.CardDraw, key, data, mayReplace ? CampaignSupply.FinishDraw : null) && mayReplace)
            hero.Cards[index] = card with { SecretOwner = "p2" };
        else
            CampaignSupply.LogClaim(rules, hero, card);
    }

    // 分支中也能嵌套二选一。
    private static bool ContainsSupplyPair(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Array => value.EnumerateArray().Any(ContainsSupplyPair),
        JsonValueKind.Object => Text(Field(value, "type")) == "chooseSupplyPair"
            || value.EnumerateObject().Any(item => ContainsSupplyPair(item.Value)),
        _ => false
    };

    internal static bool EnqueueCardMove(RuleBatchContext rules, ZoneState from, ZoneState to, CardView card,
        string? userFigureId = null, bool asCommandAction = false)
    {
        if (from.Id.StartsWith("p2-hero-", StringComparison.Ordinal) || to.Id.StartsWith("p2-hero-", StringComparison.Ordinal))
            SyncEquipment(rules.Room, rules.Board, to, card);
        if (to.Kind == "discard")
            EnqueueDiscard(rules, to.Owner ?? rules.Seat, card, from.Id);
        if (rules.Room.Mode != "skirmish" || from.Kind != "hand" || to.Kind != "play"
            || from.Owner is not { } seat || to.Owner != seat || to.Visibility != "all"
            || !card.FaceUp || card.SecretOwner is not null || card.Disabled
            || !rules.Room.Package.Cards.Any(definition => definition.Id == card.DefId && definition.Deck == "command"))
            return false;

        var window = CommandPlayWindow(rules.Board, seat, card.Id, userFigureId, asCommandAction);
        rules.Board.Effects.LastCommandPlayRound[seat] = rules.Board.Round;
        Enqueue(rules, RuleTiming.CommandCardPlay, $"command-play:{rules.Sequence}:{card.Id}", window);
        return true;
    }

    // 预检与实际出牌共用窗口，预检不能消耗本轮首次出牌。
    internal static EffectWindow CommandPlayWindow(BoardState board, string seat, string id, string? figureId, bool asAction)
    {
        var first = !board.Effects.LastCommandPlayRound.TryGetValue(seat, out var round) || round != board.Round;
        var difference = TrackerValue(board, "vp-p2") + SkirmishBonusPoints.Total(board, "p2")
            - TrackerValue(board, "vp-p1") - SkirmishBonusPoints.Total(board, "p1");
        return new(seat, figureId, CardId: id, Values: Fields(("card.id", id), ("card.playSeat", seat),
            ("card.asAction", asAction), ("card.firstPlayThisRound", first),
            ("card.opponentScoreLead", seat == "p1" ? difference : -difference)));
    }

    internal static void EnqueueDiscard(RuleBatchContext rules, string seat, CardView card, string? fromZoneId, bool logSupply = true)
    {
        if (logSupply && card.Supply == true && fromZoneId?.StartsWith("p2-hero-", StringComparison.Ordinal) == true)
            rules.Log("supply.discard", $"弃置补给牌「{CampaignSupply.Name(rules.Room, card)}」。");
        Enqueue(rules, RuleTiming.CardDiscard, $"discard:{rules.Sequence}:{card.Id}",
            new(seat, CardId: card.Id, Values: Fields(("card.id", card.Id), ("card.deck", fromZoneId),
                ("card.supply", card.Supply == true))));
    }

    // 投影只读房间快照，主动效果仍在执行时重新校验。
    private static readonly RuleHooks ProjectedHooks = new();

    internal static IEnumerable<ActionOptionView> Options(RoomState room, string? seat, ActionContext action)
    {
        if (seat is null || action.Choice is not null
            || action.Phase == "ended" || room.Package.Effects is not { Length: > 0 })
            return [];
        var rules = new RuleBatchContext(room, room.Board, seat, null, ProjectedHooks, new("view"));
        if ((action.ActiveSeat != seat || !CanActivateNormally(rules) && !InOptionalDeployment(rules))
            && (!InFigureActivation(rules) || !room.Package.Effects.Any(effect => effect.Source.DuringAnyActivation)))
            return [];
        return ActivationButtons(rules, action.ActiveSeat == seat).Select(button => button.Option);
    }

    private static IEnumerable<(ActiveEffect Effect, ActionOptionView Option)> ActivationButtons(RuleBatchContext rules, bool acting)
    {
        var trigger = ActivationTrigger(rules, null);
        var buttons = Discover(rules, trigger, offerActivated: true)
            .Where(effect => CanActivate(rules, effect, trigger, inserted: false))
            .Where(effect => acting || effect.Definition.Source.DuringAnyActivation)
            .Select(effect => (Effect: effect, Label: ButtonLabel(effect))).ToArray();
        // 只比较本席此刻能用的按钮，不能让隐藏或不可用的能力影响显示。
        var counts = buttons.CountBy(button => button.Label).ToDictionary();
        return buttons.Select(button =>
        {
            var (effect, label) = button;
            var def = effect.Definition;
            var text = def.TextZh ?? def.Text;
            string? description = def.Source.Kind is "scenario" or "mission" ? text : null;
            if (def.Source.Kind is "unit" or "card")
            {
                var hint = def.Hint?.TextZh ?? def.Hint?.Text;
                description = !string.IsNullOrWhiteSpace(hint) && hint != label ? hint : text;
                if (counts[label] > 1 && description is { Length: > 0 })
                    label = description;
            }
            var (ids, reason) = EffectExecution.OpeningTargets(rules, effect, trigger);
            if (reason is null && EffectExecution.NothingToRecover(rules, effect, trigger))
                description = (description is { Length: > 0 } && description != label ? description + " " : "") + "现在没有可恢复的";
            return (effect, new ActionOptionView(effect.Id, "effect.activate", label, reason is null, reason, ids)
            {
                Description = description is { Length: > 0 } && description != label ? description : null,
                Cost = CostLabel(effect, label),
                CardId = def.Source.Kind == "card" ? effect.CardId : null
            });
        });
    }

    private static string ButtonLabel(ActiveEffect effect)
    {
        var def = effect.Definition;
        if (def.Source.Kind is not ("unit" or "card"))
            return effect.PromptLabel;
        if (!string.IsNullOrWhiteSpace(def.NameZh))
            return def.NameZh.Trim();
        if (!string.IsNullOrWhiteSpace(def.Name))
            return def.Name.Trim();
        return def.Source.Kind == "card" ? effect.Label : effect.PromptLabel;
    }

    // 按钮名里已经写了的不重复给。
    private static string? CostLabel(ActiveEffect effect, string label)
    {
        if (effect.Definition.Cost is not { } cost)
            return null;
        var parts = new List<string>();
        var actions = cost.Actions ?? (cost.Type == "action" ? cost.Amount : 0);
        if (actions > 0)
            parts.Add($"{actions} 个行动");
        if (cost.MovementPoints is > 0)
            parts.Add($"{cost.MovementPoints} 移动点");
        if (cost.Strain is > 0)
            parts.Add($"{cost.Strain} 疲劳");
        return parts.Count == 0 || parts.All(part => label.Contains(part, StringComparison.Ordinal))
            ? null : string.Join("、", parts);
    }

    internal static IEnumerable<(ActiveEffect Effect, string[]? Targets)> AvailableInsertedActivations(
        RuleBatchContext rules, string seat)
    {
        var preview = new RuleBatchContext(rules.Room, rules.Board, seat, null, ProjectedHooks, new("inserted-action"));
        return AvailableEffects(preview, inserted: true);
    }

    // 秘密议程不算，否则激活迟迟不结束会让对方猜到手里有牌可用。
    internal static bool HasPublicActivation(RoomState room, BoardState board, string seat) =>
        room.Package.Effects is { Length: > 0 }
        && AvailableActivations(new(room, board, seat, null, ProjectedHooks, new("activation-end")))
            .Any(effect => !effect.Definition.Source.SecretAgenda);

    internal static IEnumerable<ActiveEffect> AvailableActivations(RuleBatchContext rules) =>
        AvailableEffects(rules, inserted: false).Select(item => item.Effect);

    private static IEnumerable<(ActiveEffect Effect, string[]? Targets)> AvailableEffects(RuleBatchContext rules, bool inserted)
    {
        var trigger = ActivationTrigger(rules, null, inserted);
        foreach (var effect in Discover(rules, trigger, offerActivated: true))
        {
            if (!CanActivate(rules, effect, trigger, inserted))
                continue;
            var (ids, reason) = EffectExecution.OpeningTargets(rules, effect, trigger);
            if (reason is null)
                yield return (effect, ids);
        }
    }

    private static RuleTrigger ActivationTrigger(RuleBatchContext rules, string? id, bool inserted = false)
    {
        var figure = inserted || CanActivateNormally(rules) || InFigureActivation(rules)
            ? ActionEngine.CurrentFigure(rules.Board) : null;
        var window = new EffectWindow(rules.Seat, figure?.Id, EffectId: id);
        if (figure is not null)
        {
            var group = rules.Board.Groups.Single(item => item.Id == figure.GroupId);
            window = window with
            {
                Values = Fields(("activation.figure", figure.Id), ("activation.seat", figure.Owner),
                    ("activation.groupId", group.Id), ("activation.hero", FigureDamage.IsHero(rules.Room, rules.Board, figure)),
                    ("activation.damage", figure.Damage), ("activation.tokens", group.ActivationTokens))
            };
        }
        return new(RuleTiming.EffectActivate, $"effect:{rules.Sequence}",
            JsonSerializer.SerializeToElement(window, Database.Json), rules.Seat);
    }

    internal static bool InOptionalDeployment(RuleBatchContext rules)
    {
        if (rules.Seat != "p1" || rules.Room.Mode != "campaign"
            || rules.Board.Story is not { ResultId: null } story)
            return false;
        return story.DeploymentWindowOpen
            ? story.DeploymentWindow?.OptionalDeployment == true
            : rules.Board.Phase == BoardState.StatusPhase && !story.BlockStatusDeployment;
    }

    private static bool InFigureActivation(RuleBatchContext rules) =>
        rules.Board.Phase == BoardState.ActivationPhase && rules.Board.Story?.DeploymentWindowOpen != true
        && rules.Board.Attack is null && ActionEngine.CurrentFigure(rules.Board) is not null;

    private static bool CanActivateNormally(RuleBatchContext rules) =>
        rules.Board.Phase == BoardState.ActivationPhase && rules.Board.Story?.DeploymentWindowOpen != true
        && (rules.Board.Activation?.Seat ?? BoardActions.ActivationTurn(rules.Board)) == rules.Seat;

    private static bool CanActivate(RuleBatchContext rules, ActiveEffect effect, RuleTrigger trigger, bool inserted)
    {
        if (effect.Definition.Mode != "activated" || effect.Seat != rules.Seat
            || effect.Scope == RuleHookScope.Mission && (effect.Definition.Fallback == "manual"
                || ActionEngine.CurrentFigure(rules.Board)?.Owner != rules.Seat)
            || effect.Definition.Source.SecretAgenda && ActionEngine.CurrentFigure(rules.Board)?.Owner != rules.Seat
            || LimitReached(rules.Board, effect))
            return false;
        var first = effect.Definition.Choices is not { Length: > 0 }
            ? effect.Definition.Operations.FirstOrDefault() : null;
        if (inserted)
        {
            // 只列出由行动棋子支付一个行动的特殊行动。
            if (effect.FigureId != rules.Board.Activation?.FigureId
                || EffectExecution.ActionCost(effect.Definition.Cost) != 1 || first?.Type == "deploySeatCompanion")
                return false;
        }
        else if (effect.Definition.Source.DuringAnyActivation)
        {
            // 持牌方只支付牌的费用，激活和行动数仍属于原棋子。
            if (!InFigureActivation(rules))
                return false;
        }
        else if (first?.Type == "deploySeatCompanion" ? !InOptionalDeployment(rules) : !CanActivateNormally(rules))
            return false;
        // 激活中只列行动棋子自己的能力。发动时也这样查，列出别的棋子的只会被拒。
        else if (effect.FigureId is { } holder && ActionEngine.CurrentFigure(rules.Board) is { } acting && holder != acting.Id)
            return false;

        var state = new EffectContinuation(effect, trigger, ReadWindow(rules, trigger));
        if (first is
                { Type: "place" or "move" or "chooseInteract" or "chooseDoorAction" or "closeDoor" or "openDoor"
                    or "searchSupplyCrate" or "exhaust" or "readyCard" or "extraAttack" or "insertAction" or "attachToGroup" or "deploySeatCompanion" or "deployTemporaryUnit" })
            state.Steps.Add(new(first, null));
        var execution = new EffectExecution(rules, state);
        return execution.CanPayPreviewCosts() && execution.HasRequiredMovementCandidate()
            && execution.HasTemporaryDeploymentCandidate()
            && execution.HasSeatCompanionDeploymentCandidate() && execution.HasRequiredInteractionCandidate()
            && execution.HasRequiredPowerRecipient()
            && execution.HasRequiredAttachmentCandidate() && execution.HasRequiredCardCandidate()
            && execution.Matches(effect.Definition.Conditions)
            && execution.HasRequiredAttackCandidate();
    }

    internal static string Activate(RuleBatchContext rules, string id, bool inserted = false, string? targetId = null)
    {
        if (!inserted && !CanActivateNormally(rules) && !InOptionalDeployment(rules) && !InFigureActivation(rules))
            throw new OperationError("当前不能使用主动效果");
        var trigger = ActivationTrigger(rules, id, inserted);
        var available = Discover(rules, trigger).Where(effect => CanActivate(rules, effect, trigger, inserted)).Take(2).ToArray();
        if (available.Length != 1)
            throw new OperationError("找不到可用的主动效果，请指定场上实例");

        var (targets, reason) = EffectExecution.OpeningTargets(rules, available[0], trigger);
        if (reason is not null)
            throw new OperationError(reason);
        var window = ReadWindow(rules, trigger) with { EffectId = available[0].Id };
        if (targetId is not null)
        {
            if (targets?.Contains(targetId) != true)
                throw new OperationError("请选择这项能力当前可用的目标");
            window.Values!["activation.target"] = JsonSerializer.SerializeToElement(targetId);
        }
        Enqueue(rules, trigger.Timing, trigger.Key, window);
        // 日志可能在双方可见的操作条目中，效果内容由独立日志按座位投影。
        return "使用主动效果";
    }
}

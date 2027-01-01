using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private const string HeroZonePrefix = "p2-hero-";

    private string? CardReference(string? reference) =>
        reference is null or "self" && Source.CardId is { } cardId ? cardId : Reference(reference) ?? Source.CardId;

    private (ZoneState Zone, int Index, CardView Card)? FindCard(string? reference)
    {
        var id = CardReference(reference);
        foreach (var zone in Board.Zones)
        {
            var index = zone.Cards.FindIndex(card => (card.Id == id || card.Id == Source.CardId && card.DefId == id)
                && (CanSeeCard(zone, card) || Board.Effects.CardOrigins.ContainsKey(card.Id)
                    && zone.Owner == Seat && card.SecretOwner is null));
            if (index >= 0 && !zone.Disabled && !zone.Cards[index].Disabled)
                return (zone, index, zone.Cards[index]);
        }
        return null;
    }

    private void LogReadiness(ZoneState zone, CardView card, bool exhausted, bool task = false)
    {
        var first = IsCardIdentityVisible(zone, card, "p1");
        var second = IsCardIdentityVisible(zone, card, "p2");
        if (!first && !second)
            return;
        var audience = first && second ? null : StoryVisibility.Only(first ? "p1" : "p2");
        var definition = rules.Room.Package.Cards.FirstOrDefault(item => item.Id == card.DefId);
        if (definition is null)
            return;
        var label = ContentName.Display(definition.Name, definition.NameZh);
        var summary = BattleReport.Readiness($"「{label}」", exhausted, task);
        var readers = StoryVisibility.Intersect(Audience, audience);
        // 单独横置或重置来源牌时，生效行已经点名。只有受众一致才能把结果写回那一行。
        if (Source.CardId == card.Id && SingleReadiness && readers == Audience)
        {
            completionSummary = summary;
            return;
        }
        rules.Log("effect.result", $"{EffectLabel}，{summary}。", readers,
            summary: summary, resultOrder: ResultOrder(summary));
    }

    private void ExhaustCard()
    {
        if (ArgText("zone") is not null || ArgText("weaponOf") is not null)
        {
            ChooseCardToChangeReadiness(exhausted: true);
            return;
        }
        if (FindCard(ArgText("card")) is not { } entry)
            return;
        if (Arg("forTask").ValueKind == JsonValueKind.True)
        {
            if (CardLifecycle.UnavailableReason(CampaignCards.Lifecycle(Board, entry.Zone, entry.Card)) is null
                && CampaignCards.ExhaustForTask(rules, entry.Card))
            {
                LogReadiness(entry.Zone, entry.Card, true, task: true);
                state.Changed = true;
            }
        }
        else
        {
            entry.Zone.Cards[entry.Index] = entry.Card with { Exhausted = true };
            if (!entry.Card.Exhausted)
                LogReadiness(entry.Zone, entry.Card, true);
            state.Changed = true;
        }
    }

    private void ReadyCard()
    {
        if (ArgText("card") is not { } reference)
        {
            ChooseCardToChangeReadiness(exhausted: false);
            return;
        }

        var id = Reference(reference);
        var zone = Board.Zones.Find(zone => !zone.Disabled && zone.Cards.Any(card => card.Id == id));
        if (zone is null)
            return;
        var index = zone.Cards.FindIndex(card => card.Id == id
            && CardReadinessCandidate(zone, card, Seat, exhausted: false) is not null);
        if (index < 0)
            return;
        zone.Cards[index] = zone.Cards[index] with { Exhausted = false };
        LogReadiness(zone, zone.Cards[index], false);
        state.Changed = true;
    }

    private void ChooseCardToChangeReadiness(bool exhausted)
    {
        var zone = CardReadinessZone();
        if (zone is null)
            return;

        var chooser = CardReadinessChooser(zone);
        var options = CardReadinessOptions(zone, chooser, exhausted);
        var prompt = ArgText("prompt") ?? (exhausted ? "横置哪张牌？" : "重置哪张牌？");
        if (Pick("card", options, prompt, always: true,
                optional: Arg("optional").ValueKind == JsonValueKind.True, choosingSeat: chooser,
                hideOptionCount: PrivateCardSelection(zone)) is not { } selected)
            return;

        var index = zone.Cards.FindIndex(card => card.Id == selected
            && CardReadinessCandidate(zone, card, chooser, exhausted) is not null);
        if (index < 0)
            throw new OperationError("所选牌已不能更改状态");
        zone.Cards[index] = zone.Cards[index] with { Exhausted = exhausted };
        LogReadiness(zone, zone.Cards[index], exhausted);
        if (ArgText("storeAs") is { } key)
            state.Values[key] = JsonSerializer.SerializeToElement(selected);
        state.Changed = true;
        Insert(Read<EffectOp[]>("onSuccess") ?? []);
    }

    internal bool HasRequiredCardCandidate() => state.Steps.FirstOrDefault()?.Operation.Type switch
    {
        "exhaust" => ArgText("weaponOf") is null || Arg("optional").ValueKind == JsonValueKind.True
            || CardReadinessOptions(exhausted: true).Length > 0,
        "readyCard" => Arg("requireCandidate").ValueKind != JsonValueKind.True
            || HasOpeningReadinessOption(),
        _ => true
    };

    internal static bool IsCardReadinessChoice(EffectOp operation) =>
        operation.Type is "exhaust" or "readyCard" && operation.Arguments is { } args
        && (args.ContainsKey("zone") || args.ContainsKey("weaponOf"));

    private string CardReadinessChooser(ZoneState zone) => ArgText("chooser") switch
    {
        "p1" => "p1",
        "p2" => "p2",
        _ => zone.Owner ?? Seat
    };

    internal bool CanSkipCardReadiness() =>
        Definition.Cost is null && state.Steps.Count == 1 && IsCardReadinessChoice(Step.Operation)
        && Arg("optional").ValueKind == JsonValueKind.True
        && CardReadinessZone() is { } zone && CardReadinessChooser(zone) == Source.Seat;

    internal bool HasOpeningCardCandidate()
    {
        // 暗议程先由持牌方确认是否打出，不能用后面的选牌结果改变这个窗口。
        if (Definition.OrderBy != "controller" || Definition.Source.SecretAgenda
            || state.Steps.Count == 0 || !IsCardReadinessChoice(Step.Operation))
            return HasRequiredCardCandidate();
        // 有独立后续步骤时，只有明确要求首步候选的重置才会挡住整个效果。
        if (state.Steps.Count > 1)
            return Step.Operation.Type != "readyCard" || HasRequiredCardCandidate();
        return HasOpeningReadinessOption();
    }

    private bool HasOpeningReadinessOption()
    {
        // 不能从主动按钮或排序列表推知另一席是否有可选的暗牌。
        var zone = CardReadinessZone();
        return zone is not null && (CardReadinessChooser(zone) != Source.Seat
            || CardReadinessOptions(zone, Source.Seat, exhausted: Step.Operation.Type == "exhaust").Length > 0);
    }

    internal bool HasRequiredCardChoiceCandidates()
    {
        var operations = Definition.Operations ?? [];
        for (var i = 0; i < operations.Length; i++)
        {
            var operation = operations[i];
            if (!IsCardReadinessChoice(operation))
                continue;
            var args = operation.Arguments!;
            var requiredOpening = i == 0 && operation.Type == "readyCard"
                && args.GetValueOrDefault("requireCandidate").ValueKind == JsonValueKind.True;
            if (!requiredOpening && args.GetValueOrDefault("optional").ValueKind == JsonValueKind.True)
                continue;

            var preview = new EffectContinuation(Source, state.Trigger, state.Window);
            preview.Steps.Add(new(operation, null));
            var readiness = new EffectExecution(rules, preview);
            if (requiredOpening ? !readiness.HasOpeningReadinessOption()
                : readiness.CardReadinessOptions(exhausted: operation.Type == "exhaust").Length == 0)
                return false;
        }
        return true;
    }

    private ZoneState? CardReadinessZone()
    {
        var zoneId = CardZoneReference(ArgText("zone"));
        if (ArgText("weaponOf") is { } holder)
        {
            var holderId = Reference(holder);
            var figure = Board.Figures.Find(item => item.Id == holderId);
            zoneId = figure is not null && FigureDamage.IsHero(rules.Room, Board, figure)
                ? HeroPlayZone(Board, figure.GroupId) : null;
        }
        return Board.Zones.Find(zone => zone.Id == zoneId && !zone.Disabled);
    }

    private ChoiceOptionView[] CardReadinessOptions(bool exhausted)
    {
        var zone = CardReadinessZone();
        if (zone is null)
            return [];

        return CardReadinessOptions(zone, CardReadinessChooser(zone), exhausted);
    }

    private ChoiceOptionView[] CardReadinessOptions(ZoneState zone, string chooser, bool exhausted)
    {
        // 牌堆分类读取当前战役的整备定义，场上牌区还可能混有其他来源的牌。
        HashSet<string>? deckCards = null;
        if (ArgText("deckKind") is { } deckKind)
        {
            var book = rules.Room.Package.Storybooks.FirstOrDefault(item => item.Id == Board.Story?.StorybookId);
            deckCards = (book?.Preparation?.Decks ?? []).Where(deck => deck.Kind == deckKind)
                .SelectMany(deck => deck.CardIds).ToHashSet();
        }
        return zone.Cards.Where(card => deckCards is null || card.DefId is { } id && deckCards.Contains(id))
            .Select(card => (Card: card, Definition: CardReadinessCandidate(zone, card, chooser, exhausted)))
            .Where(item => item.Definition is not null)
            .Select(item => new ChoiceOptionView(item.Card.Id,
                ContentName.Display(item.Definition!.Name, item.Definition.NameZh)))
            .ToArray();
    }

    private string? CardZoneReference(string? reference) => reference == "source.cardZone"
        ? Board.Zones.Find(zone => zone.Cards.Any(card => card.Id == Source.CardId))?.Id
        : Reference(reference);

    private CardDef? CardReadinessCandidate(ZoneState zone, CardView card, string seat, bool exhausted)
    {
        if (card.Exhausted == exhausted || card.Disabled || card.Supply == true
            || Board.Interaction.ExhaustedCardIds.Contains(card.Id))
            return null;
        if (!IsCardIdentityVisible(zone, card, seat))
            return null;
        var definition = rules.Room.Package.Cards.FirstOrDefault(item => item.Id == card.DefId);
        if (ArgText("weaponOf") is not null
            && (!card.FaceUp || card.OwnedCardId is null || definition?.Weapon is not { } weapon
                || ArgText("weaponType") is { } weaponType && weapon.Attack.Type != weaponType))
            return null;
        var deck = ArgText("deck");
        var cost = Arg("cost");
        return definition is not null && (deck is null || definition.Deck == deck)
            && (cost.ValueKind == JsonValueKind.Undefined || definition.Cost == cost.GetInt32())
            ? definition : null;
    }

    // 这些选项只以 id 续跑，没有携带 CardId。筛选后的张数也不能公开。
    private static bool PrivateCardSelection(ZoneState zone) =>
        zone.Visibility != "all" || zone.Cards.Any(card => card.SecretOwner is not null);

    // 待选与桌面投影使用同样的牌面可见条件。
    internal static bool IsCardIdentityVisible(ZoneState zone, CardView card, string seat) =>
        (card.SecretOwner is null || card.SecretOwner == seat)
        && (zone.Visibility == "all" || zone.Visibility == "owner" && zone.Owner == seat
            || card.FaceUp && card.SecretOwner is null);

    private void DiscardSupplyDraw()
    {
        if (state.Trigger.Timing != RuleTiming.SupplyDraw || state.Window.CardId is not { } id)
            return;
        // 只能拦截窗口绑定的补给实例。
        var zone = Board.Zones.Find(zone => zone.Kind == "play" && zone.Owner == "p2"
            && zone.Cards.Any(card => card.Id == id && card.Supply == true));
        if (zone is null)
            return;
        var index = zone.Cards.FindIndex(card => card.Id == id);
        var card = zone.Cards[index];
        var discard = Board.Zones.Single(zone => zone.Id == "p2-discard");
        zone.Cards.RemoveAt(index);
        discard.Cards.Add(card);
        rules.MoveCard(zone, discard, card, card, Audience);
        EffectRuntime.EnqueueDiscard(rules, "p2", card, zone.Id);
        state.Changed = true;
    }

    private void BorrowCommand()
    {
        var options = CommandPlay.LoanCandidates(rules.Room, rules.Board, Seat).Select(card =>
        {
            var def = rules.Room.Package.Cards.Single(d => d.Id == card.DefId);
            return new ChoiceOptionView(card.Id, ContentName.Display(def.Name, def.NameZh));
        }).ToArray();
        if (Pick("borrowCommand", options, "本轮借用哪张指令牌一次？") is not { } id)
            return;
        Board.Effects.CommandLoans.Add(new(Seat, id));
        state.Changed = true;
    }

    private void DiscardCard()
    {
        if (FindCard(ArgText("card")) is not { } entry || entry.Card.SupplyAttachment)
            return;
        var destination = Board.Zones.Find(zone => zone.Id == (Reference(ArgText("destination")) ??
            $"{entry.Card.CommandReturnSeat ?? entry.Zone.Owner ?? Seat}-discard")) ?? throw new OperationError("找不到效果的弃牌区");
        Remember(entry.Zone, entry.Index, entry.Card);
        entry.Zone.Cards.RemoveAt(entry.Index);
        var discarded = entry.Card with
        {
            DefId = entry.Card.CommandOriginalDefId ?? entry.Card.DefId, CommandOriginalDefId = null,
            FaceUp = destination.Visibility == "all", AttachedToGroupId = null, CommandAttachment = false, CommandReturnSeat = null
        };
        destination.Cards.Add(discarded);
        rules.MoveCard(entry.Zone, destination, entry.Card, discarded, Audience);
        if (destination.Kind == "discard")
            EffectRuntime.EnqueueDiscard(rules, destination.Owner ?? Seat, discarded, entry.Zone.Id);
        state.Changed = true;
    }

    private void MoveCard()
    {
        if (FindCard(ArgText("card")) is not { } entry)
            return;

        var destinationReference = ArgText("destination");
        var destinationId = CardZoneReference(destinationReference) ?? Reference(destinationReference) ?? destinationReference;
        if (Arg("destinationHero").ValueKind != JsonValueKind.Undefined)
        {
            string? HeroZone(FigureView figure) => HeroPlayZone(Board, figure.GroupId);
            var hero = Target("destinationHero", item => item.Figure is { } figure
                && HeroZone(figure) is { } zoneId && zoneId != entry.Zone.Id)?.Figure;
            if (hero is null)
                return;
            destinationId = HeroZone(hero);
        }

        var destination = Board.Zones.Find(zone => zone.Id == destinationId && !zone.Disabled)
            ?? throw new OperationError("找不到效果的目标牌区");
        if (destination == entry.Zone)
            throw new OperationError("效果移动牌不能使用相同牌区");

        Remember(entry.Zone, entry.Index, entry.Card);
        entry.Zone.Cards.RemoveAt(entry.Index);
        var moved = entry.Card with
        {
            FaceUp = destination.Visibility == "all",
            SecretOwner = HiddenOwner(destination, entry.Card),
            AttachedToGroupId = null
        };
        if (moved.Supply == true)
        {
            // 直接转交不重置横置和标记。只有从弃牌堆取回才重置横置。
            if (destination.Id.StartsWith(HeroZonePrefix, StringComparison.Ordinal))
                moved = moved with
                {
                    HeroId = destination.Id[HeroZonePrefix.Length..],
                    Exhausted = entry.Zone.Kind != "discard" && entry.Card.Exhausted
                };
        }
        destination.Cards.Add(moved);
        rules.MoveCard(entry.Zone, destination, entry.Card, moved, Audience, position: "bottom");
        EffectRuntime.EnqueueCardMove(rules, entry.Zone, destination, moved);
        // 从弃牌堆抽回才是一次新抽牌。英雄之间转交同一实例不能再次触发。
        if (moved.Supply == true && entry.Zone.Kind == "discard"
            && destination.Id.StartsWith(HeroZonePrefix, StringComparison.Ordinal))
        {
            rules.Log("supply.recover", $"取回补给牌「{CampaignSupply.Name(rules.Room, moved)}」。");
            EffectRuntime.EnqueueDraw(rules, $"recover:{state.Trigger.Key}:{Source.Id}:{state.StepsRun}",
                "p2", moved.Id, entry.Zone.Id);
        }
        state.Changed = true;
    }

    private static string? HeroPlayZone(BoardState board, string groupId)
    {
        var heroId = board.Groups.Find(group => group.Id == groupId)?.HeroId
            ?? board.Story?.HeroIdsByGroup.GetValueOrDefault(groupId);
        return heroId is null ? null : board.Zones.Find(zone => zone.Id == $"p2-hero-{heroId}" && !zone.Disabled)?.Id;
    }

    private ZoneState? OwnedCardZone(string key)
    {
        var reference = ArgText(key);
        var id = reference is "owner.hand" or "owner.discard" or "owner.deck" or "owner.play"
            ? $"{Seat}-{reference[6..]}"
            : CardZoneReference(reference);
        return Board.Zones.Find(zone => zone.Id == id && zone.Owner == Seat && !zone.Disabled);
    }

    private void ChooseMoveCard()
    {
        var source = OwnedCardZone("zone");
        var destination = OwnedCardZone("destination");
        var shuffle = Read<bool>("shuffle");
        if (source is null || destination is null || source == destination || shuffle && destination.Kind != "deck")
            return;

        var deck = ArgText("deck");
        var options = (from card in source.Cards
                       where !card.Disabled && card.Supply != true && !card.SupplyAttachment
                           && card.AttachedToGroupId is null && IsCardIdentityVisible(source, card, Seat)
                       join definition in rules.Room.Package.Cards on card.DefId equals definition.Id
                       where deck is null || definition.Deck == deck
                       select new ChoiceOptionView(card.Id, ContentName.Display(definition.Name, definition.NameZh))).ToArray();
        if (Pick("chooseMoveCard", options, ArgText("prompt")!, always: true, optional: Read<bool>("optional"),
                hideOptionCount: PrivateCardSelection(source)) is not { } selected)
            return;

        MoveSelectedCard(source, destination, selected, shuffle);
    }

    // 与 ZoneState.View 一致，暗手牌可数牌背，保密牌和未公开的组队区连张数也不显示。
    private bool CountVisible(CardView card) =>
        Board.SkirmishReadySeats is null && card.SecretOwner is null && !card.SupplyAttachment;

    private void LogCards(string owner, int count, bool draw, bool command, bool visible, bool top = false)
    {
        if (count == 0)
            return;
        var summary = BattleReport.Cards(rules.Room.Seats[owner].Label, count, draw, command, top);
        var audience = visible ? null : StoryVisibility.Intersect(Audience, StoryVisibility.Only(owner));
        // 转区公开不代表来源公开。不能借此把对方的私有能力名带进战报。
        var text = visible && Audience is not (null or "all") ? summary : $"{EffectLabel}，{summary}";
        rules.Log("effect.result", text + "。", audience, summary: summary, resultOrder: ResultOrder(summary));
    }

    private void MoveSelectedCard(ZoneState source, ZoneState destination, string selected, bool shuffle)
    {
        var index = source.Cards.FindIndex(card => card.Id == selected);
        var moving = source.Cards[index];
        Remember(source, index, moving);
        source.Cards.RemoveAt(index);
        // 公开弃牌后清除手牌的保密归属。洗回牌库时隐藏牌面及位置。
        var moved = moving with
        {
            FaceUp = destination.Visibility == "all",
            SecretOwner = HiddenOwner(destination, moving) is null ? null : Seat
        };
        destination.Cards.Add(moved);
        rules.MoveCard(source, destination, moving, moved, Audience, position: shuffle ? "shuffle" : "bottom");
        if (shuffle)
            ShuffleDeck(destination);
        EffectRuntime.EnqueueCardMove(rules, source, destination, moved);
        if (source.Kind == "hand" && source.Owner is "p1" or "p2" && destination.Kind == "discard")
            LogCards(source.Owner, 1, false, CommandPlay.IsCommand(rules.Room, moved),
                CountVisible(moving) && CountVisible(moved) && destination.Visibility == "all");
        state.Values.Remove("discardedCommand.cost");
        if ((source.Kind == "hand" || state.Steps[0].Operation.Type == "inspectCommandTop")
            && destination.Kind == "discard" && moved.FaceUp
            && rules.Room.Package.Cards.FirstOrDefault(item => item.Id == moved.DefId)
                is { Deck: "command", Cost: { } cost })
            state.Values["discardedCommand.cost"] = JsonSerializer.SerializeToElement(cost);

        state.Changed = true;
        Insert(Read<EffectOp[]>("onSuccess") ?? []);
    }

    private void OfferCommandDiscard()
    {
        if (rules.Room.Mode != "skirmish")
            return;
        var opponent = EffectRuntime.Opponent(Seat);
        var deck = Board.Zones.Find(z => z.Id == $"{opponent}-deck" && z.Owner == opponent && !z.Disabled);
        var discard = Board.Zones.Find(z => z.Id == $"{opponent}-discard" && z.Owner == opponent
            && z.Visibility == "all" && !z.Disabled);
        var count = Number("count", 1);
        // 只允许从顶部连续支付全额。确认前不显示牌名，也不触发抽牌。
        if (deck is null || discard is null || deck.Cards.Count < count
            || deck.Cards.Take(count).Any(card => !UsableCommand(card, opponent)))
        {
            Insert(Read<EffectOp[]>("onFailure") ?? []);
            return;
        }
        var payment = Pick("offerCommandDiscard", [new("pay", $"从牌堆顶弃置 {count} 张指令牌")],
            ArgText("prompt")!, optional: true, choosingSeat: opponent);
        if (rules.IsPaused)
            return;
        if (payment is null)
        {
            Insert(Read<EffectOp[]>("onFailure") ?? []);
            return;
        }
        DiscardTop(deck, discard, count);
        Insert(Read<EffectOp[]>("onSuccess") ?? []);
    }

    private CardDef? UsableCommandDefinition(CardView card, string seat) =>
        !card.Disabled && card.AttachedToGroupId is null && (card.SecretOwner is null || card.SecretOwner == seat)
            ? rules.Room.Package.Cards.FirstOrDefault(def => def.Id == card.DefId && def.Deck == "command") : null;

    private bool UsableCommand(CardView card, string seat) => UsableCommandDefinition(card, seat) is not null;

    private void InspectBothCommandTops()
    {
        if (rules.Room.Mode != "skirmish")
            return;

        // 只在发动者的私有选项中显示牌名。同名牌也要能按来源区分，单边有牌仍可跳过。
        var tops = new List<(ZoneState Deck, ZoneState Discard, ChoiceOptionView Option)>();
        foreach (var seat in new[] { Seat, EffectRuntime.Opponent(Seat) })
        {
            if (FindDeck($"{seat}-deck") is not { } deck || deck.Owner != seat
                || deck.Cards.FirstOrDefault() is not { } card || !UsableCommand(card, seat)
                || Board.Zones.Find(z => z.Id == $"{seat}-discard" && z.Owner == seat
                    && z.Visibility == "all" && !z.Disabled) is not { } discard)
                continue;
            var definition = rules.Room.Package.Cards.Single(def => def.Id == card.DefId);
            var label = seat == Seat ? "己方" : "对方";
            tops.Add((deck, discard, new(card.Id, $"{label} · {ContentName.Display(definition.Name, definition.NameZh)}")));
        }
        if (Pick("inspectBothCommandTops", tops.Select(t => t.Option).ToArray(),
                "看双方指令牌堆顶，要不要弃掉其中一张？", optional: true, hideOptionCount: true) is { } selected)
        {
            var top = tops.Single(t => t.Option.Id == selected);
            DiscardTop(top.Deck, top.Discard, 1);
        }
    }

    private void InspectCommandTop()
    {
        var opponent = EffectRuntime.Opponent(Seat);
        if (rules.Room.Mode != "skirmish" || FindDeck($"{opponent}-deck") is not { } deck
            || Board.Zones.Find(z => z.Id == $"{opponent}-discard" && z.Visibility == "all" && !z.Disabled) is not { } discard)
            return;

        // 只在查看者的待选里列出牌名，未选的牌保持原顺序和保密归属。
        var options = deck.Cards.Take(Number("count", 1)).TakeWhile(card => UsableCommand(card, opponent))
            .Select(card =>
            {
                var definition = rules.Room.Package.Cards.Single(def => def.Id == card.DefId);
                return new ChoiceOptionView(card.Id, ContentName.Display(definition.Name, definition.NameZh));
            }).ToArray();
        var prompt = ArgText("prompt") ?? $"从对方牌堆顶{options.Length}张指令牌中弃掉哪张？";
        if (Pick("inspectCommandTop", options, prompt, hideOptionCount: true) is { } selected)
            MoveSelectedCard(deck, discard, selected, shuffle: false);
    }

    private void DiscardRandomCommands()
    {
        var owner = ArgText("side") == "owner" ? Seat : EffectRuntime.Opponent(Seat);
        if (TryDiscardRandomCommands(owner, Number("count", 1)))
            Insert(Read<EffectOp[]>("onSuccess") ?? []);
    }

    private bool TryDiscardRandomCommands(string owner, int count)
    {
        if (rules.Room.Mode != "skirmish"
            || Board.Zones.Find(z => z.Id == $"{owner}-hand" && !z.Disabled) is not { } hand
            || Board.Zones.Find(z => z.Id == $"{owner}-discard" && z.Visibility == "all" && !z.Disabled) is not { } discard)
            return false;

        var choices = hand.Cards.Where(card => UsableCommand(card, owner)).ToList();
        var before = hand.Cards.Count;
        var visible = true;
        for (var i = 0; i < count; i++)
        {
            if (choices.Count == 0)
                break;
            var index = rules.Room.Next(Board, "discard-command", choices.Count);
            var card = choices[index];
            choices.RemoveAt(index);
            visible &= CountVisible(card);
            Remember(hand, hand.Cards.IndexOf(card), card);
            hand.Cards.Remove(card);
            var moved = card with { FaceUp = true, SecretOwner = null };
            discard.Cards.Add(moved);
            rules.MoveCard(hand, discard, card, moved, Audience);
            EffectRuntime.EnqueueCardMove(rules, hand, discard, moved);
            state.Changed = true;
        }
        var removed = before - hand.Cards.Count;
        LogCards(owner, removed, false, true, visible);
        return removed == count;
    }

    private void RemoveOpponentCommandDiscard()
    {
        var opponent = EffectRuntime.Opponent(Seat);
        if (rules.Room.Mode != "skirmish" || Board.Zones.Find(z => z.Id == $"{opponent}-discard")
            is not { Disabled: false, Visibility: "all" } discard)
            return;

        // 移出游戏不再触发弃牌。只清除实例引用，保留本轮已经打出的效果。
        var ids = discard.Cards.Where(c => c.SecretOwner is null && UsableCommand(c, opponent))
            .Select(c => c.Id).ToHashSet();
        if (ids.Count == 0)
            return;
        foreach (var removed in discard.Cards.Where(c => ids.Contains(c.Id)))
            rules.MoveCard(discard, null, removed, null, Audience);
        discard.Cards.RemoveAll(c => ids.Contains(c.Id));
        Board.Effects.CommandLoans.RemoveAll(loan => ids.Contains(loan.CardId));
        foreach (var id in ids)
        {
            Board.Effects.CardOrigins.Remove(id);
            Board.Interaction.ExhaustedCardIds.Remove(id);
        }
        state.Changed = true;
        rules.Log("effect.execute", $"从对手弃牌区移出 {ids.Count} 张指令牌。", Audience);
    }

    private void DiscardCommandTop()
    {
        if (rules.Room.Mode != "skirmish")
            return;
        var opponent = EffectRuntime.Opponent(Seat);
        if (FindDeck($"{opponent}-deck") is not { } deck
            || Board.Zones.Find(z => z.Id == $"{opponent}-discard" && !z.Disabled && z.Visibility == "all") is not { } discard)
            return;
        var count = deck.Cards.Take(Number("count", 1)).TakeWhile(card => UsableCommand(card, opponent)).Count();
        if (count > 0)
            DiscardTop(deck, discard, count);
    }

    private void DiscardTop(ZoneState deck, ZoneState discard, int count, bool revealed = false)
    {
        for (var i = 0; i < count; i++)
        {
            var card = deck.Cards[0];
            Remember(deck, 0, card);
            deck.Cards.RemoveAt(0);
            var moved = card with { FaceUp = true, SecretOwner = null };
            discard.Cards.Add(moved);
            if (!revealed)
                rules.MoveCard(deck, discard, card, moved, Audience);
            EffectRuntime.EnqueueCardMove(rules, deck, discard, moved);
        }
        if (deck.Owner is "p1" or "p2")
            LogCards(deck.Owner, count, false, true, discard.Visibility == "all" && Board.SkirmishReadySeats is null, top: true);
        state.Changed = true;
    }

    private void ReturnRandomCommand()
    {
        if (rules.Room.Mode != "skirmish")
            return;
        var opponent = EffectRuntime.Opponent(Seat);
        if (FindDeck($"{opponent}-deck") is not { } deck
            || Board.Zones.Find(z => z.Id == $"{opponent}-hand" && !z.Disabled) is not { } hand)
            return;
        var choices = hand.Cards.Where(card => UsableCommand(card, opponent)).ToArray();
        if (choices.Length == 0)
            return;
        var card = choices[rules.Room.Next(Board, "return-command", choices.Length)];
        Remember(hand, hand.Cards.IndexOf(card), card);
        hand.Cards.Remove(card);
        deck.Cards.Insert(0, card with { FaceUp = false, SecretOwner = null });
        rules.MoveCard(hand, deck, card, deck.Cards[0], Audience, position: "top");
        state.Changed = true;
    }

    private void PreventCommands(bool draw)
    {
        if (rules.Room.Mode != "skirmish")
            return;
        if (draw)
            Board.Effects.CommandDrawBlockedRound = Board.Round;
        else
            Board.Effects.CommandPlayBlockedRound[EffectRuntime.Opponent(Seat)] = Board.Round;
        state.Changed = true;
    }

    private void SearchCommandByFigureName()
    {
        if (rules.Room.Mode != "skirmish" || FindDeck(SourceDeckId) is not { } deck
            || Board.Zones.Find(zone => zone.Id == $"{Seat}-hand" && !zone.Disabled) is not { } hand)
            return;

        // 先选棋子，再查私有牌堆。即使没有匹配牌也要洗牌。
        var allies = SkirmishCommandCards.AdjacentAllies(rules, Seat, Source.FigureId)
            .Select(f => new ChoiceOptionView(f.Id, GroupDisplay.InSentence(rules.Room, Board, f, Seat))).ToArray();
        if (Pick("searchAlly", allies, "选哪名相邻友军？") is not { } id)
            return;
        var unit = ActionEngine.Unit(rules.Room, Board.Figures.Single(f => f.Id == id));
        var name = unit.PrintedName ?? unit.Name;
        if (!CommandPlay.DrawBlocked(Board))
        {
            var matches = (from card in deck.Cards
                           where UsableCommand(card, Seat)
                           join def in rules.Room.Package.Cards on card.DefId equals def.Id
                           where def.CommandUser?.UnitName == name
                           select new ChoiceOptionView(card.Id, ContentName.Display(def.Name, def.NameZh))).ToArray();
            if (matches.Length > 0)
            {
                if (Pick("searchCard", matches, "抽取并展示哪张指令牌？", always: true, hideOptionCount: true) is not { } selected)
                    return;
                var index = deck.Cards.FindIndex(c => c.Id == selected);
                var card = deck.Cards[index];
                Remember(deck, index, card);
                deck.Cards.RemoveAt(index);
                hand.Cards.Add(card with { FaceUp = false, SecretOwner = null, Exhausted = false });
                EffectRuntime.EnqueueDraw(rules, $"search:{state.Trigger.Key}:{Source.Id}", Seat, selected, deck.Id);
                var label = matches.Single(option => option.Id == selected).Label;
                rules.Log(RuleTiming.CardDraw, $"抽取并展示指令牌「{label}」",
                    changes: [LogChange.Reveal(card.DefId, "hand") with { FromZoneId = deck.Id }]);
            }
        }
        ShuffleDeck(deck);
        rules.Log("card.shuffle", "洗混指令牌堆");
        state.Changed = true;
    }

    private void ShuffleDeck(ZoneState deck)
    {
        var shuffled = deck.Cards.ToArray();
        rules.Room.Shuffle(Board, deck.Id, shuffled);
        deck.Cards.Clear();
        deck.Cards.AddRange(shuffled);
        rules.ShuffleCards(deck, Audience);
    }

    private (ZoneState Deck, ZoneState Hand)? CommandDrawZones()
    {
        if (rules.Room.Mode != "skirmish" || CommandPlay.DrawBlocked(Board)
            || FindDeck(SourceDeckId) is not { } deck
            || Board.Zones.Find(zone => zone.Id == $"{Seat}-hand" && !zone.Disabled) is not { } hand)
            return null;
        return (deck, hand);
    }

    private (ZoneState Deck, string Name, int Cost)? CommandTop()
    {
        if (rules.Room.Mode != "skirmish" || FindDeck(SourceDeckId) is not { } deck || deck.Owner != Seat
            || deck.Cards.FirstOrDefault() is not { } card
            || UsableCommandDefinition(card, Seat) is not { Cost: int cost } def || cost < 0)
            return null;
        return (deck, ContentName.Display(def.Name, def.NameZh), cost);
    }

    private void RevealCommandForScore()
    {
        // 前一步可能已经从牌堆顶弃牌。直到实际展示才读取顶牌，恢复待选时不重复公开。
        if (CommandTop() is not { } top)
            return;
        var scoreIndex = Board.Trackers.FindIndex(t => t.Id == $"vp-{Seat}");
        if (scoreIndex < 0)
            return;
        var score = Board.Trackers[scoreIndex].Value;
        var cost = top.Cost;
        var label = $"指令牌「{top.Name}」（费用 {cost}）";
        var discard = Board.Zones.Find(z => z.Id == $"{Seat}-discard" && z.Owner == Seat
            && z.Visibility == "all" && !z.Disabled);
        var hand = CommandDrawZones()?.Hand;
        List<ChoiceOptionView> options = [];
        if (hand is not null && score >= cost)
            options.Add(new("draw", $"花{cost}胜利分抽取"));
        if (discard is not null && (long)score + cost <= int.MaxValue)
            options.Add(new("discard", $"弃牌得{cost}胜利分"));
        options.Add(new("return", "放回牌堆顶"));

        const string key = "commandTop";
        if (!state.Selections.ContainsKey(key))
            state.PendingRevealId = rules.ShowCard("effect.result", $"{rules.Room.Seats[Seat].Label}展示{label}。",
                top.Deck.Cards[0].DefId, top.Deck.Id);
        if (Pick(key, options.ToArray(), $"怎么处理{label}？") is not { } action)
            return;
        state.Changed = true;
        var revealId = state.PendingRevealId;
        if (action != "draw")
            rules.FinishReveal(revealId, action == "return" ? "top" : "discard");
        state.PendingRevealId = null;
        if (action == "return")
        {
            state.Details.Add($"将{label}放回牌堆顶。");
            return;
        }
        var draw = action == "draw";
        var updated = ModePreset.SetTracker(rules.Room, Board, scoreIndex, (long)score + (draw ? -cost : cost), rules, BalanceLabel, BalanceAudience, BalanceSourceAudience);
        if (draw)
            DrawCards(top.Deck, hand!, 1, Seat, null, revealId: revealId);
        else
            DiscardTop(top.Deck, discard!, 1, revealed: true);
        state.Details.Add($"{(draw ? "抽取" : "弃置")}{label}，{rules.Room.Seats[Seat].Label} 胜利分 {score} → {updated.Value}。");
    }

    private void DrawCommands()
    {
        if (CommandDrawZones() is not { } zones)
            return;
        var (deck, hand) = zones;
        var prompt = ArgText("discardOnePrompt");
        var discard = Board.Zones.Find(zone => zone.Id == $"{Seat}-discard" && zone.Visibility == "all" && !zone.Disabled);
        if (prompt is not null && discard is null)
            return;

        // 待选恢复时仍在同一步，只从上次抽到的实例中选择，不能再抽一次。
        if (!state.Selections.ContainsKey("drawn:0"))
        {
            var drawn = deck.Cards.Take(Number("count", 1)).TakeWhile(card => UsableCommand(card, Seat)).ToArray();
            if (drawn.Length == 0)
                return;
            if (PauseForCommandSearch(deck, hand, drawn.Length, prompt))
                return;
            for (var i = 0; i < drawn.Length; i++)
                state.Selections[$"drawn:{i}"] = drawn[i].Id;
            DrawCards(deck, hand, drawn.Length, Seat, "owner", allowSearch: false);
        }
        if (prompt is not null)
            DiscardDrawn(hand, discard!, prompt);
    }

    private void DiscardDrawn(ZoneState hand, ZoneState discard, string prompt)
    {
        var options = (from card in hand.Cards
                       where state.Selections.Any(entry => entry.Key.StartsWith("drawn:", StringComparison.Ordinal)
                           && entry.Value == card.Id)
                       join definition in rules.Room.Package.Cards on card.DefId equals definition.Id
                       select new ChoiceOptionView(card.Id, ContentName.Display(definition.Name, definition.NameZh))).ToArray();
        if (Pick("discardDrawn", options, prompt, hideOptionCount: true) is { } selected)
            MoveSelectedCard(hand, discard, selected, shuffle: false);
    }

    // 遭遇战手牌区已隐藏牌面。额外设置保密归属会连对手可见的牌背也隐藏，张数就少了。
    private string? HiddenOwner(ZoneState destination, CardView card) =>
        destination.Visibility != "owner" || rules.Room.Mode == "skirmish" && destination.Kind == "hand"
            && CommandPlay.IsCommand(rules.Room, card) ? null : destination.Owner;

    private void RedrawSourceCommand()
    {
        if (CommandPlay.DrawBlocked(Board)
            || FindCard(null) is not { } entry || entry.Zone.Id != $"{Seat}-discard"
            || Board.Zones.Find(zone => zone.Id == $"{Seat}-hand" && !zone.Disabled) is not { } hand)
            return;

        if (Definition.Source.CommandRedrawOnDefeat is not null
            && Pick("redraw", [new("draw", "抽回")], $"要不要抽回指令牌「{Source.Label}」？", optional: true) is null)
            return;

        // 抽回原实例，保留其余弃牌顺序。和从牌堆抽取一样触发抽牌窗口。
        Remember(entry.Zone, entry.Index, entry.Card);
        entry.Zone.Cards.RemoveAt(entry.Index);
        hand.Cards.Add(entry.Card with { FaceUp = false, SecretOwner = null, Exhausted = false });
        rules.MoveCard(entry.Zone, hand, entry.Card, hand.Cards[^1], Audience);
        EffectRuntime.EnqueueDraw(rules, $"redraw:{state.Trigger.Key}:{Source.Id}", Seat, entry.Card.Id, entry.Zone.Id);
        state.Changed = true;
    }

    private void RedrawCommandHand()
    {
        if (rules.Room.Mode != "skirmish")
            return;
        var seat = Pick("redrawCommandHand", [new("p1", rules.Room.Seats["p1"].Label),
            new("p2", rules.Room.Seats["p2"].Label)], ArgText("prompt")!);
        if (seat is null || FindDeck($"{seat}-deck") is not { } deck
            || Board.Zones.Find(z => z.Id == $"{seat}-hand" && !z.Disabled) is not { } hand
            || deck.Cards.Any(card => !UsableCommand(card, seat)))
            return;
        // 先把手牌洗回，空手时仍洗牌并抽牌。已打出的牌留在公开区。
        foreach (var card in hand.Cards.Where(card => UsableCommand(card, seat)).ToArray())
        {
            Remember(hand, hand.Cards.IndexOf(card), card);
            hand.Cards.Remove(card);
            deck.Cards.Add(card with { FaceUp = false, SecretOwner = null });
            rules.MoveCard(hand, deck, card, deck.Cards[^1], Audience, position: "bottom");
        }
        if (deck.Cards.Count == 0)
            return;
        ShuffleDeck(deck);
        DrawCards(deck, hand, Math.Min(Number("count", 1), deck.Cards.Count), seat, "owner");
    }

    private void InspectCommandHand()
    {
        if (rules.Room.Mode != "skirmish")
            return;
        var opponent = EffectRuntime.Opponent(Seat);
        if (Board.Zones.Find(zone => zone.Id == $"{opponent}-hand" && !zone.Disabled) is not { } hand)
            return;
        var cards = (from card in hand.Cards
                     where !card.Disabled && card.AttachedToGroupId is null
                     join definition in rules.Room.Package.Cards on card.DefId equals definition.Id
                     where definition.Deck == "command"
                     select new ChoiceOptionView(card.Id, ContentName.Display(definition.Name, definition.NameZh))).ToArray();
        // 牌名只进查看者的私有选项。选中后才把这一张公开到原持有者的弃牌区。
        if (Read<bool>("mayDiscard") && cards.Length > 0)
        {
            if (Board.Zones.Find(zone => zone.Id == $"{opponent}-discard" && zone.Owner == opponent
                    && zone.Kind == "discard" && zone.Visibility == "all" && !zone.Disabled) is { } discard
                && Pick("inspectCommandHand", cards, "要不要弃掉对方一张指令牌？", optional: true, hideOptionCount: true) is { } selected)
                MoveSelectedCard(hand, discard, selected, shuffle: false);
            return;
        }
        var label = cards.Length == 0 ? "没有指令牌" : string.Join("、", cards.Select(card => card.Label));
        Pick("inspectCommandHand", [new("confirm", label)], "看完对方指令牌后确认", always: true, hideOptionCount: true);
    }

    private void ReturnExchangePayment()
    {
        // 回手并非抽牌，不受禁止抽牌影响，后续抽牌另行检查。
        if (Reference("effect.target") is not { } id
            || Board.Zones.Find(z => z.Id == $"{Seat}-discard" && !z.Disabled) is not { } discard
            || Board.Zones.Find(z => z.Id == $"{Seat}-hand" && !z.Disabled) is not { } hand
            || !discard.Cards.Any(c => c.Id == id && c.FaceUp && UsableCommand(c, Seat)))
            return;
        MoveSelectedCard(discard, hand, id, shuffle: false);
    }

    private void ExchangeCommandDiscards()
    {
        if (rules.Room.Mode != "skirmish")
            return;
        var opponent = EffectRuntime.Opponent(Seat);
        var hand = Board.Zones.Find(zone => zone.Id == $"{Seat}-hand" && !zone.Disabled);
        var otherHand = Board.Zones.Find(zone => zone.Id == $"{opponent}-hand" && !zone.Disabled);
        var discard = Board.Zones.Find(zone => zone.Id == $"{Seat}-discard" && !zone.Disabled);
        var otherDiscard = Board.Zones.Find(zone => zone.Id == $"{opponent}-discard" && !zone.Disabled);
        if (hand is null || otherHand is null || discard is null || otherDiscard is null)
            return;

        // 只把对手的牌名放入发给效果所属方的待选，直到实际弃牌才公开。
        var otherCards = CommandCards(otherHand).ToArray();
        var targetId = Pick("exchangeCommandTarget", otherCards.Select(Option).ToArray(),
            ArgText("prompt")!, always: true, hideOptionCount: true);
        if (targetId is null)
            return;

        var target = otherCards.Single(entry => entry.Card.Id == targetId);
        var payments = CommandCards(hand).Where(entry => entry.Definition.Cost >= target.Definition.Cost).ToArray();
        var paymentId = Pick("exchangeCommandPayment", payments.Select(Option).ToArray(),
            ArgText("paymentPrompt")!, optional: true, hideOptionCount: true);
        if (paymentId is null)
            return;

        Discard(hand, discard, payments.Single(entry => entry.Card.Id == paymentId).Card);
        Discard(otherHand, otherDiscard, target.Card);
        state.Values["exchange.payment"] = JsonSerializer.SerializeToElement(paymentId);
        state.Changed = true;

        IEnumerable<(CardView Card, CardDef Definition)> CommandCards(ZoneState zone) =>
            from card in zone.Cards
            where !card.Disabled && card.Supply != true && !card.SupplyAttachment && card.AttachedToGroupId is null
            join definition in rules.Room.Package.Cards on card.DefId equals definition.Id
            where definition.Deck == "command" && definition.Cost is not null
            select (card, definition);

        static ChoiceOptionView Option((CardView Card, CardDef Definition) entry) =>
            new(entry.Card.Id, $"{ContentName.Display(entry.Definition.Name, entry.Definition.NameZh)}（费用 {entry.Definition.Cost}）");

        void Discard(ZoneState from, ZoneState to, CardView card)
        {
            Remember(from, from.Cards.IndexOf(card), card);
            from.Cards.Remove(card);
            var moved = card with { FaceUp = true, SecretOwner = null };
            to.Cards.Add(moved);
            rules.MoveCard(from, to, card, moved, Audience);
            EffectRuntime.EnqueueDiscard(rules, to.Owner!, moved, from.Id);
        }
    }

    private void ChooseSupplyCard()
    {
        if (Seat != "p2" || Board.Story is not { } story
            || FindDeck(CampaignSupply.ZoneId) is not { } deck || deck.Cards.Count == 0)
            return;

        string? HeroId(FigureView figure) => EffectRuntime.ActivationGroup(Board, figure.Id)?.HeroId
            ?? story.HeroIdsByGroup.GetValueOrDefault(figure.GroupId);
        if (Target(legal: item => item.Figure is { Owner: "p2", IsIncapacitated: false } candidate
                && HeroId(candidate) is not null)?.Figure is not { } figure)
            return;
        var heroId = HeroId(figure)!;
        var destination = Board.Zones.Find(zone => zone.Id == $"p2-hero-{heroId}" && !zone.Disabled);
        if (destination is null)
            return;

        var top = Arg("topCount").ValueKind == JsonValueKind.Number;
        ChoiceOptionView[] options;
        if (top)
        {
            // 按实例选择，不能把牌顶两张同名牌合并，也不能从更深的位置补候选。
            options = deck.Cards.Take(Arg("topCount").GetInt32())
                .Where(card => card.Supply == true && !card.Disabled).Select(CardOption).ToArray();
        }
        else
        {
            // 每种牌只列一次，选项顺序与牌堆顺序无关。
            var allowed = Read<string[]>("cardDefIds")!;
            var available = deck.Cards.Where(card => card.Supply == true && !card.Disabled)
                .Select(card => card.DefId).ToHashSet();
            options = rules.Room.Package.Cards.Where(card => allowed.Contains(card.Id) && available.Contains(card.Id))
                .OrderBy(card => card.Id, StringComparer.Ordinal)
                .Select(card => new ChoiceOptionView(card.Id, ContentName.Display(card.Name, card.NameZh))).ToArray();
        }
        var selected = Pick("chooseSupplyCard", options, ArgText("prompt")!, always: true, hideOptionCount: true);
        if (rules.IsPaused)
            return;

        if (selected is not null)
        {
            var index = deck.Cards.FindIndex(card => (top ? card.Id : card.DefId) == selected
                && card.Supply == true && !card.Disabled);
            var kept = CampaignSupply.Claim(deck, destination, heroId, index);
            if (top)
                EffectRuntime.EnqueueDraw(rules, state.Window.DrawEvent ?? $"supply:{state.Trigger.Key}:{Source.Id}:{state.StepsRun}",
                    Seat, kept.Id, deck.Id);
            else
                CampaignSupply.LogClaim(rules, destination, kept);
        }

        ShuffleDeck(deck);
        state.Changed = true;
    }

    private bool SupplyDrawReplaced => rules.EffectOutputs.Any(output =>
        output.TriggerKey == state.Trigger.Key && output.Type is "replaceSupplyDraw" or "chooseSupplyPair");

    private void ChooseSupplyPair()
    {
        if (Seat != "p2" || Board.Story is null || FindDeck(CampaignSupply.ZoneId) is not { } deck)
            return;

        // 领箱时尚未抽牌。只把未选的实例移到底部，让原流程领取牌顶并登记箱子。
        if (state.Trigger.Timing == RuleTiming.BeforeSupplyDraw)
        {
            if (SupplyDrawReplaced || deck.Cards.Count < 2 || deck.Cards[0].Disabled || deck.Cards[1].Disabled)
                return;
            var first = deck.Cards[0];
            var second = deck.Cards[1];
            if (Pick("supplyPair", [CardOption(first), CardOption(second)], ArgText("prompt")!, always: true, hideOptionCount: true) is not { } keep)
                return;
            var returned = keep == first.Id ? second : first;
            deck.Cards.Remove(returned);
            deck.Cards.Add(returned);
            Output("chooseSupplyPair");
            return;
        }

        // 直接抽牌已落到英雄牌区，只允许用本次抽到的实例换牌顶。
        if (Reference("card.deck") != CampaignSupply.ZoneId || state.Window.CardId is not { } id
            || deck.Cards.FirstOrDefault() is not { Disabled: false } next
            || Board.Zones.Find(zone => zone.Owner == Seat && zone.Id.StartsWith(HeroZonePrefix, StringComparison.Ordinal)
                && zone.Cards.Any(card => card.Id == id && card.Supply == true)) is not { } zone)
            return;
        var index = zone.Cards.FindIndex(card => card.Id == id);
        var drawn = zone.Cards[index];
        if (drawn.SecretOwner != "p2") // 已经确定领取，后续同类效果不能再把它放回牌底。
            return;
        if (Pick("supplyPair", [CardOption(drawn), CardOption(next)], ArgText("prompt")!, always: true, hideOptionCount: true) is not { } selected)
            return;
        deck.Cards.RemoveAt(0);
        zone.Cards[index] = (selected == drawn.Id ? drawn : next) with
        {
            FaceUp = true, HeroId = drawn.HeroId, SecretOwner = null
        };
        deck.Cards.Add((selected == drawn.Id ? next : drawn) with
        {
            FaceUp = false, HeroId = null, SecretOwner = null
        });
        CampaignSupply.LogClaim(rules, zone, zone.Cards[index]);
        state.Changed = true;
    }

    private void ReplaceSupplyDraw()
    {
        if (state.Trigger.Timing != RuleTiming.BeforeSupplyDraw || Seat != "p2"
            || Board.Story is null || state.Window.FigureId is not { } figureId
            || Board.Figures.Find(figure => figure.Id == figureId && figure.Owner == Seat) is not { } figure
            || Board.Groups.Find(group => group.Id == figure.GroupId)?.HeroId is null
            || FindDeck(CampaignSupply.ZoneId) is not { } deck
            || SupplyDrawReplaced)
            return;

        var allowed = Read<string[]>("cardDefIds")!;
        var topCards = deck.Cards.Take(Number("count", 1, fallback: 1))
            .Where(card => card.Supply == true && !card.Disabled
                && card.DefId is { } id && allowed.Contains(id))
            .ToArray();
        var availableIds = topCards.Select(card => card.DefId).ToHashSet();
        var options = rules.Room.Package.Cards.Where(card => availableIds.Contains(card.Id))
            .OrderBy(card => card.Id, StringComparer.Ordinal)
            .Select(card => new ChoiceOptionView(card.Id, ContentName.Display(card.Name, card.NameZh)))
            .ToArray();
        var selected = Pick("replaceSupplyDraw", options, ArgText("prompt")!, always: true, hideOptionCount: true, choosingSeat: Seat);
        if (rules.IsPaused || selected is null)
            return;

        var selectedCard = topCards.First(card => card.DefId == selected);
        Output("replaceSupplyDraw", ("cardId", selectedCard.Id));
    }

    private string SourceDeckId => $"{Seat}-deck";

    private ZoneState? FindDeck(string? id) =>
        Board.Zones.Find(zone => zone.Id == id && zone.Kind == "deck" && !zone.Disabled);

    private void Draw()
    {
        var deckId = Reference(ArgText("deck"));
        var deck = FindDeck(deckId) ?? throw new OperationError("找不到效果的牌堆");
        var number = Number("count", 1);
        if (number > deck.Cards.Count && Arg("ifAvailable").ValueKind == JsonValueKind.True)
            return;
        if (number > deck.Cards.Count || deck.Cards.Take(number).Any(card => card.Disabled))
            throw new OperationError("牌堆没有足够可抽取的牌");
        var visibility = ArgText("visibility");
        var owner = visibility is "p1" or "p2" ? visibility : deck.Owner ?? Seat;
        var destinationId = ArgText("destination") is { } destinationReference
            ? Reference(destinationReference) ?? destinationReference
            : $"{owner}-{(visibility == "all" ? "play" : "hand")}";
        var destination = Board.Zones.Single(zone => zone.Id == destinationId && !zone.Disabled);
        DrawCards(deck, destination, number, owner, visibility);
    }

    private bool PauseForCommandSearch(ZoneState deck, ZoneState hand, int count, string? prompt, string? revealId = null)
    {
        var start = rules.AppendedHookIndex;
        if (!QueueCommandSearch(rules, deck, hand, count, prompt, revealId))
            return false;
        state.Changed = true;
        WaitForAppendedHooks(start, CommandDrawContinuation);
        return true;
    }

    private void DrawCards(ZoneState deck, ZoneState destination, int number, string owner, string? visibility,
        bool allowSearch = true, string? revealId = null)
    {
        if (allowSearch && owner == destination.Owner && PauseForCommandSearch(deck, destination, number, null, revealId))
            return;
        if (CommandPlay.DrawBlocked(Board))
        {
            number = deck.Cards.Take(number).TakeWhile(c => !CommandPlay.IsCommand(rules.Room, c)).Count();
            if (number == 0)
                return;
        }
        var cards = deck.Cards.Take(number).ToArray();
        for (var i = 0; i < cards.Length; i++)
            Remember(deck, i, cards[i]);
        deck.Cards.RemoveRange(0, number);
        var visible = destination.Kind == "hand" && destination.Owner == owner;
        for (var i = 0; i < cards.Length; i++)
        {
            var privateHand = destination.Owner == owner && destination.Visibility == "owner" && HiddenOwner(destination, cards[i]) is null;
            var card = cards[i] with { FaceUp = visibility == "all", SecretOwner = visibility == "all" || privateHand ? null : owner };
            if (card.Supply == true && destination.Id.StartsWith(HeroZonePrefix, StringComparison.Ordinal))
                card = card with { HeroId = destination.Id[HeroZonePrefix.Length..], FaceUp = true, SecretOwner = null };
            destination.Cards.Add(card);
            // 补给还可能被换回牌底，统一到领取时才公布。已亮出的牌只补原项。
            if (revealId is not null && i == 0)
                rules.FinishReveal(revealId, "hand");
            else if (deck.Id != CampaignSupply.ZoneId || card.Supply != true || destination.Kind != "play")
                rules.MoveCard(deck, destination, cards[i], card, Audience);
            visible &= CountVisible(card);
            EffectRuntime.EnqueueCardMove(rules, deck, destination, card);
            var drawEvent = state.Window.DrawEvent ?? $"draw:{state.Trigger.Key}:{Source.Id}:{state.StepsRun}:{i}";
            EffectRuntime.EnqueueDraw(rules, drawEvent, owner, card.Id, deck.Id);
        }
        LogCards(owner, cards.Length, true, cards.All(card => CommandPlay.IsCommand(rules.Room, card)), visible);
        state.Changed = true;
    }

    private void SearchDeck()
    {
        var deckId = Reference(ArgText("deck"));
        var deck = Board.Zones.Find(zone => zone.Id == deckId && zone.Kind == "deck" && !zone.Disabled)
            ?? throw new OperationError("找不到效果的牌堆");
        var count = Number("count", 1);
        var definitionIds = Read<string[]>("cardDefIds");
        var candidates = definitionIds is { Length: > 0 }
            ? deck.Cards.Where(card => definitionIds.Contains(card.DefId)).ToArray()
            : deck.Cards.Take(count).ToArray();
        if (candidates.Length < count || candidates.Take(count).Any(card => card.Disabled))
            throw new OperationError("牌堆没有足够可查看的牌");

        var destination = Board.Zones.Find(zone => zone.Id == Reference(ArgText("destination")) && !zone.Disabled)
            ?? throw new OperationError("找不到效果的目标牌区");
        if (destination == deck)
            throw new OperationError("查看牌堆不能把牌移动回同一牌堆");

        var chooser = ArgText("chooser") switch
        {
            "p1" => "p1",
            "p2" => "p2",
            _ => deck.Owner ?? Seat
        };
        var cards = candidates.Take(count).ToArray();
        var options = cards.Select(card =>
        {
            var definition = rules.Room.Package.Cards.FirstOrDefault(item => item.Id == card.DefId);
            var label = definition is null ? "演习牌" : ContentName.Display(definition.Name, definition.NameZh);
            return new ChoiceOptionView(card.Id, label);
        }).ToArray();
        var selected = Pick("searchDeck", options, ArgText("prompt") ?? "选哪张牌？", always: true,
            choosingSeat: chooser, hideOptionCount: true);
        if (rules.IsPaused || selected is null)
            return;

        var index = deck.Cards.FindIndex(card => card.Id == selected);
        if (index < 0)
            throw new OperationError("所选牌已不在牌堆中");
        var card = deck.Cards[index];
        Remember(deck, index, card);
        deck.Cards.RemoveAt(index);
        var moved = card with
        {
            FaceUp = destination.Visibility == "all",
            SecretOwner = HiddenOwner(destination, card),
            AttachedToGroupId = null
        };
        destination.Cards.Add(moved);
        rules.MoveCard(deck, destination, card, moved, Audience);
        EffectRuntime.EnqueueCardMove(rules, deck, destination, moved);
        if (ArgText("returnUnselected") == "bottom")
        {
            var returned = cards.Where(item => item.Id != selected).ToArray();
            foreach (var returnedCard in returned)
            {
                deck.Cards.Remove(returnedCard);
                deck.Cards.Add(returnedCard);
            }
        }
        if (Arg("shuffle").ValueKind == JsonValueKind.True)
            ShuffleDeck(deck);
        state.Changed = true;
    }

    private void PeekDeck()
    {
        var deck = Board.Zones.Find(zone => zone.Id == Reference(ArgText("deck"))
            && zone.Kind == "deck" && !zone.Disabled)
            ?? throw new OperationError("找不到效果的牌堆");
        if (deck.Cards.Count == 0 || deck.Cards[0].Disabled)
            throw new OperationError("牌堆没有可查看的牌");
        var definition = rules.Room.Package.Cards.FirstOrDefault(item => item.Id == deck.Cards[0].DefId);
        var label = definition is null ? "演习牌" : ContentName.Display(definition.Name, definition.NameZh);
        var chooser = ArgText("chooser") switch
        {
            "p1" => "p1",
            "p2" => "p2",
            _ => deck.Owner ?? Seat
        };
        // 查看和放回都要续跑这一步，只在第一次展示时公开牌名。
        if (Read<bool>("reveal") && !state.Selections.ContainsKey("peekDeck.card"))
            state.PendingRevealId = rules.ShowCard("effect.result", $"展示牌堆顶牌「{label}」。", definition?.Id, deck.Id);
        if (Pick("peekDeck.card", [new(deck.Cards[0].Id, label)], "查看牌堆顶牌", always: true, hideOptionCount: true,
                choosingSeat: chooser) is null || rules.IsPaused)
            return;
        var position = Pick("peekDeck.position", [new("top", "放回牌堆顶"), new("bottom", "放回牌堆底")],
            "把牌放回哪里？", always: true, choosingSeat: chooser, hideOptionCount: true);
        if (position is null || rules.IsPaused)
            return;
        // 展示牌面不公开由哪一端放回，只有放牌人能看去向。
        rules.FinishReveal(state.PendingRevealId, position, Stories.StoryVisibility.Only(chooser));
        state.PendingRevealId = null;
        if (position == "bottom")
        {
            var card = deck.Cards[0];
            deck.Cards.RemoveAt(0);
            deck.Cards.Add(card);
            state.Changed = true;
        }
    }

    private void ArrangeDeck()
    {
        var deck = Board.Zones.Find(zone => zone.Id == Reference(ArgText("deck"))
            && zone.Kind == "deck" && !zone.Disabled)
            ?? throw new OperationError("找不到效果的牌堆");
        var count = Number("count", 1);
        var orderOnly = Read<bool>("orderOnly");
        if (orderOnly)
            count = Math.Min(count, deck.Cards.Count);
        if (count > deck.Cards.Count || deck.Cards.Take(count).Any(card => card.Disabled))
            throw new OperationError("牌堆没有足够可处理的牌");
        var viewed = deck.Cards.Take(count).ToArray();
        if (orderOnly && viewed.Length == 1)
        {
            Pick("inspectTop", [CardOption(viewed[0])], "查看牌堆顶牌后确认", always: true, hideOptionCount: true,
                choosingSeat: ArgText("chooser") is "p1" or "p2" ? ArgText("chooser") : Seat);
            return;
        }
        var discarded = state.Selections
            .Where(item => item.Key.StartsWith("arrange.discard.") && item.Value != "@arrange.done")
            .Select(item => viewed.FirstOrDefault(card => card.Id == item.Value))
            .Where(card => card is not null).Cast<CardView>().DistinctBy(card => card.Id).ToArray();
        if (!orderOnly && !state.Selections.ContainsKey("arrange.discard.done"))
        {
            var options = viewed.Where(card => !discarded.Any(item => item.Id == card.Id))
                .Select(CardOption).Append(new("@arrange.done", "结束弃牌")).ToArray();
            var selected = Pick($"arrange.discard.{discarded.Length}", options, "还要弃哪张牌？也可以结束弃牌",
                always: true, hideOptionCount: true, choosingSeat: ArgText("chooser") is "p1" or "p2" ? ArgText("chooser") : Seat);
            if (selected is null || rules.IsPaused)
                return;
            if (selected == "@arrange.done")
                state.Selections["arrange.discard.done"] = "1";
            else
                return;
        }

        var remaining = viewed.Where(card => !discarded.Any(item => item.Id == card.Id)).ToArray();
        var ordered = state.Selections
            .Where(item => item.Key.StartsWith("arrange.order."))
            .Select(item => remaining.FirstOrDefault(card => card.Id == item.Value))
            .Where(card => card is not null).Cast<CardView>().DistinctBy(card => card.Id).ToList();
        while (ordered.Count < remaining.Length)
        {
            var options = remaining.Where(card => !ordered.Any(item => item.Id == card.Id))
                .Select(CardOption).ToArray();
            var selected = Pick($"arrange.order.{ordered.Count}", options, $"从牌堆顶往下，第{ordered.Count + 1}张放哪张？",
                always: !orderOnly, hideOptionCount: true, choosingSeat: ArgText("chooser") is "p1" or "p2" ? ArgText("chooser") : Seat);
            if (selected is null || rules.IsPaused)
                return;
            ordered.Add(remaining.Single(card => card.Id == selected));
        }

        var destinationId = Reference(ArgText("destination")) ?? $"{deck.Owner ?? Seat}-discard";
        var destination = Board.Zones.Find(zone => zone.Id == destinationId
            && zone.Kind == "discard" && !zone.Disabled);
        if (destination is null && discarded.Length > 0)
            throw new OperationError("找不到效果的弃牌区");
        deck.Cards.RemoveRange(0, count);
        deck.Cards.InsertRange(0, ordered);
        foreach (var card in discarded)
        {
            destination!.Cards.Add(card with { FaceUp = destination.Visibility == "all", AttachedToGroupId = null });
            rules.MoveCard(deck, destination, card, destination.Cards[^1], Audience);
            EffectRuntime.EnqueueDiscard(rules, destination.Owner ?? Seat, card, deck.Id);
        }
        state.Changed = true;
    }

    private ChoiceOptionView CardOption(CardView card)
    {
        var definition = rules.Room.Package.Cards.FirstOrDefault(item => item.Id == card.DefId);
        return new(card.Id, definition is null ? "演习牌" : ContentName.Display(definition.Name, definition.NameZh));
    }

    private void Reveal()
    {
        var reference = ArgText("object");
        var id = Reference(reference);
        var visibility = ArgText("visibility");
        var viewer = visibility is "p1" or "p2" ? visibility : Seat;
        if (FindCard(reference) is { } entry)
        {
            if (visibility == "all" && (entry.Zone.Visibility != "all" || !entry.Card.FaceUp || entry.Card.SecretOwner is not null))
                rules.ShowInstance(entry.Card, entry.Zone.Id);
            if (entry.Zone.Visibility == "all" && visibility == "all")
                entry.Zone.Cards[entry.Index] = entry.Card with { FaceUp = true, SecretOwner = null };
            else
            {
                Remember(entry.Zone, entry.Index, entry.Card);
                entry.Zone.Cards.RemoveAt(entry.Index);
                var play = Board.Zones.Single(zone => zone.Id == $"{entry.Zone.Owner ?? Seat}-play");
                play.Cards.Add(entry.Card with { FaceUp = true, SecretOwner = visibility == "all" ? null : viewer });
                if (visibility != "all")
                    rules.MoveCard(entry.Zone, play, entry.Card, play.Cards[^1], Stories.StoryVisibility.Only(viewer));
            }
            state.Changed = true;
            return;
        }

        var index = Board.Tokens.FindIndex(item => item.Id == id && (Board.Story is null ||
            Stories.StoryVisibility.CanSeeToken(Board.Story, item.Id, Seat)));
        if (index >= 0)
        {
            var token = Board.Tokens[index];
            if (Board.Story is { } story && story.Tokens.TryGetValue(token.Id, out var metadata))
                story.Tokens[token.Id] = metadata with { Audience = visibility == "all" ? null : viewer };
            else if (visibility != "all")
                throw new OperationError("此标记只支持公开揭示");
            Board.Tokens[index] = token with { FaceUp = true };
            state.Changed = true;
            return;
        }

        var deck = Board.Zones.Find(zone => zone.Id == id && zone.Kind == "deck" && zone.Owner == Seat);
        // 整叠公开只发牌面，不能通过战报的顺序还原牌堆。
        if (deck is not null && visibility == "all")
            foreach (var card in deck.Cards.OrderBy(card => card.DefId, StringComparer.Ordinal))
                rules.ShowInstance(card, deck.Id);
        if (deck is not null)
            foreach (var card in deck.Cards.ToArray())
            {
                var target = Board.Zones.Single(zone => zone.Id == $"{Seat}-play");
                Remember(deck, deck.Cards.IndexOf(card), card);
                target.Cards.Add(card with { FaceUp = true, SecretOwner = visibility == "all" ? null : viewer });
                state.Changed = true;
            }
        deck?.Cards.Clear();
    }

    private void ReturnCard()
    {
        if (FindCard(ArgText("card")) is not { } entry ||
            !Board.Effects.CardOrigins.TryGetValue(entry.Card.Id, out var origin))
            return;
        var zone = Board.Zones.Find(item => item.Id == origin.ZoneId)
            ?? throw new OperationError("找不到卡牌原来的区域");
        entry.Zone.Cards.RemoveAt(entry.Index);
        var position = ArgText("position");
        var index = zone.Kind == "deck" ? position switch
        {
            "top" => 0,
            "bottom" => zone.Cards.Count,
            _ => Math.Min(origin.Index, zone.Cards.Count)
        } : Math.Min(origin.Index, zone.Cards.Count);
        zone.Cards.Insert(index, entry.Card with
        {
            FaceUp = zone.Visibility == "all", SecretOwner = origin.SecretOwner, AttachedToGroupId = null
        });
        rules.MoveCard(entry.Zone, zone, entry.Card, zone.Cards[index], Audience, position: position);
        Board.Effects.CardOrigins.Remove(entry.Card.Id);
        state.Changed = true;
    }

    private void Remember(ZoneState zone, int index, CardView card) =>
        Board.Effects.CardOrigins.TryAdd(card.Id, new(zone.Id, index, card.SecretOwner));
}

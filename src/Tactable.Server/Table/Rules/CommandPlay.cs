using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal static partial class CommandPlay
{
    internal const string Discard = "command.discardAfterPlay";
    internal const string Next = "command.next";
    private const string TileChoice = "command.tile";
    private sealed record Play(string CardId, string? FigureId, string? CopyDefId = null, string? AttackCondition = null);
    private sealed record Batch(string Seat, Play[] Plays, InsertedAction? Inserted = null, string[]? Applied = null);

    internal static void Register(RuleHooks hooks)
    {
        hooks.RegisterChoice(DeclarationChoice, ResolveDeclaration);
        hooks.RegisterChoice(CopyChoice, ResolveCopy);
        hooks.RegisterChoice(PhysicalChoice, ResolvePhysical);
        hooks.RegisterChoice(CancelChoice, ResolveCancel);
        hooks.RegisterChoice(TileChoice, (rules, option, data) =>
            Finish(rules, data!.Value.Deserialize<Batch>(Database.Json)!, option));
        hooks.RegisterChoice(PhaseChoice, ResolvePhase);
        hooks.RegisterContinuation(PhaseChoice, (rules, trigger) => AskPhase(rules, trigger.Data!.Value.Deserialize<PhaseCard>(Database.Json)!));
        hooks.RegisterContinuation(EndAfterStatus, (rules, _) => ActionEngine.EndRound(rules));
        hooks.RegisterContinuation(Next, (rules, trigger) =>
        {
            // 上一张牌的出牌或弃牌响应可能由对方回答。
            var batch = trigger.Data!.Value.Deserialize<Batch>(Database.Json)!;
            rules.ResumeAs(batch.Seat);
            Reveal(rules, batch);
        });
        hooks.RegisterContinuation(Discard, (rules, trigger) => Finish(rules, trigger.Data!.Value.Deserialize<Batch>(Database.Json)!));
    }

    internal static string Start(RuleBatchContext rules, OperationInput input)
    {
        var hand = CommandHand(rules);
        var selected = ReadSelection(rules, hand, input.Property("plays"));
        if (BatchError(rules, selected) is { } error)
            throw new OperationError(error);
        var batch = new Batch(rules.Seat, selected.Select(c => c.Play).ToArray());
        if (selected.Any(c => c.Definition.CommandCopyTag is not null))
            SelectCopies(rules, batch);
        else
            Reveal(rules, batch);
        return $"打出 {selected.Length} 张指令牌";
    }

    private sealed record Candidate(Play Play, CardDef Definition, EffectDef[] Effects);

    private static ZoneState CommandHand(RuleBatchContext rules)
    {
        if (rules.Room.Mode != "skirmish")
            throw new OperationError("指令牌只用于遭遇战");
        var seat = rules.Seat;
        if (Blocked(rules.Board, seat))
            throw new OperationError("本轮不能打出指令牌");
        var hand = Zone(rules, seat, "hand");
        if (hand.Disabled || Zone(rules, seat, "play").Disabled || Zone(rules, seat, "discard").Disabled)
            throw new OperationError("指令牌所需牌区已停用");
        return hand;
    }

    private static Candidate[] ReadSelection(RuleBatchContext rules, ZoneState hand, JsonElement plays)
    {
        var selected = new List<Candidate>();
        foreach (var item in OperationInput.Elements(plays, "plays"))
        {
            var fields = new OperationInput(item);
            var play = new Play(fields.Text("cardId"), fields.OptionalText("figureId"));
            var candidate = PrepareCard(rules, hand, play, selected);
            if (UserError(rules, candidate, out _) is { } error)
                throw new OperationError(error);
            selected.Add(candidate);
        }
        return [.. selected];
    }

    private static Candidate PrepareCard(RuleBatchContext rules, ZoneState hand, Play play, IReadOnlyList<Candidate> selected)
    {
        var card = HandCard(rules, hand, play.CardId);
        if (card is null || rules.Room.Package.Cards.SingleOrDefault(c => c.Id == card.DefId)
            is not { Deck: "command" } definition)
            throw new OperationError("只能打出本方手中的指令牌");
        if (definition.CommandWindow is not null)
            throw new OperationError(WindowReason(definition.CommandWindow));
        if (definition.CommandCancel is not null)
            throw new OperationError("这张指令牌只能响应已公开的指令牌");
        if (rules.Room.Package.Effects is { } effects
            && effects.Any(e => e.Source.CommandResponse is not null && e.Source.Ref == definition.Id)
            && !effects.Any(e => e.Source.CommandAction && e.Source.Ref == definition.Id))
            throw new OperationError(ResponseReason(effects.Where(e => e.Source.Ref == definition.Id
                && e.Source.CommandResponse is not null)));
        // 规则参考手册第 8 页。同一时点只检查这一批的牌名。
        if (selected.Any(c => c.Definition.Name == definition.Name))
            throw new OperationError("同一时点不能打出多张同名指令牌");
        if (definition.CommandUser?.DeclareAttack is not null)
            play = play with { AttackCondition = AttackCondition(rules, definition) };
        // 同一张牌试不同使用者时，只找一次出牌效果。
        return new(play, definition, PlayEffects(rules, definition));
    }

    internal static string WindowReason(string window) => window switch
    {
        RuleTiming.RoundStart => "轮初才能用",
        RuleTiming.RoundStatus => "状态阶段开始时才能用",
        RuleTiming.RoundEnd => "轮末才能用",
        _ => "这张指令牌只能在指定阶段响应"
    };

    private static string ResponseReason(IEnumerable<EffectDef> responses)
    {
        // 同一张牌可能既能攻击响应，也能防守响应，不能只看第一项。
        var windows = responses.Select(e => e.Source.CommandResponse switch
        {
            "attacker" => "攻击时",
            "defender" => "防守时",
            "active" => "激活开始时",
            "ending" => "激活结束时",
            "groupEnd" => "整组激活结束时",
            "afterSpecial" => "特殊行动结束后",
            "effectUser" or "exchange" => "牌面写的能力结算后",
            "mover" => "移动结束、压到别的棋子时",
            "nonUniqueGroupDefeated" => "本方非唯一部署组全灭时",
            "support" => e.Timing[0] switch
            {
                RuleTiming.ActivationStart => "对方激活开始时",
                RuleTiming.ActivationEnd => "激活结束时",
                RuleTiming.ActivationGroupEnd => "整组激活结束时",
                RuleTiming.FigureEnterSpace => "对方进入格子时",
                RuleTiming.FigureBeforeLeaveSpace => "对方离开格子前",
                RuleTiming.FigureDamageSuffered => "棋子受到伤害后",
                RuleTiming.FigureBeforeDefeat => "棋子被击败前",
                RuleTiming.FigureDefeated => "棋子被击败后",
                RuleTiming.TestRoll => "检定掷骰时",
                RuleTiming.DiceRoll => "效果掷骰时",
                RuleTiming.DiceReroll => "重掷时",
                var timing when RuleTiming.IsAttackWindow(timing) => "攻击时",
                _ => null
            },
            _ => null
        }).Distinct().ToArray();
        if (windows.Contains(null))
            return "这张指令牌须在攻击流程、击败前或其他指定窗口中响应";
        if (windows.Length == 2 && windows.Contains("攻击时") && windows.Contains("防守时"))
            return "攻击或防守时才能用";
        return string.Join("或", windows) + "才能用";
    }

    private static string? UserError(RuleBatchContext rules, Candidate candidate, out int stage)
    {
        var (play, definition, effects) = candidate;
        if (EligibilityError(rules, rules.Seat, play.FigureId, definition.CommandUser, out stage) is { } error)
            return error;
        stage = 3;
        return CommandPlayError(rules, rules.Seat, play, definition, effects: effects);
    }

    private const string NoAttack = "当前不能宣告这张牌指定的攻击或能力";

    private static string? BatchError(RuleBatchContext rules, Candidate[] selected)
    {
        if (selected.Length == 0)
            return "请至少选择一张指令牌";
        if (selected.Any(c => c.Play.AttackCondition is not null))
        {
            var id = selected[0].Play.FigureId;
            if (selected.Any(c => c.Play.AttackCondition is null || c.Play.FigureId != id))
                return "同一次攻击只能合用同一棋子的攻击宣告牌";
            if (!CanAttackWith(rules, rules.Board.Figures.Single(f => f.Id == id), null, selected.Select(c => c.Play).ToArray()))
                return NoAttack;
        }
        else if (selected.Length > 1 && selected.Any(c => c.Definition.CommandUser?.DeclareAbility is not null))
            return "宣告能力的指令牌须单独打出";
        return null;
    }

    // 只扩展打出入口。手牌数量、查看手牌和弃牌费用仍按实际牌区计算。
    internal static IEnumerable<CardView> LoanCandidates(RoomState room, BoardState board, string seat)
    {
        var discard = board.Zones.Find(z => z.Id == $"{EffectRuntime.Opponent(seat)}-discard");
        return discard is { Disabled: false, Visibility: "all" }
            ? discard.Cards.Where(c => c.FaceUp && !c.Disabled && c.SecretOwner is null && IsCommand(room, c))
            : [];
    }

    internal static IEnumerable<CardView> BorrowedCards(RoomState room, BoardState board, string seat) =>
        board.Effects.CommandLoans.Count == 0 ? [] : LoanCandidates(room, board, seat)
            .Where(c => board.Effects.CommandLoans.Contains(new(seat, c.Id)));

    internal static IEnumerable<CardView> PlayableCards(RuleBatchContext rules, ZoneState hand) =>
        hand.Kind == "hand" && hand.Owner is "p1" or "p2" && rules.Board.Effects.CommandLoans.Count > 0
            ? hand.Cards.Concat(BorrowedCards(rules.Room, rules.Board, hand.Owner)) : hand.Cards;

    private static CardView? HandCard(RuleBatchContext rules, ZoneState hand, string id) =>
        PlayableCards(rules, hand).FirstOrDefault(card => card.Id == id && !card.Disabled
            && (card.SecretOwner is null || card.SecretOwner == hand.Owner));

    private static bool Eligible(RuleBatchContext rules, string seat, string? id, CommandUserDef? user) =>
        EligibilityError(rules, seat, id, user, out _) is null;

    private const string NoUser = "请指定一枚同时符合所有使用条件的本方在场棋子";

    private static string? EligibilityError(RuleBatchContext rules, string seat, string? id, CommandUserDef? user,
        out int stage)
    {
        stage = 0;
        if (id is null)
            return user is null ? null : NoUser;
        var figure = rules.Board.Figures.Find(f => f.Id == id && f.Owner == seat && !f.IsIncapacitated && EffectRuntime.InPlay(f));
        if (figure is null)
            return NoUser;
        if (user is null)
            return null;
        var unit = rules.Room.Package.Units.Single(u => u.Id == figure.UnitDefId);
        var tags = user.TagsAny is null && user.Tags is null ? [] :
            EffectRuntime.FigureTags(rules.Room, rules.Board, figure, includeNotes: false);
        if (user.UnitName is not null && user.UnitName != unit.Name
            || user.UnitDefIds is not null && !user.UnitDefIds.Contains(unit.Id)
            || user.Faction is not null && user.Faction != unit.Faction
            || user.Small == true && (figure.W != 1 || figure.H != 1)
            || user.Large == true && figure.W <= 1 && figure.H <= 1
            || user.Unique == true && !unit.Unique || user.Massive == true && !unit.Massive
            || user.TagsAny is not null && !user.TagsAny.Any(tags.Contains)
            || user.Tags is not null && !user.Tags.All(tags.Contains))
            return NoUser;
        stage = 1;
        if (user.DuringActivation == true && (rules.Board.ActionState.IsInsertedAction
            || rules.Board.Activation is not { } active || active.Seat != seat || active.FigureId != id))
            return "请由当前激活的本方棋子使用这张指令牌";
        stage = 2;
        if (user.VisibleOpposingPair == true && (!EffectRuntime.VisibleFigures(rules, figure, seat).Any()
            || !EffectRuntime.VisibleFigures(rules, figure, EffectRuntime.Opponent(seat)).Any()))
            return "视线内需要同时有友方和敌方棋子";
        if (user.AdjacentEnemy == true && !SkirmishCommandCards.AdjacentEnemy(rules, figure))
            return "没有相邻的敌方棋子";
        if (user.AdjacentTerminal == true && !SkirmishCommandCards.AdjacentTerminal(rules, figure))
            return "没有相邻的终端";
        return null;
    }

    private static ZoneState Zone(RuleBatchContext rules, string seat, string kind) =>
        rules.Board.Zones.Single(zone => zone.Id == $"{seat}-{kind}");

    internal static bool CanRespond(RuleBatchContext rules, ZoneState hand, CardView card, CardDef definition,
        string seat, string? figureId) =>
        rules.Room.Mode == "skirmish" && !Blocked(rules.Board, seat) && hand.Id == $"{seat}-hand" && hand.Owner == seat
        && !Zone(rules, seat, "play").Disabled && !Zone(rules, seat, "discard").Disabled
        && HandCard(rules, hand, card.Id) is not null && EligibleForCard(rules, seat, figureId, card, definition);

    internal static CommandOffer ResponseOffer(RuleBatchContext rules, ActiveEffect source)
    {
        var physical = HandCard(rules, Zone(rules, source.Seat, "hand"), source.CardId!)!;
        var card = WithCopies(rules, [physical]).First(c => c.DefId == source.Definition.Source.Ref);
        ChoiceOptionView[] users = source.CommandUsers is { } ids
            ? [.. ids.Select(id => new ChoiceOptionView(id, GroupDisplay.InSentence(rules.Room, rules.Board, rules.Board.Figures.Single(f => f.Id == id))))]
            : [new("play", "打出")];
        return new(card, source.Label, users, source.CommandUsers is not null);
    }

    internal static void Respond(RuleBatchContext rules, EffectContinuation response) =>
        SelectPhysical(rules, response.Source.Seat, response.Source.CardId!, response.Source.FigureId,
            response.Source.Definition.Source.Ref, response);

    private static void Reveal(RuleBatchContext rules, Batch batch, EffectContinuation? response = null, bool phase = false)
    {
        var play = batch.Plays[0];
        var hand = Zone(rules, batch.Seat, "hand");
        var physical = HandCard(rules, hand, play.CardId);
        var card = physical is null || play.CopyDefId is null ? physical
            : WithCopies(rules, [physical]).FirstOrDefault(c => c.DefId == play.CopyDefId);
        var definition = card is null ? null : rules.Room.Package.Cards.Single(c => c.Id == card.DefId);
        if (card is not null && definition is not null && !Blocked(rules.Board, batch.Seat)
            && (response is not null || CommandPlayError(rules, batch.Seat, play, definition, !phase, batch.Inserted) is null)
            && EligibleForCard(rules, batch.Seat, play.FigureId, card, definition)
            && (play.AttackCondition is null || CanAttackWith(rules,
                rules.Board.Figures.Single(f => f.Id == play.FigureId), batch.Inserted, batch.Plays)))
        {
            var start = rules.AppendedHookIndex;
            var revealed = Publish(rules, batch.Seat, card, definition, play.FigureId, response is null && !phase);
            var data = JsonSerializer.SerializeToElement(batch, Database.Json);
            // 攻防响应嵌在原攻击内，必须在下一个攻防效果前结清公开和弃牌。
            if (phase || response is not null || batch.Inserted is not null)
                rules.ContinueAfterAppendedHooks(start, Discard, data);
            else
                rules.EnqueueContinuation(Discard, data);
            OfferCancel(rules, batch.Seat, revealed, response);
            return;
        }
        if (response is not null)
            throw new OperationError("指令牌或参战棋子已不符合响应条件");
        // 上一张的效果可能已移走手牌或让使用者离场，此时不能公开下一张牌的身份。
        rules.Log(RuleTiming.CommandCardPlay, "下一张指令牌已不满足打出条件，跳过");
        Continue(rules, batch);
    }

    private static CardView Publish(RuleBatchContext rules, string seat, CardView card, CardDef definition, string? figureId,
        bool asAction = false)
    {
        var hand = Zone(rules, seat, "hand");
        var table = Zone(rules, seat, "play");
        // 公开时即消费许可，被取消也不能再打。仍按从手牌打出触发效果。
        var revealed = card with { FaceUp = true, SecretOwner = null };
        var physical = card.CommandOriginalDefId is { } original
            ? card with { DefId = original, CommandOriginalDefId = null } : card;
        if (!hand.Cards.Remove(physical))
        {
            var owner = EffectRuntime.Opponent(seat);
            if (!rules.Board.Effects.CommandLoans.Remove(new(seat, card.Id))
                || !Zone(rules, owner, "discard").Cards.Remove(physical))
                throw new OperationError("借用的指令牌已不可打出");
            revealed = revealed with { CommandReturnSeat = owner };
        }
        table.Cards.Add(revealed);
        rules.MoveCard(revealed.CommandReturnSeat is { } lender ? Zone(rules, lender, "discard") : hand, table, physical, revealed);
        rules.Log(RuleTiming.CommandCardPlay, $"{rules.Room.Seats[seat].Label} 公开指令牌「{PlayLabel(rules, card, definition)}」");
        EffectRuntime.EnqueueCardMove(rules, hand, table, revealed, figureId, asAction);
        return revealed;
    }

    private static void Finish(RuleBatchContext rules, Batch batch, string? tile = null)
    {
        var id = batch.Plays[0].CardId;
        var table = Zone(rules, batch.Seat, "play");
        var played = table.Cards.Find(card => card.Id == id);
        // 被取消的牌已离开场上区。记录成功结算的实例，后续攻击不依赖使用者仍在场。
        if (played?.DefId is { } defId
            && rules.Room.Package.Effects?.Any(e => e.Source.CommandThisRound && e.Source.Ref == defId) == true)
        {
            if (tile is null && rules.Room.Package.Cards.Single(c => c.Id == defId).CommandChooseTile)
            {
                var options = rules.Board.Map.TileCells!.Select(pair =>
                    new ChoiceOptionView(pair.Key, $"{pair.Key}（{CellLabel.For(pair.Value[0][0], pair.Value[0][1])}）")
                        { Cell = new(pair.Value[0][0], pair.Value[0][1]) }).ToArray();
                rules.Ask(batch.Seat, "effect", "本轮哪块地图生效？", options, TileChoice,
                    JsonSerializer.SerializeToElement(batch, Database.Json), resumeSeat: rules.Seat,
                    source: new(ChoiceSource.Card(rules.Room.Package, defId)));
                return;
            }
            if (tile is not null)
                rules.Log("command.tile", $"选择地图板块 {tile}。");
            rules.Board.Effects.RoundCommands.Add(new(defId, id, batch.Seat, batch.Plays[0].FigureId, tile));
        }
        if (played is { CommandAttachment: false })
        {
            var definition = rules.Room.Package.Cards.Single(c => c.Id == played.DefId);
            if (definition.CommandAttachToUserGroup && rules.Board.Figures.Find(f =>
                f.Id == batch.Plays[0].FigureId && EffectRuntime.InPlay(f)) is { } figure)
            {
                var attached = played with { AttachedToGroupId = figure.GroupId, CommandAttachment = true };
                table.Cards[table.Cards.IndexOf(played)] = attached;
                rules.MoveCard(table, table, played, attached, action: "attach");
            }
            else if (!definition.CommandCancelNext && !definition.CommandStayInPlay)
                DiscardPlayed(rules, batch.Seat, id);
        }
        var user = played is null ? null : rules.Room.Package.Cards.Single(c => c.Id == played.DefId).CommandUser;
        if (played is not null && batch.Plays[0].AttackCondition is { } condition)
            batch = batch with { Applied = [.. batch.Applied ?? [], condition] };
        Continue(rules, batch, user);
    }

    private static void DiscardPlayed(RuleBatchContext rules, string seat, string id)
    {
        var table = Zone(rules, seat, "play");
        if (table.Cards.Find(card => card.Id == id) is { } card)
        {
            table.Cards.Remove(card);
            var owner = card.CommandReturnSeat ?? seat;
            var discarded = card with
            {
                DefId = card.CommandOriginalDefId ?? card.DefId, CommandOriginalDefId = null,
                FaceUp = true, AttachedToGroupId = null, CommandReturnSeat = null
            };
            Zone(rules, owner, "discard").Cards.Add(discarded);
            rules.MoveCard(table, Zone(rules, owner, "discard"), card with { DefId = discarded.DefId }, discarded);
            EffectRuntime.EnqueueDiscard(rules, owner, discarded, table.Id);
        }
    }

    private static void Continue(RuleBatchContext rules, Batch batch, CommandUserDef? user = null)
    {
        var last = batch.Plays.Length == 1;
        if (last && (batch.Inserted is not null || batch.Applied is not null)
            || batch.Plays[0].AttackCondition is null && IsDeclaration(user))
            FinishDeclaration(rules, batch, user);
        if (last)
            return;
        var data = JsonSerializer.SerializeToElement(batch with { Plays = batch.Plays[1..] }, Database.Json);
        if (batch.Inserted is not null)
            rules.ContinueAfterAppendedHooks(rules.AppendedHookIndex, Next, data);
        else
            rules.EnqueueContinuation(Next, data);
    }
}

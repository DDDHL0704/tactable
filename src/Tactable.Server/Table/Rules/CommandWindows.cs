using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal static partial class CommandPlay
{
    internal const string EndAfterStatus = "command.endAfterStatus";
    private const string PhaseChoice = "command.phase";
    // CardId 为空时列出 Timing 能打的全部手牌。升级前存档里排着的是单张牌，没有 Timing，仍按单张问完。
    private sealed record PhaseCard(string Seat, string? CardId, string? DefId = null, string? Timing = null, string[]? Played = null, bool Round = false);

    private static PhaseCard RoundCard(SkirmishRoundWindow window) =>
        new(window.Seat, null, Timing: window.CommandTiming, Played: window.Played, Round: true);

    internal static List<CommandOffer> RoundOffers(RuleBatchContext rules, SkirmishRoundWindow window) =>
        PhaseOffers(rules, RoundCard(window));

    internal static void AskRoundCards(RuleBatchContext rules, SkirmishRoundWindow window) =>
        AskPhase(rules, RoundCard(window));

    internal static void ResolveRoundCard(RuleBatchContext rules, SkirmishRoundWindow window, string option) =>
        ResolvePhase(rules, option, JsonSerializer.SerializeToElement(RoundCard(window), Database.Json));

    internal static bool Blocked(BoardState board, string seat) =>
        board.Effects.CommandPlayBlockedRound.TryGetValue(seat, out var round) && round == board.Round;

    internal static bool DrawBlocked(BoardState board) => board.Effects.CommandDrawBlockedRound == board.Round;

    internal static bool IsCommand(RoomState room, CardView card) =>
        room.Package.Cards.Any(c => c.Id == card.DefId && c.Deck == "command");

    private static EffectDef[] PlayEffects(RuleBatchContext rules, CardDef definition) =>
        rules.Room.Package.Effects?.Where(e => e.Source.Kind == "card" && e.Source.Ref == definition.Id
            && e.Timing.Contains(RuleTiming.CommandCardPlay)).ToArray() ?? [];

    private static string? CommandPlayError(RuleBatchContext rules, string seat, Play play, CardDef definition,
        bool asAction = true, InsertedAction? inserted = null, EffectDef[]? effects = null)
    {
        const string actionError = "请由当前激活棋子支付指令牌所需行动";
        if (definition.CommandAffiliation is { } affiliation && SkirmishRoster.Affiliation(rules, seat) != affiliation)
            return "军队阵营不符合这张指令牌";
        effects ??= PlayEffects(rules, definition);
        if (effects.Any(e => e.Operations is [{ Type: "attachCommandToEnemyGroup" }])
            && !EffectExecution.EnemyCommandGroups(rules.Board, seat).Any())
            return "没有可附属的敌方部署组";
        if (effects.Any(e => e.Operations is [{ Type: "borrowCommand" }])
            && !LoanCandidates(rules.Room, rules.Board, seat).Any())
            return "对手弃牌堆没有可借用的指令牌";
        if (effects.Any(e => e.Operations is [{ Type: "searchCommandByFigureName" }])
            && !SkirmishCommandCards.AdjacentAllies(rules, seat, play.FigureId).Any())
            return "没有相邻的友方棋子";
        if (IsDeclaration(definition.CommandUser)
            && !CanDeclare(rules, seat, play, definition.CommandUser!, effects, inserted))
            return "当前不能宣告这张牌指定的攻击或能力";
        var cost = effects.Sum(e => EffectExecution.ActionCost(e.Cost));
        // 揭示前沿用结算时的攻击额度和首步目标预检。取消的牌不扣行动。
        var missing = effects.Sum(e => (long)(e.Cost?.MovementPoints ?? 0)) - rules.Board.ActionState.MovementPoints;
        if (missing > 0)
            return rules.Board.Activation?.Seat == seat ? $"打这张牌还差{missing}移动点" : "当前激活棋子的移动点不足";
        foreach (var effect in effects.Where(e => e.Cost?.CountsAsAttack == true || e.Cost?.MovementPoints is not null
            || e.Cost?.ActionOptions is not null
            || e.Operations.FirstOrDefault()?.Type == "reinforceAdjacent"))
        {
            var source = new ActiveEffect(play.CardId, seat == "p1" ? RuleHookScope.P1 : RuleHookScope.P2,
                0, effect, definition.Name, seat, play.FigureId, play.CardId);
            var window = new EffectWindow(seat, play.FigureId, play.CardId, Values: EffectRuntime.Fields(("card.id", play.CardId)));
            var state = new EffectContinuation(source, new(RuleTiming.CommandCardPlay, play.CardId, null, seat), window);
            state.Steps.Add(new(effect.Operations[0], null));
            var preview = new EffectExecution(rules, state);
            if (!preview.HasAdjacentReinforcementCandidate())
                return "没有可增援的棋子、相邻空格或可用的指令牌堆";
            if (!preview.CanPayPreviewCosts())
                return effect.Cost?.MovementPoints is null ? actionError : "当前激活棋子无法支付移动点";
            if (!preview.HasRequiredAttackCandidate())
                return effect.Operations[0].Type == "extraAttack" ? "当前没有可用的攻击或合法目标" : actionError;
        }
        if (cost > 0 && !(rules.Board.Activation is { FigureId: not null } active && active.Seat == seat
            && !FigureConditionHooks.PreventsSpecialActions(rules.Room.Package, ActionEngine.CurrentFigure(rules.Board))
            && active.FigureId == play.FigureId && ActionEngine.UnrestrictedActions(rules.Board, active) >= cost))
            return actionError;
        // 公开后效果一条都用不上，牌会白白弃掉。公开前就拦下，牌留在手里。
        var usable = effects.Where(e => e.Source.CommandResponse is null).ToArray();
        var played = EffectRuntime.CommandPlayWindow(rules.Board, seat, play.CardId, play.FigureId, asAction);
        return usable.Length == 0 || usable.Any(e => e.Fallback is not null
            || CanResolve(rules, seat, play.CardId, play.FigureId, definition, e, played))
            ? null : "现在没有合法目标，或不满足这张牌的使用条件";
    }

    private static bool CanResolve(RuleBatchContext rules, string seat, string cardId, string? figureId, CardDef definition,
        EffectDef effect, EffectWindow window)
    {
        var source = new ActiveEffect(cardId, seat == "p1" ? RuleHookScope.P1 : RuleHookScope.P2,
            0, effect, definition.Name, seat, figureId, cardId);
        var state = new EffectContinuation(source, new(RuleTiming.CommandCardPlay, cardId, null, seat), window);
        var preview = new EffectExecution(rules, state);
        state.Steps.AddRange(effect.Operations.Select(operation => new EffectStep(operation, null)));
        return preview.Matches(effect.Conditions) && preview.CanStart();
    }

    internal static bool QueueWindow(RuleBatchContext rules, string timing)
    {
        if (rules.Room.Mode != "skirmish")
            return false;
        string[] seats = [rules.Board.Initiative, EffectRuntime.Opponent(rules.Board.Initiative)];
        if (!seats.Any(seat => PhaseOffers(rules, new(seat, null, Timing: timing)).Count > 0))
            return false;
        // 后手方到自己的窗口才列牌。先手方的出牌可能改变它能打哪些。
        foreach (var seat in seats)
            rules.EnqueueContinuation(PhaseChoice, JsonSerializer.SerializeToElement(new PhaseCard(seat, null, Timing: timing), Database.Json));
        return true;
    }

    // 同一时点同名牌只能打一张，已打过的名称不再列出。
    private static List<CommandOffer> PhaseOffers(RuleBatchContext rules, PhaseCard window)
    {
        var offers = new List<CommandOffer>();
        var names = new HashSet<string>(window.Played ?? []);
        foreach (var card in WithCopies(rules, PlayableCards(rules, Zone(rules, window.Seat, "hand"))))
        {
            if (rules.Room.Package.Cards.FirstOrDefault(c => c.Id == card.DefId && c.CommandWindow == window.Timing)
                is not { } def || names.Contains(def.Name))
                continue;
            var users = PhaseOptions(rules, window.Seat, card, def).ToArray();
            if (users.Length > 0 && names.Add(def.Name))
                offers.Add(new(card, PlayLabel(rules, card, def), users, def.CommandUser is not null));
        }
        return offers;
    }

    private static IEnumerable<ChoiceOptionView> PhaseOptions(RuleBatchContext rules, string seat, CardView card, CardDef def)
    {
        var hand = Zone(rules, seat, "hand");
        if (def.CommandChooseTile && rules.Board.Map.TileCells is not { Count: > 0 })
            yield break;
        if (Blocked(rules.Board, seat) || hand.Disabled || HandCard(rules, hand, card.Id) is null
            || Zone(rules, seat, "play").Disabled || Zone(rules, seat, "discard").Disabled)
            yield break;
        if (def.CommandUser is null)
        {
            if (Matches(null))
                yield return new("play", "打出");
        }
        else
            foreach (var figure in rules.Board.Figures)
                if (EligibleForCard(rules, seat, figure.Id, card, def) && Matches(figure.Id))
                    yield return new(figure.Id, GroupDisplay.InSentence(rules.Room, rules.Board, figure));

        bool Matches(string? figureId)
        {
            // 和公开前用同一个检查，免得列出来的牌点了打出又被跳过。
            if (CommandPlayError(rules, seat, new(card.Id, figureId), def, false) is not null)
                return false;
            if (!def.CommandRequiresMatch)
                return true;
            var window = EffectRuntime.CommandPlayWindow(rules.Board, seat, card.Id, figureId, false);
            return rules.Room.Package.Effects?.Any(effect => effect.Source.Kind == "card" && effect.Source.Ref == def.Id
                && effect.Timing is [RuleTiming.CommandCardPlay] && effect.Conditions is not null
                && CanResolve(rules, seat, card.Id, figureId, def, effect, window)) == true;
        }
    }

    private static void AskPhase(RuleBatchContext rules, PhaseCard window)
    {
        List<CommandOffer> offers;
        if (window.CardId is null)
            offers = PhaseOffers(rules, window);
        else
        {
            if (HandCard(rules, Zone(rules, window.Seat, "hand"), window.CardId) is not { } physical
                || WithCopies(rules, [physical]).FirstOrDefault(c => c.DefId == (window.DefId ?? physical.DefId)) is not { } card)
                return;
            var def = rules.Room.Package.Cards.Single(c => c.Id == card.DefId);
            offers = PhaseOptions(rules, window.Seat, card, def).ToArray() is { Length: > 0 } users
                ? [new(card, PlayLabel(rules, card, def), users, def.CommandUser is not null)] : [];
        }
        if (offers.Count == 0)
            return;
        var single = offers.Count == 1 ? offers[0] : null;
        var data = single is null ? window : window with { CardId = single.Card.Id, DefId = single.Card.DefId };
        rules.Ask(window.Seat, "effect", single is null ? CommandOffer.Prompt : $"要不要打出指令牌「{single.Label}」？",
            single is null ? CommandOffer.List(offers) : [.. single.Choices, new("@skip", "跳过")],
            PhaseChoice, JsonSerializer.SerializeToElement(data, Database.Json), resumeSeat: rules.Seat,
            source: single?.PrivateSource(window.Seat));
    }

    private static void ResolvePhase(RuleBatchContext rules, string option, JsonElement? data)
    {
        var window = data!.Value.Deserialize<PhaseCard>(Database.Json)!;
        if (option == "@skip")
        {
            if (window.Round)
                rules.AdvanceRoundSide();
            return;
        }
        var list = window with { CardId = null, DefId = null };
        if (option == CommandOffer.Back)
        {
            if (!window.Round)
                AskPhase(rules, list);
            return;
        }
        if (window.CardId is null)
        {
            var offer = PhaseOffers(rules, window).Single(o => o.Id == option);
            window = window with { CardId = offer.Card.Id, DefId = offer.Card.DefId };
            if (offer.Users.Length > 1)
            {
                rules.Ask(window.Seat, "effect", offer.UserPrompt, offer.UserChoices,
                    PhaseChoice, JsonSerializer.SerializeToElement(window, Database.Json), resumeSeat: rules.Seat,
                    source: offer.PrivateSource(window.Seat));
                return;
            }
            option = offer.Users[0].Id;
        }
        var defId = window.DefId ?? HandCard(rules, Zone(rules, window.Seat, "hand"), window.CardId!)!.DefId;
        // 这张牌的响应、效果和弃置都结完，再列一次还能打的牌。
        if (window.Round)
            rules.RecordRoundCard(rules.Room.Package.Cards.Single(c => c.Id == defId).Name);
        else if (window.Timing is not null)
            rules.EnqueueContinuationNext(PhaseChoice, JsonSerializer.SerializeToElement(list with
                { Played = [.. window.Played ?? [], rules.Room.Package.Cards.Single(c => c.Id == defId).Name] }, Database.Json));
        SelectPhysical(rules, window.Seat, window.CardId!, option == "play" ? null : option, defId, null);
    }
}

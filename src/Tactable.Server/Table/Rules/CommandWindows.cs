using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal static partial class CommandPlay
{
    internal const string EndAfterStatus = "command.endAfterStatus";
    private const string PhaseChoice = "command.phase";
    private sealed record PhaseCard(string Seat, string CardId, string? DefId = null);

    internal static bool Blocked(BoardState board, string seat) =>
        board.Effects.CommandPlayBlockedRound.TryGetValue(seat, out var round) && round == board.Round;

    internal static bool DrawBlocked(BoardState board) => board.Effects.CommandDrawBlockedRound == board.Round;

    internal static bool IsCommand(RoomState room, CardView card) =>
        room.Package.Cards.Any(c => c.Id == card.DefId && c.Deck == "command");

    private static string? CommandPlayError(RuleBatchContext rules, string seat, Play play, CardDef definition)
    {
        const string actionError = "请由当前激活棋子支付指令牌所需行动";
        var effects = rules.Room.Package.Effects?.Where(e => e.Source.Kind == "card" && e.Source.Ref == definition.Id
            && e.Timing.Contains(RuleTiming.CommandCardPlay)).ToArray() ?? [];
        if (effects.Any(e => e.Operations is [{ Type: "attachCommandToEnemyGroup" }])
            && !EffectExecution.EnemyCommandGroups(rules.Board, seat).Any())
            return "没有可附属的敌方部署组";
        if (effects.Any(e => e.Operations is [{ Type: "borrowCommand" }])
            && !LoanCandidates(rules.Room, rules.Board, seat).Any())
            return "对手弃牌堆没有可借用的指令牌";
        if (effects.Any(e => e.Operations is [{ Type: "searchCommandByFigureName" }])
            && !SkirmishCommandCards.AdjacentAllies(rules, seat, play.FigureId).Any())
            return "没有相邻的友方棋子";
        var cost = effects.Sum(e => EffectExecution.ActionCost(e.Cost));
        // 揭示前沿用结算时的攻击额度和首步目标预检。取消的牌不扣行动。
        if (effects.Sum(e => (long)(e.Cost?.MovementPoints ?? 0)) > rules.Board.ActionState.MovementPoints)
            return "当前激活棋子的移动点不足";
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
        return cost == 0 || rules.Board.Activation is { FigureId: not null } active && active.Seat == seat
            && !FigureConditionHooks.PreventsSpecialActions(rules.Room.Package, ActionEngine.CurrentFigure(rules.Board))
            && active.FigureId == play.FigureId && ActionEngine.UnrestrictedActions(rules.Board, active) >= cost
            ? null : actionError;
    }

    internal static bool QueueWindow(RuleBatchContext rules, string timing)
    {
        if (rules.Room.Mode != "skirmish")
            return false;
        var queued = false;
        foreach (var seat in new[] { rules.Board.Initiative, EffectRuntime.Opponent(rules.Board.Initiative) })
        {
            var names = new HashSet<string>();
            foreach (var card in WithCopies(rules, PlayableCards(rules, Zone(rules, seat, "hand"))))
            {
                if (rules.Room.Package.Cards.FirstOrDefault(c => c.Id == card.DefId && c.CommandWindow == timing)
                    is not { } def || !PhaseOptions(rules, seat, card, def).Any() || !names.Add(def.Name))
                    continue;
                rules.EnqueueContinuation(PhaseChoice, JsonSerializer.SerializeToElement(new PhaseCard(seat, card.Id, def.Id), Database.Json));
                queued = true;
            }
        }
        return queued;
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
                    yield return new(figure.Id, figure.Label);

        bool Matches(string? figureId)
        {
            if (!def.CommandRequiresMatch)
                return true;
            var window = EffectRuntime.CommandPlayWindow(rules.Board, seat, card.Id, figureId, false);
            foreach (var effect in rules.Room.Package.Effects ?? [])
            {
                if (effect.Source.Kind != "card" || effect.Source.Ref != def.Id
                    || effect.Timing is not [RuleTiming.CommandCardPlay] || effect.Conditions is null)
                    continue;
                var source = new ActiveEffect(card.Id, seat == "p1" ? RuleHookScope.P1 : RuleHookScope.P2,
                    0, effect, def.Name, seat, figureId, card.Id);
                var state = new EffectContinuation(source, new(RuleTiming.CommandCardPlay, card.Id, null, seat), window);
                var preview = new EffectExecution(rules, state);
                state.Steps.AddRange(effect.Operations.Select(operation => new EffectStep(operation, null)));
                if (preview.Matches(effect.Conditions) && preview.CanStart())
                    return true;
            }
            return false;
        }
    }

    private static void AskPhase(RuleBatchContext rules, JsonElement data)
    {
        var (seat, id, defId) = data.Deserialize<PhaseCard>(Database.Json)!;
        if (HandCard(rules, Zone(rules, seat, "hand"), id) is not { } physical
            || WithCopies(rules, [physical]).FirstOrDefault(c => c.DefId == (defId ?? physical.DefId)) is not { } card)
            return;
        var def = rules.Room.Package.Cards.Single(c => c.Id == card.DefId);
        var options = PhaseOptions(rules, seat, card, def).ToArray();
        if (options.Length > 0)
            rules.Ask(seat, "effect", $"是否打出指令牌「{PlayLabel(rules, card, def)}」？",
                [.. options, new("@skip", "跳过")], PhaseChoice, data, resumeSeat: rules.Seat);
    }

    private static void ResolvePhase(RuleBatchContext rules, string option, JsonElement? data)
    {
        if (option == "@skip")
            return;
        var (seat, id, defId) = data!.Value.Deserialize<PhaseCard>(Database.Json)!;
        SelectPhysical(rules, seat, id, option == "play" ? null : option, defId, null);
    }
}

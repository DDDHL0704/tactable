using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal static partial class CommandPlay
{
    internal const string EndAfterStatus = "command.endAfterStatus";
    private const string PhaseChoice = "command.phase";
    private sealed record PhaseCard(string Seat, string CardId);

    internal static bool Blocked(BoardState board, string seat) =>
        board.Effects.CommandPlayBlockedRound.TryGetValue(seat, out var round) && round == board.Round;

    internal static bool DrawBlocked(BoardState board) => board.Effects.CommandDrawBlockedRound == board.Round;

    internal static bool IsCommand(RoomState room, CardView card) =>
        room.Package.Cards.Any(c => c.Id == card.DefId && c.Deck == "command");

    private static bool CanPayCommand(RuleBatchContext rules, string seat, Play play, CardDef definition)
    {
        var cost = rules.Room.Package.Effects?.Where(e => e.Source.Kind == "card" && e.Source.Ref == definition.Id
            && e.Timing.Contains(RuleTiming.CommandCardPlay)).Sum(e => EffectExecution.ActionCost(e.Cost)) ?? 0;
        return cost == 0 || rules.Board.Activation is { FigureId: not null } active && active.Seat == seat
            && !FigureConditionHooks.PreventsSpecialActions(rules.Room.Package, ActionEngine.CurrentFigure(rules.Board))
            && active.FigureId == play.FigureId && ActionEngine.UnrestrictedActions(rules.Board, active) >= cost;
    }

    internal static bool QueueWindow(RuleBatchContext rules, string timing)
    {
        if (rules.Room.Mode != "skirmish")
            return false;
        var queued = false;
        foreach (var seat in new[] { rules.Board.Initiative, EffectRuntime.Opponent(rules.Board.Initiative) })
        {
            var names = new HashSet<string>();
            foreach (var card in Zone(rules, seat, "hand").Cards)
            {
                if (rules.Room.Package.Cards.FirstOrDefault(c => c.Id == card.DefId && c.CommandWindow == timing)
                    is not { } def || !PhaseOptions(rules, seat, card, def).Any() || !names.Add(def.Name))
                    continue;
                rules.EnqueueContinuation(PhaseChoice, JsonSerializer.SerializeToElement(new PhaseCard(seat, card.Id), Database.Json));
                queued = true;
            }
        }
        return queued;
    }

    private static IEnumerable<ChoiceOptionView> PhaseOptions(RuleBatchContext rules, string seat, CardView card, CardDef def)
    {
        var hand = Zone(rules, seat, "hand");
        if (Blocked(rules.Board, seat) || hand.Disabled || HandCard(hand, card.Id) is null
            || Zone(rules, seat, "play").Disabled || Zone(rules, seat, "discard").Disabled)
            yield break;
        if (def.CommandUser is null)
            yield return new("play", "打出");
        else
            foreach (var figure in rules.Board.Figures)
                if (Eligible(rules, seat, figure.Id, def.CommandUser))
                    yield return new(figure.Id, figure.Label);
    }

    private static void AskPhase(RuleBatchContext rules, JsonElement data)
    {
        var (seat, id) = data.Deserialize<PhaseCard>(Database.Json)!;
        if (HandCard(Zone(rules, seat, "hand"), id) is not { } card)
            return;
        var def = rules.Room.Package.Cards.Single(c => c.Id == card.DefId);
        var options = PhaseOptions(rules, seat, card, def).ToArray();
        if (options.Length > 0)
            rules.Ask(seat, "effect", $"是否打出指令牌「{ContentName.Display(def.Name, def.NameZh)}」？",
                [.. options, new("@skip", "跳过")], PhaseChoice, data, resumeSeat: rules.Seat);
    }

    private static void ResolvePhase(RuleBatchContext rules, string option, JsonElement? data)
    {
        if (option == "@skip")
            return;
        var (seat, id) = data!.Value.Deserialize<PhaseCard>(Database.Json)!;
        Reveal(rules, new(seat, [new(id, option == "play" ? null : option)]), phase: true);
    }
}

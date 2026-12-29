using System.Text.Json;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal sealed partial class RuleBatchContext
{
    private const string CommandOffers = "command.offer";

    internal static void RegisterCommandOffers(RuleHooks hooks) =>
        hooks.RegisterChoice(CommandOffers, (rules, option, data) => rules.ResolveCommandOffer(option, data));

    // 同一时点几张手牌都能响应时一次列完。只有一张时仍由效果自己询问。
    private bool AskCommandOffers()
    {
        var offers = PendingCommandOffers();
        if (offers.Count < 2)
            return false;
        var options = CommandOffer.List(offers.Select(o => o.Offer));
        for (var i = 0; i < offers.Count; i++)
            options[i] = BoardActions.WithAttackHint(this, offers[i].State, options[i]);
        Ask(offers[0].State.Source.Seat, "effect", CommandOffer.Prompt, options,
            CommandOffers, rollId: offers[0].State.Window.AttackId);
        return true;
    }

    private void ResolveCommandOffer(string option, JsonElement? data)
    {
        // 待选期间队列和桌面都不变，重新取一遍就是刚才列出的那几张。
        var offers = PendingCommandOffers();
        if (option == EffectRuntime.Skip)
        {
            foreach (var skipped in offers.OrderByDescending(o => o.Index))
                batch.Queue.RemoveAt(skipped.Index);
            return;
        }
        if (option == CommandOffer.Back)
            return;
        var selected = data is { } card ? card.GetString() : option;
        var (index, state, offer) = offers.Single(o => o.Offer.Id == selected);
        if (data is null && offer.Users.Length > 1)
        {
            Ask(state.Source.Seat, "effect", offer.UserPrompt, offer.UserChoices, CommandOffers,
                JsonSerializer.SerializeToElement(offer.Id), rollId: state.Window.AttackId,
                source: offer.PrivateSource(state.Source.Seat));
            return;
        }
        batch.Queue.RemoveAt(index);
        if (offer.NamesUser)
            state = state with { Source = state.Source with { FigureId = data is null ? offer.Users[0].Id : option } };
        // 其余候选留在队列里，这张结算完会重新检查并再列一次。
        CommandPlay.Respond(this, state);
    }

    private List<(int Index, EffectContinuation State, CommandOffer Offer)> PendingCommandOffers()
    {
        var offers = new List<(int, EffectContinuation, CommandOffer)>();
        if (Room.Mode != "skirmish" || batch.Queue is not [{ Continuation: false } first, ..]
            || !EffectRuntime.IsCommandResponse(Room.Package, first.EffectId))
            return offers;
        string? seat = null;
        for (var i = 0; i < batch.Queue.Count; i++)
        {
            var hook = batch.Queue[i];
            if (hook.Continuation || hook.Trigger.Key != first.Trigger.Key || hook.Trigger.Timing != first.Trigger.Timing
                || !hook.EffectId.StartsWith(EffectRuntime.IdPrefix, StringComparison.Ordinal))
                break;
            var state = EffectRuntime.Prepare(this, hook);
            if (state is null || !new EffectExecution(this, state).CanStart())
                continue;
            // 中间夹着会生效的其他效果时先停下。它的结果可能影响后面的牌打不打。
            var source = state.Source;
            if (source.Definition.Source.CommandResponse is null || (seat ??= source.Seat) != source.Seat)
                break;
            offers.Add((i, state, CommandPlay.ResponseOffer(this, source)));
        }
        return offers;
    }
}

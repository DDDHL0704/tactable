using System.Text.Json;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal sealed record SkirmishRoundWindow(RuleTrigger Trigger, string First, int Stage = 0, string[]? Played = null, bool SkipCards = false)
{
    internal string Seat => Stage == 1 ? First : EffectRuntime.Opponent(First);
    internal string CommandTiming => Trigger.Timing == RuleTiming.RoundEnd ? RuleTiming.RoundEnd : RuleTiming.RoundStart;
}

internal sealed partial class RuleBatchContext
{
    private const string RoundOrder = "round.order";
    private sealed record RoundOptions(QueuedRuleHook[] Abilities);

    internal bool HasRoundWindow => batch.RoundWindow is not null;

    internal void BeginRoundWindow(string timing, string key)
    {
        if (Room.Mode != "skirmish" || !Board.SkirmishSetupCompleted)
        {
            Enqueue(timing, key);
            return;
        }
        var trigger = new RuleTrigger(timing, key, null, Seat);
        var window = new SkirmishRoundWindow(trigger, Board.Initiative);
        // 没有任何开场响应时，旧客户端仍能用第一次激活直接完成布置。
        if (timing == RuleTiming.SkirmishSetupComplete && !HasHooks(trigger)
            && CommandPlay.RoundOffers(this, window with { Stage = 1 }).Count == 0
            && CommandPlay.RoundOffers(this, window with { Stage = 2 }).Count == 0)
            return;
        batch.RoundWindow = window;
        EnqueueHooks(trigger, AppendedHookIndex, RuleHookScope.Mission);
    }

    // 旧队列、插入行动、伤害和待选都清空后，才按此刻的桌面查下一项。
    private bool ContinueRoundWindow()
    {
        if (batch.RoundWindow is not { } window || Board.SkirmishResult is not null)
            return false;
        if (window.Stage == 0)
        {
            AdvanceRoundSide();
            if (window.Trigger.Timing == RuleTiming.RoundEnd)
            {
                SkirmishControl.Score(this);
                SettleScore();
                if (Board.SkirmishResult is null)
                    SkirmishHazards.Queue(this);
            }
            return true;
        }
        var scope = window.Seat == "p1" ? RuleHookScope.P1 : RuleHookScope.P2;
        var abilities = new List<QueuedRuleHook>();
        var hideOptionCount = false;
        foreach (var (id, side, order) in hooks.Effects(this, window.Trigger))
        {
            if (side != scope || batch.Scheduled.Contains(new(window.Trigger.Timing, id, window.Trigger.Key)))
                continue;
            var hook = new QueuedRuleHook(id, window.Trigger, OrderBy: order);
            if (order != "controller")
            {
                if (abilities.Count == 0)
                {
                    QueueAbility(hook);
                    return true;
                }
                break;
            }
            if (EffectRuntime.Prepare(this, hook) is { } state && EligibleForOrder(state, ref hideOptionCount))
                abilities.Add(hook);
        }

        List<CommandOffer> cards = window.SkipCards ? [] : CommandPlay.RoundOffers(this, window);
        if (abilities.Count == 0)
        {
            if (cards.Count > 0)
                CommandPlay.AskRoundCards(this, window);
            else
                AdvanceRoundSide();
            return true;
        }
        if (abilities.Count == 1 && cards.Count == 0)
        {
            QueueAbility(abilities[0]);
            return true;
        }
        var options = new List<ChoiceOptionView>();
        var optional = true;
        foreach (var hook in abilities)
        {
            var state = EffectRuntime.Prepare(this, hook)!;
            options.Add(OrderOption(state, options.Count, window.Seat));
            optional &= CanSkip(state);
        }
        options.AddRange(CommandOffer.List(cards).Where(o => o.Id != EffectRuntime.Skip));
        if (optional)
            options.Add(new(EffectRuntime.Skip, cards.Count == 0 ? "都不用" : "都不用，也不打指令牌"));
        Ask(window.Seat, "effect", "先结算哪项效果？", [.. options], RoundOrder,
            JsonSerializer.SerializeToElement(new RoundOptions([.. abilities]), Database.Json), resumeSeat: Seat,
            hideOptionCount: hideOptionCount);
        return true;
    }

    private void QueueAbility(QueuedRuleHook hook)
    {
        Schedule(hook.Trigger, hook.EffectId);
        batch.Queue.Add(hook with { OrderBy = null });
    }

    internal void AdvanceRoundSide()
    {
        var window = batch.RoundWindow!;
        if (window.Stage == 2)
        {
            batch.RoundWindow = null;
            EnqueueHooks(window.Trigger, AppendedHookIndex, RuleHookScope.AfterSides);
        }
        else
            batch.RoundWindow = window with { Stage = window.Stage + 1, Played = null, SkipCards = false };
    }

    internal void RecordRoundCard(string name)
    {
        var window = batch.RoundWindow!;
        batch.RoundWindow = window with { Played = [.. window.Played ?? [], name] };
    }

    internal static void RegisterRoundOrder(RuleHooks hooks) =>
        hooks.RegisterChoice(RoundOrder, (rules, option, data) =>
        {
            var choices = data!.Value.Deserialize<RoundOptions>(Database.Json)!;
            if (option == EffectRuntime.Skip)
            {
                foreach (var ability in choices.Abilities)
                    rules.Schedule(ability.Trigger, ability.EffectId);
                rules.batch.RoundWindow = rules.batch.RoundWindow! with { SkipCards = true };
            }
            else if (int.TryParse(option, out var index))
                rules.QueueAbility(choices.Abilities[index] with { Chosen = true });
            else
                CommandPlay.ResolveRoundCard(rules, rules.batch.RoundWindow!, option);
        });
}

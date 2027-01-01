using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    internal const string CommandDrawContinuation = "skirmish.commandDraw";

    private static IEnumerable<FigureView> SearchPayers(RuleBatchContext context, string owner, string tag) =>
        context.Board.Figures.Where(f => f.Owner == owner && !f.IsIncapacitated && EffectRuntime.InPlay(f)
            && FigureRules.CanBeTargeted(context.Board, f)
            && EffectRuntime.FigureTags(context.Room, context.Board, f).Contains(tag));

    // 不预查牌堆中有无匹配牌。先决定是否横置，再抽取剩余张数，最后才检索。
    internal static bool QueueCommandSearch(RuleBatchContext context, ZoneState deck, ZoneState hand, int count,
        string? discardPrompt = null, string? revealId = null)
    {
        var board = context.Board;
        if (context.Room.Mode != "skirmish" || count <= 0 || hand.Owner is not ("p1" or "p2") ||
            hand.Id != $"{hand.Owner}-hand" || deck.Id != $"{hand.Owner}-deck" || CommandPlay.DrawBlocked(board)
            || board.Zones.Find(z => z.Id == $"{hand.Owner}-play" && !z.Disabled) is not { } play)
            return false;
        var owner = hand.Owner;
        foreach (var card in play.Cards)
        {
            if (!card.FaceUp || card.SecretOwner is not null
                || CardLifecycle.UnavailableReason(CampaignCards.Lifecycle(board, play, card)) is not null
                || context.Room.Package.Cards.FirstOrDefault(c => c.Id == card.DefId) is not { } definition
                || definition.SkirmishUpgrade?.CommandDrawSearchTag is not { } tag
                || !SearchPayers(context, owner, tag).Any()
                || deck.Cards.Take(count).Any(c => !CommandPlay.IsCommand(context.Room, c)))
                continue;
            var operation = new EffectOp(CommandDrawContinuation)
            {
                Arguments = EffectRuntime.Fields(("count", count), ("tag", tag), ("discardOnePrompt", discardPrompt))
            };
            var effect = new EffectDef(CommandDrawContinuation, 1, new("card", definition.Id), "triggered",
                [CommandDrawContinuation], [operation]);
            var label = ContentName.Display(definition.Name, definition.NameZh);
            var source = new ActiveEffect(card.Id, owner == "p1" ? RuleHookScope.P1 : RuleHookScope.P2, 0,
                effect, label, owner, CardId: card.Id);
            var pending = new EffectContinuation(source, new(CommandDrawContinuation, RoomState.NewId(), null, owner),
                new(owner, CardId: card.Id, Values: [])) { Steps = [new(operation, null)], CostPaid = true };
            // 跨待选只按实例认亮出的牌，同名的另一张仍是独立的一次入手。
            if (revealId is not null)
            {
                pending.PendingRevealId = revealId;
                pending.Selections["shownInstance"] = deck.Cards[0].Id;
            }
            context.EnqueueContinuation(CommandDrawContinuation, JsonSerializer.SerializeToElement(pending, Database.Json));
            return true;
        }
        return false;
    }

    private void SearchOnDraw()
    {
        if (CommandDrawZones() is not { } zones)
            return;
        var (deck, hand) = zones;
        var tag = ArgText("tag")!;
        if (!state.Selections.ContainsKey("dealt"))
        {
            var count = Number("count", 1);
            var use = Pick("search", [new("activate", "横置并少抽一张")],
                $"要不要横置{PromptEffectLabel}，少抽一张并按特性找指令牌？", optional: true);
            if (rules.IsPaused)
                return;
            if (use is not null)
            {
                var play = Board.Zones.Single(z => z.Id == $"{Seat}-play");
                var index = play.Cards.FindIndex(c => c.Id == Source.CardId);
                play.Cards[index] = CardLifecycle.Exhaust(CampaignCards.Lifecycle(Board, play, play.Cards[index])).Card;
                count--;
                rules.Log("effect.cost", $"横置{EffectLabel}，少抽一张指令牌。");
            }
            for (var i = 0; i < count; i++)
                state.Selections[$"drawn:{i}"] = deck.Cards[i].Id;
            if (count > 0)
            {
                DrawCards(deck, hand, count, Seat, "owner", allowSearch: false, revealId: state.PendingRevealId);
                rules.Log(RuleTiming.CardDraw, $"{rules.Room.Seats[Seat].Label} 抽取 {count} 张指令牌");
            }
            state.Selections["dealt"] = use ?? "skip";
        }
        if (state.Selections["dealt"] == "activate" && !state.Selections.ContainsKey("settled"))
        {
            if (!SearchAndSuffer(deck, hand, tag))
                return;
            state.Selections["settled"] = "done";
        }
        if (ArgText("discardOnePrompt") is { } prompt)
            DiscardDrawn(hand, Board.Zones.Single(z => z.Id == $"{Seat}-discard"), prompt);
        // 具体步骤已有日志，跳过替换时不记录升级牌生效。
        state.Changed = false;
    }

    private bool SearchAndSuffer(ZoneState deck, ZoneState hand, string tag)
    {
        if (!state.Selections.TryGetValue("revealed", out var revealed))
        {
            var options = (from card in deck.Cards
                           let def = UsableCommandDefinition(card, Seat)
                           where def?.CommandUser?.Tags?.Contains(tag) == true || def?.CommandUser?.TagsAny?.Contains(tag) == true
                           select new ChoiceOptionView(card.Id, ContentName.Display(def.Name, def.NameZh))).ToArray();
            var selected = Pick("match", options, "展示哪张指令牌并加入手牌？", always: true, hideOptionCount: true);
            if (rules.IsPaused)
                return false;
            var sameCard = state.PendingRevealId is not null && selected == state.Selections["shownInstance"];
            rules.FinishReveal(state.PendingRevealId, sameCard ? "hand" : "shuffle");
            if (selected is not null)
            {
                var index = deck.Cards.FindIndex(c => c.Id == selected);
                var card = deck.Cards[index];
                Remember(deck, index, card);
                deck.Cards.RemoveAt(index);
                hand.Cards.Add(card with { FaceUp = false, SecretOwner = null, Exhausted = false });
                var label = options.Single(o => o.Id == selected).Label;
                rules.Log("card.reveal", $"{rules.Room.Seats[Seat].Label} 展示指令牌「{label}」并加入手牌",
                    changes: sameCard ? null : [LogChange.Reveal(card.DefId, "hand") with { FromZoneId = deck.Id }]);
                state.Selections["revealed"] = revealed = card.DefId!;
            }
            ShuffleDeck(deck);
            rules.Log("card.shuffle", "洗混指令牌堆");
            if (selected is null)
                return true;
        }
        var cost = rules.Room.Package.Cards.Single(c => c.Id == revealed).Cost ?? 0;
        if (cost == 0)
            return true;
        var payers = SearchPayers(rules, Seat, tag).ToArray();
        var choices = payers.Select(f => new ChoiceOptionView(f.Id, GroupDisplay.InSentence(rules.Room, Board, f, Seat))
            { Cell = new(f.X!.Value, f.Y!.Value) }).ToArray();
        if (Pick("payer", choices, $"哪名友军承受{cost}疲劳？") is not { } id)
            return !rules.IsPaused;
        SufferStrain(payers.Single(f => f.Id == id), cost);
        return !rules.IsPaused;
    }
}

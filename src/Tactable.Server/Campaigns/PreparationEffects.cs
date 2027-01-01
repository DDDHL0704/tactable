using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table;

namespace Tactable.Server.Campaigns;

internal sealed record PreparationStart(string Seat, string[] Sources, string[]? Candidates = null, string[]? Kept = null);
internal sealed record PreparationSelection(string Seat, string SourceId, string? DeckId = null);

internal static class PreparationEffects
{
    public static long ExtraShopDraws(Campaign campaign) =>
        OwnedSources(campaign).Where(item => item.Card.Seat == "p2" && item.Effect.Op == "drawExtraShopOffer")
            .Sum(item => (long)item.Effect.Amount!.Value);

    public static (string[] Payments, string[] Commander) InitialSources(Campaign campaign)
    {
        var sources = OwnedSources(campaign).Where(item => item.Card.Seat == "p1").ToArray();
        return (
            sources.Where(item => item.Effect.Op == "payToDiscard")
                .Select(item => item.Card.Id).ToArray(),
            // 先处理英雄回应，额外候选与本轮常规候选一起抽。
            sources.Where(item => item.Effect.Op == "payToDiscardAtCommanderStart")
                .Concat(sources.Where(item => item.Effect.Op == "orderAgenda"))
                .Select(item => item.Card.Id).ToArray());
    }

    public static ChoiceView? Choice(Campaign campaign, string seat)
    {
        if (CampaignRewards.FinalReward(campaign) is { } reward)
            return reward.Seat != seat ? null : View(campaign, $"领取延后奖励「{reward.Label}」",
                reward.ChooseHero ? campaign.Story!.Heroes.Select(hero =>
                    new ChoiceOptionView($"hero:{hero.Id}", ContentName.Display(hero.Name, hero.NameZh)))
                    : [new("accept", "现在领取")]);
        if (seat == "p1" && PendingEarnedVillain(campaign) is { } earned)
            return View(campaign, earned.Choice.Prompt, earned.Candidates.Select(unit =>
                new ChoiceOptionView(unit.Id, ContentName.Display(unit.Name, unit.NameZh))));
        if (PreparationRules.VisibleRound(campaign) is not { } round || round.CurrentSeat != seat)
            return null;

        if (round.ChoosingAgendaDraw)
            return View(campaign, $"要不要多抽{campaign.Preparation!.PendingOptionalAgendaDraws[0]}张议程牌？",
                [new("draw", "额外抽取"), new("skip", "跳过")]);
        if (round.DiscardingAgendas)
            return View(campaign, $"最多留{campaign.Story!.Book.Preparation!.Agenda!.Limit}张议程，还要弃哪{ExcessAgendas(campaign)}张？",
                HeldAgendas(campaign).Select(card => new ChoiceOptionView(card.Id, Name(campaign, card.CardDefId))));
        if (round.Start is { } start)
            return StartChoice(campaign, start);
        if (round.ClassSeat == seat)
            return null;
        if (round.PendingSearch is { } search)
        {
            var options = SearchCandidates(campaign, round, search)
                .Select(id => new ChoiceOptionView($"card:{id}", Name(campaign, id)));
            return View(campaign, $"从第{search.Tier}档选1件上架，减价{search.Discount}信用点",
                options.Append(new("skip", "跳过")));
        }
        if (round.Selection is { } selection)
            return TargetChoice(campaign, round, selection);
        if (round.SkippedEffects.Contains(seat))
            return null;

        var available = OwnedSources(campaign)
            .Where(item => item.Card.Seat == seat && (item.Effect.Op is "replaceSide" or "addShopOffer")
                && Targets(campaign, round, item.Effect, null).Any())
            .Select(item => new ChoiceOptionView(item.Card.Id, Name(campaign, item.Card.CardDefId))).ToArray();
        return available.Length == 0 ? null : View(campaign, "整备时用哪张牌？", available.Append(new("skip", "本轮跳过")));
    }

    public static void RequireNoChoice(Campaign campaign, string seat)
    {
        if (seat == "p1" && HasEarnedVillainChoice(campaign)
            || PreparationRules.VisibleRound(campaign)?.RequiresChoice(seat) == true)
            throw PreparationRules.Conflict("请先处理当前整备待选");
    }

    public static Campaign Choose(Campaign campaign, string seat, ChooseStoryBranch request)
    {
        var round = PreparationRules.VisibleRound(campaign);
        var choice = Choice(campaign, seat);
        if (choice is null || choice.Id != request.ChoiceId)
            throw PreparationRules.Conflict("整备待选已过期，请刷新战役");
        if (!choice.Options!.Any(option => option.Id == request.OptionId))
            throw PreparationRules.BadRequest("整备待选没有这个选项");

        if (CampaignRewards.FinalReward(campaign) is { } reward)
        {
            var hero = reward.ChooseHero ? request.OptionId["hero:".Length..] : null;
            var ledger = new List<LogChange>();
            var updated = CampaignRewards.ClaimFinalRewards(campaign, reward.Id, hero, ledger);
            PreparationRules.Note(updated, seat, $"领取延后奖励「{reward.Label}」", ledger: ledger,
                ownerOnly: ledger.Any(item => item.Audience is not null));
            return updated;
        }
        if (seat == "p1" && PendingEarnedVillain(campaign) is { } earned)
        {
            var unit = earned.Candidates.Single(unit => unit.Id == request.OptionId);
            PreparationRules.Note(campaign, "p1", $"战役取得单位「{ContentName.Display(unit.Name, unit.NameZh)}」", earned.Card);
            var story = campaign.Story!;
            return campaign with { Story = story with
            {
                EarnedVillains = [.. story.EarnedVillains, new(earned.Card.Id, earned.Index, unit.Id)]
            } };
        }
        if (round is null)
            throw PreparationRules.Conflict("整备待选已过期，请刷新战役");

        if (round.ChoosingAgendaDraw)
        {
            var prep = campaign.Preparation!;
            var extra = request.OptionId == "draw" ? prep.PendingOptionalAgendaDraws[0] : 0;
            return PreparationRules.DrawAgenda(campaign with { Preparation = prep with
            {
                PendingAgendaDraws = prep.PendingAgendaDraws + extra,
                PendingOptionalAgendaDraws = prep.PendingOptionalAgendaDraws[1..]
            } });
        }
        if (round.DiscardingAgendas)
        {
            var card = campaign.OwnedCards.Single(item => item.Id == request.OptionId);
            // 已经登记的议程支线跟着牌一起撤掉。
            if (campaign.Preparation!.ResolvedAgendaCards.Remove(card.Id))
                campaign = campaign with { Story = campaign.Story!.RemoveAgendaMission(card.Id) };
            campaign = Discard(campaign, card);
            return ExcessAgendas(campaign) > 0 ? campaign
                : PreparationRules.Finish(WithRound(campaign, round with { DiscardingAgendas = false }), seat);
        }
        if (round.Start is { } start)
            return ChooseStart(campaign, round, start, request.OptionId!);
        if (round.PendingSearch is { } search)
        {
            round = round with { PendingSearch = null };
            if (request.OptionId == "skip")
                return WithRound(campaign, round);

            var id = request.OptionId!["card:".Length..];
            var offers = round.ShopOffers;
            var tier = search.Tier;
            var updated = offers.Any(o => o.Tier == tier)
                ? offers.Select(o => o.Tier == tier ? o with { CardDefIds = [.. o.CardDefIds, id] } : o).ToArray()
                : [.. offers, new ShopOffer(tier, [id]) { SearchOnly = true }];
            PreparationRules.Note(campaign, seat, $"加入待售物品「{Name(campaign, id)}」，该物品减价 {search.Discount} 信用点");
            return WithRound(campaign, round with { ShopOffers = updated, ItemDiscount = new(id, search.Discount) });
        }
        if (round.Selection is { } selection)
            return ChooseTarget(campaign, round, selection, request.OptionId!);
        if (request.OptionId == "skip")
            return WithRound(campaign, round with { SkippedEffects = [.. round.SkippedEffects, seat] });
        return WithRound(campaign, round with { Selection = new(seat, request.OptionId!) });
    }

    // 手里的和场上的议程都算，议程任务结算后牌会收走，不用另外排除。
    private static IEnumerable<OwnedCard> HeldAgendas(Campaign campaign) =>
        campaign.OwnedCards.Where(card => card.Seat == "p1"
            && campaign.Story!.Package.Cards.Single(item => item.Id == card.CardDefId).Preparation?.AgendaKind is not null);

    public static int ExcessAgendas(Campaign campaign) =>
        campaign.Story!.Book.Preparation?.Agenda?.Limit is { } limit ? Math.Max(0, HeldAgendas(campaign).Count() - limit) : 0;

    public static bool HasEarnedVillainChoice(Campaign campaign) => PendingEarnedVillain(campaign) is not null;

    private static (OwnedCard Card, int Index, EarnedVillainChoice Choice, UnitDef[] Candidates)? PendingEarnedVillain(Campaign campaign)
    {
        if (campaign is not { Preparation: not null, ActiveRoomId: null, Story: { Finished: false } story })
            return null;

        var earnedIds = story.EarnedVillains.Select(item => item.UnitDefId).ToHashSet();
        foreach (var card in campaign.OwnedCards.Where(card => card.Seat == "p1"))
        {
            var choices = story.Package.Cards.Single(definition => definition.Id == card.CardDefId)
                .Preparation?.EarnedVillainChoices ?? [];
            for (var i = 0; i < choices.Length; i++)
            {
                if (story.EarnedVillains.Any(item => item.SourceCardId == card.Id && item.ChoiceIndex == i))
                    continue;
                var choice = choices[i];
                var candidates = story.Package.Units.Where(unit => choice.UnitDefIds.Contains(unit.Id)
                    && !earnedIds.Contains(unit.Id)).ToArray();
                if (candidates.Length > 0)
                    return (card, i, choice, candidates);
            }
        }
        return null;
    }

    public static Campaign BeginCommander(Campaign campaign)
    {
        // 付款和整理牌顶都在职业升级前。这里只看牌顶，实际抽牌仍由结束升级后的 BeginAgenda 处理。
        var round = campaign.Preparation!.Round!;
        return AdvanceCommander(campaign, round with
        {
            ClassSeat = "p1", CommanderSources = [], Start = new("p1", round.CommanderSources)
        });
    }

    public static Campaign BeginAgenda(Campaign campaign)
    {
        var round = campaign.Preparation!.Round!;
        if (round.CommanderSources.Length == 0)
            return PreparationRules.DrawAgenda(campaign);

        var start = new PreparationStart("p1", round.CommanderSources);
        return AdvanceCommander(campaign, round with { CommanderSources = [], Start = start });
    }

    private static ChoiceView? StartChoice(Campaign campaign, PreparationStart start)
    {
        if (start.Sources.Length == 0 || Find(campaign, start.Sources[0]) is not { } source)
            return null;
        if (source.Effect.Op is "payToDiscard" or "payToDiscardAtCommanderStart")
        {
            ChoiceOptionView[] options = Balance(campaign, "p2", "credits") >= source.Effect.Cost!.Value
                ? [new ChoiceOptionView("pay", $"付{source.Effect.Cost}信用点并弃牌"),
                   new ChoiceOptionView("skip", "跳过")]
                : [new ChoiceOptionView("skip", "跳过")];
            return View(campaign, $"要不要支付信用点处理「{Name(campaign, source.Card.CardDefId)}」？", options);
        }

        var candidates = start.Candidates!;
        var kept = start.Kept ?? [];
        var optionsForOrder = candidates.Except(kept)
            .Select(id => new ChoiceOptionView($"keep:{id}", Name(campaign, id)))
            .Append(new("done", "完成并弃置其余牌"));
        return View(campaign, $"从牌堆顶往下，第{kept.Length + 1}张放哪张？", optionsForOrder) with
        {
            AgendaReturnOrder = kept.Select(id => new AgendaReturnCardView(id, Name(campaign, id))).ToArray()
        };
    }

    private static ChoiceView? TargetChoice(Campaign campaign, PreparationRound round, PreparationSelection selection)
    {
        if (Find(campaign, selection.SourceId) is not { } source)
            return null;

        var prompt = source.Effect.Op == "addShopOffer" && selection.DeckId is null
            ? "从哪个物品牌堆选？"
            : $"用「{Name(campaign, source.Card.CardDefId)}」处理哪张牌？";
        return View(campaign, prompt,
            Targets(campaign, round, source.Effect, selection.DeckId).Append(new("cancel", "取消")));
    }

    private static Campaign ChooseStart(Campaign campaign, PreparationRound round, PreparationStart start, string option)
    {
        var source = Find(campaign, start.Sources[0])!.Value;

        if (source.Effect.Op is "payToDiscard" or "payToDiscardAtCommanderStart")
        {
            if (option == "pay")
            {
                var ledger = new List<LogChange>();
                campaign = campaign with { Sides = PreparationRules.AddBalance(campaign, campaign.Sides,
                    "p2", "credits", null, -source.Effect.Cost!.Value, checkFunds: true,
                    ledger: ledger, source: PublicName(campaign, source.Card)) };
                PreparationRules.Note(campaign, "p2", $"整备效果支付 {source.Effect.Cost} 信用点", ledger: ledger);
            }
            else
                campaign = ApplyFallback(campaign, source);
            if (option == "pay" || source.Effect.Op == "payToDiscard")
                campaign = Discard(campaign, source.Card);
            var remaining = start.Sources[1..];
            if (source.Effect.Op == "payToDiscardAtCommanderStart")
                return AdvanceCommander(campaign, round with { Start = new("p1", remaining) });
            return WithRound(campaign, round with { Start = remaining.Length == 0 ? null : start with { Sources = remaining } });
        }

        var keptIds = start.Kept ?? [];
        if (option != "done")
        {
            keptIds = [.. keptIds, option["keep:".Length..]];
            if (keptIds.Length < start.Candidates!.Length)
                return WithRound(campaign, round with { Start = start with { Kept = keptIds } });
        }
        var pool = campaign.Preparation!.AgendaPool;
        var newPool = keptIds.Concat(pool.Skip(start.Candidates!.Length)).ToList();
        campaign = campaign with { Preparation = campaign.Preparation with { AgendaPool = newPool } };
        // 只给查看者记录实际放回或移出的牌，不能按放回顺序播放。
        var moves = start.Candidates.Order(StringComparer.Ordinal).Select((id, i) =>
            CampaignCardMoves.Move("agendaPool", keptIds.Contains(id) ? "agendaPool" : "removed", id,
                i + 1, StoryVisibility.Only("p1"))).ToList();
        PreparationRules.Note(campaign, "p1", $"查看 {start.Candidates.Length} 张议程，放回 {keptIds.Length} 张", ledger: moves, ownerOnly: true);
        return AdvanceCommander(campaign, round with { Start = new("p1", start.Sources[1..]) });
    }

    private static Campaign AdvanceCommander(Campaign campaign, PreparationRound round)
    {
        var start = round.Start;
        if (start is null || start.Sources.Length == 0)
        {
            if (round.ClassSeat == "p1")
                return PreparationRules.BeginClass(WithRound(campaign, round with { Start = null }), "p1");
            var updated = WithRound(campaign, round with { Start = null, DrawAgendaAtCommanderStart = false });
            return PreparationRules.DrawAgenda(updated);
        }

        if (Find(campaign, start.Sources[0]) is not { } source)
            return AdvanceCommander(campaign, round with { Start = start with { Sources = start.Sources[1..] } });

        if (source.Effect.Op == "payToDiscardAtCommanderStart")
        {
            // 指挥方整备开始时，英雄方已经结束整备，不能再卖装备凑钱。
            if (Balance(campaign, "p2", "credits") < source.Effect.Cost!.Value)
                return ChooseStart(campaign, round, start, "skip");
            return WithRound(campaign, round with { Start = start with { Seat = "p2" } });
        }

        var candidates = campaign.Preparation!.AgendaPool.Take(source.Effect.Amount!.Value).ToArray();
        if (candidates.Length == 0)
            return AdvanceCommander(campaign, round with { Start = start with { Sources = start.Sources[1..] } });
        var current = start with { Candidates = candidates };
        return WithRound(campaign, round with { Start = current });
    }

    private static Campaign ChooseTarget(Campaign campaign, PreparationRound round, PreparationSelection selection, string option)
    {
        if (option == "cancel")
            return WithRound(campaign, round with { Selection = null });

        var source = Find(campaign, selection.SourceId)!.Value;
        if (source.Effect.Op == "addShopOffer" && selection.DeckId is null)
        {
            return WithRound(campaign, round with { Selection = selection with { DeckId = option["deck:".Length..] } });
        }

        var cardDefId = option["card:".Length..];
        if (source.Effect.Op == "replaceSide")
        {
            var ledger = new List<LogChange>();
            campaign = campaign with { Sides = PreparationRules.AddBalance(campaign, campaign.Sides,
                "p1", "influence", null, -source.Effect.Cost!.Value, checkFunds: true,
                    ledger: ledger, source: PublicName(campaign, source.Card)) };
            var sideDeck = campaign.Preparation!.SideDeck!;
            var replacement = sideDeck.Undrawn[0];
            campaign = campaign with { Preparation = campaign.Preparation with
                { SideDeck = sideDeck with
                {
                    Undrawn = sideDeck.Undrawn[1..],
                    Revealed = sideDeck.Revealed.Select(card => card.CardDefId == cardDefId ? replacement : card).ToArray()
                } } };
            ledger.Add(CampaignCardMoves.Move("revealed", "removed", cardDefId, ledger.Count + 1));
            ledger.Add(CampaignCardMoves.Move("sideDeck", "revealed", replacement.CardDefId, ledger.Count + 1));
            PreparationRules.Note(campaign, "p1",
                $"支付 {source.Effect.Cost} 影响力，替换一张支线并翻开「{Name(campaign, replacement.CardDefId)}」", ledger: ledger);
        }
        else
        {
            var deck = campaign.Story!.Book.Preparation!.Decks.Single(item => item.Id == selection.DeckId);
            var tier = deck.Tier!;
            round = round with
            {
                ShopOffers = round.ShopOffers.Select(offer => offer.Tier == tier
                    ? offer with { CardDefIds = [.. offer.CardDefIds, cardDefId] } : offer).ToArray(),
                FirstShopDiscount = round.FirstShopDiscount + (long)source.Effect.CreditsPerHero!.Value
                    * campaign.Story.Heroes.Length
            };
            PreparationRules.Note(campaign, source.Card.Seat, $"加入待售物品「{Name(campaign, cardDefId)}」");
        }

        campaign = Discard(campaign, source.Card);
        return WithRound(campaign, round with { Selection = null });
    }

    private static IEnumerable<string> SearchCandidates(Campaign campaign, PreparationRound round, ShopSearch search) =>
        campaign.Story!.Book.Preparation!.Decks.Where(deck => deck.Kind == "shop" && deck.Tier == search.Tier)
            .SelectMany(deck => deck.CardIds)
            .Where(id => !round.ShopOffers.Any(offer => offer.CardDefIds.Contains(id))
                && !PreparationRules.UnavailableInShop(campaign, id));

    private static IEnumerable<ChoiceOptionView> Targets(Campaign campaign, PreparationRound round,
        PreparationEffect effect, string? deckId)
    {
        if (effect.Op == "replaceSide")
        {
            if (Balance(campaign, "p1", "influence") >= effect.Cost!.Value
                && campaign.Preparation!.SideDeck is { Undrawn.Length: > 0 } sideDeck)
                foreach (var card in sideDeck.Revealed)
                    yield return new($"card:{card.CardDefId}", Name(campaign, card.CardDefId));
            yield break;
        }

        if (round.Trades.Any(trade => trade.Bought && trade.Resource == "credits"))
            yield break;
        foreach (var deck in campaign.Story!.Book.Preparation!.Decks.Where(deck => deck.Kind == "shop"
            && round.ShopOffers.Any(offer => !offer.SearchOnly && offer.Tier == deck.Tier) && (deckId is null || deck.Id == deckId)))
        {
            var cards = deck.CardIds.Where(id => !round.ShopOffers.Any(offer => offer.CardDefIds.Contains(id))
                && !PreparationRules.UnavailableInShop(campaign, id));
            if (deckId is null)
            {
                if (cards.Any())
                    yield return new($"deck:{deck.Id}", ContentName.Display(deck.Name ?? deck.Id, deck.NameZh));
                continue;
            }
            foreach (var id in cards)
                yield return new($"card:{id}", Name(campaign, id));
        }
    }

    private static Campaign ApplyFallback(Campaign campaign, (OwnedCard Card, PreparationEffect Effect) source)
    {
        var amount = source.Effect.Amount!.Value;
        if (source.Effect.Resource == "agendaDraw")
        {
            PreparationRules.Note(campaign, "p1", $"本轮多抽 {amount} 张议程");
            return campaign with { Preparation = campaign.Preparation! with
                { PendingAgendaDraws = checked(campaign.Preparation.PendingAgendaDraws + amount) } };
        }
        var ledger = new List<LogChange>();
        var sides = PreparationRules.AddBalance(campaign, campaign.Sides, "p1", "influence", null, amount,
            ledger: ledger, source: PublicName(campaign, source.Card));
        PreparationRules.Note(campaign, "p1", $"整备效果获得 {amount} 影响力", ledger: ledger);
        return campaign with { Sides = sides };
    }

    private static Campaign Discard(Campaign campaign, OwnedCard card)
    {
        PreparationRules.Note(campaign, card.Seat, $"弃置「{Name(campaign, card.CardDefId)}」", card,
            ledger: [CampaignCardMoves.Move("owned", "removed", card)]);
        return campaign with { OwnedCards = campaign.OwnedCards.Where(item => item.Id != card.Id).ToArray() };
    }

    private static IEnumerable<(OwnedCard Card, PreparationEffect Effect)> OwnedSources(Campaign campaign) =>
        from card in campaign.OwnedCards
        let effect = campaign.Story!.Package.Cards.Single(item => item.Id == card.CardDefId).Preparation?.Effect
        where effect is not null
        select (card, effect);

    private static (OwnedCard Card, PreparationEffect Effect)? Find(Campaign campaign, string id)
    {
        var card = campaign.OwnedCards.SingleOrDefault(item => item.Id == id);
        var effect = campaign.Story!.Package.Cards.SingleOrDefault(item => item.Id == card?.CardDefId)?.Preparation?.Effect;
        return card is null || effect is null ? null : (card, effect);
    }

    private static double Balance(Campaign campaign, string seat, string resource) =>
        (seat == "p1" ? campaign.Sides.P1 : campaign.Sides.P2).Values
            .SingleOrDefault(row => row.Resource == resource && row.HeroId is null)?.Value ?? 0;

    private static Campaign WithRound(Campaign campaign, PreparationRound round) =>
        campaign with { Preparation = campaign.Preparation! with { Round = round } };

    private static ChoiceView View(Campaign campaign, string prompt, IEnumerable<ChoiceOptionView> options)
    {
        var values = options.ToArray();
        return new(values.Length, $"preparation:{campaign.Id}:{campaign.Version}", "campaign.preparation", prompt, values);
    }

    private static string? PublicName(Campaign campaign, OwnedCard card) =>
        card.Visibility == "all" ? Name(campaign, card.CardDefId) : null;

    private static string Name(Campaign campaign, string id) => PreparationRules.CardName(campaign.Story!, id);
}

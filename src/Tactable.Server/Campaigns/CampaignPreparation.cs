using System.Text.Json.Serialization;
using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table;

namespace Tactable.Server.Campaigns;

public sealed record OwnedCard(string Id, string CardDefId, string Seat,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? HeroId,
    string Source, string Visibility)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AcquiredForHeroId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AttachedToOwnedCardId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? AgendaHeroChoices { get; init; }

    public bool VisibleTo(string? seat) => Visibility == "all" || Seat == seat;
}

internal sealed record CampaignPreparation(
    string CommanderDeckId, string[] AgendaSetIds, List<string> AgendaPool, HashSet<string> SoldShopCards)
{
    public HashSet<string> SoldClassCards { get; init; } = [];
    public CampaignSideDeck? SideDeck { get; init; }
    public PreparationRound? Round { get; init; }
    public int? LastThreatLevel { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long PendingAgendaDraws { get; init; }
    public int[] PendingOptionalAgendaDraws { get; init; } = [];
    public Dictionary<string, string> CollectedSupplies { get; init; } = [];
    public HashSet<string> ResolvedAgendaCards { get; init; } = [];
    public List<PreparationLog> Log { get; init; } = [];
}

internal sealed record PreparationRound(ShopOffer[] ShopOffers, string[] AgendaOffers)
{
    // 旧轮次已经生成候选，不再重新抽取。
    public string? ClassSeat { get; init; }
    public PreparationAfter? PendingShop { get; init; }
    public HashSet<string> Finished { get; init; } = [];
    public List<PreparationTrade> Trades { get; init; } = [];
    public PreparationStart? Start { get; init; }
    public PreparationSelection? Selection { get; init; }
    public string[] CommanderSources { get; init; } = [];
    public bool DrawAgendaAtCommanderStart { get; init; }
    public bool ChoosingAgendaDraw { get; init; }
    // 指挥官方点了完成，但议程牌超过上限，要先弃到上限。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DiscardingAgendas { get; init; }
    public long FirstShopDiscount { get; init; }
    public ShopSearch? PendingSearch { get; init; }
    public ShopDiscount? ItemDiscount { get; init; }
    public HashSet<string> SkippedEffects { get; init; } = [];
    [JsonIgnore]
    public string? CurrentSeat => Selection?.Seat ?? Start?.Seat ?? (!Finished.Contains("p2") ? "p2" : !Finished.Contains("p1") ? "p1" : null);
    public bool InProgress => CurrentSeat is not null;

    public bool RequiresChoice(string seat) =>
        Start?.Seat == seat || Selection?.Seat == seat || seat == "p2" && PendingSearch is not null
        || seat == "p1" && (ChoosingAgendaDraw || DiscardingAgendas);

    public string StatusFor(string seat) =>
        Finished.Contains(seat) ? "finished" : CurrentSeat == seat ? "inProgress" : "waiting";
}

internal sealed record ShopDiscount(string CardDefId, int Amount);
internal sealed record ShopOffer(string Tier, string[] CardDefIds)
{
    // 检索开放的额外档位只卖指定的牌，不扩大其他整备牌的可选档位。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SearchOnly { get; init; }
}
internal sealed record PreparationTrade(OwnedCard Card, string Resource, string? PayingHero, int Delta, bool Bought,
    bool RemovedFromShop = false, int? SoldIndex = null);
internal sealed record PreparationLog(DateTimeOffset At, string Seat, string Text, string? Audience = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reason { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PreparationLedgerEntry? Transaction { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LogChange[]? Changes { get; init; }
}

internal sealed record PreparationLedgerEntry(string Kind, string CardDefId, string OwnedCardId,
    string Resource, string? HeroId, int Delta);

internal sealed record PreparationView(bool SetupComplete)
{
    public bool CanUndo { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? CommanderDeckIds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? AgendaSetIds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? AgendaSetsToChoose { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? Status { get; init; }
    public bool ClassUpgradePending { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ShopOffer[]? ShopOffers { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, ShopModificationTarget[]>? ShopModificationTargets { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? AvailableCardIds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ChoiceRequired { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long FirstShopDiscount { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ShopDiscount? ItemDiscount { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PreparationLog[]? Log { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SideDeckView? SideDeck { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MissionLoadoutView? Loadout { get; init; }

    public static PreparationView? Create(Campaign campaign, string? seat)
    {
        if (campaign.Story?.Book.Preparation is not { } config || seat is null)
            return null;
        if (campaign.Preparation is not { } prep)
        {
            return new(false)
            {
                SideDeck = SideDeckView.Create(null, config.SideDeck, seat),
                CommanderDeckIds = seat == "p1" ? config.Decks.Where(deck => deck.Kind == "commanderClass").Select(deck => deck.Id).ToArray() : null,
                AgendaSetIds = seat == "p1" ? config.Decks.Where(deck => deck.Kind == "agenda").Select(deck => deck.Id).ToArray() : null,
                AgendaSetsToChoose = seat == "p1" ? config.Agenda?.SetsToChoose : null
            };
        }

        var view = new PreparationView(true)
        {
            ChoiceRequired = campaign.Story.NeedsReservation ? campaign.Story.ReservationTarget?.ChooseBy == seat
                : CampaignRewards.FinalReward(campaign)?.Seat == seat
                || seat == "p1" && PreparationEffects.HasEarnedVillainChoice(campaign),
            CanUndo = !campaign.Story.NeedsReservation && PreparationRules.CanUndo(campaign, seat),
            SideDeck = SideDeckView.Create(prep, config.SideDeck, seat),
            Loadout = seat == "p2" ? CampaignLoadout.View(campaign) : null,
            Log = prep.Log.Where(entry => entry.Audience is null || entry.Audience == seat)
                .Select(entry => entry with
                {
                    Audience = null, Reason = entry.Seat == seat ? entry.Reason : null,
                    Changes = LogChange.ForSeat(entry.Changes, seat)?.Select((item, i) => item with { Order = i + 1 }).ToArray()
                }).ToArray()
        };
        if (PreparationRules.VisibleRound(campaign) is not { InProgress: true } round)
            return view;
        var choiceRequired = view.ChoiceRequired || round.RequiresChoice(seat);
        var offers = round.ShopOffers.Select(offer => offer with
        {
            CardDefIds = offer.CardDefIds.Where(id => !PreparationRules.UnavailableInShop(campaign, id)).ToArray()
        }).ToArray();
        return view with
        {
            Status = new()
            {
                ["p1"] = round.StatusFor("p1"),
                ["p2"] = round.StatusFor("p2")
            },
            ClassUpgradePending = round.ClassSeat == seat,
            ShopOffers = offers,
            ItemDiscount = seat == "p2" && round.CurrentSeat == seat && round.ItemDiscount is { } item
                && !PreparationRules.UnavailableInShop(campaign, item.CardDefId) ? item : null,
            ShopModificationTargets = seat == "p2" ? CampaignLoadout.ShopModificationTargets(campaign, offers) : null,
            ChoiceRequired = choiceRequired,
            FirstShopDiscount = seat == "p2" && round.CurrentSeat == seat &&
                !round.Trades.Any(trade => trade.Bought && trade.Resource == "credits") ? round.FirstShopDiscount : 0,
            AvailableCardIds = round.CurrentSeat == seat && !choiceRequired ? PreparationRules.Available(campaign, config, seat)
                .Where(option => option.MissingPrerequisites is null
                    && (option.Resource == "xp") == (round.ClassSeat == seat))
                .Select(option => option.CardDefId).Distinct().ToArray() : []
        };
    }
}

internal sealed record SetupPreparation(int? Version, string? CommanderDeckId, string[]? AgendaSetIds, string? ChoiceId);
internal sealed record BuyPreparation(int? Version, string? CardDefId, string? HeroId);
internal sealed record SellPreparation(int? Version, string? OwnedCardId);
internal sealed record VersionPreparation(int? Version);
internal sealed record ResolveAgendaPreparation(int? Version, string? OwnedCardId);
internal sealed record AdjustPreparation(int? Version, PreparationValueEdit[]? Values,
    PreparationCardEdit[]? AddCards, string[]? RemoveCardIds, string? Reason);
internal sealed record PreparationValueEdit(string Resource, string? HeroId, [property: JsonRequired] double Value);
internal sealed record PreparationCardEdit(string CardDefId, string? HeroId);

internal static class PreparationRules
{
    internal sealed record Offer(string CardDefId, string Resource, string? PayingHero, string[]? MissingPrerequisites = null);

    public static Campaign Setup(Campaign campaign, string seat, SetupPreparation request)
    {
        if (seat != "p1")
            throw Forbidden("仅指挥官方可以设置战役");
        if (campaign.Preparation is not null || campaign.ActiveRoomId is not null || campaign.Tasks.Length != 0)
            throw Conflict("战役已经完成开局设置");

        var story = campaign.Story!;
        var config = story.Book.Preparation!;
        var commander = config.Decks.SingleOrDefault(deck => deck.Kind == "commanderClass" && deck.Id == request.CommanderDeckId)
            ?? throw BadRequest("请选择有效的指挥官方职业组");
        if (request.ChoiceId is not null && request.ChoiceId != SetupChoiceId(campaign))
            throw Conflict("议程套组待选已过期，请刷新战役");
        var agendaSets = request.AgendaSetIds;
        if (agendaSets is null || agendaSets.Length != (config.Agenda?.SetsToChoose ?? 0)
            || agendaSets.Distinct().Count() != agendaSets.Length
            || !agendaSets.All(id => config.Decks.Any(deck => deck.Id == id && deck.Kind == "agenda")))
            throw BadRequest("请选择规定数量的不同议程套组");

        var pool = config.Decks.Where(deck => agendaSets.Contains(deck.Id)).SelectMany(deck => deck.CardIds).ToArray();
        ReplayRandom.Shuffle(pool);
        var prepared = new CampaignPreparation(commander.Id, agendaSets, [.. pool], []);
        if (config.SideDeck is { } sideDeck && sideDeck.Chosen.Length == sideDeck.ChooseCount)
            prepared = prepared with { SideDeck = CampaignSideDeck.Build(sideDeck, story.Heroes, sideDeck.Chosen) };
        var sides = SetBalance(campaign, campaign.Sides, "p1", "xp", null, config.StartingBalances.CommanderXp);
        sides = SetBalance(campaign, sides, "p1", "influence", null, config.StartingBalances.Influence);
        var credits = config.StartingBalances.Credits
            + story.Heroes.Length * config.StartingBalances.CreditsPerHero.GetValueOrDefault();
        sides = SetBalance(campaign, sides, "p2", "credits", null, credits);
        var starting = commander.StartingCardIds!.Select(id => NewCard(story, id, "p1", null, "starting")).ToList();
        var awards = config.StartingAwards?.SingleOrDefault(award => award.HeroCount == story.Heroes.Length)?.EachHeroCardIds ?? [];
        foreach (var hero in story.Heroes)
        {
            sides = SetBalance(campaign, sides, "p2", "xp", hero.Id, config.StartingBalances.HeroXp);
            var deck = config.Decks.Single(item => item.Kind == "heroClass" && item.UnitDefId == hero.UnitDefId);
            starting.AddRange(deck.StartingCardIds!.Concat(awards).Select(id => NewCard(story, id, "p2", hero.Id, "starting")));
        }

        var initialized = campaign with { Sides = sides, Preparation = prepared, OwnedCards = [.. campaign.OwnedCards, .. starting] };
        return config.StartingUpgrade is { } upgrade
            ? StartRound(initialized, upgrade, drawAgenda: false)
            : initialized;
    }

    private static string SetupChoiceId(Campaign campaign) => $"agenda-setup:{campaign.Id}";

    // 候选和回合状态都在存档里。读档和重连时按原样投影，无须重新抽牌。
    public static ChoiceView? AgendaChoice(Campaign campaign, string? seat)
    {
        if (seat != "p1" || campaign.Story?.Book.Preparation is not { Agenda: { } agenda } config)
            return null;
        if (campaign.Preparation is null && campaign.ActiveRoomId is null && campaign.Tasks.Length == 0)
        {
            var sets = config.Decks.Where(deck => deck.Kind == "agenda")
                .Select(deck => new ChoiceOptionView(deck.Id, ContentName.Display(deck.Name ?? deck.Id, deck.NameZh))).ToArray();
            return new(sets.Length, SetupChoiceId(campaign), "campaign.agendaSetup", $"选{agenda.SetsToChoose}组议程组成牌堆", sets);
        }
        if (VisibleRound(campaign) is not { CurrentSeat: "p1", ClassSeat: null })
            return null;
        var options = Available(campaign, config, seat).Where(offer => offer.Resource == "influence")
            .Select(offer => new ChoiceOptionView($"agenda:{offer.CardDefId}", CardName(campaign.Story, offer.CardDefId)))
            .Append(new("finish", "完成整备")).ToArray();
        return new(options.Length, $"agenda:{campaign.Id}:{campaign.Tasks.Length}", "campaign.agenda",
            "买哪张议程？也可以完成整备", options);
    }

    public static Campaign ChooseAgenda(Campaign campaign, string seat, ChooseStoryBranch request)
    {
        if (seat != "p1")
            throw Forbidden("仅指挥官方可以选择议程");
        if (AgendaChoice(campaign, seat) is not { Kind: "campaign.agenda" } choice || choice.Id != request.ChoiceId)
            throw Conflict("议程待选已过期，请刷新战役");
        if (!choice.Options!.Any(option => option.Id == request.OptionId))
            throw BadRequest("议程待选没有这个选项");
        return request.OptionId == "finish" ? Finish(campaign, seat)
            : Buy(campaign, seat, new(request.Version, request.OptionId["agenda:".Length..], null));
    }

    public static void RequireReady(Campaign campaign)
    {
        if (ReadyBlock(campaign) is { } reason)
            throw Conflict(reason);
    }

    internal const string ReservationBlock = "请先完成关末选关";

    public static string? ReadyBlock(Campaign campaign)
    {
        if (campaign.Story?.NeedsReservation == true)
            return ReservationBlock;
        if (campaign.Story?.Book.Preparation is null)
            return null;
        if (campaign.Preparation is null)
            return "请先完成战役开局设置";
        if (PreparationEffects.HasEarnedVillainChoice(campaign))
            return "请先选择战役取得的单位";
        if (campaign.Story.Book.Preparation.SideDeck is not null && campaign.Preparation.SideDeck is null)
            return "等英雄方挑支线";
        return VisibleRound(campaign) is { InProgress: true } ? "请等待双方完成整备" : null;
    }

    // 旧存档可能已经提前发牌。先暂停这轮，队列清空后继续用同一轮。
    // 有强制任务排队时先打任务，整备轮次不露出来，弃议程的待选里也就不会有排队的任务牌。
    // 弃牌途中打完强制任务或手动改账，议程可能已经不超上限，这时收起弃牌待选，重新点完成就行。
    public static PreparationRound? VisibleRound(Campaign campaign)
    {
        if (campaign.Story is { Forced.Length: > 0 } or { NeedsReservation: true } || campaign.Preparation?.Round is not { } round)
            return null;
        return round.DiscardingAgendas && PreparationEffects.ExcessAgendas(campaign) == 0
            ? round with { DiscardingAgendas = false } : round;
    }

    public static Campaign StartRound(Campaign campaign, PreparationAfter upgrade, bool drawAgenda = true)
    {
        var prep = campaign.Preparation!;
        prep.AgendaPool.RemoveAll(id => campaign.OwnedCards.Any(card => card.CardDefId == id));
        var start = drawAgenda ? PreparationEffects.InitialSources(campaign) : (Payments: [], Commander: []);
        var round = new PreparationRound([], [])
        {
            PendingShop = upgrade,
            Start = start.Payments.Length > 0 ? new PreparationStart("p2", start.Payments) : null,
            CommanderSources = start.Commander,
            DrawAgendaAtCommanderStart = drawAgenda
        };
        return BeginClass(campaign with { Preparation = prep with { Round = round } }, "p2");
    }

    internal static Campaign BeginClass(Campaign campaign, string seat)
    {
        var story = campaign.Story!;
        var prep = campaign.Preparation!;
        var round = prep.Round! with { ClassSeat = seat };
        campaign = campaign with { Preparation = prep with { Round = round } };
        var affordable = Available(campaign, story.Book.Preparation!, seat).Any(offer =>
            offer.Resource == "xp" && offer.MissingPrerequisites is null
            && Balance(campaign.Sides, seat, "xp", offer.PayingHero) >= story.Package.Cards.Single(c => c.Id == offer.CardDefId).Cost);
        return affordable ? campaign : CloseClass(campaign, seat);
    }

    public static Campaign FinishClass(Campaign campaign, string seat)
    {
        var round = ActiveRound(campaign, seat);
        PreparationEffects.RequireNoChoice(campaign, seat);
        if (round.ClassSeat != seat)
            throw Conflict("本方已经完成职业升级");
        Note(campaign, seat, "完成职业升级");
        return CloseClass(campaign, seat);
    }

    private static Campaign CloseClass(Campaign campaign, string seat)
    {
        var prep = campaign.Preparation!;
        var round = prep.Round! with { ClassSeat = null };
        if (seat == "p1")
        {
            var updated = campaign with { Preparation = prep with { Round = round } };
            return round.DrawAgendaAtCommanderStart ? PreparationEffects.BeginAgenda(updated) : updated;
        }
        var upgrade = round.PendingShop!;
        var tiers = upgrade.ShopTiers;
        var config = campaign.Story!.Book.Preparation!;
        var shop = new List<ShopOffer>(tiers.Length);
        var extraDraws = tiers.Length == 0 ? 0 : PreparationEffects.ExtraShopDraws(campaign);
        foreach (var tier in tiers)
        {
            var deck = config.Decks.Single(deck => deck.Kind == "shop" && deck.Tier == tier);
            var available = deck.CardIds.Where(id => !UnavailableInShop(campaign, id)).ToArray();
            ReplayRandom.Shuffle(available);
            var normalDraw = Math.Min(upgrade.DrawPerTier ?? config.Shop!.DrawPerTier, available.Length);
            // 额外张数是本轮总量。前一个档位的余牌用完后再从下一个档位抽。
            var extraDraw = (int)Math.Min(extraDraws, available.Length - normalDraw);
            shop.Add(new(tier, available[..(normalDraw + extraDraw)]));
            extraDraws -= extraDraw;
        }
        return campaign with { Preparation = prep with { Round = round with
        {
            ShopOffers = [.. shop], PendingShop = null, PendingSearch = upgrade.ShopSearch
        } } };
    }

    internal static Campaign DrawAgenda(Campaign campaign)
    {
        var prep = campaign.Preparation!;
        var config = campaign.Story!.Book.Preparation!;
        // 先完成抽牌前效果，再逐笔询问。玩家决定前不取出或展示牌库中的候选。
        if (prep.PendingOptionalAgendaDraws.Length > 0)
            return campaign with { Preparation = prep with
            {
                Round = prep.Round! with { ChoosingAgendaDraw = true, DrawAgendaAtCommanderStart = false }
            } };
        var count = (int)Math.Min(prep.AgendaPool.Count, (config.Agenda?.Draw ?? 0) + prep.PendingAgendaDraws);
        var drawn = prep.AgendaPool.Take(count).ToArray();
        prep.AgendaPool.RemoveRange(0, drawn.Length);
        return campaign with { Preparation = prep with
        {
            PendingAgendaDraws = 0,
            Round = prep.Round! with { AgendaOffers = drawn, DrawAgendaAtCommanderStart = false, ChoosingAgendaDraw = false }
        } };
    }

    public static bool UnavailableInShop(Campaign campaign, string id) =>
        campaign.Preparation!.SoldShopCards.Contains(id) || campaign.OwnedCards.Any(card => card.CardDefId == id)
        || campaign.Preparation.Round?.Trades.Any(trade => trade.Bought && trade.Resource == "credits" && trade.Card.CardDefId == id) == true;

    public static IEnumerable<Offer> Available(Campaign campaign, StoryPreparation config, string seat)
    {
        var prep = campaign.Preparation!;
        var round = prep.Round!;
        if (seat == "p1")
        {
            var commander = config.Decks.Single(deck => deck.Id == prep.CommanderDeckId);
            foreach (var offer in ClassCards(campaign, commander, "p1", null))
                yield return offer;
            foreach (var id in round.AgendaOffers)
                if (!round.Trades.Any(trade => trade.Bought && trade.Card.CardDefId == id)
                    && !campaign.OwnedCards.Any(card => card.CardDefId == id))
                    yield return new(id, "influence", null);
        }
        else
        {
            foreach (var hero in campaign.Story!.Heroes)
            {
                var deck = config.Decks.Single(item => item.Kind == "heroClass" && item.UnitDefId == hero.UnitDefId);
                foreach (var offer in ClassCards(campaign, deck, "p2", hero.Id))
                    yield return offer;
            }
            foreach (var id in round.ShopOffers.SelectMany(offer => offer.CardDefIds))
                if (!UnavailableInShop(campaign, id))
                    yield return new(id, "credits", null);
        }
    }

    private static IEnumerable<Offer> ClassCards(Campaign campaign, PreparationDeck deck, string seat, string? heroId)
    {
        var owned = campaign.OwnedCards.Where(card => card.Seat == seat && card.HeroId == heroId)
            .Select(card => card.CardDefId).ToHashSet();
        // 转交职业物品后，原英雄仍不能重复购买这份职业牌。
        var acquired = campaign.OwnedCards.Where(card => card.Seat == seat && card.AcquiredForHeroId is not null
            && card.AcquiredForHeroId == heroId).Select(card => card.CardDefId);
        foreach (var id in deck.CardIds.Except(deck.StartingCardIds!).Except(owned).Except(acquired)
            .Except(campaign.Preparation!.SoldClassCards))
        {
            var missing = deck.Prerequisites?.GetValueOrDefault(id)?.Where(required => !owned.Contains(required)).ToArray();
            yield return new(id, "xp", heroId, missing is { Length: > 0 } ? missing : null);
        }
    }

    public static Campaign Buy(Campaign campaign, string seat, BuyPreparation request)
    {
        var round = ActiveRound(campaign, seat);
        PreparationEffects.RequireNoChoice(campaign, seat);
        var story = campaign.Story!;
        RequireHero(story, seat, request.HeroId);
        var offer = Available(campaign, story.Book.Preparation!, seat).FirstOrDefault(item => item.CardDefId == request.CardDefId
            && (item.Resource == "credits" ? request.HeroId is not null : item.PayingHero == request.HeroId))
            ?? throw Conflict(seat == "p2" && story.Book.Preparation!.Decks.Any(deck => deck.Kind == "shop"
                && deck.CardIds.Contains(request.CardDefId))
                    ? "这张物品不在本轮可购的商店牌中，或未指定接收英雄"
                    : "这张牌当前不可购买，请核对接收英雄和候选");
        if (offer.Resource != "xp" && round.ClassSeat == seat)
            throw Conflict("请先完成职业升级");
        if (offer.Resource == "xp" && round.ClassSeat != seat)
            throw Conflict("本方已经完成职业升级，不能再购买职业牌");
        if (offer.MissingPrerequisites is { } missing)
            throw Conflict($"须先持有职业牌「{string.Join("」「", missing.Select(id => CardName(story, id)))}」");
        var definition = story.Package.Cards.Single(card => card.Id == offer.CardDefId);
        long discount = 0;
        if (offer.Resource == "credits" && seat == "p2")
        {
            if (!round.Trades.Any(trade => trade.Bought && trade.Resource == "credits"))
                discount = round.FirstShopDiscount;
            if (round.ItemDiscount is { } item && item.CardDefId == definition.Id)
                discount += item.Amount;
        }
        var charge = -(int)Math.Max(0, definition.Cost!.Value - discount);
        var sides = AddBalance(campaign, campaign.Sides, seat, offer.Resource, offer.PayingHero, charge, checkFunds: true);
        var card = NewCard(story, definition.Id, seat, request.HeroId, "purchase");
        var trade = new PreparationTrade(card, offer.Resource, offer.PayingHero, charge, true);
        round.Trades.Add(trade);
        Note(campaign, seat, $"购买「{ContentName.Display(definition.Name, definition.NameZh)}」", card,
            transaction: Ledger("buy", trade, charge));
        var updated = campaign with { Sides = sides, OwnedCards = [.. campaign.OwnedCards, card] };
        return definition.Preparation?.AgendaKind is "sideMission" or "forcedMission"
            ? ResolveAgenda(updated, seat, new(request.Version, card.Id)) : updated;
    }

    public static Campaign Sell(Campaign campaign, string seat, SellPreparation request)
    {
        var round = ActiveRound(campaign, seat);
        PreparationEffects.RequireNoChoice(campaign, seat);
        if (seat != "p2")
            throw Forbidden("仅英雄方可以出售物品");
        if (round.ClassSeat == seat)
            throw Conflict("请先完成职业升级");
        // 物品购买开始后，本轮的出售阶段已经结束。撤销购买会一并恢复可出售状态。
        if (round.Trades.Any(trade => trade.Bought && trade.Resource == "credits"))
            throw Conflict("请在本轮购买物品前出售已有物品");
        var story = campaign.Story!;
        var card = RequireOwned(campaign, seat, request.OwnedCardId);
        var definition = story.Package.Cards.Single(item => item.Id == card.CardDefId);
        var config = story.Book.Preparation!;
        var shopCard = config.Decks.Any(deck => deck.Kind == "shop" && deck.CardIds.Contains(card.CardDefId));
        var classItem = config.Decks.Any(deck => deck.Kind == "heroClass" && deck.CardIds.Contains(card.CardDefId));
        var settings = config.Shop;
        if (definition.Preparation?.RequiredForMission == true)
            throw Conflict("任务必带物品不能出售");
        if (settings is null || definition.Preparation?.AgendaKind is not null
            || !(definition.Preparation?.Sellable ?? shopCard))
            throw Conflict("这张牌不能出售");

        var amount = definition.Preparation switch
        {
            { SellFor: { } price } => price,
            { SellUnpriced: true } => settings.SellUnpricedFor,
            // 职业牌的费用是经验，不能当信用点折价。
            _ when classItem => settings.SellUnpricedFor,
            _ when definition.Cost is >= 0 and var cost =>
                checked((int)(Math.Ceiling(cost / (2d * settings.SellRoundUpTo)) * settings.SellRoundUpTo)),
            _ => throw Conflict("这张牌缺少出售价格")
        };
        var sides = AddBalance(campaign, campaign.Sides, seat, "credits", null, amount);
        var removedFromShop = shopCard && campaign.Preparation!.SoldShopCards.Add(card.CardDefId);
        if (classItem)
            campaign.Preparation!.SoldClassCards.Add(card.CardDefId);
        var trade = new PreparationTrade(card, "credits", null, amount, false, removedFromShop,
            Array.FindIndex(campaign.OwnedCards, item => item.Id == card.Id));
        round.Trades.Add(trade);
        Note(campaign, seat, $"出售「{ContentName.Display(definition.Name, definition.NameZh)}」", card,
            transaction: Ledger("sell", trade, amount));
        return campaign with { Sides = sides, OwnedCards = campaign.OwnedCards.Where(item => item.Id != card.Id).ToArray() };
    }

    public static bool CanUndo(Campaign campaign, string seat)
    {
        var round = campaign.Preparation?.Round;
        if (campaign.ActiveRoomId is not null || round?.CurrentSeat != seat || !round.Trades.Any(trade => trade.Card.Seat == seat))
            return false;

        try
        {
            UndoTrade(campaign, seat);
            return true;
        }
        catch (CampaignException)
        {
            return false;
        }
    }

    private static (PreparationRound Round, int Index, CampaignSides Sides) UndoTrade(Campaign campaign, string seat)
    {
        if (campaign.ActiveRoomId is not null)
            throw Conflict("战役已有进行中的任务房间");
        var round = campaign.Preparation?.Round;
        if (round?.CurrentSeat != seat)
            throw Conflict("当前还未轮到本方整备，或本方已完成整备");
        PreparationEffects.RequireNoChoice(campaign, seat);
        var index = round.Trades.FindLastIndex(trade => trade.Card.Seat == seat);
        if (index < 0)
            throw Conflict("本方没有可撤销的买卖");
        var trade = round.Trades[index];
        if (trade.Resource == "xp" && round.ClassSeat != seat)
            throw Conflict("抽取候选后不能撤销职业升级");
        var card = trade.Card;
        // 强制任务可在开房前撤销购买。任务结算后保留交易记录，继续整备时不能退回已用掉的牌款。
        if (campaign.Story!.Forced.FirstOrDefault() is { } forced && forced.AgendaCardId != card.Id)
            throw Conflict("请先完成强制任务");
        if (trade.Bought && trade.Resource == "influence" && !campaign.OwnedCards.Any(item => item.Id == card.Id))
            throw Conflict("这张议程已处理，不能撤销购买");
        var sides = AddBalance(campaign, campaign.Sides, seat, trade.Resource, trade.PayingHero, -trade.Delta, checkFunds: !trade.Bought);
        return (round, index, sides);
    }

    public static Campaign Undo(Campaign campaign, string seat)
    {
        var (round, index, sides) = UndoTrade(campaign, seat);
        var prep = campaign.Preparation!;
        var trade = round.Trades[index];
        var card = trade.Card;
        round.Trades.RemoveAt(index);
        if (!trade.Bought)
            prep.SoldClassCards.Remove(card.CardDefId);
        if (trade.RemovedFromShop)
            prep.SoldShopCards.Remove(card.CardDefId);
        var at = Math.Min(trade.SoldIndex ?? campaign.OwnedCards.Length, campaign.OwnedCards.Length);
        var cards = trade.Bought ? campaign.OwnedCards.Where(item => item.Id != card.Id).ToArray()
            : [.. campaign.OwnedCards[..at], card, .. campaign.OwnedCards[at..]];
        if (trade.Bought && campaign.Story!.EarnedVillains.Any(item => item.SourceCardId == card.Id))
            campaign = campaign with { Story = campaign.Story with
            {
                EarnedVillains = campaign.Story.EarnedVillains.Where(item => item.SourceCardId != card.Id).ToArray()
            } };
        if (trade.Bought && prep.ResolvedAgendaCards.Remove(card.Id))
            campaign = campaign with { Story = campaign.Story!.RemoveAgendaMission(card.Id) };
        var definition = campaign.Story!.Package.Cards.Single(item => item.Id == card.CardDefId);
        Note(campaign, seat, $"撤销{(trade.Bought ? "购买" : "出售")}「{ContentName.Display(definition.Name, definition.NameZh)}」", card,
            transaction: Ledger("undo", trade, -trade.Delta));
        return campaign with { Sides = sides, OwnedCards = cards };
    }

    public static Campaign Finish(Campaign campaign, string seat)
    {
        var prep = campaign.Preparation!;
        var round = ActiveRound(campaign, seat);
        PreparationEffects.RequireNoChoice(campaign, seat);
        if (round.ClassSeat == seat)
            throw Conflict("请先完成职业升级");
        if (seat == "p1" && PreparationEffects.ExcessAgendas(campaign) > 0)
            return campaign with { Preparation = prep with { Round = round with { DiscardingAgendas = true } } };
        List<LogChange>? returns = null;
        if (seat == "p1")
        {
            var remaining = round.AgendaOffers.Where(id => !round.Trades.Any(trade => trade.Bought && trade.Card.CardDefId == id)
                && !campaign.OwnedCards.Any(card => card.CardDefId == id));
            // 不记洗混后的牌序，也不给另一席退回的张数。
            returns = remaining.Order(StringComparer.Ordinal).Select((id, i) =>
                CampaignCardMoves.Move("agendaOffers", "agendaPool", id, i + 1, StoryVisibility.Only(seat))).ToList();
            var pool = prep.AgendaPool.Concat(remaining).ToArray();
            ReplayRandom.Shuffle(pool);
            prep = prep with { AgendaPool = [.. pool] };
        }

        round.Finished.Add(seat);
        Note(campaign, seat, "完成整备", ledger: returns);
        var updated = campaign with { Preparation = prep with { Round = round.InProgress ? round : null } };
        if (seat == "p2" && round.InProgress && round.AgendaOffers.Length == 0)
            updated = PreparationEffects.BeginCommander(updated);
        return updated;
    }

    public static Campaign ResolveAgenda(Campaign campaign, string seat, ResolveAgendaPreparation request)
    {
        if (seat != "p1")
            throw Forbidden("仅指挥官方可以确认议程");
        var story = campaign.Story!;
        if (campaign.Preparation is not { } prep || campaign.ActiveRoomId is not null
            || (story.Step is null && story.Forced.Length == 0))
            throw Conflict("当前不能加入议程任务");
        if (prep.Round is { CurrentSeat: not null })
            ActiveRound(campaign, seat);
        var card = RequireOwned(campaign, seat, request.OwnedCardId);
        var definition = story.Package.Cards.Single(item => item.Id == card.CardDefId);
        var agenda = definition.Preparation;
        if (agenda is not { AgendaKind: "sideMission" or "forcedMission", MissionId: { } id })
            throw BadRequest("这张议程没有任务");
        if (prep.ResolvedAgendaCards.Contains(card.Id) || story.Forced.Any(task => task.MissionId == id)
            || story.AgendaSides.Any(task => task.MissionId == id)
            || CampaignTask.IsSettled(campaign.Tasks, id))
            throw Conflict("该议程任务已经登记或完成");

        prep.ResolvedAgendaCards.Add(card.Id);
        story = agenda.AgendaKind == "forcedMission"
            ? story with { Forced = [.. story.Forced, new(id, prep.LastThreatLevel ?? story.Step?.ThreatLevel, card.Id)] }
            : story with { AgendaSides = [.. story.AgendaSides, new(id, card.Id)] };
        Note(campaign, seat, $"确认议程任务「{ContentName.Display(definition.Name, definition.NameZh)}」");
        return campaign with { Story = story };
    }

    public static Campaign Adjust(Campaign campaign, string seat, AdjustPreparation request)
    {
        var story = campaign.Story!;
        if (campaign.Preparation is null)
            throw Conflict("请先完成战役开局设置");
        var reason = request.Reason?.Trim();
        if (string.IsNullOrEmpty(reason))
            throw BadRequest("请填写手动修正的理由");
        var changed = request.Values ?? [];
        var adding = request.AddCards ?? [];
        var removing = request.RemoveCardIds ?? [];
        if (changed.Length + adding.Length + removing.Length == 0
            || changed.Any(edit => edit is null || !double.IsFinite(edit.Value))
            || changed.Select(edit => (edit.Resource, edit.HeroId)).Distinct().Count() != changed.Length
            || adding.Any(edit => edit is null) || removing.Distinct().Count() != removing.Length)
            throw BadRequest("请填写有效的修正项");

        var sides = campaign.Sides;
        var start = campaign.TaskStart;
        var corrected = start?.CorrectedSides ?? start?.Sides;
        var ledger = new List<LogChange>();
        foreach (var edit in changed)
        {
            sides = SetBalance(campaign, sides, seat, edit.Resource, edit.HeroId, edit.Value, ledger, "手动修正");
            if (corrected is not null)
            {
                // 在开局账目上保留本次手动增减，任务内的扣费只影响当前余额。
                var current = Balance(campaign.Sides, seat, edit.Resource, edit.HeroId);
                var opening = Balance(corrected, seat, edit.Resource, edit.HeroId);
                var correctedValue = edit.Value + (opening - current);
                if (!double.IsFinite(correctedValue))
                    throw BadRequest("放弃任务后的余额超出范围");
                corrected = SetBalance(campaign, corrected, seat, edit.Resource, edit.HeroId, correctedValue);
            }
        }
        var cards = campaign.OwnedCards.ToList();
        var restoredCards = (start?.CorrectedOwnedCards ?? start?.OwnedCards)?.ToList();
        foreach (var id in removing)
        {
            var card = RequireOwned(campaign, seat, id);
            if (campaign.Preparation.Round is { } round &&
                (round.Start?.Sources.Contains(id) == true || round.Selection?.SourceId == id))
                throw Conflict("请先处理这张卡牌的整备待选");
            if (story.ActiveMissionId is { } active && story.AgendaCardForMission(active) == id)
                throw Conflict("该议程任务正在进行，请在任务结算后修正");
            cards.Remove(card);
            restoredCards?.RemoveAll(item => item.Id == id);
            if (campaign.Preparation.ResolvedAgendaCards.Remove(id))
                story = story.RemoveAgendaMission(id);
            Note(campaign, seat, $"手动移除「{CardName(story, card.CardDefId)}」", card, reason,
                ledger: [CampaignCardMoves.Move("owned", "removed", card)]);
        }
        foreach (var edit in adding)
        {
            if (edit.CardDefId is not { } id || story.Package.Cards.SingleOrDefault(card => card.Id == id) is not { } definition
                || !CanOwn(story, definition, seat, edit.HeroId))
                throw BadRequest("卡牌或接收英雄无效");
            var card = NewCard(story, id, seat, edit.HeroId, "manual");
            cards.Add(card);
            restoredCards?.Add(card);
            Note(campaign, seat, $"手动加入「{CardName(story, id)}」", card, reason,
                ledger: [CampaignCardMoves.Move("reward", "owned", card)]);
        }

        if (changed.Length > 0)
            Note(campaign, seat, "手动修正余额", reason: reason, ledger: ledger);
        if (start is not null)
            start = start with { CorrectedSides = corrected, CorrectedOwnedCards = restoredCards!.ToArray() };
        var updated = campaign with { Sides = sides, OwnedCards = cards.ToArray(), Story = story, TaskStart = start };
        return campaign.Story.Forced.Length > 0 && story.Forced.Length == 0 ? FinishForcedQueue(updated) : updated;
    }

    internal static Campaign FinishForcedQueue(Campaign campaign)
    {
        var story = campaign.Story!;
        campaign = campaign with
        {
            Story = story with
            {
                Forced = [],
                DeferredPreparation = null,
                CampaignWinner = story.StepId is null ? story.PendingWinner ?? story.CampaignWinner : story.CampaignWinner,
                Epilogue = story.StepId is null ? story.PendingEpilogue : story.Epilogue,
                PendingWinner = null,
                PendingEpilogue = null
            }
        };
        if (story.StepId is null)
        {
            var ledger = new List<LogChange>();
            var result = CampaignRewards.ClaimFinalRewards(campaign, ledger: ledger);
            if (ledger.Count > 0 && result.Preparation?.Log.LastOrDefault() is { } last)
            {
                var start = last.Changes?.Length ?? 0;
                result.Preparation.Log[^1] = last with
                {
                    Changes = [.. last.Changes ?? [], .. ledger.Select(change => change with { Order = start + change.Order })]
                };
            }
            return result;
        }
        return story.DeferredPreparation is { } deferred
            && campaign.Preparation?.Round is not { InProgress: true }
            ? StartRound(campaign, deferred) : campaign;
    }

    private static bool CanOwn(CampaignStory story, CardDef card, string seat, string? heroId) =>
        (string.IsNullOrEmpty(card.Side) || card.Side == seat)
        && (heroId is null || seat == "p2" && story.Heroes.Any(hero => hero.Id == heroId))
        && (card.Preparation?.AgendaKind is null || seat == "p1")
        && (card.Preparation?.MissionId is not { } mission || story.Book.Missions.Any(item => item.Id == mission
            && item.Kind == (card.Preparation.AgendaKind == "sideMission" ? "side" : "forced")))
        && !story.Book.Preparation!.Decks.Any(deck => deck.CardIds.Contains(card.Id) && (deck.Kind switch
        {
            "heroClass" => seat != "p2" || !story.Heroes.Any(hero => hero.Id == heroId && hero.UnitDefId == deck.UnitDefId),
            "shop" => seat != "p2",
            _ => seat != "p1"
        }));

    public static OwnedCard NewCard(CampaignStory story, string id, string seat, string? heroId, string source) =>
        new(Table.RoomState.NewId(), id, seat, heroId, source,
            story.Package.Cards.Single(card => card.Id == id).Preparation?.AgendaKind == "secret" ? "owner" : "all");

    public static void RequireHero(CampaignStory story, string seat, string? heroId)
    {
        if (heroId is not null && (seat != "p2" || !story.Heroes.Any(hero => hero.Id == heroId)))
            throw BadRequest("找不到接收英雄");
    }

    internal static OwnedCard RequireOwned(Campaign campaign, string seat, string? id) =>
        campaign.OwnedCards.SingleOrDefault(card => card.Id == id && card.Seat == seat)
        ?? throw BadRequest("找不到本方持有的卡牌");

    private static PreparationRound ActiveRound(Campaign campaign, string seat) =>
        VisibleRound(campaign) is { } round && round.CurrentSeat == seat
            ? round : throw Conflict("当前还未轮到本方整备，或本方已完成整备");

    public static CampaignSides KeepResourceRows(CampaignSides current, CampaignSides requested) => new(
        KeepResourceRows(current.P1, requested.P1), KeepResourceRows(current.P2, requested.P2));

    private static CampaignSide KeepResourceRows(CampaignSide current, CampaignSide requested) => requested with
    {
        Values = [.. requested.Values.Where(value => value.Resource is null), .. current.Values.Where(value => value.Resource is not null)]
    };

    public static CampaignSides AddBalance(Campaign campaign, CampaignSides sides, string seat, string resource,
        string? heroId, int delta, bool checkFunds = false, List<LogChange>? ledger = null, string? source = null)
    {
        var current = Balance(sides, seat, resource, heroId);
        var next = current + delta;
        if (!double.IsFinite(next))
            throw Conflict("余额超出范围");
        if (checkFunds && next < 0)
            throw Conflict($"还差{-next}{ResourceName(resource)}");
        return SetBalance(campaign, sides, seat, resource, heroId, next, ledger, source);
    }

    internal static double Balance(CampaignSides sides, string seat, string resource, string? heroId) =>
        (seat == "p1" ? sides.P1 : sides.P2).Values
            .SingleOrDefault(value => value.Resource == resource && value.HeroId == heroId)?.Value ?? 0;

    private static CampaignSides SetBalance(Campaign campaign, CampaignSides sides, string seat, string resource,
        string? heroId, double value, List<LogChange>? ledger = null, string? source = null)
    {
        var hero = campaign.Story!.Heroes.SingleOrDefault(hero => hero.Id == heroId);
        var valid = (seat, resource, heroId) switch
        {
            ("p1", "xp" or "influence", null) or ("p2", "credits", null) => true,
            ("p2", "xp", not null) => hero is not null,
            _ => false
        };
        if (!valid)
            throw BadRequest("余额的资源、座位或英雄无效");
        var side = seat == "p1" ? sides.P1 : sides.P2;
        var rows = side.Values.ToList();
        var index = rows.FindIndex(item => item.Resource == resource && item.HeroId == heroId);
        if (ledger is not null)
        {
            var previous = index < 0 ? 0 : rows[index].Value;
            if (previous != value)
                ledger.Add(LogChange.Balance(seat, resource, previous, value, source, heroId) with { Order = ledger.Count + 1 });
        }
        if (index < 0)
            rows.Add(new(ResourceName(resource), value, hero is null ? null : ContentName.Display(hero.Name, hero.NameZh)) { Resource = resource, HeroId = heroId });
        else
            rows[index] = rows[index] with { Value = value };
        return seat == "p1" ? sides with { P1 = side with { Values = rows.ToArray() } }
            : sides with { P2 = side with { Values = rows.ToArray() } };
    }

    internal static string CardName(CampaignStory story, string id)
    {
        var card = story.Package.Cards.Single(item => item.Id == id);
        return ContentName.Display(card.Name, card.NameZh);
    }

    internal static string ResourceName(string resource) => resource switch
    {
        "xp" => "经验值",
        "credits" => "信用点",
        "influence" => "影响力",
        _ => throw BadRequest("余额的资源无效")
    };

    private static PreparationLedgerEntry Ledger(string kind, PreparationTrade trade, int delta) =>
        new(kind, trade.Card.CardDefId, trade.Card.Id, trade.Resource, trade.PayingHero, delta);

    internal static void Note(Campaign campaign, string seat, string text, OwnedCard? card = null, string? reason = null,
        PreparationLedgerEntry? transaction = null, List<LogChange>? ledger = null, bool ownerOnly = false)
    {
        // 交易的原日志已按牌的可见性过滤。在提交时记余额，报价和撤销预查不留记录。
        if (transaction is { Delta: not 0 } trade)
        {
            var before = Balance(campaign.Sides, seat, trade.Resource, trade.HeroId);
            ledger = [LogChange.Balance(seat, trade.Resource, before, before + trade.Delta,
                CardName(campaign.Story!, trade.CardDefId), trade.HeroId) with { Order = 1 }];
        }
        var log = campaign.Preparation!.Log;
        if (card is not null && transaction is { Kind: "buy" or "sell" })
        {
            ledger ??= [];
            var from = transaction.Resource switch { "credits" => "shopOffers", "xp" => "class", _ => "agendaOffers" };
            ledger.Add(transaction.Kind == "buy"
                ? CampaignCardMoves.Move(from, "owned", card, ledger.Count + 1)
                : CampaignCardMoves.Move("owned", "removed", card, ledger.Count + 1));
        }
        else if (transaction is { Kind: "undo" })
        {
            // 撤销保留原有收支审计，但撤掉当时的移牌，不另演一次反向移动。
            var index = log.FindLastIndex(row => row.Transaction?.OwnedCardId == transaction.OwnedCardId
                && row.Changes?.Any(item => item.Kind == "cardMove") == true);
            if (index >= 0 && log[index].Changes is { } changes)
            {
                var kept = changes.Where(item => item.Kind != "cardMove").ToArray();
                log[index] = log[index] with { Changes = kept.Length > 0 ? kept : null };
            }
        }
        log.Add(
            new(DateTimeOffset.UtcNow, seat, text, ownerOnly || card?.Visibility == "owner" ? seat : null)
            {
                Reason = reason,
                Transaction = transaction,
                Changes = ledger is { Count: > 0 } ? [.. ledger] : null
            });
    }

    public static CampaignException BadRequest(string text) => new(StatusCodes.Status400BadRequest, text);
    public static CampaignException Forbidden(string text) => new(StatusCodes.Status403Forbidden, text);
    public static CampaignException Conflict(string text) => new(StatusCodes.Status409Conflict, text);
}

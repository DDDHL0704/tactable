using Tactable.Server.Campaigns;
using Tactable.Server.Content;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

internal sealed record AgendaEffectChange(OwnedCard Card, string Action, int Influence = 0)
{
    public int? ShuffleIndex { get; init; }

    // 部署候选在读视图时预演。新操作和旧存档都不能为预演消耗正式对局的随机数。
    internal static int InsertPosition(int count, bool preview) => preview ? 0 : ReplayRandom.Next(count + 1);

    public void ApplyToPool(List<string> pool, bool preview = false)
    {
        if (Action == "draw" && pool.FirstOrDefault() == Card.CardDefId)
            pool.RemoveAt(0);
        else if (Action == "shuffle" && !pool.Contains(Card.CardDefId))
        {
            // 旧房间记录的洗回操作没有预先生成的插入位置。
            var index = ShuffleIndex ?? InsertPosition(pool.Count, preview);
            pool.Insert(index, Card.CardDefId);
        }
    }
}

internal sealed record AgendaChange(Guid Player, OwnedCard Card, string Action, int? Version);

internal static class CampaignCards
{
    public static void Initialize(BoardState board, Campaign campaign)
    {
        if (campaign.Preparation is null)
            return;
        var story = campaign.Story!;
        var supply = story.Book.Preparation?.Supply;
        var collected = campaign.Preparation.CollectedSupplies;
        CampaignSupply.Initialize(board, supply, collected);
        foreach (var hero in story.Heroes)
            board.Zones.Add(new($"p2-hero-{hero.Id}", "p2", "play", ContentName.Display(hero.Name, hero.NameZh), "all", []));
        CampaignSupply.RestoreCollection(board, supply, collected);
        foreach (var owned in campaign.OwnedCards)
        {
            var definition = story.Package.Cards.Single(card => card.Id == owned.CardDefId);
            if (definition.Preparation is { AgendaKind: "sideMission" or "forcedMission" } or { DeploymentOnly: true })
                continue;
            var secret = owned.Visibility == "owner";
            var zoneId = secret ? $"{owned.Seat}-hand" : owned.HeroId is { } hero ? $"p2-hero-{hero}" : $"{owned.Seat}-play";
            board.Zones.Single(zone => zone.Id == zoneId).Cards.Add(Instance(owned, secret));
        }
    }

    private static HashSet<string> PersistentMarkers(Campaign campaign) =>
        (from owned in campaign.OwnedCards
         join card in campaign.Story!.Package.Cards on owned.CardDefId equals card.Id
         where card.Preparation?.PersistentHeroMarker is not null
         select card.Preparation!.PersistentHeroMarker!).ToHashSet();

    internal static Campaign SaveHeroMarkers(BoardState board, Campaign campaign)
    {
        var ids = PersistentMarkers(campaign);
        var saved = new Dictionary<string, InstanceMarkerView[]>();
        foreach (var figure in board.Figures)
        {
            if (board.Story!.HeroIdsByGroup.TryGetValue(figure.GroupId, out var heroId)
                && figure.Markers?.Where(marker => ids.Contains(marker.Id)).ToArray() is { Length: > 0 } remaining)
                saved[heroId] = remaining;
        }
        return campaign with { HeroMarkers = saved.Count == 0 ? null : saved };
    }

    internal static void RestoreHeroMarkers(BoardState board, Campaign campaign)
    {
        if (campaign.HeroMarkers is not { } saved)
            return;

        // 新任务重建组和棋子，只有战役英雄编号不变。开场效果随后才检查是否需要补发。
        var ids = PersistentMarkers(campaign);
        for (var i = 0; i < board.Figures.Count; i++)
        {
            var figure = board.Figures[i];
            if (board.Story!.HeroIdsByGroup.TryGetValue(figure.GroupId, out var heroId)
                && saved.TryGetValue(heroId, out var markers)
                && markers.Where(marker => ids.Contains(marker.Id)).ToArray() is { Length: > 0 } kept)
                board.Figures[i] = figure with { Markers = kept };
        }
    }

    internal static Campaign SaveHeroChoices(BoardState board, Campaign campaign)
    {
        // 结算时只保存仍持有的实例。撤销、放弃任务或已弃掉的议程都不会留下新绑定。
        var cards = campaign.OwnedCards;
        foreach (var choice in board.Effects.Choices)
        {
            if (choice.CampaignHeroId is not { } heroId || choice.CardId is null)
                continue;
            var ownedId = board.Zones.SelectMany(zone => zone.Cards).FirstOrDefault(card => card.Id == choice.CardId)?.OwnedCardId;
            var index = Array.FindIndex(cards, card => card.Id == ownedId);
            if (index < 0)
                continue;
            if (ReferenceEquals(cards, campaign.OwnedCards))
                cards = [.. cards];
            var choices = new Dictionary<string, string>(cards[index].AgendaHeroChoices ?? []);
            choices[choice.Key["choice.".Length..]] = heroId;
            cards[index] = cards[index] with { AgendaHeroChoices = choices };
        }
        return campaign with { OwnedCards = cards };
    }

    internal static bool ExhaustForTask(RuleBatchContext context, CardView card)
    {
        if (!context.Board.Interaction.ExhaustedCardIds.Add(card.Id))
            return false;
        context.Story?.RemoveTaskHealth(context, card);
        return true;
    }

    internal static void RegisterLifecycleHooks(RuleHooks hooks)
    {
        hooks.Register(RuleTiming.RoundStatus, RuleHookScope.Mission, 0, "card.ready.status",
            (context, _) =>
            {
                if (context.Room.Mode == "campaign")
                    ReadyAtStatus(context.Board);
            });
        hooks.Register(RuleTiming.ActivationStart, RuleHookScope.Mission, 0, "card.ready.hero", (context, trigger) =>
        {
            if (trigger.Data is { } data && data.TryGetProperty("groupId", out var groupId))
                ReadyAtHeroActivation(context.Board, groupId.GetString()!);
        });
        hooks.Register(RuleTiming.MissionEnd, RuleHookScope.Mission, int.MaxValue, "card.ready.task",
            (context, _) => ClearTaskExhaustion(context.Board));
    }

    internal static void ReadyAtStatus(BoardState board)
    {
        foreach (var zone in board.Zones)
            ReadyZone(board, zone, CardLifecycle.ReadyAtStatus);
    }

    internal static bool ReadyAtHeroActivation(BoardState board, string groupId)
    {
        var group = board.Groups.Find(item => item.Id == groupId);
        var heroId = group?.HeroId ?? board.Story?.HeroIdsByGroup.GetValueOrDefault(groupId);
        if (heroId is null)
            return false;
        var zone = board.Zones.Find(item => item.Id == $"p2-hero-{heroId}");
        return zone is not null && ReadyZone(board, zone, card =>
            CardLifecycle.ReadyAtHeroActivation(card with { HeroId = card.HeroId ?? heroId }, heroId));
    }

    private static bool ReadyZone(BoardState board, ZoneState zone, Func<LifecycleCard, LifecycleCard> ready)
    {
        var changed = false;
        for (var index = 0; index < zone.Cards.Count; index++)
        {
            var old = zone.Cards[index];
            var current = ready(Lifecycle(board, zone, old)).Card;
            if (current != old)
            {
                zone.Cards[index] = current;
                changed = true;
            }
        }
        return changed;
    }

    internal static void ClearTaskExhaustion(BoardState board)
    {
        foreach (var zone in board.Zones)
            ReadyZone(board, zone, CardLifecycle.EndTask);
        board.Interaction.ExhaustedCardIds.Clear();
    }

    internal static LifecycleCard Lifecycle(BoardState board, ZoneState zone, CardView card) =>
        new(card, card.SecretOwner ?? zone.Owner, card.HeroId,
            board.Interaction.ExhaustedCardIds.Contains(card.Id), zone.Disabled);

    internal static BoardState EndTask(BoardState board)
    {
        if (board.Interaction.ExhaustedCardIds.Count == 0)
            return board;

        // 结算可能还会失败。先生成新卡区，旧桌面留给重试。
        var zones = board.Zones.Select(zone => zone with
        {
            Cards = zone.Cards.Select(card => CardLifecycle.EndTask(Lifecycle(board, zone, card)).Card).ToList()
        }).ToList();
        return board with { Zones = zones, Interaction = board.Interaction with { ExhaustedCardIds = [] } };
    }

    public static void DisableHero(BoardState board, string groupId)
    {
        var story = board.Story!;
        var heroId = story.HeroIdsByGroup.GetValueOrDefault(groupId);
        // 旧房间按同一份英雄名单依次建组和建卡区。
        var zoneId = heroId is not null ? $"p2-hero-{heroId}" : board.Zones
            .Where(zone => zone.Id.StartsWith("p2-hero-", StringComparison.Ordinal))
            .ElementAtOrDefault(story.HeroGroups.TakeWhile(id => id != groupId).Count())?.Id;
        for (var index = 0; index < board.Zones.Count; index++)
        {
            var zone = board.Zones[index];
            var heroZone = zone.Id == zoneId;
            if (heroZone)
                board.Zones[index] = zone with { Disabled = true };
            for (var cardIndex = 0; cardIndex < zone.Cards.Count; cardIndex++)
            {
                var card = zone.Cards[cardIndex];
                if (heroZone || heroId is not null && card.HeroId == heroId)
                    zone.Cards[cardIndex] = card with { Disabled = true };
            }
        }
    }

    internal static void RemoveReward(RuleBatchContext rules, string id)
    {
        if (Remove(rules.Board, id, out var zone) is { } card)
            rules.MoveCard(zone, null, card, null);
    }

    public static CardView? Remove(BoardState board, string ownedCardId) => Remove(board, ownedCardId, out _);

    public static CardView? Remove(BoardState board, string ownedCardId, out ZoneState? source)
    {
        source = null;
        foreach (var zone in board.Zones)
        {
            var index = zone.Cards.FindIndex(card => card.OwnedCardId == ownedCardId);
            if (index < 0)
                continue;
            var card = zone.Cards[index];
            zone.Cards.RemoveAt(index);
            source = zone;
            board.ReturnedAgendaIds.Remove(ownedCardId);
            return card;
        }
        return null;
    }

    public static void Reveal(BoardState board, OwnedCard card, bool placeIfMissing)
    {
        var current = Remove(board, card.Id);
        if (current is null && !placeIfMissing)
            return;
        board.Zones.Single(zone => zone.Id == $"{card.Seat}-play").Cards.Add(
            (current ?? Instance(card, secret: false)) with { FaceUp = true, SecretOwner = null });
    }

    public static void PlaceDrawnAgenda(BoardState board, OwnedCard card, RuleBatchContext rules)
    {
        var secret = card.Visibility == "owner";
        var zoneId = secret ? "p1-hand" : "p1-play";
        var target = board.Zones.Single(zone => zone.Id == zoneId);
        var drawn = Instance(card, secret);
        target.Cards.Add(drawn);
        rules.MoveCard(null, target, drawn, drawn);
    }

    public static OwnedCard? FindAgenda(RuleBatchContext rules, Campaign campaign, string id) =>
        campaign.OwnedCards.FirstOrDefault(card => card.Id == id)
        ?? rules.Board.AgendaEffects.Skip(rules.SavedAgendaEffectCount)
            .FirstOrDefault(change => change.Action == "draw" && change.Card.Id == id)?.Card;

    public static bool CanPlaySecretAgenda(BoardState board, ZoneState zone, CardView card) =>
        zone is { Kind: "hand", Owner: "p1" } && card.OwnedCardId is { } id
        && (card.SecretOwner == "p1" || card is { SecretOwner: null, FaceUp: true } && board.ReturnedAgendaIds.Contains(id));

    public static void KeepPublicInCurrentZone(BoardState board, OwnedCard card)
    {
        foreach (var zone in board.Zones)
        {
            var index = zone.Cards.FindIndex(item => item.OwnedCardId == card.Id);
            if (index < 0)
                continue;
            // 只有撤销退回手牌的实例能再次打出。手动移回的公开牌不能重用。
            if (zone.Kind == "hand" && zone.Cards[index].SecretOwner == card.Seat)
                board.ReturnedAgendaIds.Add(card.Id);
            zone.Cards[index] = zone.Cards[index] with { FaceUp = true, SecretOwner = null };
            return;
        }
    }

    private static CardView Instance(OwnedCard card, bool secret) =>
        new(RoomState.NewId(), card.CardDefId, !secret, false)
        {
            OwnedCardId = card.Id,
            AttachedToOwnedCardId = card.AttachedToOwnedCardId,
            HeroId = card.HeroId,
            SecretOwner = secret ? card.Seat : null
        };
}

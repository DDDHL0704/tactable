using Tactable.Server.Content;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed record PendingSupply(string TokenId, string HeroId, string InstanceId, LogChange Change);

internal static class CampaignSupply
{
    public const string ZoneId = "supply-deck";

    internal const string FinishDraw = "supply.finishDraw";

    internal static void RestoreVisibility(IEnumerable<ZoneState> zones, RuleBatch? batch)
    {
        // 旧档把已领取的牌也记成私牌。正在二选一的实例仍可能回到牌底。
        foreach (var zone in zones.Where(z => z.Id == "p2-discard" || z.Id.StartsWith("p2-hero-", StringComparison.Ordinal)))
        {
            for (var i = 0; i < zone.Cards.Count; i++)
            {
                var card = zone.Cards[i];
                if (card is not { Supply: true, FaceUp: true, SecretOwner: "p2" })
                    continue;
                if (batch?.Choice is { } choice && EffectRuntime.Text(EffectRuntime.Field(choice.Data, "awaiting")) == "supplyPair"
                    && choice.Options.Any(option => option.Id == card.Id))
                    continue;
                if (batch?.Queue.Any(h => h.EffectId == FinishDraw
                    && EffectRuntime.Text(EffectRuntime.Field(h.Trigger.Data, "cardId")) == card.Id) != true)
                    zone.Cards[i] = card with { SecretOwner = null };
            }
        }
    }

    internal static void AttachClaims(List<LogEntry> log, string batchId, IReadOnlyList<PendingSupply> claims)
    {
        foreach (var claim in claims)
        {
            // 领取明细可能已合入摘要，或在待选前就已写入。旧日志被截断也不影响开箱历史。
            var index = log.FindLastIndex(entry => entry.BatchId == batchId && entry.Changes?.Any(
                item => item.Kind == "token.remove" && item.TokenId == claim.TokenId) == true);
            if (index < 0)
                continue;
            var entry = log[index];
            var change = claim.Change.Used is null ? claim.Change with { Revealed = null } : claim.Change;
            log[index] = entry with { Changes = [.. entry.Changes!, change] };
        }
    }

    internal static string Name(RoomState room, CardView card)
    {
        var def = room.Package.Cards.Single(item => item.Id == card.DefId);
        return ContentName.Display(def.Name, def.NameZh);
    }

    internal static void LogClaim(RuleBatchContext rules, ZoneState target, CardView card)
    {
        var deck = rules.Board.Zones.Single(z => z.Id == ZoneId);
        var move = RuleBatchContext.CardChange(rules.Board, deck, target, card with { FaceUp = false }, card, null, null);
        rules.Log("supply.claim", $"领取补给牌「{Name(rules.Room, card)}」。", changes: move is null ? null : [move]);
    }

    internal static void FinishDirectDraw(RuleBatchContext rules, RuleTrigger trigger)
    {
        var id = EffectRuntime.Field(trigger.Data, "cardId").GetString();
        foreach (var zone in rules.Board.Zones)
        {
            var index = zone.Cards.FindIndex(card => card.Id == id && card.Supply == true && card.SecretOwner == "p2");
            if (index < 0)
                continue;
            var kept = zone.Cards[index] with { SecretOwner = null };
            zone.Cards[index] = kept;
            LogClaim(rules, zone, kept);
            return;
        }
    }

    // 每次从当前英雄区读取，转交、弃牌和撤销都不额外保存派生值。
    internal static IEnumerable<SupplyBonus> Bonuses(RoomState room, BoardState board, FigureView figure) =>
        HeldBonuses(room, board, figure).Select(item => item.Bonus);

    private static IEnumerable<(ZoneState Zone, CardView Card, SupplyBonus Bonus)> HeldBonuses(
        RoomState room, BoardState board, FigureView figure)
    {
        if (!FigureDamage.IsHero(room, board, figure)
            || board.Groups.Find(group => group.Id == figure.GroupId)?.HeroId is not { } hero
            || board.Zones.Find(zone => zone.Id == $"p2-hero-{hero}" && !zone.Disabled) is not { } zone)
            yield break;
        foreach (var card in zone.Cards)
            // 替换待选期间暂放的牌还不属于英雄，不能让公开属性提前暴露牌面。
            if (card.Supply == true && card.HeroId == hero && card.SecretOwner is null && card.FaceUp && !card.Disabled
                && !board.Interaction.ExhaustedCardIds.Contains(card.Id)
                && room.Package.Cards.FirstOrDefault(def => def.Id == card.DefId)?.SupplyBonus is { } bonus)
                yield return (zone, card, bonus);
    }

    internal static FigureView StoreStrain(RoomState room, BoardState board, RuleBatchContext? rules,
        FigureView before, FigureView after)
    {
        // 规则参考手册第 23 页。先检查费用和溢出伤害，只有实际承受的疲劳改变放置位置。
        var amount = after.Strain - before.Strain;
        if (amount <= 0)
            return after;
        foreach (var (zone, card, bonus) in HeldBonuses(room, board, before))
        {
            if (bonus.StoreStrainUntil is not { } threshold)
                continue;
            var markers = InstanceMarkers.Change(card.Markers, "strain", "疲劳", amount);
            var count = InstanceMarkers.Count(markers, "strain");
            var updated = card with { Markers = markers };
            if (count >= threshold)
            {
                var discard = board.Zones.Single(item => item.Id == "p2-discard");
                zone.Cards.Remove(card);
                discard.Cards.Add(updated with { FaceUp = discard.Visibility == "all" });
                rules?.MoveCard(zone, discard, card, discard.Cards[^1]);
                if (rules is not null)
                    EffectRuntime.EnqueueDiscard(rules, "p2", updated, zone.Id, logSupply: false);
            }
            else
                zone.Cards[zone.Cards.IndexOf(card)] = updated;
            var result = count >= threshold ? "，弃置此牌" : "";
            rules?.Log("supply.strain", $"补给牌「{Name(room, card)}」放置 {amount} 点疲劳，累计 {count} 点{result}。");
            return after with { Strain = before.Strain };
        }
        return after;
    }

    public static bool IsCrate(PackageDef package, TokenView token) =>
        package.Tokens.Any(def => def.Id == token.DefId && def.Kind == "crate");

    public static void Initialize(BoardState board, PreparationSupply? supply, Dictionary<string, string> collected)
    {
        if (supply is not null)
            board.Zones.Add(CreateDeck(supply, collected));
    }

    public static void RestoreCollection(BoardState board, PreparationSupply? supply, Dictionary<string, string> collected)
    {
        if (supply?.Collection is not { } collection || collection.CardIds.All(collected.ContainsKey))
            return;
        foreach (var id in collection.CardIds)
            if (collected.TryGetValue(id, out var hero))
                board.Zones.Single(zone => zone.Id == $"p2-hero-{hero}").Cards.Add(
                    new(RoomState.NewId(), id, true, false) { Supply = true, HeroId = hero });
    }

    public static CardView Draw(RoomState room, BoardState board, string heroId, string? selectedCardId = null)
    {
        var deck = board.Zones.Find(zone => zone.Id == ZoneId) ?? throw new OperationError("此任务未配置补给牌堆");
        if (deck.Cards.Count == 0)
            throw new OperationError("补给牌已抽完");
        var target = board.Zones.Single(zone => zone.Id == $"p2-hero-{heroId}");
        var index = selectedCardId is null ? 0 : deck.Cards.FindIndex(card => card.Id == selectedCardId);
        if (index < 0)
            throw new OperationError("所选补给牌已不可用");
        var claimed = Claim(deck, target, heroId, index);
        if (selectedCardId is not null)
        {
            var shuffled = deck.Cards.ToArray();
            room.Shuffle(board, ZoneId, shuffled);
            deck.Cards.Clear();
            deck.Cards.AddRange(shuffled);
        }
        return claimed;
    }

    internal static CardView Claim(ZoneState deck, ZoneState target, string heroId, int index)
    {
        var card = deck.Cards[index] with { FaceUp = true, HeroId = heroId, SecretOwner = null };
        deck.Cards.RemoveAt(index);
        target.Cards.Add(card);
        return card;
    }

    public static BoardState Collect(BoardState board, PreparationSupply supply, List<LogChange> returns)
    {
        board = CampaignCards.EndTask(board);
        if (!board.Zones.Any(zone => zone.Id == ZoneId))
            return board;
        // 结算预览已固定收集进度，普通补给仍整副收回。
        var collected = board.Story?.Resolution?.CollectedSupplies;
        // 只记从英雄手中交回的实例，重建整副牌堆不算一次过区。
        foreach (var zone in board.Zones.Where(z => z.Id.StartsWith("p2-hero-", StringComparison.Ordinal)))
            foreach (var card in zone.Cards)
                if (card is { Supply: true, DefId: { } id } && collected?.ContainsKey(id) != true)
                    returns.Add(new("cardMove", Amount: 1, Order: returns.Count + 1)
                        { FromZoneId = zone.Id, ToZoneId = ZoneId, CardId = id });
        var zones = board.Zones.Select(zone => zone.Id == ZoneId ? CreateDeck(supply, collected)
            : zone.Cards.Any(card => card.Supply == true)
                ? zone with { Cards = zone.Cards.Where(card => card.Supply != true).ToList() }
                : zone).ToList();
        return board with { Zones = zones };
    }

    private static ZoneState CreateDeck(PreparationSupply supply, Dictionary<string, string>? collected)
    {
        var cards = supply.CardIds.Where(id => collected?.ContainsKey(id) != true)
            .Select(id => new CardView(RoomState.NewId(), id, false, false) { Supply = true }).ToArray();
        ReplayRandom.Shuffle(cards);
        return new(ZoneId, null, "deck", "补给牌堆", "none", [.. cards]);
    }
}

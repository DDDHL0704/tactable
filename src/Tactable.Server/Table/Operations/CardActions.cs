using System.Security.Cryptography;
using Tactable.Server.Content;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    public string? CardAudience { get; private set; }

    private string AddCards()
    {
        var def = Find(room.Package.Cards, input.Text("defId"), card => card.Id, "卡牌定义");
        var zone = Zone("zoneId");
        var count = Count(input.OptionalInt("count") ?? 1);
        AppendCards(zone, def.Id, count);
        foreach (var card in zone.Cards.TakeLast(count))
            rules?.MoveCard(null, zone, card, card);
        var name = zone.Visibility == "all" ? $"（{ContentName.Display(def.Name, def.NameZh)}）" : "";
        return $"向 {zone.Name} 加入 {count} 张牌{name}";
    }

    private static void AppendCards(ZoneState zone, string defId, int count)
    {
        for (var i = 0; i < count; i++)
        {
            zone.Cards.Add(new(RoomState.NewId(), defId, zone.Visibility == "all", false));
        }
    }

    private string DrawCards()
    {
        var from = Zone("fromZoneId");
        var to = Zone("toZoneId");
        var count = Count(input.Int("count"));
        var drawn = from.Cards.Where(card => card.SecretOwner is null || card.SecretOwner == seat).Take(count).ToArray();
        if (from == to || drawn.Length < count || drawn.Any(card => card.Disabled))
            throw new OperationError("抽牌区域或张数无效");

        if (CommandPlay.DrawBlocked(board) && drawn.Any(card => CommandPlay.IsCommand(room, card)))
            throw new OperationError("本轮不能抽取指令牌");
        if (drawn.Any(card => card.Supply == true))
            throw new OperationError("补给牌只能由领取的英雄使用或弃置");
        if (drawn.Any(card => card.SupplyAttachment))
            throw new OperationError("供应附属牌由小组效果更换或归还");
        foreach (var card in drawn)
            ValidateDestination(card, from, to);
        if (rules is not null && seat == to.Owner && drawn.SequenceEqual(from.Cards.Take(count))
            && EffectExecution.QueueCommandSearch(rules, from, to, count))
            return $"从 {from.Name} 开始抽牌";
        foreach (var card in drawn)
            from.Cards.Remove(card);
        foreach (var card in drawn)
        {
            var moved = card with { FaceUp = to.Visibility == "all", Exhausted = false };
            to.Cards.Add(moved);
            rules?.MoveCard(from, to, card, moved);
        }
        return $"从 {from.Name} 抽 {count} 张牌到 {to.Name}";
    }

    private string MoveCard()
    {
        var (from, index, card) = Card();
        if (card.SupplyAttachment)
            throw new OperationError("供应附属牌由小组效果更换或归还");
        var to = Zone("toZoneId");
        if (card.Supply == true && (seat != "p2" || to.Id != "p2-discard"))
            throw new OperationError("补给牌只能由领取的英雄弃置");
        ValidateDestination(card, from, to);
        from.Cards.RemoveAt(index);
        var faceUp = card.Supply == true || (input.OptionalBool("faceUp") ?? to.Visibility == "all");
        var moved = card with { FaceUp = faceUp, AttachedToGroupId = from.Id == to.Id && faceUp ? card.AttachedToGroupId : null };
        to.Cards.Insert(input.OptionalBool("toTop") == true ? 0 : to.Cards.Count, moved);
        rules?.MoveCard(from, to, card, moved);
        var label = PublicCardName(to, moved) ?? "1 张牌";
        return $"从 {from.Name} 移动 {label} 到 {to.Name}";
    }

    private string ExhaustCard()
    {
        var (zone, index, card) = Card();
        if ((card.SecretOwner ?? zone.Owner) is { } owner && owner != seat)
            throw new OperationError("只能耗用本方的卡牌");

        var forTask = input.OptionalBool("forTask") ?? false;
        var state = CampaignCards.Lifecycle(board, zone, card);
        if (CardLifecycle.UnavailableReason(state) is { } reason)
            throw new OperationError(reason);

        var exhausted = CardLifecycle.Exhaust(state, forTask);
        zone.Cards[index] = exhausted.Card;
        if (exhausted.ExhaustedForTask)
            CampaignCards.ExhaustForTask(rules!, card);

        var label = PublicCardName(zone, card) ?? "1 张牌";
        if (card.Supply == true && room.Package.Effects?.Any(effect => effect.Source.Kind == "card"
            && effect.Source.Ref == card.DefId && effect.Fallback != "manual") != true)
            return $"耗用 {label}，补给牌效果请按牌面手动处理";
        return $"{(forTask ? "本任务耗用" : "横置")} {label}";
    }

    private string ChangeCard(string verb)
    {
        var (zone, index, card) = Card();
        if (verb == "移除")
        {
            if (card.SupplyAttachment)
                throw new OperationError("供应附属牌由小组效果更换或归还");
            zone.Cards.RemoveAt(index);
            rules?.MoveCard(zone, null, card, null);
            EffectRuntime.SyncEquipment(room, board, zone, card with { FaceUp = false });
            board.Interaction.ExhaustedCardIds.Remove(card.Id);
        }
        else
        {
            if (board.Interaction.ExhaustedCardIds.Contains(card.Id))
                throw new OperationError("这张牌本任务已耗用");
            zone.Cards[index] = card with { Exhausted = input.Bool("exhausted") };
        }
        var label = PublicCardName(zone, card) ?? "1 张牌";
        return $"{verb} {zone.Name} 的 {label}";
    }

    private string? PublicCardName(ZoneState zone, CardView card)
    {
        // 操作日志对双方可见，只有公开区的正面牌可以记名字。
        if (zone.Visibility != "all" || !card.FaceUp || card.SecretOwner is not null)
            return null;

        var def = room.Package.Cards.FirstOrDefault(item => item.Id == card.DefId);
        return def is null ? null : ContentName.Display(def.Name, def.NameZh);
    }

    private string Shuffle()
    {
        var zone = Zone("zoneId");
        var slots = zone.Cards.Select((card, index) => (card, index))
            .Where(item => item.card.SecretOwner is null || item.card.SecretOwner == seat).ToArray();
        if (seat != "p2" && slots.Any(item => item.card.Supply == true))
            throw new OperationError("只能由英雄方洗匀补给牌所在的牌区");
        if (slots.Any(item => item.card.Disabled))
            throw new OperationError("卡区有已停用的牌");
        if (slots.Any(item => item.card.SecretOwner == seat))
            CardAudience = seat;
        for (var i = slots.Length - 1; i > 0; i--)
        {
            var j = room.Next(board, "deck:" + zone.Id, i + 1);
            var left = slots[i].index;
            var right = slots[j].index;
            (zone.Cards[left], zone.Cards[right]) = (zone.Cards[right], zone.Cards[left]);
        }

        rules?.ShuffleCards(zone, CardAudience);
        return $"洗匀 {zone.Name} 的 {slots.Length} 张牌";
    }

    private (ZoneState Zone, int Index, CardView Card) Card()
    {
        var id = input.Text("cardId");
        foreach (var zone in board.Zones)
        {
            var index = zone.Cards.FindIndex(card => card.Id == id);
            if (index < 0)
                continue;
            // 牌库只支持整区操作，已知实例 id 也不能操作牌库中的单张牌。
            if (zone.Visibility == "none" || (zone.Visibility == "owner" && zone.Owner != seat))
                break;
            var card = zone.Cards[index];
            if (card.SecretOwner is { } secretOwner && secretOwner != seat || card.Supply == true && seat != "p2")
                break;
            if (zone.Disabled || card.Disabled)
                throw new OperationError("这张牌已停用");
            CardAudience = card.SecretOwner;
            return (zone, index, card);
        }

        throw new OperationError("找不到可操作的卡牌");
    }

    private void ValidateDestination(CardView card, ZoneState from, ZoneState to)
    {
        if (CommandPlay.DrawBlocked(board) && from.Kind == "deck" && to.Kind == "hand" && CommandPlay.IsCommand(room, card))
            throw new OperationError("本轮不能抽取指令牌");
        if (room.Mode == "skirmish" && from.Kind == "hand" && to.Kind == "play"
            && room.Package.Cards.SingleOrDefault(def => def.Id == card.DefId) is { Deck: "command" } command)
        {
            if (CommandPlay.Blocked(board, from.Owner!))
                throw new OperationError("本轮不能打出指令牌");
            if (command.CommandWindow is not null)
                throw new OperationError(CommandPlay.WindowReason(command.CommandWindow));
        }
        if (room.Mode == "skirmish" && from.Kind == "hand" && to.Kind == "play"
            && room.Package.Cards.Any(def => def.Id == card.DefId && def.CommandCancel is not null))
            throw new OperationError("这张指令牌只能响应已公开的指令牌");
        if (room.Mode == "skirmish" && from.Kind == "hand" && to.Kind == "play"
            && room.Package.Cards.Any(def => def.Id == card.DefId && def.CommandUser is not null))
            throw new OperationError("这张指令牌需要通过打出操作指定使用棋子");
        if (card.SecretOwner is not { } owner || card.Supply == true)
            return;
        if (to.Owner != owner || to.Visibility == "all")
            throw new OperationError("请用议程操作公开秘密牌");
        CardAudience = owner;
    }

    private ZoneState Zone(string key)
    {
        var zone = Find(board.Zones, input.Text(key), zone => zone.Id, "卡区");
        if (zone.Visibility != "all" && zone.Owner != seat)
            throw new OperationError("只能操作自己的暗区");
        if (zone.Disabled)
            throw new OperationError("这个卡区已停用");
        return zone;
    }

    private static int Count(int count) => count is > 0 and <= 200
        ? count : throw new OperationError("牌数须为 1 到 200");
}

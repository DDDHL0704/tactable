using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal static class CommandPlay
{
    internal const string Discard = "command.discardAfterPlay";
    internal const string Next = "command.next";
    private sealed record Play(string CardId, string? FigureId);
    private sealed record Batch(string Seat, Play[] Plays);

    internal static void Register(RuleHooks hooks)
    {
        hooks.RegisterContinuation(Next, (rules, trigger) => Reveal(rules, trigger.Data!.Value.Deserialize<Batch>(Database.Json)!));
        hooks.RegisterContinuation(Discard, (rules, trigger) => Finish(rules, trigger.Data!.Value.Deserialize<Batch>(Database.Json)!));
    }

    internal static string Start(RuleBatchContext rules, OperationInput input)
    {
        if (rules.Room.Mode != "skirmish")
            throw new OperationError("指令牌只用于遭遇战");
        var seat = rules.Seat;
        var hand = Zone(rules, seat, "hand");
        if (hand.Disabled || Zone(rules, seat, "play").Disabled || Zone(rules, seat, "discard").Disabled)
            throw new OperationError("指令牌所需牌区已停用");

        // 规则参考手册第 8 页。同一时点提交的牌一起校验，后续时点可以再次打出同名牌。
        var names = new HashSet<string>();
        var plays = new List<Play>();
        foreach (var item in OperationInput.Elements(input.Property("plays"), "plays"))
        {
            var fields = new OperationInput(item);
            var play = new Play(fields.Text("cardId"), fields.OptionalText("figureId"));
            var card = HandCard(hand, play.CardId);
            if (card is null || rules.Room.Package.Cards.SingleOrDefault(c => c.Id == card.DefId)
                is not { Deck: "command" } definition)
                throw new OperationError("只能打出本方手中的指令牌");
            if (rules.Room.Package.Effects?.Any(e => e.Source.CommandResponse is not null && e.Source.Ref == definition.Id) == true)
                throw new OperationError("这张指令牌须在攻击流程或指定掷骰窗口中响应");
            if (!names.Add(definition.Name))
                throw new OperationError("同一时点不能打出多张同名指令牌");
            if (!Eligible(rules, seat, play.FigureId, definition.CommandUser))
                throw new OperationError("请指定一枚同时符合所有使用条件的本方在场棋子");
            plays.Add(play);
        }
        if (plays.Count == 0)
            throw new OperationError("请至少选择一张指令牌");
        Reveal(rules, new(seat, [.. plays]));
        return $"{rules.Room.Seats[seat].Label} 打出 {plays.Count} 张指令牌";
    }

    private static CardView? HandCard(ZoneState hand, string id) =>
        hand.Cards.Find(card => card.Id == id && !card.Disabled
            && (card.SecretOwner is null || card.SecretOwner == hand.Owner));

    private static bool Eligible(RuleBatchContext rules, string seat, string? id, CommandUserDef? user)
    {
        if (id is null)
            return user is null;
        var figure = rules.Board.Figures.Find(f => f.Id == id && f.Owner == seat && !f.IsIncapacitated && EffectRuntime.InPlay(f));
        if (figure is null)
            return false;
        var unit = rules.Room.Package.Units.Single(u => u.Id == figure.UnitDefId);
        return (user?.UnitName is null || user.UnitName == unit.Name)
            && (user?.Faction is null || user.Faction == unit.Faction)
            && (user?.Small != true || figure.W == 1 && figure.H == 1)
            && (user?.Large != true || figure.W > 1 || figure.H > 1)
            && (user?.Unique != true || unit.Unique)
            && (user?.Massive != true || unit.Massive)
            && (user?.TagsAny is null || user.TagsAny.Any(tag => unit.Tags?.Contains(tag) == true))
            && (user?.Tags is null || user.Tags.All(tag => unit.Tags?.Contains(tag) == true));
    }

    private static ZoneState Zone(RuleBatchContext rules, string seat, string kind) =>
        rules.Board.Zones.Single(zone => zone.Id == $"{seat}-{kind}");

    internal static bool CanRespond(RuleBatchContext rules, ZoneState hand, CardView card, CardDef definition,
        string seat, string figureId) =>
        rules.Room.Mode == "skirmish" && hand.Id == $"{seat}-hand" && hand.Owner == seat
        && !Zone(rules, seat, "play").Disabled && !Zone(rules, seat, "discard").Disabled
        && HandCard(hand, card.Id) is not null && Eligible(rules, seat, figureId, definition.CommandUser);

    internal static void Respond(RuleBatchContext rules, string seat, string cardId, string figureId) =>
        Reveal(rules, new(seat, [new(cardId, figureId)]), response: true);

    private static void Reveal(RuleBatchContext rules, Batch batch, bool response = false)
    {
        var play = batch.Plays[0];
        var hand = Zone(rules, batch.Seat, "hand");
        var table = Zone(rules, batch.Seat, "play");
        var card = HandCard(hand, play.CardId);
        var definition = card is null ? null : rules.Room.Package.Cards.Single(c => c.Id == card.DefId);
        if (card is not null && definition is not null
            && Eligible(rules, batch.Seat, play.FigureId, definition.CommandUser))
        {
            hand.Cards.Remove(card);
            var revealed = card with { FaceUp = true, SecretOwner = null };
            table.Cards.Add(revealed);
            rules.Log(RuleTiming.CommandCardPlay, $"{rules.Room.Seats[batch.Seat].Label} 公开指令牌「{ContentName.Display(definition.Name, definition.NameZh)}」");
            var start = rules.AppendedHookIndex;
            EffectRuntime.EnqueueCardMove(rules, hand, table, revealed, play.FigureId);
            var data = JsonSerializer.SerializeToElement(batch, Database.Json);
            // 攻防响应嵌在原攻击内，必须在下一个攻防效果前结清公开和弃牌。
            if (response)
                rules.ContinueAfterAppendedHooks(start, Discard, data);
            else
                rules.EnqueueContinuation(Discard, data);
            return;
        }
        if (response)
            throw new OperationError("指令牌或参战棋子已不符合响应条件");
        // 上一张的效果可能已移走手牌或让使用者离场，此时不能公开下一张牌的身份。
        rules.Log(RuleTiming.CommandCardPlay, "下一张指令牌已不满足打出条件，跳过");
        Continue(rules, batch);
    }

    private static void Finish(RuleBatchContext rules, Batch batch)
    {
        var table = Zone(rules, batch.Seat, "play");
        if (table.Cards.Find(card => card.Id == batch.Plays[0].CardId) is { } card)
        {
            table.Cards.Remove(card);
            var discarded = card with { FaceUp = true, AttachedToGroupId = null };
            Zone(rules, batch.Seat, "discard").Cards.Add(discarded);
            EffectRuntime.EnqueueDiscard(rules, batch.Seat, discarded, table.Id);
        }
        Continue(rules, batch);
    }

    private static void Continue(RuleBatchContext rules, Batch batch)
    {
        if (batch.Plays.Length > 1)
            rules.EnqueueContinuation(Next, JsonSerializer.SerializeToElement(batch with { Plays = batch.Plays[1..] }, Database.Json));
    }
}

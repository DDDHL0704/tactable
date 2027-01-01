using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal static class SkirmishCommandCards
{
    internal const string AfterDraw = "skirmish.afterDraw";

    internal static void FinishDraw(RuleBatchContext rules, RuleTrigger trigger)
    {
        if (trigger.Data!.Value.GetBoolean())
            SkirmishSetup.AfterDraw(rules);
        else
            ActionEngine.QueueRoundEnd(rules);
    }

    internal static bool Draw(RuleBatchContext rules, bool opening)
    {
        var board = rules.Board;
        if (CommandPlay.DrawBlocked(board))
        {
            rules.Log(RuleTiming.RoundStatus, "本轮双方不能抽取指令牌");
            return false;
        }
        var pending = false;
        var commands = rules.Room.Package.Cards.Where(card => card.Deck == "command")
            .Select(card => card.Id).ToHashSet();
        var terminals = opening ? [] : ControlledTerminals(rules.Room, board);
        foreach (var seat in new[] { board.Initiative, board.Initiative == "p1" ? "p2" : "p1" })
        {
            var deck = board.Zones.Single(zone => zone.Id == $"{seat}-deck");
            var hand = board.Zones.Single(zone => zone.Id == $"{seat}-hand");
            if (deck.Disabled || hand.Disabled)
                continue;

            bool CanDraw(CardView card) => card.DefId is { } id && commands.Contains(id)
                && !card.Disabled && (card.SecretOwner is null || card.SecretOwner == seat);
            var count = opening ? 3 : 1 + terminals.Count(owner => owner == seat);
            // 自由桌面可能已经手抽或只放了部分牌。只对完整、尚未发牌的指令牌堆自动洗发。
            if (opening)
            {
                if (hand.Cards.Count != 0 || deck.Cards.Count != 15 || !deck.Cards.All(CanDraw))
                    continue;
                count = DealOpeningCommands(rules, seat, deck, hand, count);
                var shuffled = deck.Cards.ToArray();
                rules.Room.Shuffle(board, deck.Id, shuffled);
                deck.Cards.Clear();
                deck.Cards.AddRange(shuffled);
            }
            var drawn = deck.Cards.Take(count).TakeWhile(CanDraw).ToArray();
            if (drawn.Length == 0)
                continue;
            if (EffectExecution.QueueCommandSearch(rules, deck, hand, drawn.Length))
            {
                pending = true;
                continue;
            }
            deck.Cards.RemoveRange(0, drawn.Length);
            for (var i = 0; i < drawn.Length; i++)
            {
                var card = drawn[i] with { FaceUp = false, Exhausted = false };
                hand.Cards.Add(card);
                rules.MoveCard(deck, hand, drawn[i], card);
                board.Effects.CardOrigins.TryAdd(card.Id, new(deck.Id, i, card.SecretOwner));
                EffectRuntime.EnqueueDraw(rules, $"draw:{rules.Sequence}:{seat}:{i}", seat, card.Id, deck.Id);
            }
            rules.Log(RuleTiming.CardDraw, $"{rules.Room.Seats[seat].Label} 抽取 {drawn.Length} 张指令牌");
        }
        // 抽到的牌也可能参加接下来的开场或轮末窗口，必须等双方抽完再收集。
        if (pending)
            rules.EnqueueContinuation(AfterDraw, System.Text.Json.JsonSerializer.SerializeToElement(opening));
        return pending;
    }

    private static int DealOpeningCommands(RuleBatchContext rules, string seat, ZoneState deck, ZoneState hand, int count)
    {
        foreach (var group in rules.Board.Groups.Where(g => g.Owner == seat && !g.IsCompanion))
        {
            var attached = SkirmishAttachments.AttachedCard(rules.Room, rules.Board, seat, group.Id);
            if (attached is not { } entry || entry.Card.ExhaustedForTask
                || entry.Definition.SkirmishUpgrade?.Attachment?.OpeningCommandId is not { } id)
                continue;

            // 检索入手与起手抽牌分开结算。检索牌公开名称，实例在手中仍然保密。
            count--;
            var index = deck.Cards.FindIndex(c => c.DefId == id);
            if (index < 0)
                continue;
            var card = deck.Cards[index];
            deck.Cards.RemoveAt(index);
            hand.Cards.Add(card with { FaceUp = false, SecretOwner = null, Exhausted = false });
            rules.Board.Effects.CardOrigins.TryAdd(card.Id, new(deck.Id, index, card.SecretOwner));
            var definition = rules.Room.Package.Cards.Single(c => c.Id == id);
            var label = ContentName.Display(definition.Name, definition.NameZh);
            rules.Log("card.reveal", $"{rules.Room.Seats[seat].Label} 展示指令牌「{label}」并加入手牌",
                changes: [LogChange.Reveal(card.DefId, "hand") with { FromZoneId = deck.Id }]);
        }
        return Math.Max(0, count);
    }

    // 老包用通用编号 terminal。公开双面终端翻面后仍可用于相邻和控制判定。
    internal static bool IsTerminal(RoomState room, BoardState board, TokenView token) =>
        (token.FaceUp || TokenFaces.IsTwoSided(room, token)) && !board.Interaction.Carriers.ContainsKey(token.Id)
        && room.Package.Tokens.Any(t => t.Id == token.DefId && (t.Kind == "terminal" || t is { Kind: null, Id: "terminal" }));

    internal static IEnumerable<FigureView> AdjacentAllies(RuleBatchContext rules, string seat, string? figureId)
    {
        if (rules.Board.Figures.Find(f => f.Id == figureId && f.Owner == seat && EffectRuntime.InPlay(f)) is not { } actor)
            return [];
        var geometry = TableGeometry.For(rules.Board, rules.Room.Package);
        var origin = MeasureTarget.ForFigure(actor.Id);
        return rules.Board.Figures.Where(f => f.Id != actor.Id && f.Owner == seat
            && EffectRuntime.InPlay(f) && !f.IsIncapacitated && geometry.IsAdjacent(origin, MeasureTarget.ForFigure(f.Id)));
    }

    internal static bool AdjacentEnemy(RuleBatchContext rules, FigureView figure)
    {
        var geometry = TableGeometry.For(rules.Board, rules.Room.Package);
        var actor = MeasureTarget.ForFigure(figure.Id);
        return rules.Board.Figures.Any(other => other.Owner == EffectRuntime.Opponent(figure.Owner)
            && EffectRuntime.InPlay(other) && !other.IsIncapacitated
            && geometry.IsAdjacent(actor, MeasureTarget.ForFigure(other.Id)));
    }

    internal static bool AdjacentTerminal(RuleBatchContext rules, FigureView figure)
    {
        var geometry = TableGeometry.For(rules.Board, rules.Room.Package);
        var actor = MeasureTarget.ForFigure(figure.Id);
        return rules.Board.Tokens.Any(t => IsTerminal(rules.Room, rules.Board, t)
            && geometry.IsAdjacent(actor, TableGeometry.TokenEndpoint(rules.Room, rules.Board, t)));
    }

    private static List<string> ControlledTerminals(RoomState room, BoardState board)
    {
        var terminals = board.Tokens.Where(t => t.FaceUp && IsTerminal(room, board, t)).ToArray();
        if (terminals.Length == 0)
            return [];
        var geometry = TableGeometry.For(board, room.Package);
        return terminals.Select(token => TableGeometry.TokenController(room, board, token, geometry))
            .OfType<string>().ToList();
    }
}

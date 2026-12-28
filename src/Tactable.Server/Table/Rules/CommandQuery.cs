using System.Text.Json;

namespace Tactable.Server.Table.Rules;

internal static partial class CommandPlay
{
    internal static CommandPlaysView Query(RuleBatchContext rules, JsonElement plays, long viewOrder)
    {
        var hand = CommandHand(rules);
        var selected = ReadSelection(rules, hand, plays);
        var error = PreviewError(rules, selected);
        var cards = PlayableCards(rules, hand)
            .Where(c => (c.SecretOwner is null || c.SecretOwner == rules.Seat) && IsCommand(rules.Room, c)).ToArray();
        var figures = rules.Board.Figures.Where(f => f.Owner == rules.Seat && !f.IsIncapacitated && Effects.EffectRuntime.InPlay(f))
            .Select(f => f.Id).ToArray();
        var remaining = 64;
        var options = new List<CommandCardOption>();
        foreach (var card in cards)
        {
            Candidate candidate;
            try
            {
                candidate = PrepareCard(rules, hand, new(card.Id, null), selected);
            }
            catch (OperationError exception)
            {
                options.Add(new(card.Id, false, [], false, exception.Message));
                continue;
            }

            var users = new List<string>();
            var queueOnly = new List<string>();
            var bestStage = -1;
            string? reason = NoUser;
            var withoutFigure = false;
            // 无使用者限制时优先省略棋子。少数效果仍需要指定棋子才有目标。
            if (candidate.Definition.CommandUser is null)
                Check(null);
            if (!withoutFigure)
                foreach (var id in figures)
                    Check(id);
            var playable = withoutFigure || users.Count > 0;
            options.Add(new(card.Id, playable, [.. users], withoutFigure, playable ? null : reason,
                queueOnly.Count == 0 ? null : [.. queueOnly]));

            void Check(string? figureId)
            {
                var next = candidate with { Play = candidate.Play with { FigureId = figureId } };
                var problem = UserError(rules, next, out var stage);
                if (problem is null)
                {
                    stage++;
                    Candidate[] batch = [.. selected, next];
                    problem = PreviewError(rules, batch);
                    if (problem is null)
                    {
                        if (figureId is null)
                            withoutFigure = true;
                        else
                            users.Add(figureId);
                        return;
                    }
                    if (problem == NoAttack && figureId is not null && CanExtend(batch, figureId, 0))
                        queueOnly.Add(figureId);
                }
                if (stage > bestStage)
                {
                    bestStage = stage;
                    reason = problem;
                }
            }
        }
        return new(viewOrder, error is null, error, [.. options]);

        // 同一棋子的宣告牌可能合用才有目标。全次查询共用上限，耗尽时允许先排队，提交仍严格核对。
        bool CanExtend(Candidate[] batch, string figureId, int start)
        {
            for (var i = start; i < cards.Length; i++)
            {
                var card = cards[i];
                if (batch.Any(c => c.Play.CardId == card.Id)
                    || !rules.Room.Package.Cards.Any(d => d.Id == card.DefId && d.CommandUser?.DeclareAttack is not null))
                    continue;
                if (remaining-- <= 0)
                    return true;
                Candidate extra;
                try
                {
                    extra = PrepareCard(rules, hand, new(card.Id, figureId), batch);
                }
                catch (OperationError)
                {
                    continue;
                }
                if (UserError(rules, extra, out _) is not null)
                    continue;
                Candidate[] extended = [.. batch, extra];
                if (BatchError(rules, extended) is null || CanExtend(extended, figureId, i + 1))
                    return true;
            }
            return false;
        }
    }

    private static string? PreviewError(RuleBatchContext rules, Candidate[] selected)
    {
        if (BatchError(rules, selected) is { } error)
            return error;
        if (selected.Any(c => c.Definition.CommandCopyTag is not null)
            && NextCopy(rules, new(rules.Seat, selected.Select(c => c.Play).ToArray())) is { Options.Length: 0 })
            return NoCopy;
        return null;
    }
}

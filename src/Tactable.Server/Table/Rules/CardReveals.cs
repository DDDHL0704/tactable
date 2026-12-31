namespace Tactable.Server.Table.Rules;

internal sealed partial class RuleBatchContext
{
    internal sealed record RevealResult(string Id, string Destination, string? Audience);
    internal List<RevealResult>? RevealResults { get; private set; }

    internal string ShowCard(string type, string text, string? cardId)
    {
        var change = LogChange.Reveal(cardId, null);
        Log(type, text, changes: [change]);
        return change.RevealId!;
    }

    internal void FinishReveal(string? id, string destination, string? audience = null)
    {
        if (id is not null)
            (RevealResults ??= []).Add(new(id, destination, audience));
    }

    // 续答时只改新快照中对应的一项。不能改到上一次已推送的视图，也不能按牌名配对。
    internal static void CompleteReveals(List<LogEntry> log, string batchId, List<RevealResult>? results)
    {
        if (results is null)
            return;
        foreach (var result in results)
        {
            for (var i = log.Count - 1; i >= 0 && log[i].BatchId == batchId; i--)
            {
                if (log[i].Changes is not { } changes)
                    continue;
                var index = Array.FindIndex(changes, c => c.RevealId == result.Id);
                if (index < 0)
                    continue;
                var copy = changes.ToArray();
                copy[index] = copy[index] with { Destination = result.Destination, DestinationAudience = result.Audience };
                log[i] = log[i] with { Changes = copy };
                break;
            }
        }
    }
}

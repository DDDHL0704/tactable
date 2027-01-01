using System.Text.Json;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Campaigns;

internal static class CampaignSettlementRules
{
    public static (RoomState Room, IReadOnlyList<StoryLog> Logs, IReadOnlySet<string>? RewardRemovals, int LastOrder) Run(
        RoomState room, Campaign campaign, RuleHooks hooks)
    {
        var original = room;
        // 钩子失败时，未提交的副本不能改动房间服务仍在使用的桌面。
        var board = JsonSerializer.Deserialize<BoardState>(JsonSerializer.SerializeToUtf8Bytes(room.Board, Database.Json),
            Database.Json)!;
        room = room with { Board = board };
        var entry = room.Log.Last();
        var story = board.Story is null ? null : new StoryEngine(room, board, room.Seq, () => campaign);
        var batch = new RuleBatch(entry.BatchId!) { LastOrder = entry.Changes?.Length ?? 0 };
        var rules = new RuleBatchContext(room, board, entry.Seat!, story, hooks, batch);
        EffectRuntime.Enqueue(rules, RuleTiming.CampaignSettle, $"campaign-settle:{room.RoomId}",
            new(Seat: entry.Seat, Values: EffectRuntime.Fields(("mission.id", room.MissionId),
                ("mission.resultId", board.Story?.ResultId), ("mission.winner", board.Story?.Resolution?.Winner))));
        if (batch.Queue.Count == 0)
            return (original, [], null, batch.LastOrder);
        rules.Drain();
        if (batch.Choice is not null)
            throw new OperationError("战役结算钩子须在同一次提交中完成");

        if (rules.TakeBalances() is { } balances)
            room.Log[^1] = entry with { Changes = [.. entry.Changes ?? [], .. balances] };
        return (room, story?.Logs ?? rules.Logs, rules.SettlementRewardRemovals, batch.LastOrder);
    }

    public static RoomState AppendLogs(RoomState room, IReadOnlyList<StoryLog> logs)
    {
        if (logs.Count == 0)
            return room;

        var entry = room.Log.Last();
        var details = logs.TakeLast(199).Select(log => new LogEntry(entry.Seq, entry.At, entry.Seat, log.Text, false)
        {
            BatchId = entry.BatchId,
            Audience = log.Audience,
            Summary = log.Summary,
            ResultOrder = log.ResultOrder,
            Kind = log.Kind,
            RollId = log.RollId,
            Order = log.Order,
            Changes = log.Changes,
            Movement = log.Movement
        });
        return room with { Log = [.. room.Log.TakeLast(200 - Math.Min(199, logs.Count)), .. details] };
    }
}

using System.Net;
using Tactable.Server.Campaigns;

namespace Tactable.Server.Table;

internal sealed partial class RoomService
{
    // 只按来源计数，换玩家编号或换战役均不重置。访问和清理都在房间锁内。
    private readonly Dictionary<IPAddress, Queue<long>> recoveryFailures = [];
    private long nextRecoveryCleanup;

    public Task<(RecoveredSeat? Seat, int RetryAfter)> RecoverSeat(RecoverSeat request, Guid player, IPAddress address) =>
        Locked<(RecoveredSeat?, int)>(() =>
        {
            const int limit = 5;
            const int window = 60_000;
            const int cooldown = 300_000;
            var now = Environment.TickCount64;
            if (now >= nextRecoveryCleanup)
            {
                foreach (var (key, times) in recoveryFailures)
                    if (times.Count == 0 || now - times.Last() >= cooldown)
                        recoveryFailures.Remove(key);
                nextRecoveryCleanup = now + window;
            }

            var failures = recoveryFailures.GetValueOrDefault(address) ?? new Queue<long>();
            if (failures.Count == limit && failures.Last() + cooldown > now)
                return (null, (int)((failures.Last() + cooldown - now + 999) / 1000));
            while (failures.TryPeek(out var first) && now - first >= window)
                failures.Dequeue();

            if (campaigns.Recover(request, player) is not { } transfer)
            {
                failures.Enqueue(now);
                recoveryFailures[address] = failures;
                return (null, failures.Count == limit ? cooldown / 1000 : 0);
            }

            var (result, previous) = transfer;
            if (previous == player)
                return (result, 0);

            // 已提交。先移除旧设备在本战役的全部连接，再按更新后的席位推送。
            foreach (var (key, client) in clients)
            {
                if (client.PlayerId != previous || !rooms.TryGetValue(client.RoomId, out var room)
                    || room.CampaignId != result.CampaignId)
                    continue;
                clients.Remove(key);
                client.Push.Send(room.RoomId, result.Seat, "SeatTransferred", new { result.CampaignId, room.RoomId });
            }

            foreach (var room in rooms.Values.Where(r => r.CampaignId == result.CampaignId).ToArray())
            {
                var owner = room.Seats[result.Seat];
                if (room.RoomId != result.ActiveRoomId && owner.PlayerId != previous)
                    continue;
                var seats = new Dictionary<string, SeatState>(room.Seats)
                {
                    [result.Seat] = owner with { PlayerId = player }
                };
                var updated = room with { Seats = seats };
                rooms[room.RoomId] = updated;
                ClearWatching(updated, result.Seat);
                Broadcast(updated);
            }
            logger.LogInformation("战役 {CampaignId} 座位 {Seat} 换席", result.CampaignId, result.Seat);
            return (result, 0);
        });
}

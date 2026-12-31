using System.Text.Json.Serialization;
using Tactable.Server.Stories;

namespace Tactable.Server.Table;

internal sealed record WatchingInfo(
    [property: JsonRequired] string? Kind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BatchId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Index = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Total = null)
{
    public bool Valid() => Kind is (null or "attack" or "check" or "move" or "story" or "round")
        && (BatchId is null || BatchId.Length <= 64 && !string.IsNullOrWhiteSpace(BatchId))
        && Index is not <= 0 && Total is not <= 0 && !(Index > Total);

    // 批次按接收席当前战报的可见范围判断，重连时也重新判断。
    public WatchingInfo ForSeat(RoomState room, string seat) =>
        BatchId is not null && !room.Log.Any(line => line.BatchId == BatchId && StoryVisibility.Allows(line.Audience, seat))
            ? new(Kind) : this;
}

internal sealed partial class RoomService
{
    // 不挂在 RoomState 上，撤销、存档和重新加载都不带走播放进度。
    private readonly Dictionary<(string Room, string Seat), WatchingSlot> watching = [];

    private sealed class WatchingSlot
    {
        public string? Sender;
        public WatchingInfo Latest = new(null);
        public readonly Queue<long> Sent = new();
        public bool Scheduled;
    }

    public Task Watching(string connectionId, WatchingInfo? info) => Locked(() =>
    {
        if (!TryGetClient(connectionId, out var room, out var client) || room.SeatOf(client.PlayerId) is not { } seat
            || info?.Valid() == false)
            return false;
        if (info?.Kind is null)
            ClearWatching(room, seat, connectionId);
        else
        {
            if (!watching.TryGetValue((room.RoomId, seat), out var slot))
                watching[(room.RoomId, seat)] = slot = new();
            slot.Sender = connectionId;
            slot.Latest = info;
            ForwardWatching(room, seat, slot);
        }
        return true;
    });

    private void ClearWatching(RoomState room, string? seat, string? connectionId = null)
    {
        // 刷新后旧连接可能更晚断开，不能清掉新连接报过的进度。
        if (seat is null || !watching.TryGetValue((room.RoomId, seat), out var slot)
            || slot.Sender is null || connectionId is not null && slot.Sender != connectionId)
            return;
        slot.Sender = null;
        slot.Latest = new(null);
        ForwardWatching(room, seat, slot);
    }

    private void SendCurrentWatching(RoomState room, string? seat, RoomPush push)
    {
        if (seat is not null && watching.TryGetValue((room.RoomId, seat == "p1" ? "p2" : "p1"), out var other)
            && other.Latest.Kind is not null)
            push.Send(room.RoomId, seat, "WatchingChanged", other.Latest.ForSeat(room, seat));
    }

    private void ForwardWatching(RoomState room, string seat, WatchingSlot slot)
    {
        if (slot.Scheduled)
            return;
        var now = Environment.TickCount64;
        while (slot.Sent.TryPeek(out var first) && now - first >= 1000)
            slot.Sent.Dequeue();
        if (slot.Sent.Count == 5)
        {
            slot.Scheduled = true;
            _ = FlushWatching(room.RoomId, seat, slot, (int)(slot.Sent.Peek() + 1000 - now));
            return;
        }

        var other = seat == "p1" ? "p2" : "p1";
        var message = slot.Latest.ForSeat(room, other);
        slot.Sent.Enqueue(now);
        foreach (var receiver in clients.Values)
            if (receiver.RoomId == room.RoomId && receiver.PlayerId == room.Seats[other].PlayerId)
                receiver.Push.Send(room.RoomId, other, "WatchingChanged", message);
    }

    private async Task FlushWatching(string roomId, string seat, WatchingSlot slot, int delay)
    {
        // 等待期间同席只更新最后一份，包含播放结束和断线清空。到时回房间锁内取最新值。
        await Task.Delay(delay);
        await Locked(() =>
        {
            slot.Scheduled = false;
            if (watching.GetValueOrDefault((roomId, seat)) == slot && rooms.TryGetValue(roomId, out var room))
                ForwardWatching(room, seat, slot);
            return true;
        });
    }
}

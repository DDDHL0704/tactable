using System.Text.Json.Serialization;
using Tactable.Server.Stories;

namespace Tactable.Server.Table;

internal sealed record WatchingInfo(
    [property: JsonRequired] string? Kind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BatchId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Index = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Total = null)
{
    public bool Valid() => Kind is (null or "attack" or "check" or "move" or "story" or "briefing" or "round")
        && (BatchId is null || BatchId.Length <= 64 && !string.IsNullOrWhiteSpace(BatchId))
        && Index is not <= 0 && Total is not <= 0 && !(Index > Total);

    // 不可见和未在播放同义，连演出种类也不公布。
    public WatchingInfo ForSeat(RoomState room, string seat)
    {
        if (Kind == "briefing")
            return BatchId is null && room.Board.Story is not null ? new("briefing") : new(Kind: null);
        if (BatchId is null)
            return Kind == "round" ? this : new(Kind: null);

        var batch = room.Log.Where(line => line.BatchId == BatchId && !line.Undone).ToArray();
        if (!batch.Any(line => StoryVisibility.Allows(line.Audience, seat)))
            return new(Kind: null);

        // 重掷待选时已有骰卡，公开的操作摘要不能代替尚未写入的检定结果。
        if (Kind == "check" && !batch.Any(line => line.Kind == "check.result" && line.RollId is not null))
            return new(Kind: null);

        // 同一批可能既有公开摘要也有私密明细。没有单项编号时，混合批次不报这一类进度。
        if (Kind == "story")
        {
            if (room.Board.Story is not { } story)
                return new(Kind: null);
            var script = room.Package.Scenarios.Single(s => s.Id == room.ScenarioId).Script!;
            var steps = batch.Select(line => line.Seq).ToHashSet();
            var events = story.Events.Where(e => steps.Contains(e.Seq)).ToArray();
            if (events.Length == 0 || events.Any(e =>
                script.Events.FirstOrDefault(item => item.Id == e.Id) is not { } definition
                || !StoryVisibility.CanSeeEvent(definition, e.Actions, "p1")
                || !StoryVisibility.CanSeeEvent(definition, e.Actions, "p2")))
                return new(Kind: null);
        }
        else if (batch.Any(line => !StoryVisibility.Allows(line.Audience, seat)
            || line.Movement is { } move && !StoryVisibility.CanSeeFigure(room.Board, move.FigureId, seat)
            || line.RollId is { } id && !room.Board.Rolls.Any(r => r.Id == id && StoryVisibility.CanSeeRoll(room.Board, r, seat))))
            return new(Kind: null);
        return this;
    }
}

internal sealed partial class RoomService
{
    // 不挂在 RoomState 上，撤销、存档和重新加载都不带走播放进度。
    private readonly Dictionary<(string Room, string Seat), WatchingSlot> watching = [];

    private sealed class WatchingSlot
    {
        public string? Sender;
        public WatchingInfo Latest = new(Kind: null);
        public readonly Queue<long> Sent = new();
        public bool Scheduled;
    }

    public Task Watching(string connectionId, WatchingInfo? info) => Locked(() =>
    {
        if (!TryGetClient(connectionId, out var room, out var client) || room.SeatOf(client.PlayerId) is not { } seat
            || info?.Valid() == false)
            return false;
        // 私密进度不进缓存。已经空闲时不额外发一条清空，避免暴露开始时间。
        info = info?.ForSeat(room, seat == "p1" ? "p2" : "p1");
        if (info?.Kind is null)
            ClearWatching(room, seat, connectionId);
        else
        {
            if (!watching.TryGetValue((room.RoomId, seat), out var slot))
                watching[(room.RoomId, seat)] = slot = new();
            slot.Sender = connectionId;
            slot.Latest = info;
            ForwardWatching(room, seat, slot, info);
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
        slot.Latest = new(Kind: null);
        ForwardWatching(room, seat, slot);
    }

    private void SendCurrentWatching(RoomState room, string? seat, RoomPush push)
    {
        if (seat is not null && watching.TryGetValue((room.RoomId, seat == "p1" ? "p2" : "p1"), out var other)
            && other.Latest.ForSeat(room, seat) is { Kind: not null } message)
            push.Send(room.RoomId, seat, "WatchingChanged", message);
    }

    private void ForwardWatching(RoomState room, string seat, WatchingSlot slot, WatchingInfo? visible = null)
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
        var message = visible ?? slot.Latest.ForSeat(room, other);
        slot.Sent.Enqueue(now);
        foreach (var receiver in clients.Values)
            if (receiver.RoomId == room.RoomId && room.SeatOf(receiver.PlayerId) == other)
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

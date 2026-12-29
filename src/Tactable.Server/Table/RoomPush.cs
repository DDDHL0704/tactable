using Microsoft.AspNetCore.SignalR;

namespace Tactable.Server.Table;

internal sealed class RoomPush(HubCallerContext caller, IClientProxy proxy, ILogger logger)
{
    private const int Limit = 16;
    private int queued;
    private long viewOrder;
    public long ViewOrder => viewOrder;

    private (string Seat, long Seq, string Kind)? lastActivity;
    private long lastActivityTime;

    // 只限流同一步的重复动向，切换和清除必须立即送到。
    public bool AcceptActivity(string seat, long seq, string kind)
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (kind != "none" && lastActivity is { } last && last == (seat, seq, kind)
            && System.Diagnostics.Stopwatch.GetElapsedTime(lastActivityTime, now) < TimeSpan.FromSeconds(1))
            return false;
        lastActivity = (seat, seq, kind);
        lastActivityTime = now;
        return true;
    }

    // 进房响应和推送共用同一连接内的顺序。待选、聊天、换座不会推进操作序号。
    public TableView Stamp(TableView view) => view with { ViewOrder = ++viewOrder };
    public Task Pending { get; private set; } = Task.CompletedTask;

    // 由房间锁内调用。慢连接只占自己的队列，积压过多时让它重连取最新快照。
    public void Send(string roomId, string? seat, string method, object payload)
    {
        if (caller.ConnectionAborted.IsCancellationRequested)
            return;
        if (Volatile.Read(ref queued) >= Limit)
        {
            logger.LogWarning("房间 {RoomId} 座位 {Seat} 操作 {Operation} 推送积压，断开连接", roomId, seat, method);
            caller.Abort();
            return;
        }

        Interlocked.Increment(ref queued);
        Pending = SendAfter(Pending, roomId, seat, method, payload);
    }

    private async Task SendAfter(Task previous, string roomId, string? seat, string method, object payload)
    {
        try
        {
            await previous;
            if (!caller.ConnectionAborted.IsCancellationRequested)
                await proxy.SendAsync(method, payload, caller.ConnectionAborted);
        }
        catch (OperationCanceledException) when (caller.ConnectionAborted.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "房间 {RoomId} 座位 {Seat} 操作 {Operation} 推送失败", roomId, seat, method);
            caller.Abort();
        }
        finally
        {
            Interlocked.Decrement(ref queued);
        }
    }
}

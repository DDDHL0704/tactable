using Microsoft.AspNetCore.SignalR;

namespace Tactable.Server.Table;

internal sealed class RoomPush(HubCallerContext caller, IClientProxy proxy, ILogger logger)
{
    private const int Limit = 16;
    private int queued;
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

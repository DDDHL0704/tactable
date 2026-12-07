using Microsoft.AspNetCore.SignalR;
using Tactable.Server.Table;

namespace Tactable.Server.Hubs;

internal sealed class TableHub(RoomService rooms) : Hub
{
    public Task<TableView> JoinRoom(string roomId, string playerId, string nickname) =>
        rooms.Join(Context.ConnectionId, roomId, playerId, nickname);

    public Task<TableResult> TakeSeat(string seat) => seat is null
        ? Task.FromResult(new TableResult(false, "座位无效"))
        : rooms.ChangeSeat(Context.ConnectionId, seat);

    public Task<TableResult> LeaveSeat() => rooms.ChangeSeat(Context.ConnectionId, null);

    public override Task OnDisconnectedAsync(Exception? exception) => rooms.Disconnect(Context.ConnectionId);
}

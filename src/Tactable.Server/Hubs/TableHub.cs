using System.Text.Json;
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

    public Task<TableResult> Do(JsonElement op) => rooms.Do(Context.ConnectionId, op);

    public Task Ping(int x, int y) => rooms.Ping(Context.ConnectionId, x, y);

    public Task Chat(string text) => rooms.Chat(Context.ConnectionId, text);

    public override Task OnDisconnectedAsync(Exception? exception) => rooms.Disconnect(Context.ConnectionId);
}

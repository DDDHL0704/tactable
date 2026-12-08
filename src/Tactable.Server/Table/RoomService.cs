using System.Security.Cryptography;
using Microsoft.AspNetCore.SignalR;
using Tactable.Server.Campaigns;
using Tactable.Server.Hubs;
using Tactable.Server.Plans;
using Tactable.Server.Stories;

namespace Tactable.Server.Table;

internal sealed partial class RoomService(
    RoomStore store, CampaignStore campaigns, PlanStore plans, IHubContext<TableHub> hub, ILogger<RoomService> logger)
{
    private readonly Dictionary<string, RoomState> rooms = store.LoadActive().ToDictionary(room => room.RoomId);
    private readonly Dictionary<string, Client> clients = [];
    // 状态写入和推送一起串行，两个操作的桌面不会倒序到达。
    private readonly SemaphoreSlim gate = new(1);
    private IHubClients HubClients => hub.Clients;
    private PlanStore Plans => plans;

    public Task<RoomState> Create(CreateRoom request, Guid? player) => Locked(() =>
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 80)
            throw Error("房间名称须为 1 到 80 字");
        if (request.Mode is not ("skirmish" or "campaign"))
            throw Error("未知游戏模式");
        if (request.CampaignId is not null && request.Mode != "campaign")
            throw Error("关联战役存档须使用战役模式");
        if (request.MissionId is not null && request.CampaignId is null)
            throw Error("请选择故事书战役存档");

        RoomState? room;
        do
        {
            room = store.Insert(request, player, RandomNumberGenerator.GetHexString(6));
        } while (room is null);

        rooms.Add(room.RoomId, room);
        Log(room, null, "room.create");
        return Task.FromResult(room);
    });

    public Task<RoomSummary[]> List() => Locked(() => Task.FromResult(
        rooms.Values.Where(room => room.CampaignTaskStatus != RoomState.SettledTask)
            .OrderByDescending(room => room.UpdatedAt)
            .Select(room => new RoomSummary(room.RoomId, room.Code, room.Name, room.Mode, room.Package.Id,
                room.SeatViews(Connected(room.RoomId)), room.UpdatedAt, room.CampaignId, room.CampaignTaskStatus)).ToArray()));

    public Task<bool> Archive(string id, Guid? player) => Locked(() =>
    {
        if (!rooms.TryGetValue(id, out var room))
            return Task.FromResult(false);
        store.Archive(room with { UpdatedAt = DateTimeOffset.UtcNow }, player);
        rooms.Remove(id);
        undo.Remove(id);
        foreach (var (connectionId, _) in clients.Where(pair => pair.Value.RoomId == id).ToArray())
        {
            clients.Remove(connectionId);
        }

        Log(room, null, room.CampaignTaskStatus == RoomState.ActiveTask ? "campaign.abandon" : "room.archive");
        return Task.FromResult(true);
    });

    public Task<TableView> Join(string connectionId, string roomId, string playerId, string nickname) => Locked(async () =>
    {
        if (!rooms.TryGetValue(roomId, out var room))
            throw Error("房间不存在或已归档");
        if (!Guid.TryParse(playerId, out var player) || player == Guid.Empty)
            throw Error("玩家编号必须是 UUID");
        if (string.IsNullOrWhiteSpace(nickname) || nickname.Trim().Length > 40)
            throw Error("昵称须为 1 到 40 字");

        nickname = nickname.Trim();
        var seat = campaigns.StoryForRoom(room)?.SeatOf(player) ?? room.SeatOf(player);
        if (seat is not null && (room.Seats[seat].Nickname != nickname || room.Seats[seat].PlayerId != player))
        {
            var seats = new Dictionary<string, SeatState>(room.Seats)
            {
                [seat] = new(room.Seats[seat].Label, player, nickname)
            };
            room = Save(room with { Seats = seats });
        }

        clients.Remove(connectionId, out var previous);
        clients.Add(connectionId, new(roomId, player, nickname));
        if (previous is not null && previous.RoomId != roomId && rooms.TryGetValue(previous.RoomId, out var oldRoom))
        {
            await Broadcast(oldRoom);
        }

        Log(room, seat, "room.join");
        await Broadcast(room, connectionId);
        return room.View(player, Connected(roomId));
    });

    public Task<TableResult> ChangeSeat(string connectionId, string? requestedSeat) => Locked(async () =>
    {
        if (!TryGetClient(connectionId, out var room, out var client))
            return new TableResult(false, "请先加入房间");
        if (requestedSeat is not (null or "p1" or "p2"))
            return new TableResult(false, "座位无效");

        var current = room.SeatOf(client.PlayerId);
        if (current == requestedSeat)
            return new TableResult(true);
        if (requestedSeat is not null && room.Seats[requestedSeat].PlayerId is not null)
            return new TableResult(false, "座位已被占用");

        (string Seat, Guid Player)? binding = null;
        if (requestedSeat is not null && room.MissionId is not null)
        {
            var story = campaigns.StoryForRoom(room);
            if (story?.SeatOf(client.PlayerId) is { } bound)
            {
                if (bound != requestedSeat)
                    return new TableResult(false, "只能回到存档绑定的座位");
            }
            else
            {
                if (story is null || room.CampaignTaskStatus != RoomState.ActiveTask || story.Players.ContainsKey(requestedSeat))
                    return new TableResult(false, "座位已绑定");
                binding = (requestedSeat, client.PlayerId);
            }
        }

        var seats = new Dictionary<string, SeatState>(room.Seats);
        if (current is not null)
            seats[current] = new(seats[current].Label);
        if (requestedSeat is not null)
            seats[requestedSeat] = new(seats[requestedSeat].Label, client.PlayerId, client.Nickname);

        try
        {
            room = Save(room with { Seats = seats }, binding: binding);
        }
        catch (CampaignException exception)
        {
            return new TableResult(false, exception.Message);
        }

        Log(room, requestedSeat ?? current, requestedSeat is null ? "seat.leave" : "seat.take");
        await Broadcast(room);
        return new TableResult(true);
    });

    public Task Disconnect(string connectionId) => Locked(async () =>
    {
        if (clients.Remove(connectionId, out var client) && rooms.TryGetValue(client.RoomId, out var room))
        {
            Log(room, room.SeatOf(client.PlayerId), "room.disconnect");
            await Broadcast(room);
        }

        return true;
    });

    private RoomState Save(RoomState room, string? operation = null, long? undoneSeq = null,
        CampaignSettlement? settlement = null, (string Seat, Guid Player)? binding = null,
        IReadOnlyList<StoryLog>? storyActions = null)
    {
        room = room with { UpdatedAt = DateTimeOffset.UtcNow };
        store.Save(room, operation, undoneSeq, settlement, binding, storyActions);
        rooms[room.RoomId] = room;
        return room;
    }

    private bool TryGetClient(string id, out RoomState room, out Client client)
    {
        if (clients.TryGetValue(id, out client!) && rooms.TryGetValue(client.RoomId, out room!))
            return true;
        room = null!;
        return false;
    }

    private async Task Broadcast(RoomState room, string? exclude = null)
    {
        var connected = Connected(room.RoomId);
        await Task.WhenAll(clients.Where(pair => pair.Key != exclude && pair.Value.RoomId == room.RoomId)
            .Select(pair => hub.Clients.Client(pair.Key).SendAsync("View", room.View(pair.Value.PlayerId, connected))));
    }

    private HashSet<Guid> Connected(string roomId) =>
        clients.Values.Where(client => client.RoomId == roomId).Select(client => client.PlayerId).ToHashSet();

    private void Log(RoomState room, string? seat, string operation) =>
        logger.LogInformation("房间 {RoomId} 座位 {Seat} 操作 {Operation}", room.RoomId, seat, operation);

    private async Task<T> Locked<T>(Func<Task<T>> action)
    {
        await gate.WaitAsync();
        try
        {
            return await action();
        }
        finally
        {
            gate.Release();
        }
    }

    private static HubException Error(string message) => new(message);

    private sealed record Client(string RoomId, Guid PlayerId, string Nickname);
}

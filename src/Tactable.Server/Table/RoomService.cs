using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.AspNetCore.SignalR;
using Tactable.Server.Campaigns;
using Tactable.Server.Content;
using Tactable.Server.Hubs;
using Tactable.Server.Plans;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Table;

internal sealed partial class RoomService(
    RoomStore store, CampaignStore campaigns, PlanStore plans, RuleHooks ruleHooks,
    IHubContext<TableHub> hub, ILogger<RoomService> logger)
{
    private readonly Dictionary<string, RoomState> rooms = LoadRooms(store, logger);
    private readonly Dictionary<string, Client> clients = [];
    // 状态写入和推送入队一起串行，网络写入由各连接单独处理。
    private readonly SemaphoreSlim gate = new(1);
    private PlanStore Plans => plans;

    private static Dictionary<string, RoomState> LoadRooms(RoomStore store, ILogger<RoomService> logger)
    {
        var start = Stopwatch.GetTimestamp();
        var loaded = store.LoadActive().ToDictionary(room => room.RoomId);
        logger.LogInformation("启动加载 {Count} 间房，用时 {ElapsedMs:F0} 毫秒",
            loaded.Count, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        return loaded;
    }

    // 进房、取包和归档都在同一把锁内查找，首次并发回看只从库里读一次。
    private RoomState? FindRoom(string id)
    {
        if (rooms.TryGetValue(id, out var room))
            return room;
        room = store.LoadSettled(id);
        if (room is null)
            return null;
        rooms.Add(id, room);
        Log(room, null, "room.load");
        return room;
    }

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
        return room;
    });

    // 开房后也可以从战役页入席。绑定和房间内撤销共用同一把锁。
    public Task<Campaign> JoinCampaign(string id, Guid? player, bool sideDeckOnly) => Locked(() =>
    {
        var campaign = sideDeckOnly ? campaigns.JoinSideDeck(id, player) : campaigns.Join(id, player);
        if (campaign is { ActiveRoomId: { } roomId, Story: { } story }
            && rooms.TryGetValue(roomId, out var room) && room.CampaignId == id
            && story.SeatOf(player) is { } seat && room.Seats[seat].PlayerId != player)
        {
            room = room.WithOwners(story.Players) with { CampaignVersion = campaign.Version };
            rooms[roomId] = room;
            Log(room, seat, "campaign.join");
            Broadcast(room);
        }
        return campaign;
    });

    public Task<RoomSummary[]> List() => Locked(() =>
        rooms.Values.Where(room => room.CampaignTaskStatus != RoomState.SettledTask)
            .OrderByDescending(room => room.UpdatedAt)
            .Select(room => new RoomSummary(room.RoomId, room.Code, room.Name, room.Mode, room.Package.Id,
                room.SeatViews(Connected(room.RoomId)), room.UpdatedAt, room.CampaignId, room.CampaignTaskStatus,
                room.Board.SkirmishResult is not null || room.Board.Story?.ResultId is not null)).ToArray());

    public Task<PackageDef?> GetPackage(string roomId) => Locked(() => FindRoom(roomId)?.Package);

    public Task<CampaignActiveChoice[]> ActiveCampaignChoices(Guid? player) => Locked(() =>
    {
        if (player is not { } id)
            return [];

        var result = new List<CampaignActiveChoice>();
        foreach (var room in rooms.Values)
        {
            if (room.CampaignTaskStatus == RoomState.ActiveTask && room.MissionId is not null &&
                room.CampaignId is { } campaign && room.PendingBatch?.Choice is { } choice &&
                campaigns.IsActiveStorySeat(room, choice.Seat, id))
                result.Add(new(campaign, room.RoomId));
        }
        return result.ToArray();
    });

    public Task<bool> Archive(string id, Guid? player) => Locked(() =>
    {
        if (FindRoom(id) is not { } room)
            return false;
        store.Archive(room with { UpdatedAt = DateTimeOffset.UtcNow }, player);
        rooms.Remove(id);
        foreach (var seat in room.Seats.Keys)
            watching.Remove((id, seat));
        // 连接仍可能加入别的房间，保留它的推送队列到下次进房或断开。
        var notice = new { room.RoomId };
        foreach (var client in clients.Values)
        {
            if (client.RoomId == room.RoomId)
                client.Push.Send(room.RoomId, room.SeatOf(client.PlayerId), "RoomArchived", notice);
        }

        Log(room, null, room.CampaignTaskStatus == RoomState.ActiveTask ? "campaign.abandon" : "room.archive");
        return true;
    });

    public async Task<TableView> Join(HubCallerContext caller, string roomId, string playerId, string nickname)
    {
        var (view, pending) = await Locked(() => JoinRoom(caller, roomId, playerId, nickname));
        // 同一条连接再次进房时，旧房间已经入队的推送先于进房响应。
        await pending;
        return view;
    }

    private (TableView View, Task Pending) JoinRoom(HubCallerContext caller, string roomId, string playerId, string nickname)
    {
        if (FindRoom(roomId) is not { } room)
            throw Error("房间不存在或已归档");
        if (!Guid.TryParse(playerId, out var player) || player == Guid.Empty)
            throw Error("玩家编号必须是 UUID");
        if (string.IsNullOrWhiteSpace(nickname) || nickname.Trim().Length > 40)
            throw Error("昵称须为 1 到 40 字");

        nickname = nickname.Trim();
        var seat = campaigns.StoryForRoom(room)?.SeatOf(player) ?? room.SeatOf(player);
        if (seat is not null && (room.Seats[seat].Nickname != nickname || room.Seats[seat].PlayerId != player
            || room.Seats[seat].Spectating))
        {
            var seats = new Dictionary<string, SeatState>(room.Seats)
            {
                [seat] = new(room.Seats[seat].Label, player, nickname)
            };
            if (room.Seats[seat].PlayerId != player)
                room = room.FinishUndoRequest();
            room = Save(room with { Seats = seats });
        }

        var connectionId = caller.ConnectionId;
        clients.TryGetValue(connectionId, out var previous);
        var push = previous?.Push ?? new RoomPush(caller, hub.Clients.Client(connectionId), logger);
        if (previous is not null && rooms.TryGetValue(previous.RoomId, out var prior))
            ClearWatching(prior, prior.SeatOf(previous.PlayerId), connectionId);
        ClearWatching(room, seat);
        clients[connectionId] = new(roomId, player, nickname, push);
        if (previous is not null && previous.RoomId != roomId && rooms.TryGetValue(previous.RoomId, out var oldRoom))
        {
            Broadcast(oldRoom);
        }

        Log(room, seat, "room.join");
        room = Broadcast(room, connectionId);
        SendCurrentWatching(room, seat, push);
        return (push.Stamp(View(room, player, Connected(roomId))), push.Pending);
    }

    public Task<TableResult> ChangeSeat(string connectionId, string? requestedSeat) => Locked(() =>
    {
        if (!TryGetClient(connectionId, out var room, out var client))
            return new TableResult(false, "请先加入房间");
        if (requestedSeat is not (null or "p1" or "p2"))
            return new TableResult(false, "座位无效");

        var current = room.SeatOf(client.PlayerId);
        if (current == requestedSeat)
            return new TableResult(true);
        if (requestedSeat is not null && room.Seats[requestedSeat].PlayerId is { } owner && owner != client.PlayerId)
            return new TableResult(false, "座位已被占用");

        // 双方已确认说明阵容公开后撤销了部署。此时换人也只能重新部署。
        if (current is not null && room.Board.SkirmishReadySeats is { Length: < 2 })
            room = SkirmishOpening.LeaveRoster(room, current);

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
                if (story is null || room.CampaignTaskStatus != RoomState.ActiveTask || story.Players!.ContainsKey(requestedSeat))
                    return new TableResult(false, "座位已绑定");
                binding = (requestedSeat, client.PlayerId);
            }
        }

        var seats = new Dictionary<string, SeatState>(room.Seats);
        var reserved = room.MissionId is not null && room.CampaignTaskStatus == RoomState.ActiveTask && binding is null;
        if (current is not null)
            seats[current] = reserved ? seats[current] with { Spectating = true } : new(seats[current].Label);
        if (requestedSeat is not null)
            seats[requestedSeat] = new(seats[requestedSeat].Label, client.PlayerId, client.Nickname);

        try
        {
            // 临时旁观和返回原席都没有换席主，不影响已发出的请求。
            if (!reserved)
                room = room.FinishUndoRequest();
            room = Save(room with { Seats = seats }, binding: binding);
        }
        catch (CampaignException exception)
        {
            return new TableResult(false, exception.Message);
        }

        ClearWatching(room, current);
        Log(room, requestedSeat ?? current, requestedSeat is null ? "seat.leave" : "seat.take");
        Broadcast(room);
        if (requestedSeat is not null)
            foreach (var receiver in clients.Values.Where(c => c.RoomId == room.RoomId && c.PlayerId == client.PlayerId))
                SendCurrentWatching(room, requestedSeat, receiver.Push);
        return new TableResult(true);
    });

    public Task Disconnect(string connectionId) => Locked(() =>
    {
        if (clients.Remove(connectionId, out var client) && rooms.TryGetValue(client.RoomId, out var room))
        {
            ClearWatching(room, room.SeatOf(client.PlayerId), connectionId);
            Log(room, room.SeatOf(client.PlayerId), "room.disconnect");
            Broadcast(room);
        }

        return true;
    });

    private RoomState Save(RoomState room, string? operation = null, IReadOnlyList<OwnedCard>? restoredAgendas = null,
        CampaignSettlement? settlement = null, (string Seat, Guid Player)? binding = null,
        IReadOnlyList<StoryLog>? storyActions = null, AgendaChange? agenda = null, bool updateTime = true,
        bool refreshRewards = false)
    {
        if (updateTime)
            room = room with { UpdatedAt = DateTimeOffset.UtcNow };
        var previousBoard = rooms.GetValueOrDefault(room.RoomId)?.Board;
        room = store.Save(room, operation, restoredAgendas, settlement, binding, storyActions, agenda, previousBoard, refreshRewards);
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

    private RoomState Broadcast(RoomState room, string? exclude = null)
    {
        // 战役页也能修正账目。桌面发当前版本，奖励预填保留生成时的版本。
        if (room.CampaignId is not null)
            room = room with { CampaignVersion = campaigns.CurrentVersion(room) };
        var connected = Connected(room.RoomId);
        foreach (var (id, client) in clients)
        {
            if (id != exclude && client.RoomId == room.RoomId)
                client.Push.Send(room.RoomId, room.SeatOf(client.PlayerId), "View",
                    client.Push.Stamp(View(room, client.PlayerId, connected)));
        }
        return room;
    }

    private HashSet<Guid> Connected(string roomId) =>
        clients.Values.Where(client => client.RoomId == roomId).Select(client => client.PlayerId).ToHashSet();

    private void Log(RoomState room, string? seat, string operation) =>
        logger.LogInformation("房间 {RoomId} 座位 {Seat} 操作 {Operation}", room.RoomId, seat, operation);

    private async Task<T> Locked<T>(Func<T> action)
    {
        await gate.WaitAsync();
        try
        {
            return action();
        }
        finally
        {
            gate.Release();
        }
    }

    private static HubException Error(string message) => new(message);

    private sealed record Client(string RoomId, Guid PlayerId, string Nickname, RoomPush Push);
}

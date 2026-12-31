using System.Text.Json;
using Tactable.Geometry;
using Microsoft.AspNetCore.SignalR;
using Tactable.Server.Table;

namespace Tactable.Server.Hubs;

internal sealed class TableHub(RoomService rooms) : Hub
{
    public Task<TableView> JoinRoom(string roomId, string playerId, string nickname) =>
        rooms.Join(Context, roomId, playerId, nickname);

    public Task<TableResult> TakeSeat(string seat) => seat is null
        ? Task.FromResult(new TableResult(false, "座位无效"))
        : rooms.ChangeSeat(Context.ConnectionId, seat);

    public Task<TableResult> LeaveSeat() => rooms.ChangeSeat(Context.ConnectionId, null);

    public Task<TableResult> Do(JsonElement op) => rooms.Do(Context.ConnectionId, op);

    public Task<ReachView> QueryReach(string figureId, int mp) => rooms.QueryReach(Context.ConnectionId, figureId, mp);

    public Task<RouteView> QueryRoute(RouteRequest request) =>
        rooms.QueryRoute(Context.ConnectionId, request);

    public Task<MeasureResult> QueryMeasure(JsonElement from, JsonElement to) =>
        rooms.QueryMeasure(Context.ConnectionId, from, to);

    public Task<InteractionPreview> QueryInteractionPreview(JsonElement request) =>
        rooms.QueryInteractionPreview(Context.ConnectionId, request);

    public Task<TargetReasonView> QueryTargetReason(TargetReasonRequest request) =>
        rooms.QueryTargetReason(Context.ConnectionId, request);

    public Task<LandingView> QueryLanding(LandingRequest request) =>
        rooms.QueryLanding(Context.ConnectionId, request);

    public Task<SurgePreview> QuerySurgePreview(JsonElement request) =>
        rooms.QuerySurgePreview(Context.ConnectionId, request);

    public Task<AttackPreview> QueryAttackPreview(JsonElement request) =>
        rooms.QueryAttackPreview(Context.ConnectionId, request);

    public Task<CommandPlaysView> QueryCommandPlays(JsonElement plays) =>
        rooms.QueryCommandPlays(Context.ConnectionId, plays);

    public Task Activity(string kind) => rooms.Activity(Context.ConnectionId, kind);

    public Task Watching(WatchingInfo? info) => rooms.Watching(Context.ConnectionId, info);

    public Task Ping(int x, int y) => rooms.Ping(Context.ConnectionId, x, y);

    public Task Chat(string text) => rooms.Chat(Context.ConnectionId, text);

    public override Task OnDisconnectedAsync(Exception? exception) => rooms.Disconnect(Context.ConnectionId);
}

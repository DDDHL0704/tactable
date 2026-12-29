using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Tactable.Server.Campaigns;
using Tactable.Server.Content;

namespace Tactable.Server.Table;

internal static class RoomEndpoints
{
    // 房间用建房时的包。重启后重新验证，兼容停服迁移和公开字段的变化。
    private static readonly string PackageEpoch = Guid.NewGuid().ToString("N");

    public static void MapRoomEndpoints(this WebApplication app)
    {
        app.MapGet("/api/rooms", (RoomService rooms) => rooms.List());
        app.MapGet("/api/rooms/{roomId}/package",
            async (string roomId, HttpContext context, RoomService rooms, IOptions<JsonOptions> json) =>
        {
            if (await rooms.GetPackage(roomId) is not { } package)
                return Results.NotFound();

            var tag = new EntityTagHeaderValue($"\"{PackageEpoch}-{roomId}\"", isWeak: true);
            context.Response.Headers.CacheControl = "no-cache";
            context.Response.Headers.Vary = HeaderNames.AcceptEncoding;
            // 浏览器已有这份快照时，省掉整包投影、序列化和计算摘要。
            if (context.Request.GetTypedHeaders().IfNoneMatch?.Any(value =>
                value == EntityTagHeaderValue.Any || value.Compare(tag, useStrongComparison: false)) == true)
            {
                context.Response.GetTypedHeaders().ETag = tag;
                return Results.StatusCode(StatusCodes.Status304NotModified);
            }

            // 一次写出，让 Brotli 跨段压缩大包中重复的定义。
            var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
                PackageEndpoints.PublicPackage(package), json.Value.SerializerOptions);
            return Results.Bytes(bytes, "application/json; charset=utf-8", entityTag: tag);
        });
        app.MapPost("/api/rooms", async (CreateRoom request, HttpRequest http, RoomService rooms) =>
        {
            try
            {
                var room = await rooms.Create(request, CampaignEndpoints.Player(http));
                return Results.Ok(new { room.RoomId, room.Code });
            }
            catch (CampaignException exception)
            {
                return CampaignEndpoints.Error(exception);
            }
            catch (HubException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
        });
        app.MapPost("/api/rooms/{roomId}/archive", async (string roomId, HttpRequest http, RoomService rooms) =>
        {
            try
            {
                return await rooms.Archive(roomId, CampaignEndpoints.Player(http)) ? Results.NoContent() : Results.NotFound();
            }
            catch (CampaignException exception)
            {
                return CampaignEndpoints.Error(exception);
            }
        });
    }
}

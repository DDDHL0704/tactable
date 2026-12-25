using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using Tactable.Server.Campaigns;
using Tactable.Server.Content;

namespace Tactable.Server.Table;

internal static class RoomEndpoints
{
    public static void MapRoomEndpoints(this WebApplication app)
    {
        app.MapGet("/api/rooms", (RoomService rooms) => rooms.List());
        app.MapGet("/api/rooms/{roomId}/package",
            async (string roomId, HttpContext context, RoomService rooms, IOptions<JsonOptions> json) =>
            await rooms.GetPackage(roomId) is { } package
                ? PackageEndpoints.CacheableJson(context, PackageEndpoints.PublicPackage(package), json.Value.SerializerOptions)
                : Results.NotFound());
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

using Microsoft.AspNetCore.SignalR;
using Tactable.Server.Campaigns;

namespace Tactable.Server.Table;

internal static class RoomEndpoints
{
    public static void MapRoomEndpoints(this WebApplication app)
    {
        app.MapGet("/api/rooms", (RoomService rooms) => rooms.List());
        app.MapPost("/api/rooms", async (CreateRoom request, RoomService rooms) =>
        {
            try
            {
                var room = await rooms.Create(request);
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
        app.MapPost("/api/rooms/{roomId}/archive", async (string roomId, RoomService rooms) =>
            await rooms.Archive(roomId) ? Results.NoContent() : Results.NotFound());
    }
}

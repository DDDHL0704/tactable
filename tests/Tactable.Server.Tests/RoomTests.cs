using System.Net.Http.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR.Client;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class RoomTests
{
    [Fact]
    public async Task SeatsBroadcastAndSurviveRestart()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        using var response = await http.PostAsJsonAsync("/api/rooms",
            new { name = "货运站", mode = "skirmish", packageId = "demo", scenarioId = "supplies" });
        response.EnsureSuccessStatusCode();
        var room = (await response.Content.ReadFromJsonAsync<CreatedRoom>())!;
        var playerId = Guid.NewGuid().ToString();

        await using (var first = TableClient.ConnectTo(app))
        await using (var second = TableClient.ConnectTo(app))
        {
            var views = Channel.CreateUnbounded<TableView>();
            second.On<TableView>("View", view => views.Writer.TryWrite(view));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await first.StartAsync(timeout.Token);
            await second.StartAsync(timeout.Token);
            var joined = await first.InvokeAsync<TableView>("JoinRoom", room.RoomId, playerId, "小红", timeout.Token);
            Assert.Null(joined.You);
            Assert.Equal(2, joined.Tokens.Count);
            await second.InvokeAsync<TableView>("JoinRoom", room.RoomId, Guid.NewGuid().ToString(), "小蓝", timeout.Token);
            Assert.True((await first.InvokeAsync<TableResult>("TakeSeat", "p1", timeout.Token)).Ok);
            var occupied = await views.Reader.ReadAsync(timeout.Token);
            Assert.True(occupied.Seats["p1"].Connected);
            Assert.Null(occupied.You);
            Assert.False((await second.InvokeAsync<TableResult>("TakeSeat", "p1", timeout.Token)).Ok);

            await first.StopAsync(timeout.Token);
            var disconnected = await views.Reader.ReadAsync(timeout.Token);
            Assert.False(disconnected.Seats["p1"].Connected);
            Assert.StartsWith("seat-", disconnected.Seats["p1"].PlayerId);
        }

        await using var restarted = new TactableApp(app.DataPath);
        using var after = restarted.CreateClient();
        await using var reconnected = TableClient.ConnectTo(restarted);
        await reconnected.StartAsync();
        var view = await reconnected.InvokeAsync<TableView>("JoinRoom", room.RoomId, playerId, "小红");
        Assert.Equal("p1", view.You);
        Assert.Equal(room.Code, view.Code);
        Assert.True(view.Seats["p1"].Connected);
        Assert.True((await reconnected.InvokeAsync<TableResult>("LeaveSeat")).Ok);

        using var archive = await after.PostAsync($"/api/rooms/{room.RoomId}/archive", null);
        archive.EnsureSuccessStatusCode();
        Assert.Empty((await after.GetFromJsonAsync<CreatedRoom[]>("/api/rooms"))!);
    }

    private sealed record CreatedRoom(string RoomId, string Code);
}

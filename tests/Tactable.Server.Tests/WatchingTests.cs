using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR.Client;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class WatchingTests
{
    // 标点和进度走同一个推送队列，用标点确认前面的消息都已到达。
    private static ChannelReader<JsonElement> Listen(HubConnection connection)
    {
        var messages = Channel.CreateUnbounded<JsonElement>();
        connection.On<JsonElement>("WatchingChanged", message => messages.Writer.TryWrite(message));
        connection.On<JsonElement>("Pinged", _ => messages.Writer.TryWrite(default));
        return messages.Reader;
    }

    private static async Task<TableView> Connect(HubConnection connection, string room, string id, CancellationToken token)
    {
        await connection.StartAsync(token);
        return await connection.InvokeAsync<TableView>("JoinRoom", room, id, "蓝方", token);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyOpponentReceivesProgressAndPrivateBatchesLoseAllNumbers(bool freeSetup)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await TableSession.Create(http, token, freeSetup: freeSetup);
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await using var blue = TableClient.ConnectTo(app);
        var messages = Listen(blue);
        var id = Guid.NewGuid().ToString();
        await Connect(blue, room, id, token);
        Assert.True((await blue.InvokeAsync<TableResult>("TakeSeat", "p2", token)).Ok);
        await using var spectator = TableClient.ConnectTo(app);
        var watching = Listen(spectator);
        await Connect(spectator, room, Guid.NewGuid().ToString(), token);

        var before = await red.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var batchId = before.Log.Last().BatchId;
        Assert.NotNull(batchId);
        await spectator.InvokeAsync("Watching", new { kind = "move" }, token);
        await red.Invoke<object?>("Watching", [new { kind = "attack", batchId, index = 2, total = 3 }], token);
        var message = await messages.ReadAsync(token);
        Assert.Equal("attack", message.GetProperty("kind").GetString());
        if (freeSetup)
        {
            Assert.Equal(batchId, message.GetProperty("batchId").GetString());
            Assert.Equal(2, message.GetProperty("index").GetInt32());
            Assert.Equal(3, message.GetProperty("total").GetInt32());
        }
        else
            Assert.Single(message.EnumerateObject());

        await using var again = TableClient.ConnectTo(app);
        var replay = Listen(again);
        var after = await Connect(again, room, id, token);
        Assert.Equal(message.GetRawText(), (await replay.ReadAsync(token)).GetRawText());
        Assert.Equal(freeSetup, after.Log.Any(line => line.BatchId == batchId));
        await red.Invoke<object?>("Watching", [null!], token);
        Assert.Equal(JsonValueKind.Null, (await messages.ReadAsync(token)).GetProperty("kind").ValueKind);
        await red.Invoke<object?>("Ping", [0, 0], token);
        Assert.Equal(JsonValueKind.Undefined, (await watching.ReadAsync(token)).ValueKind);

        await using var reopened = new TableSession(app, red.PlayerId);
        var current = await reopened.Connect(room, "红方", token);
        Assert.Equal(before.Seq, current.Seq);
        Assert.Equal(before.Log.Select(line => line.Text), current.Log.Select(line => line.Text));
        Assert.Equal(before.UndoTarget?.Id, current.UndoTarget?.Id);
    }

    [Fact]
    public async Task RefreshClearsProgressAndLateDisconnectDoesNotEraseNewPlayback()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await TableSession.Create(http, token);
        await using var blue = TableClient.ConnectTo(app);
        var messages = Listen(blue);
        await Connect(blue, room, Guid.NewGuid().ToString(), token);
        var id = Guid.NewGuid().ToString();
        await using (var fresh = new TableSession(app, id))
        {
            await using (var old = new TableSession(app, id))
            {
                await old.Join(room, "红方", "p1", token);
                await old.Invoke<object?>("Watching", [new { kind = "story" }], token);
                Assert.True((await blue.InvokeAsync<TableResult>("TakeSeat", "p2", token)).Ok);
                Assert.Equal("story", (await messages.ReadAsync(token)).GetProperty("kind").GetString());
                await fresh.Connect(room, "红方", token);
                Assert.Equal(JsonValueKind.Null, (await messages.ReadAsync(token)).GetProperty("kind").ValueKind);
                await fresh.Invoke<object?>("Watching", [new { kind = "move" }], token);
                Assert.Equal("move", (await messages.ReadAsync(token)).GetProperty("kind").GetString());
            }
            await fresh.Invoke<object?>("Ping", [0, 0], token);
            Assert.Equal(JsonValueKind.Undefined, (await messages.ReadAsync(token)).ValueKind);
        }
        Assert.Equal(JsonValueKind.Null, (await messages.ReadAsync(token)).GetProperty("kind").ValueKind);
    }

    [Fact]
    public async Task BurstKeepsOnlyTheLastOverflowUpdateForTheSeat()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await TableSession.Create(http, token);
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await using var tab = new TableSession(app, red.PlayerId);
        await tab.Connect(room, "红方", token);
        await using var blue = TableClient.ConnectTo(app);
        var messages = Listen(blue);
        await Connect(blue, room, Guid.NewGuid().ToString(), token);
        Assert.True((await blue.InvokeAsync<TableResult>("TakeSeat", "p2", token)).Ok);
        await red.Invoke<object?>("Watching", [new { kind = "other" }], token);
        await red.Invoke<object?>("Watching", [new { kind = "move", batchId = new string('x', 65) }], token);
        await red.Invoke<object?>("Watching", [new { kind = "check", index = 3, total = 2 }], token);
        for (var i = 1; i <= 8; i++)
            await (i % 2 == 0 ? red : tab).Invoke<object?>("Watching", [new { kind = "check", index = i }], token);
        await red.Invoke<object?>("Ping", [0, 0], token);
        for (var i = 1; i <= 5; i++)
            Assert.Equal(i, (await messages.ReadAsync(token)).GetProperty("index").GetInt32());
        Assert.Equal(JsonValueKind.Undefined, (await messages.ReadAsync(token)).ValueKind);
        Assert.Equal(8, (await messages.ReadAsync(token)).GetProperty("index").GetInt32());
    }
}

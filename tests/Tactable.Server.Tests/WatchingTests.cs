using System.Text.Json;
using System.Text.Json.Nodes;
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
    public async Task OnlyOpponentReceivesProgressAndPrivateBatchesClearIt(bool freeSetup)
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
        await spectator.InvokeAsync("Watching", new { kind = "round" }, token);
        await red.Invoke<object?>("Watching", [new { kind = "round" }], token);
        Assert.Equal("round", (await messages.ReadAsync(token)).GetProperty("kind").GetString());
        await red.Invoke<object?>("Watching", [new { kind = "attack", batchId, index = 2, total = 3 }], token);
        var message = await messages.ReadAsync(token);
        Assert.Equal(freeSetup ? "attack" : null, message.GetProperty("kind").GetString());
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
        if (freeSetup)
            Assert.Equal(message.GetRawText(), (await replay.ReadAsync(token)).GetRawText());
        Assert.Equal(freeSetup, after.Log.Any(line => line.BatchId == batchId));
        await red.Invoke<object?>("Watching", [null!], token);
        if (freeSetup)
        {
            Assert.Equal(JsonValueKind.Null, (await messages.ReadAsync(token)).GetProperty("kind").ValueKind);
            Assert.Equal(JsonValueKind.Null, (await replay.ReadAsync(token)).GetProperty("kind").ValueKind);
        }
        await red.Invoke<object?>("Ping", [0, 0], token);
        Assert.Equal(JsonValueKind.Undefined, (await replay.ReadAsync(token)).ValueKind);
        Assert.Equal(JsonValueKind.Undefined, (await watching.ReadAsync(token)).ValueKind);

        await using var reopened = new TableSession(app, red.PlayerId);
        var current = await reopened.Connect(room, "红方", token);
        Assert.Equal(before.Seq, current.Seq);
        Assert.Equal(before.Log.Select(line => line.Text), current.Log.Select(line => line.Text));
        Assert.Equal(before.UndoTarget?.Id, current.UndoTarget?.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StoryRequiresAPublicEventEvenWithAPublicSummary(bool mixed)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var events = new JsonArray(JsonNode.Parse("""
            {"id":"news","name":"播报","when":{"type":"round","timing":"end"},"story":{"text":"开始巡查"}}
            """));
        if (mixed)
            events.Add(JsonNode.Parse("""
                {"id":"orders","name":"内部指示","audience":"p1","when":{"type":"round","timing":"end"},"story":{"text":"守住入口"}}
                """));
        package["scenarios"]![0]!["script"]!["events"] = events;
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        var heroId = Guid.NewGuid().ToString();
        var room = await StoryEngineTests.Start(http, heroId, token);
        await using var hero = TableClient.ConnectTo(app);
        var messages = Listen(hero);
        await Connect(hero, room, heroId, token);
        await using var officer = new TableSession(app);
        await officer.Join(room, "守卫", "p1", token);
        await officer.Apply(new { type = "round.end" }, token);
        var view = await officer.Apply(new { type = "round.statusDone" }, token);
        var batchId = view.Log.Last(line => line.Seq == view.Seq).BatchId;
        Assert.NotNull(batchId);
        Assert.Equal(mixed ? 2 : 1, view.Story!.Events.Length);

        await officer.Invoke<object?>("Watching", [new { kind = "briefing" }], token);
        Assert.Equal("briefing", (await messages.ReadAsync(token)).GetProperty("kind").GetString());
        await officer.Invoke<object?>("Watching", [new { kind = "story" }], token);
        Assert.Equal(JsonValueKind.Null, (await messages.ReadAsync(token)).GetProperty("kind").ValueKind);
        await officer.Invoke<object?>("Watching", [new { kind = "story", batchId, index = 1, total = 1 }], token);
        if (!mixed)
            Assert.Equal("story", (await messages.ReadAsync(token)).GetProperty("kind").GetString());

        await using var again = TableClient.ConnectTo(app);
        var replay = Listen(again);
        var restored = await Connect(again, room, heroId, token);
        Assert.Contains(restored.Log, line => line.BatchId == batchId);
        Assert.Equal("news", Assert.Single(restored.Story!.Events).Id);
        if (!mixed)
            Assert.Equal(batchId, (await replay.ReadAsync(token)).GetProperty("batchId").GetString());
        await officer.Invoke<object?>("Ping", [0, 0], token);
        Assert.Equal(JsonValueKind.Undefined, (await messages.ReadAsync(token)).ValueKind);
        Assert.Equal(JsonValueKind.Undefined, (await replay.ReadAsync(token)).ValueKind);
    }

    [Fact]
    public async Task PrivateCheckWaitingForRerollDoesNotAnnouncePlaybackOrReplayIt()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var group = package["scenarios"]![0]!["script"]!["setup"]!["groups"]![0]!;
        group["reserve"] = false;
        group["regionId"] = "depot";
        var unit = package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p1-unit-1")!;
        unit["figures"] = 1;
        unit["attributes"] = JsonNode.Parse("""{"insight":["strike","strike"]}""");
        package["effects"] = JsonNode.Parse("""
            [{"id":"inspect","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"activated","timing":["effect.activate"],"cost":{"type":"action","amount":1},
              "operations":[{"type":"test","target":{"kind":"self"},"attribute":"insight","difficulty":1}]},
             {"id":"retry","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"triggered","timing":["test.roll"],
              "operations":[{"type":"rerollDie","pool":"test","count":1,"choose":"optional"}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var heroes = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, heroes.PlayerId, token);
        var initial = await heroes.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        await heroes.Apply(new { type = "activation.start", groupId = initial.Groups.First(g => g.Owner == "p2").Id }, token);
        await heroes.Apply(new { type = "activation.end" }, token);
        var active = await officer.Apply(new { type = "activation.start", groupId = initial.Groups.Single(g => g.Owner == "p1").Id }, token);
        var effect = Assert.Single(active.Action.Available, option => option.Type == "effect.activate");
        var pending = await officer.Apply(new { type = "effect.activate", effectId = effect.Id }, token);
        var roll = Assert.Single(pending.Rolls);
        Assert.Equal(roll.Id, pending.Action.Choice?.RollId);
        Assert.False(roll.Applied);
        Assert.DoesNotContain(pending.Log, line => line.RollId == roll.Id);

        await using var hero = TableClient.ConnectTo(app);
        var messages = Listen(hero);
        var other = await Connect(hero, room, heroes.PlayerId, token);
        Assert.Empty(other.Rolls);
        await officer.Invoke<object?>("Watching", [new { kind = "round" }], token);
        Assert.Equal("round", (await messages.ReadAsync(token)).GetProperty("kind").GetString());
        await officer.Invoke<object?>("Watching", [new { kind = "move" }], token);
        Assert.Equal(JsonValueKind.Null, (await messages.ReadAsync(token)).GetProperty("kind").ValueKind);
        await officer.Invoke<object?>("Watching", [new { kind = "attack", index = 1 }], token);
        await officer.Invoke<object?>("Watching", [new { kind = "check" }], token);

        await using var again = TableClient.ConnectTo(app);
        var replay = Listen(again);
        await Connect(again, room, heroes.PlayerId, token);
        await officer.Invoke<object?>("Ping", [0, 0], token);
        Assert.Equal(JsonValueKind.Undefined, (await messages.ReadAsync(token)).ValueKind);
        Assert.Equal(JsonValueKind.Undefined, (await replay.ReadAsync(token)).ValueKind);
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
                await old.Invoke<object?>("Watching", [new { kind = "round" }], token);
                Assert.True((await blue.InvokeAsync<TableResult>("TakeSeat", "p2", token)).Ok);
                Assert.Equal("round", (await messages.ReadAsync(token)).GetProperty("kind").GetString());
                await fresh.Connect(room, "红方", token);
                Assert.Equal(JsonValueKind.Null, (await messages.ReadAsync(token)).GetProperty("kind").ValueKind);
                await fresh.Invoke<object?>("Watching", [new { kind = "round" }], token);
                Assert.Equal("round", (await messages.ReadAsync(token)).GetProperty("kind").GetString());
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
        await red.Invoke<object?>("Watching", [new { kind = "round", index = 3, total = 2 }], token);
        for (var i = 1; i <= 8; i++)
            await (i % 2 == 0 ? red : tab).Invoke<object?>("Watching", [new { kind = "round", index = i }], token);
        await red.Invoke<object?>("Ping", [0, 0], token);
        for (var i = 1; i <= 5; i++)
            Assert.Equal(i, (await messages.ReadAsync(token)).GetProperty("index").GetInt32());
        Assert.Equal(JsonValueKind.Undefined, (await messages.ReadAsync(token)).ValueKind);
        Assert.Equal(8, (await messages.ReadAsync(token)).GetProperty("index").GetInt32());
    }
}

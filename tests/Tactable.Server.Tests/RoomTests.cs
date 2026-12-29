using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Server.Content;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class RoomTests
{
    [Fact]
    public async Task RestartSharesOnlyIdenticalPackageSnapshots()
    {
        await using var storage = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        string first, second, updated;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            first = await TableSession.Create(http, token);
            second = await TableSession.Create(http, token);
            var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
            using var response = await http.PutAsJsonAsync("/api/packages/demo", demo with { NameZh = "新路线" }, token);
            response.EnsureSuccessStatusCode();
            updated = await TableSession.Create(http, token);
        }

        var rooms = storage.Services.GetRequiredService<RoomService>();
        Assert.Equal(3, (await rooms.List()).Length);
        var original = Assert.IsType<PackageDef>(await rooms.GetPackage(first));
        Assert.Same(original, await rooms.GetPackage(second));
        Assert.NotEqual("新路线", original.NameZh);
        Assert.Equal("新路线", (await rooms.GetPackage(updated))!.NameZh);
    }

    [Fact]
    public async Task ArchiveNotifiesEveryConnectionInTheRoomAfterItsPendingViews()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        var roomId = await TableSession.Create(http, token);
        var otherId = await TableSession.Create(http, token);

        var players = Channel.CreateUnbounded<string>();
        var spectators = Channel.CreateUnbounded<string>();
        await using var player = TableClient.ConnectTo(app);
        await using var spectator = TableClient.ConnectTo(app);
        player.On<CreatedRoom>("RoomArchived", room => players.Writer.TryWrite(room.RoomId));
        spectator.On<CreatedRoom>("RoomArchived", room => spectators.Writer.TryWrite(room.RoomId));
        spectator.On<TableView>("View", view => spectators.Writer.TryWrite(view.Seats["p1"].Connected ? "已入席" : "空席"));
        await player.StartAsync(token);
        await spectator.StartAsync(token);
        await player.InvokeAsync<TableView>("JoinRoom", roomId, Guid.NewGuid().ToString(), "玩家", token);
        await spectator.InvokeAsync<TableView>("JoinRoom", roomId, Guid.NewGuid().ToString(), "旁观者", token);
        Assert.True((await player.InvokeAsync<TableResult>("TakeSeat", "p1", token)).Ok);

        using var unrelated = await http.PostAsync($"/api/rooms/{otherId}/archive", null, token);
        unrelated.EnsureSuccessStatusCode();
        using var archive = await http.PostAsync($"/api/rooms/{roomId}/archive", null, token);
        archive.EnsureSuccessStatusCode();
        Assert.Equal(roomId, await players.Reader.ReadAsync(token));
        Assert.Equal("已入席", await spectators.Reader.ReadAsync(token));
        Assert.Equal(roomId, await spectators.Reader.ReadAsync(token));
        Assert.False((await player.InvokeAsync<TableResult>("TakeSeat", "p2", token)).Ok);
    }

    [Theory]
    [InlineData("gzip")]
    [InlineData("br")]
    public async Task RoomPackageSupportsCompressionAndRevalidation(string encoding)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var path = $"/api/rooms/{await TableSession.Create(http, CancellationToken.None)}/package";
        var identity = await http.GetByteArrayAsync(path);

        async Task<HttpResponseMessage> Get(string url, EntityTagHeaderValue? known = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.AcceptEncoding.ParseAdd(encoding);
            if (known is not null) request.Headers.IfNoneMatch.Add(known);
            return await http.SendAsync(request);
        }

        using var downloaded = await Get(path);
        downloaded.EnsureSuccessStatusCode();
        Assert.Equal(encoding, Assert.Single(downloaded.Content.Headers.ContentEncoding));
        Assert.True(downloaded.Headers.CacheControl?.NoCache);
        var packed = await downloaded.Content.ReadAsByteArrayAsync();
        Assert.True(packed.Length < identity.Length);
        await using Stream decoded = encoding == "gzip" ? new GZipStream(new MemoryStream(packed), CompressionMode.Decompress)
            : new BrotliStream(new MemoryStream(packed), CompressionMode.Decompress);
        using var bytes = new MemoryStream();
        await decoded.CopyToAsync(bytes);
        Assert.Equal(identity, bytes.ToArray());

        // 库里的包换了新版本，房间快照不变，浏览器手里那份照样能用。
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        using var replaced = await http.PutAsJsonAsync("/api/packages/demo", demo with { NameZh = "新补给路线" });
        replaced.EnsureSuccessStatusCode();
        using var cached = await Get(path, downloaded.Headers.ETag);
        Assert.Equal(HttpStatusCode.NotModified, cached.StatusCode);
        Assert.Equal(downloaded.Headers.ETag, cached.Headers.ETag);
        Assert.Empty(await cached.Content.ReadAsByteArrayAsync());

        var next = await TableSession.Create(http, CancellationToken.None);
        using var fresh = await Get($"/api/rooms/{next}/package", downloaded.Headers.ETag);
        Assert.Equal(HttpStatusCode.OK, fresh.StatusCode);
        Assert.NotEqual(downloaded.Headers.ETag, fresh.Headers.ETag);
        Assert.Equal("新补给路线", (await http.GetFromJsonAsync<PackageDef>($"/api/rooms/{next}/package"))!.NameZh);

        // 房间列表不是公开包，照旧不压。
        using var rooms = await Get("/api/rooms");
        rooms.EnsureSuccessStatusCode();
        Assert.Empty(rooms.Content.Headers.ContentEncoding);
    }

    [Theory]
    [InlineData("supplies")]
    [InlineData("signals")]
    public async Task SeatsBroadcastAndSurviveRestart(string scenarioId)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        using var response = await http.PostAsJsonAsync("/api/rooms",
            new { name = "货运站", mode = "skirmish", packageId = "demo", scenarioId });
        response.EnsureSuccessStatusCode();
        var room = (await response.Content.ReadFromJsonAsync<CreatedRoom>())!;
        var playerId = Guid.NewGuid().ToString();
        var packagePath = $"/api/rooms/{room.RoomId}/package";
        var opening = await http.GetFromJsonAsync<JsonObject>(packagePath);
        Assert.NotNull(opening);
        var scenario = Assert.Single(opening["scenarios"]!.AsArray(), item => (string?)item!["id"] == scenarioId);
        Assert.False(string.IsNullOrWhiteSpace((string?)scenario!["notes"]));

        await using (var first = TableClient.ConnectTo(app))
        await using (var second = TableClient.ConnectTo(app))
        {
            var views = Channel.CreateUnbounded<TableView>();
            second.On<TableView>("View", view => views.Writer.TryWrite(view));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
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
        Assert.Equal(scenarioId, view.ScenarioId);
        Assert.True(view.Seats["p1"].Connected);
        Assert.True(JsonNode.DeepEquals(opening, await after.GetFromJsonAsync<JsonObject>(packagePath)));
        Assert.True((await reconnected.InvokeAsync<TableResult>("LeaveSeat")).Ok);

        using var archive = await after.PostAsync($"/api/rooms/{room.RoomId}/archive", null);
        archive.EnsureSuccessStatusCode();
        Assert.Empty((await after.GetFromJsonAsync<CreatedRoom[]>("/api/rooms"))!);
        using var archivedPackage = await after.GetAsync(packagePath);
        Assert.Equal(HttpStatusCode.NotFound, archivedPackage.StatusCode);
    }

    [Fact]
    public async Task LegacyRoomKeepsItsPackageAfterUpdatesAndRestart()
    {
        await using var storage = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        var player = Guid.NewGuid().ToString();
        string roomId;
        UnitDef unit;
        int version;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
            unit = package.Units.First(item => item.Side == "p1");
            version = package.Version;
            roomId = await TableSession.Create(http, token);
            await using var session = new TableSession(app, player);
            await session.Join(roomId, "小红", "p1", token);
            await session.Apply(new { type = "round.end" }, token);
            var replacement = package with
            {
                Version = version + 1,
                Units = package.Units.Select(item => item.Id == unit.Id
                    ? item with { Name = "新版步兵", NameZh = "新版步兵", Cost = unit.Cost + 4 } : item).ToArray()
            };
            using var response = await http.PutAsJsonAsync("/api/packages/demo", replacement, token);
            response.EnsureSuccessStatusCode();
            var newRoomId = await TableSession.Create(http, token);
            await AssertPackage(http, newRoomId, version + 1, unit.Cost + 4);
            await AssertPackage(http, roomId, version, unit.Cost);
        }

        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(storage.DataPath, "tactable.db")
        }.ToString());
        await connection.OpenAsync(token);
        await using var command = connection.CreateCommand();
        // 模拟升级前的存储格式，把原有快照装回房间 JSON。
        command.CommandText = """
            UPDATE rooms
            SET snapshot = json_set(snapshot, '$.package', json((SELECT document FROM room_packages WHERE room_id = $id)))
            WHERE id = $id;
            DELETE FROM room_packages WHERE room_id = $id;
            """;
        command.Parameters.AddWithValue("$id", roomId);
        await command.ExecuteNonQueryAsync(token);

        await using (var app = new TactableApp(storage.DataPath))
        await using (var session = new TableSession(app, player))
        {
            using var http = app.CreateClient();
            await AssertPackage(http, roomId, version, unit.Cost);
            var view = await session.Connect(roomId, "小红", token);
            Assert.Equal(1, view.Seq);
            Assert.Equal(2, view.Round);
            view = await session.Apply(new { type = "group.create", owner = "p1", unitDefId = unit.Id }, token);
            Assert.Equal(unit.NameZh ?? unit.Name, Assert.Single(view.Groups).Label);
        }

        async Task AssertPackage(HttpClient http, string room, int expectedVersion, int expectedCost)
        {
            var snapshot = (await http.GetFromJsonAsync<PackageDef>($"/api/rooms/{room}/package", token))!;
            Assert.Equal(expectedVersion, snapshot.Version);
            Assert.Equal(expectedCost, Assert.Single(snapshot.Units, item => item.Id == unit.Id).Cost);
        }

        command.CommandText = "SELECT json_type(snapshot, '$.package') FROM rooms WHERE id = $id";
        Assert.Equal(DBNull.Value, await command.ExecuteScalarAsync(token));
        await using (var app = new TactableApp(storage.DataPath))
        await using (var session = new TableSession(app, player))
        {
            var view = await session.Connect(roomId, "小红", token);
            Assert.Equal(2, view.Seq);
            Assert.Equal(unit.NameZh ?? unit.Name, Assert.Single(view.Groups).Label);
        }
    }

    private sealed record CreatedRoom(string RoomId, string Code);
}

using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Tactable.Server.Content;

namespace Tactable.Server.Tests;

public sealed class PlanTests
{
    [Fact]
    public async Task PlansArePrivateAndSurviveRestart()
    {
        await using var storage = new TactableApp();
        var owner = Guid.NewGuid().ToString();
        var otherPlayer = Guid.NewGuid().ToString();
        var id = Guid.NewGuid().ToString();
        var path = $"/api/plans/{id}";
        await using (var server = new TactableApp(storage.DataPath))
        {
            using var http = server.CreateClient();
            using var missingPlayer = await http.GetAsync("/api/plans?packageId=demo");
            Assert.Equal(HttpStatusCode.BadRequest, missingPlayer.StatusCode);
            http.DefaultRequestHeaders.Add("X-Player-Id", owner);
            using var empty = await http.PutAsJsonAsync(path, Payload([], []));
            Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
            await Save(http, id, Payload([], [new { cardDefId = "p1-card-01", count = 3 }]));
            await Save(http, id, Payload([new { unitDefId = "p1-unit-1", count = 2, label = "补给队" }], []));
            Assert.Empty((await http.GetFromJsonAsync<JsonArray>("/api/plans?packageId=other"))!);

            using var other = server.CreateClient();
            other.DefaultRequestHeaders.Add("X-Player-Id", otherPlayer);
            Assert.Empty((await other.GetFromJsonAsync<JsonArray>("/api/plans?packageId=demo"))!);
            using var hidden = await other.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
            using var overwrite = await other.PutAsJsonAsync(path, Payload([], [new { cardDefId = "p2-card-01", count = 1 }]));
            Assert.Equal(HttpStatusCode.NotFound, overwrite.StatusCode);
            using var forbiddenDelete = await other.DeleteAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, forbiddenDelete.StatusCode);
        }

        await using (var server = new TactableApp(storage.DataPath))
        {
            using var http = server.CreateClient();
            http.DefaultRequestHeaders.Add("X-Player-Id", owner);
            var entry = Assert.Single((await http.GetFromJsonAsync<JsonArray>("/api/plans?packageId=demo"))!)!;
            Assert.Equal(id, (string?)entry["id"]);
            var plan = (await http.GetFromJsonAsync<JsonObject>(path))!;
            Assert.Equal("补给队", (string?)plan["groups"]?[0]?["label"]);
            Assert.Empty((JsonArray)plan["cards"]!);
            using var deleted = await http.DeleteAsync(path);
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            Assert.Empty((await http.GetFromJsonAsync<JsonArray>("/api/plans?packageId=demo"))!);
        }
    }

    [Fact]
    public async Task ApplyUsesRoomPackageAndUndoRestoresWholeBoard()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        http.DefaultRequestHeaders.Add("X-Player-Id", red.PlayerId);

        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var neutral = demo.Units[0] with { Id = "neutral", Side = null, Name = "Patrol", NameZh = "巡线队" };
        var snapshot = demo with { Units = [.. demo.Units, neutral] };
        using var saveSnapshot = await http.PutAsJsonAsync("/api/packages/demo", snapshot, token);
        saveSnapshot.EnsureSuccessStatusCode();

        var room = await TableSession.Create(http, token);
        await red.Join(room, "小红", "p1", token);
        await blue.Join(room, "小蓝", "p2", token);
        var original = await red.Apply(new { type = "card.add", defId = "p1-card-02", zoneId = "p1-deck" }, token);

        var planId = Guid.NewGuid().ToString();
        var ownGroup = new { unitDefId = "p1-unit-1", count = 1, label = "补给队" };
        var foreignGroup = new { unitDefId = "p2-unit-1", count = 1, label = "护卫队" };
        var neutralGroup = new { unitDefId = "neutral", count = 2 };
        var card = new { cardDefId = "p1-card-01", count = 3 };
        await Save(http, planId, Payload([ownGroup, foreignGroup], [card]));
        var wrongSide = await red.Do(new { type = "plan.apply", planId }, token);
        Assert.False(wrongSide.Ok);
        Assert.Contains("不属于当前座位", wrongSide.Error);

        var newCard = demo.Cards[0] with { Id = "later-card" };
        var edited = demo with { Cards = [.. demo.Cards, newCard] };
        using var edit = await http.PutAsJsonAsync("/api/packages/demo", edited, token);
        edit.EnsureSuccessStatusCode();
        await Save(http, planId, Payload([ownGroup], [card, new { cardDefId = "later-card", count = 1 }]));
        var missingCard = await red.Do(new { type = "plan.apply", planId }, token);
        Assert.Equal("找不到卡牌定义", missingCard.Error);

        await Save(http, planId, Payload([ownGroup, neutralGroup], [card]));
        Assert.Equal("找不到方案", (await blue.Do(new { type = "plan.apply", planId }, token)).Error);
        var applied = await red.Apply(new { type = "plan.apply", planId }, token);
        Assert.Equal(original.Seq + 1, applied.Seq);
        Assert.Equal(3, applied.Groups.Count);
        Assert.Equal(3, applied.Groups.Select(group => group.Id).Distinct().Count());
        Assert.Equal(2, applied.Groups.Count(group => group is { UnitDefId: "neutral", Label: "巡线队" }));
        Assert.Contains(applied.Groups, group => group.Label == "补给队");
        Assert.All(applied.Figures, figure =>
        {
            Assert.Equal("p1", figure.Owner);
            Assert.Null(figure.X);
            Assert.Null(figure.Y);
        });
        var masked = await blue.View(view => view.Seq == applied.Seq, token);
        Assert.Equal(4, masked.Zones.Single(zone => zone.Id == "p1-deck").Count);
        Assert.All(masked.Zones.Single(zone => zone.Id == "p1-deck").Cards, entry => Assert.Null(entry.DefId));

        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Groups);
        Assert.Empty(undone.Figures);
        Assert.Equal(1, undone.Zones.Single(zone => zone.Id == "p1-deck").Count);
        Assert.True(undone.Log.Single(entry => entry.Seq == applied.Seq).Undone);
    }

    private static object Payload(object[] groups, object[] cards) =>
        new { name = "补给站方案", packageId = "demo", groups, cards };

    private static async Task Save(HttpClient client, string id, object payload)
    {
        using var response = await client.PutAsJsonAsync($"/api/plans/{id}", payload);
        response.EnsureSuccessStatusCode();
    }
}

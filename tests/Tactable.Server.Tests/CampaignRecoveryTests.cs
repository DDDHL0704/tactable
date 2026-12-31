using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.SignalR.Client;
using Tactable.Server.Table;
using PreparationGame = Tactable.Server.Tests.CampaignAgendaTests.PreparationGame;

namespace Tactable.Server.Tests;

public sealed class CampaignRecoveryTests
{
    private const string Recover = "/api/campaigns/recover";

    private static HttpClient Browser(TactableApp app, string id)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Add("X-Player-Id", id);
        return client;
    }

    private static async Task<string> Code(HttpClient client, string path, string seat, bool rotate = false)
    {
        using var response = rotate ? await client.PostAsync($"{path}/recovery-code/rotate", null)
            : await client.GetAsync($"{path}/recovery-code");
        response.EnsureSuccessStatusCode();
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.True(response.Headers.CacheControl?.Private);
        var body = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(seat, (string?)body["seat"]);
        var code = (string)body["code"]!;
        Assert.Matches("^[2-9A-HJKMNP-Z]{4}-[2-9A-HJKMNP-Z]{4}$", code);
        return code;
    }

    private static async Task<JsonObject> Move(HttpClient client, string code)
    {
        using var response = await client.PostAsJsonAsync(Recover, new { code });
        response.EnsureSuccessStatusCode();
        Assert.True(response.Headers.CacheControl?.NoStore);
        var result = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.False(result.ContainsKey("code"));
        return result;
    }

    [Fact]
    public async Task OnlyBoundSeatCanReadOrRotateAndOtherCampaignsStayWithTheirBrowser()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup();
        var before = await Code(game.OfficerHttp, game.Path, "p1");
        using var denied = await game.HeroHttp.GetAsync($"{game.Path}/recovery-code");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var refused = await game.HeroHttp.PostAsync($"{game.Path}/recovery-code/rotate", null);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        await game.JoinHero();
        var heroCode = await Code(game.HeroHttp, game.Path, "p2");
        Assert.NotEqual(before, heroCode);
        var archive = await game.Read(game.OfficerHttp);
        var id = (string)archive["id"]!;
        Assert.DoesNotContain(before.Replace("-", ""), archive.ToJsonString().Replace("-", ""));
        var newCode = await Code(game.OfficerHttp, game.Path, "p1", rotate: true);
        Assert.NotEqual(before, newCode);
        using var other = new PreparationGame(app);
        await other.Setup();
        var otherId = (string)(await other.Read(other.OfficerHttp))["id"]!;
        using var invalid = await other.OfficerHttp.PostAsJsonAsync(Recover, new { code = before });
        using var mismatch = await other.OfficerHttp.PostAsJsonAsync(Recover, new { campaignId = otherId, code = newCode });
        using var opposite = await game.HeroHttp.PostAsJsonAsync(Recover, new { code = newCode });
        foreach (var response in new[] { invalid, mismatch, opposite })
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal("recovery_failed", (string?)(await response.Content.ReadFromJsonAsync<JsonObject>())!["code"]);
            Assert.Equal(await invalid.Content.ReadAsStringAsync(), await response.Content.ReadAsStringAsync());
        }

        var result = await Move(other.OfficerHttp, " " + newCode.ToLowerInvariant().Replace("-", " ") + " ");
        Assert.Equal(id, (string?)result["campaignId"]);
        Assert.Equal("p1", (string?)result["seat"]);
        Assert.Null(result["activeRoomId"]);
        Assert.True(JsonNode.DeepEquals(result, await Move(other.OfficerHttp, newCode)));
        Assert.True(JsonNode.DeepEquals(archive, await game.Read(other.OfficerHttp)));
        Assert.Equal(2, (await other.OfficerHttp.GetFromJsonAsync<JsonArray>("/api/campaigns"))!.Count);
        Assert.Empty((await game.OfficerHttp.GetFromJsonAsync<JsonArray>("/api/campaigns"))!);
        Assert.Equal(HttpStatusCode.Forbidden, (await game.OfficerHttp.GetAsync(game.Path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await game.OfficerHttp.GetAsync($"{game.Path}/recovery-code")).StatusCode);
        await Move(game.OfficerHttp, newCode);
        Assert.Equal(newCode, await Code(game.OfficerHttp, game.Path, "p1"));
        Assert.Equal(heroCode, await Code(game.HeroHttp, game.Path, "p2"));
        Assert.Equal(otherId, (string)(await other.Read(other.OfficerHttp))["id"]!);
    }

    [Fact]
    public async Task RepeatedFailuresLimitTheSourceAcrossBrowsers()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup();
        var old = await Code(game.OfficerHttp, game.Path, "p1");
        var current = await Code(game.OfficerHttp, game.Path, "p1", rotate: true);
        for (var attempt = 1; attempt <= 30; attempt++)
        {
            using var response = await game.HeroHttp.PostAsJsonAsync(Recover, new { code = old });
            Assert.Equal(attempt < 30 ? HttpStatusCode.Forbidden : HttpStatusCode.TooManyRequests, response.StatusCode);
            if (attempt == 30)
                Assert.Equal(TimeSpan.FromMinutes(1), response.Headers.RetryAfter!.Delta);
        }
        using var next = Browser(app, Guid.NewGuid().ToString());
        using var limited = await next.PostAsJsonAsync(Recover, new { code = current });
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.InRange(limited.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 60);
        Assert.Equal("recovery_limited", (string?)(await limited.Content.ReadFromJsonAsync<JsonObject>())!["code"]);
        Assert.Equal(current, await Code(game.OfficerHttp, game.Path, "p1"));
    }

    [Fact]
    public async Task PageJoinAfterOpeningTransfersEvenBeforeTheFirstRoomVisit()
    {
        await using var storage = new TactableApp();
        var next = Guid.NewGuid().ToString();
        string room, old;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var game = new PreparationGame(app);
            await game.Setup();
            room = await game.Open("first");
            old = game.HeroId;
            await using var officer = new TableSession(app, game.OfficerId);
            var initial = await officer.Connect(room, "守卫", game.Token);
            game.Version = initial.CampaignVersion!.Value;
            Assert.True((await officer.Invoke<TableResult>("LeaveSeat", [], game.Token)).Ok);
            await game.JoinHero();
            var code = await Code(game.HeroHttp, game.Path, "p2");
            // 临时旁观仍然是对席。新入席的一方此时还没进过房。
            using var denied = await game.OfficerHttp.PostAsJsonAsync(Recover, new { code }, game.Token);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            using var browser = Browser(app, next);
            await Move(browser, code);
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var restarted = new TactableApp(storage.DataPath);
        await using var former = new TableSession(restarted, old);
        Assert.Null((await former.Connect(room, "原设备", timeout.Token)).You);
        await using var current = new TableSession(restarted, next);
        Assert.Equal("p2", (await current.Connect(room, "运输队", timeout.Token)).You);
    }

    [Fact]
    public async Task SettledRoomAndPreparationFollowTheSeatBeforeAndAfterRestart()
    {
        await using var storage = new TactableApp();
        var next = Guid.NewGuid().ToString();
        string room, path, old, code;
        JsonObject before;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var game = new PreparationGame(app);
            await game.Setup();
            await game.JoinHero();
            path = game.Path;
            old = game.OfficerId;
            code = await Code(game.OfficerHttp, path, "p1");
            room = await game.Open("first");
            await using var officer = new TableSession(app, old);
            await officer.Connect(room, "守卫", game.Token);
            await game.Settle(officer);
            before = await game.Read(game.OfficerHttp);
            Assert.NotNull(before["preparation"]);
            Assert.Single(before["tasks"]!.AsArray());
            using var http = Browser(app, next);
            await Move(http, code);
            await Check(app, http, game.Token);
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var restored = new TactableApp(storage.DataPath);
        using var browser = Browser(restored, next);
        await Check(restored, browser, timeout.Token);

        async Task Check(TactableApp app, HttpClient http, CancellationToken token)
        {
            Assert.True(JsonNode.DeepEquals(before, await http.GetFromJsonAsync<JsonObject>(path, token)));
            Assert.Equal(code, await Code(http, path, "p1"));
            await using var previous = new TableSession(app, old);
            Assert.Null((await previous.Connect(room, "守卫", token)).You);
            await using var current = new TableSession(app, next);
            var review = await current.Connect(room, "守卫", token);
            Assert.Equal("settled", review.CampaignTaskStatus);
            Assert.Equal("p1", review.You);
        }
    }

    [Fact]
    public async Task FormerBrowserReadsOnlyPublicRoomDataForActiveAndSettledMissions()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        var token = game.Token;
        await game.Setup(agendaMissions: true);
        await game.JoinHero();
        var settled = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await officer.Connect(settled, "守卫", token);
        game.Version = (await game.Settle(officer)).CampaignVersion!.Value;
        await game.Change(game.HeroHttp, "finish");
        await game.Change(game.OfficerHttp, "finish");
        var active = await game.Open("main");
        var old = game.OfficerHttp;
        using var next = Browser(app, Guid.NewGuid().ToString());
        using var spectator = Browser(app, Guid.NewGuid().ToString());
        await Move(next, await Code(old, game.Path, "p1"));

        foreach (var path in new[] { game.Path, $"{game.Path}/package" })
        {
            using var denied = await old.GetAsync(path, token);
            using var visitor = await spectator.GetAsync(path, token);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            Assert.Equal(visitor.StatusCode, denied.StatusCode);
            Assert.Equal(await visitor.Content.ReadAsStringAsync(token), await denied.Content.ReadAsStringAsync(token));
        }
        Assert.Empty((await old.GetFromJsonAsync<JsonArray>("/api/campaigns", token))!);
        var rooms = await old.GetFromJsonAsync<JsonArray>("/api/rooms", token);
        Assert.True(JsonNode.DeepEquals(rooms, await spectator.GetFromJsonAsync<JsonArray>("/api/rooms", token)));
        Assert.Equal(active, (string?)Assert.Single(rooms!)!["roomId"]);
        foreach (var room in new[] { active, settled })
        {
            var path = $"/api/rooms/{room}/package";
            var package = (await old.GetFromJsonAsync<JsonObject>(path, token))!;
            Assert.True(JsonNode.DeepEquals(package, await spectator.GetFromJsonAsync<JsonObject>(path, token)));
            Assert.Null(package["effects"]);
            Assert.Null(package["storybooks"]![0]!["flow"]);
            Assert.Null(package["scenarios"]![0]!["script"]);
        }
    }

    [Fact]
    public async Task FormerConnectionCannotSubmitAnOtherwiseValidOperation()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup();
        var room = await game.Open("first");
        await using var old = new TableSession(app, game.OfficerId);
        var initial = await old.Connect(room, "守卫", game.Token);
        Assert.Equal("p1", initial.You);
        var end = new { type = "story.end", resultId = "done", initial.Seq, requestId = Guid.NewGuid() };
        await using var next = new TableSession(app);
        using var http = Browser(app, next.PlayerId);
        await Move(http, await Code(game.OfficerHttp, game.Path, "p1"));

        var refused = await old.Do(end, game.Token);
        Assert.False(refused.Ok);
        Assert.Equal("请先加入房间", refused.Error);
        var resumed = await next.Connect(room, "守卫", game.Token);
        Assert.Equal(initial.Seq, resumed.Seq);
        Assert.Null(resumed.Story!.Result);
        Assert.NotNull((await next.Apply(end, game.Token)).Story!.Result);
    }

    [Fact]
    public async Task FormerBrowserRejoinsAsSpectatorWhileNewSeatKeepsThePendingChoice()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await SetupOpeningChoice(game);
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await officer.Connect(room, "守卫", game.Token);
        await using var old = new TableSession(app, game.HeroId);
        var opening = await old.Join(room, "运输队", "p2", game.Token);
        await using var next = new TableSession(app);
        using var http = Browser(app, next.PlayerId);
        await Move(http, await Code(game.HeroHttp, game.Path, "p2"));

        await using var rejoined = new TableSession(app, game.HeroId);
        var visitor = await rejoined.Connect(room, "原设备", game.Token);
        Assert.Null(visitor.You);
        Assert.Equal(new ChoiceView(opening.Action.Choice!.OptionCount), visitor.Action.Choice);
        const string reminders = "/api/campaigns/active-choices";
        Assert.Empty((await game.HeroHttp.GetFromJsonAsync<JsonArray>(reminders, game.Token))!);
        Assert.Single((await http.GetFromJsonAsync<JsonArray>(reminders, game.Token))!);
        var owner = await next.Connect(room, "运输队", game.Token);
        Assert.Equal("p2", owner.You);
        Assert.Equal(opening.Action.Choice.Id, owner.Action.Choice!.Id);
        Assert.NotEmpty(owner.Action.Choice.Options!);
    }

    private static Task SetupOpeningChoice(PreparationGame game) =>
        game.Setup(configure: package =>
        {
            package["tokens"]!.AsArray().Add(JsonNode.Parse("""{"id":"entrance","name":"入口"}"""));
            package["scenarios"]![0]!["tokens"]!.AsArray().Add(JsonNode.Parse("""{"defId":"entrance","x":5,"y":4}"""));
            package["scenarios"]![0]!["script"]!["chooseOpeningHeroPlacement"] = true;
        });

    [Fact]
    public async Task TransferEvictsAllOldConnectionsAndKeepsChoiceUndoAndOriginalReceipts()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        var token = game.Token;
        await SetupOpeningChoice(game);
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await officer.Connect(room, "守卫", token);
        await using var hero = new TableSession(app, game.HeroId);
        var opening = await hero.Join(room, "运输队", "p2", token);
        var code = await Code(game.HeroHttp, game.Path, "p2");
        var id = (string)(await game.Read(game.HeroHttp))["id"]!;
        await using var tab = TableClient.ConnectTo(app);
        var notice = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        tab.On<JsonObject>("SeatTransferred", message => { notice.TrySetResult(message); });
        await tab.StartAsync(token);
        await tab.InvokeAsync<TableView>("JoinRoom", room, game.HeroId, "运输队", token);

        var pick = new { type = "choice.resolve", choiceId = opening.Action.Choice!.Id,
            optionId = opening.Action.Choice.Options![0].Id, opening.Seq, requestId = Guid.NewGuid() };
        var selected = await hero.Apply(pick, token);
        await using var phone = new TableSession(app);
        using var http = Browser(app, phone.PlayerId);
        using var recovery = await http.PostAsJsonAsync(Recover, new { campaignId = id, code }, token);
        recovery.EnsureSuccessStatusCode();
        var message = await notice.Task.WaitAsync(token);
        Assert.Equal(2, message.Count);
        Assert.Equal(id, (string?)message["campaignId"]);
        Assert.Equal(room, (string?)message["roomId"]);
        Assert.False((await hero.Do(pick, token)).Ok);
        Assert.False((await tab.InvokeAsync<TableResult>("Do", pick, token)).Ok);
        var resumed = await phone.Connect(room, "运输队", token);
        Assert.Equal("p2", resumed.You);
        Assert.Equal(selected.Seq, resumed.Seq);
        Assert.Equal(selected.Action.Choice!.Id, resumed.Action.Choice!.Id);
        var placed = await phone.Apply(new { type = "choice.resolve", choiceId = resumed.Action.Choice.Id,
            optionId = resumed.Action.Choice.Options![0].Id, resumed.Seq, requestId = Guid.NewGuid() }, token);
        var undo = new { type = "undo", undoTargetId = placed.UndoTarget!.Id };
        Assert.Equal("requested", (await phone.Do(undo, token)).UndoStatus);
        var pending = (await officer.View(v => v.UndoRequest is not null, token)).UndoRequest!;
        Assert.Equal(room, (string?)(await Move(game.HeroHttp, code))["activeRoomId"]);
        await using var returned = new TableSession(app, game.HeroId);
        var latest = await returned.Connect(room, "运输队", token);
        Assert.Equal(1, latest.ViewOrder);
        Assert.Equal(pending, latest.UndoRequest);
        Assert.True((await returned.Do(pick, token)).Ok);
        var answer = new { type = "undo.answer", undoRequestId = pending.RequestId, accept = true };
        Assert.Equal("undone", (await officer.Do(answer, token)).UndoStatus);
        Assert.False((await phone.Do(undo, token)).Ok);
        await using var old = new TableSession(app, phone.PlayerId);
        var visitor = await old.Connect(room, "旧设备", token);
        Assert.Null(visitor.You);
        // 旁观者也能看到公开选项数量，但看不到问题和可提交的选项。
        Assert.Equal(new ChoiceView(opening.Action.Choice.OptionCount), visitor.Action.Choice);
    }
}

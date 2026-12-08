using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Tactable.Server.Hubs;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class RemotePlayTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejoiningRestoresTheSeatAndExactlyTheCommittedOperations(bool campaign)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var returningPlayer = Guid.NewGuid().ToString();
        if (campaign)
        {
            using var imported = await StoryDataTests.Import(http, await StoryDataTests.StoryPackage(http));
            imported.EnsureSuccessStatusCode();
        }

        var room = campaign ? await StoryEngineTests.Start(http, returningPlayer, token) : await TableSession.Create(http, token);
        await using var active = new TableSession(app);
        await active.Join(room, "守卫", "p1", token);
        long before;
        await using (var leaving = new TableSession(app, returningPlayer))
        {
            var view = campaign ? await leaving.Connect(room, "巡逻员", token)
                : await leaving.Join(room, "巡逻员", "p2", token);
            before = view.Seq;
            Assert.Equal("p2", view.You);
            Assert.True(view.Seats["p2"].Connected);
        }
        await active.View(view => !view.Seats["p2"].Connected && view.Seats["p2"].PlayerId is not null, token);

        var placed = await active.Apply(new { type = "token.place", label = "补给点", x = 1, y = 1 }, token);
        var tokenId = Assert.Single(placed.Tokens, item => item.Label == "补给点").Id;
        var moved = await active.Apply(new { type = "token.move", tokenId, x = 2, y = 1 }, token);
        await using var rejoined = new TableSession(app, returningPlayer);
        var recovered = await rejoined.Connect(room, "巡逻员", token);
        Assert.Equal("p2", recovered.You);
        Assert.True(recovered.Seats["p2"].Connected);
        Assert.Equal(before + 2, recovered.Seq);
        Assert.Equal(moved.Seq, recovered.Seq);
        Assert.Equal(new[] { before + 1, before + 2 }, recovered.Log.Where(entry => entry.Seq > before).Select(entry => entry.Seq));
        Assert.Contains(recovered.Tokens, item => item.Id == tokenId && item.X == 2 && item.Y == 1);

        var next = await rejoined.Apply(new { type = "token.remove", tokenId }, token);
        Assert.Equal(recovered.Seq + 1, next.Seq);
        Assert.DoesNotContain((await active.View(view => view.Seq == next.Seq, token)).Tokens, item => item.Id == tokenId);
    }

    [Fact]
    public async Task ConcurrentOperationsBroadcastInOrderAndConflictingRemovalCommitsOnce()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await TableSession.Create(http, token);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "小红", "p1", token);
        var initial = await blue.Join(room, "小蓝", "p2", token);

        var placed = await Task.WhenAll(
            red.Do(new { type = "token.place", label = "红方补给", x = 1, y = 1 }, token),
            blue.Do(new { type = "token.place", label = "蓝方补给", x = 2, y = 1 }, token));
        Assert.All(placed, result => Assert.True(result.Ok, result.Error));
        Assert.Equal(new long?[] { initial.Seq + 1, initial.Seq + 2 }, placed.Select(result => result.Seq).Order());
        foreach (var player in new[] { red, blue })
        {
            Assert.Equal(initial.Seq + 1, (await player.View(view => view.Seq > initial.Seq, token)).Seq);
            var second = await player.View(view => view.Seq > initial.Seq, token);
            Assert.Equal(initial.Seq + 2, second.Seq);
            Assert.Contains(second.Tokens, item => item.Label == "红方补给");
            Assert.Contains(second.Tokens, item => item.Label == "蓝方补给");
        }

        var extra = await red.Apply(new { type = "token.place", label = "补给箱", x = 3, y = 1 }, token);
        var tokenId = Assert.Single(extra.Tokens, item => item.Label == "补给箱" && item.X == 3 && item.Y == 1).Id;
        var removal = new { type = "token.remove", tokenId };
        var results = await Task.WhenAll(red.Do(removal, token), blue.Do(removal, token));
        Assert.Equal(extra.Seq + 1, Assert.Single(results, result => result.Ok).Seq);
        Assert.Equal("找不到标记物", Assert.Single(results, result => !result.Ok).Error);
        var removed = await blue.View(view => view.Seq > extra.Seq, token);
        Assert.Equal(extra.Seq + 1, removed.Seq);
        Assert.DoesNotContain(removed.Tokens, item => item.Id == tokenId);
        Assert.Single(removed.Log, entry => entry.Seq > extra.Seq);
    }

    [Fact]
    public async Task StalledConnectionDoesNotHoldUpTheOtherPlayer()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await using var app = new TactableApp();
        await using var pausedApp = app.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddSingleton<HubLifetimeManager<TableHub>, PausablePush>();
        }));
        using var http = pausedApp.CreateClient();
        var push = (PausablePush)pausedApp.Services.GetRequiredService<HubLifetimeManager<TableHub>>();
        var room = await TableSession.Create(http, token);
        await using var red = new TableSession(pausedApp);
        await using var blue = new TableSession(pausedApp);
        await red.Join(room, "小红", "p1", token);
        var joined = await blue.Join(room, "小蓝", "p2", token);
        push.Pause = new(TaskCreationOptions.RunContinuationsAsynchronously);

        var advanced = await red.Apply(new { type = "tracker.adjust", trackerId = "vp-p1", delta = 1 }, token);
        Assert.Equal(joined.Seq + 1, advanced.Seq);
        await push.Pause.Task.WaitAsync(token);
        for (var count = 0; count < 20; count++)
            advanced = await red.Apply(new { type = "tracker.adjust", trackerId = "vp-p1", delta = 1 }, token);
        if (advanced.Seats["p2"].Connected)
            await red.View(view => !view.Seats["p2"].Connected, token);
        push.Pause = null;

        await using var rejoined = new TableSession(pausedApp, blue.PlayerId);
        var latest = await rejoined.Connect(room, "小蓝", token);
        Assert.Equal("p2", latest.You);
        Assert.Equal(advanced.Seq, latest.Seq);
        Assert.Equal(21, latest.Trackers.Single(tracker => tracker.Id == "vp-p1").Value);
    }

    private sealed class PausablePush(ILogger<DefaultHubLifetimeManager<TableHub>> logger)
        : DefaultHubLifetimeManager<TableHub>(logger)
    {
        public TaskCompletionSource? Pause { get; set; }

        public override async Task SendConnectionAsync(
            string connectionId, string methodName, object?[] args, CancellationToken cancellationToken = default)
        {
            if (Pause is { } pause && methodName == "View" && args[0] is TableView { You: "p2" })
            {
                pause.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            await base.SendConnectionAsync(connectionId, methodName, args, cancellationToken);
        }
    }
}

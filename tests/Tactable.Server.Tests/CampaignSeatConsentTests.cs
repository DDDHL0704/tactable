using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Tactable.Server.Table;
using PreparationGame = Tactable.Server.Tests.CampaignAgendaTests.PreparationGame;

namespace Tactable.Server.Tests;

public sealed class CampaignSeatConsentTests
{
    [Fact]
    public async Task FirstDeploymentWaitsForTheReservedOpponentAndCanBeCancelled()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        var token = game.Token;
        await game.Setup(configure: package =>
        {
            package["tokens"]!.AsArray().Add(JsonNode.Parse("""{"id":"entrance","name":"入口"}"""));
            package["scenarios"]![0]!["tokens"]!.AsArray().Add(JsonNode.Parse("""{"defId":"entrance","x":5,"y":4}"""));
            package["scenarios"]![0]!["script"]!["chooseOpeningHeroPlacement"] = true;
        });
        await game.JoinHero();
        var room = await game.Open("first");
        var listed = Assert.Single((await game.OfficerHttp.GetFromJsonAsync<JsonArray>("/api/rooms", token))!)!;
        foreach (var seat in new[] { "p1", "p2" })
        {
            Assert.StartsWith("seat-", (string?)listed["seats"]![seat]!["playerId"]);
            Assert.False((bool)listed["seats"]![seat]!["connected"]!);
        }
        await using var hero = new TableSession(app, game.HeroId);
        var opening = await hero.Connect(room, "运输队", token);
        Assert.Equal("p2", opening.You);
        Assert.True(opening.Seats["p2"].Connected);
        Assert.False(opening.Seats["p1"].Connected);
        Assert.Null(opening.Seats["p1"].Nickname);
        Assert.Equal("story.chooseOpeningHero", opening.Action.Choice!.Kind);
        var selected = await Pick(opening);
        Assert.Equal("story.placeCell", selected.Action.Choice!.Kind);
        var placed = await Pick(selected);
        Assert.Contains(placed.Figures, f => f.Owner == "p2" && f.X is not null);
        var undo = new { type = "undo", undoTargetId = placed.UndoTarget!.Id };
        Assert.Equal("requested", (await hero.Do(undo, token)).UndoStatus);
        var first = (await hero.View(v => v.UndoRequest is not null, token)).UndoRequest!;
        Assert.Equal("cancelled", (await hero.Do(new { type = "undo.cancel", undoRequestId = first.RequestId }, token)).UndoStatus);
        Assert.Equal("requested", (await hero.Do(undo, token)).UndoStatus);
        var waiting = await hero.View(v => v.UndoRequest is not null && v.UndoRequest.RequestId != first.RequestId, token);
        Assert.Equal(placed.Seq, waiting.Seq);
        Assert.Contains(waiting.Figures, f => f.Owner == "p2" && f.X is not null);
        Assert.Equal(placed.UndoTarget.Id, waiting.UndoRequest!.TargetId);

        await using var visitor = new TableSession(app);
        Assert.Null((await visitor.Connect(room, "观众", token)).UndoRequest);
        Assert.False((await visitor.Invoke<TableResult>("TakeSeat", ["p1"], token)).Ok);
        await using var officer = new TableSession(app, game.OfficerId);
        var arrived = await officer.Connect(room, "守卫", token);
        Assert.Equal("p1", arrived.You);
        Assert.Equal(waiting.UndoRequest, arrived.UndoRequest);
        Assert.True((await officer.Invoke<TableResult>("LeaveSeat", [], token)).Ok);
        var away = await officer.View(v => v.You is null, token);
        Assert.NotNull(away.Seats["p1"].PlayerId);
        Assert.Null(away.UndoRequest);
        Assert.False((await visitor.Invoke<TableResult>("TakeSeat", ["p1"], token)).Ok);
        Assert.True((await officer.Invoke<TableResult>("TakeSeat", ["p1"], token)).Ok);
        Assert.Equal(waiting.UndoRequest, (await officer.View(v => v.You == "p1", token)).UndoRequest);
        var answer = new { type = "undo.answer", undoRequestId = waiting.UndoRequest.RequestId, accept = true };
        Assert.Equal("undone", (await officer.Do(answer, token)).UndoStatus);
        var back = await hero.View(v => v.UndoResult?.Status == "accepted", token);
        Assert.Equal("story.chooseOpeningHero", back.Action.Choice!.Kind);
        Assert.All(back.Figures.Where(f => f.Owner == "p2"), f => Assert.Null(f.X));

        Task<TableView> Pick(TableView view) => hero.Apply(new
        {
            type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId = view.Action.Choice.Options![0].Id,
            view.Seq, requestId = Guid.NewGuid()
        }, token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CampaignPageJoinReservesTheSeatEvenWhenRoomSnapshotPredatesIt(bool restart)
    {
        await using var storage = new TactableApp();
        string room, officerId, heroId;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var game = new PreparationGame(app);
            var token = game.Token;
            await game.Setup();
            room = await game.Open("first");
            officerId = game.OfficerId;
            heroId = game.HeroId;
            await using var officer = new TableSession(app, officerId);
            var initial = await officer.Connect(room, "守卫", token);
            Assert.Null(initial.Seats["p2"].PlayerId);
            game.Version = initial.CampaignVersion!.Value;
            // 只在战役页入席，不再写房间。重启时房间快照仍缺另一席。
            await game.JoinHero();
            var reserved = await officer.View(v => v.Seats["p2"].PlayerId is not null, token);
            Assert.False(reserved.Seats["p2"].Connected);
            Assert.Equal(initial.Seq, reserved.Seq);
            if (!restart)
            {
                await Verify(app, officer, token);
                return;
            }
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var restored = new TactableApp(storage.DataPath);
        await using var returning = new TableSession(restored, officerId);
        var view = await returning.Connect(room, "守卫", timeout.Token);
        Assert.NotNull(view.Seats["p2"].PlayerId);
        Assert.False(view.Seats["p2"].Connected);
        await Verify(restored, returning, timeout.Token);

        async Task Verify(TactableApp host, TableSession player, CancellationToken ct)
        {
            await player.Apply(new { type = "story.end", resultId = "done" }, ct);
            Assert.Equal("requested", (await player.Do(new { type = "undo" }, ct)).UndoStatus);
            var pending = (await player.View(v => v.UndoRequest is not null, ct)).UndoRequest!;
            await using var hero = new TableSession(host, heroId);
            Assert.Equal(pending, (await hero.Connect(room, "运输队", ct)).UndoRequest);
        }
    }
}

using Microsoft.Data.Sqlite;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class ActivationTurnTests
{
    [Fact]
    public async Task SkirmishHandsOffAfterTheEntireGroupAndSkipsAnExhaustedSide()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var roomId = await TableSession.Create(http, token);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(roomId, "红队", "p1", token);
        await blue.Join(roomId, "蓝队", "p2", token);

        var first = await CreateGroup(red, "p1", "p1-unit-1", token);
        var second = await CreateGroup(red, "p1", "p1-unit-3", token);
        var other = await CreateGroup(blue, "p2", "p2-unit-3", token);
        await Deploy(red, first.FigureIds[0], 1, token);
        await Deploy(red, first.FigureIds[1], 2, token);
        await Deploy(red, second.FigureIds[0], 3, token);
        var setup = await Deploy(blue, other.FigureIds[0], 4, token);
        Assert.Equal("p1", setup.ActivationTurn);
        var outOfTurn = await blue.Do(new { type = "activation.start", groupId = other.Id }, token);
        Assert.False(outOfTurn.Ok);
        Assert.Equal("现在轮到红方激活", outOfTurn.Error);

        var started = await red.Apply(new { type = "activation.start", groupId = first.Id }, token);
        Assert.Equal("p1", started.ActivationTurn);
        Assert.False((await blue.Do(new { type = "activationTurn.set", seat = "p2" }, token)).Ok);
        await red.Apply(new { type = "activation.end" }, token);
        var switched = await red.Apply(new { type = "activation.figure", figureId = first.FigureIds[1] }, token);
        Assert.Equal("p1", switched.ActivationTurn);
        var handedOff = await red.Apply(new { type = "activation.end" }, token);
        Assert.Equal("p2", handedOff.ActivationTurn);
        Assert.Equal("p2", (await blue.View(view => view.Seq == handedOff.Seq, token)).ActivationTurn);
        Assert.Contains(handedOff.Log, entry => entry.Seq == handedOff.Seq && entry.Text.Contains("轮到蓝方激活"));

        var undone = await blue.Apply(new { type = "undo" }, token);
        Assert.Equal("p1", undone.ActivationTurn);
        Assert.Equal(first.FigureIds[1], undone.Activation?.FigureId);
        Assert.False(undone.Groups.Single(group => group.Id == first.Id).Activated);
        await red.Apply(new { type = "activation.end" }, token);
        await blue.Apply(new { type = "activation.start", groupId = other.Id }, token);
        Assert.Equal("p1", (await blue.Apply(new { type = "activation.end" }, token)).ActivationTurn);
        var reserve = await CreateGroup(blue, "p2", "p2-unit-3", token);
        await red.Apply(new { type = "group.setActivationTokens", groupId = second.Id, tokens = 2 }, token);
        await red.Apply(new { type = "activation.start", groupId = second.Id }, token);
        Assert.Equal("p1", (await red.Apply(new { type = "activation.end" }, token)).ActivationTurn);
        Assert.False((await blue.Do(new { type = "activation.start", groupId = reserve.Id }, token)).Ok);
        await red.Apply(new { type = "activation.start", groupId = second.Id }, token);
        Assert.Null((await red.Apply(new { type = "activation.end" }, token)).ActivationTurn);

        var nextRound = await red.Apply(new { type = "round.end" }, token);
        Assert.Equal(2, nextRound.Round);
        Assert.Equal("p2", nextRound.ActivationTurn);
    }

    [Fact]
    public async Task ManualTurnIsUndoableAndSurvivesRestartAndLegacySnapshotsUseInitiative()
    {
        await using var storage = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        var redId = Guid.NewGuid().ToString();
        string roomId;
        var correction = new { type = "activation.passTurn", seat = "p2", reason = "修正先手记录" };
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            roomId = await TableSession.Create(http, token);
            await using var red = new TableSession(app, redId);
            await red.Join(roomId, "红队", "p1", token);
            var first = await CreateGroup(red, "p1", "p1-unit-3", token);
            await Deploy(red, first.FigureIds[0], 1, token);
            var second = await CreateGroup(red, "p2", "p2-unit-3", token);
            Assert.False((await red.Do(correction, token)).Ok);
            await Deploy(red, second.FigureIds[0], 2, token);
            var corrected = await red.Apply(correction, token);
            Assert.Equal("p2", corrected.ActivationTurn);
            Assert.Equal("p1", corrected.Initiative);
            Assert.Contains(corrected.Log, entry => entry.Seq == corrected.Seq && entry.Text.Contains("手动交棒"));
            Assert.Equal("p1", (await red.Apply(new { type = "undo" }, token)).ActivationTurn);
            await red.Apply(correction, token);
        }

        await using (var restarted = new TactableApp(storage.DataPath))
        {
            await using var red = new TableSession(restarted, redId);
            Assert.Equal("p2", (await red.Connect(roomId, "红队", token)).ActivationTurn);
        }

        await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(storage.DataPath, "tactable.db")
        }.ToString()))
        {
            await connection.OpenAsync(token);
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE rooms SET snapshot = json_remove(snapshot, '$.board.nextActivationSeat') WHERE id = $id";
            command.Parameters.AddWithValue("$id", roomId);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(token));
        }

        await using var upgraded = new TactableApp(storage.DataPath);
        await using var rejoined = new TableSession(upgraded, redId);
        Assert.Equal("p1", (await rejoined.Connect(roomId, "红队", token)).ActivationTurn);
    }

    [Fact]
    public async Task ThreeReselectionsAreOneUndoPointForBothSeats()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = timeout.Token;
        var room = await TableSession.Create(app.CreateClient(), ct);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红队", "p1", ct);
        await blue.Join(room, "蓝队", "p2", ct);
        var team = await CreateGroup(red, "p1", "p1-unit-1", ct);
        var reserve = await CreateGroup(red, "p1", "p1-unit-3", ct);
        var enemy = await CreateGroup(blue, "p2", "p2-unit-3", ct);
        for (var i = 0; i < 3; i++)
            await Deploy(red, team.FigureIds[i], i + 1, ct);
        await Deploy(blue, enemy.FigureIds[0], 5, ct);
        var before = await Deploy(red, reserve.FigureIds[0], 4, ct);
        var start = new { type = "activation.start", groupId = team.Id };
        var other = new { type = "activation.start", groupId = reserve.Id };
        var first = await red.Apply(start, ct);
        Assert.Equal([reserve.Id], Assert.Single(first.Action.Available, o => o.Type == "activation.start" && o.Reselect).TargetIds);
        Assert.DoesNotContain((await blue.View(v => v.Seq == first.Seq, ct)).Action.Available, o => o.Reselect);
        Assert.False((await red.Do(new { type = "activation.start", groupId = enemy.Id }, ct)).Ok);
        Assert.False((await blue.Do(new { type = "activation.start", groupId = enemy.Id }, ct)).Ok);
        Assert.Equal("requested", (await blue.Do(new { type = "undo", undoTargetId = before.UndoTarget!.Id }, ct)).UndoStatus);
        var pending = (await red.View(v => v.UndoRequest != null, ct)).UndoRequest!;
        var second = await red.Apply(new { type = "activation.figure", figureId = team.FigureIds[1] }, ct);
        Assert.Null(second.UndoRequest);
        Assert.Equal("expired", (await blue.View(v => v.Seq == second.Seq, ct)).UndoResult!.Status);
        Assert.False((await red.Do(new { type = "undo.answer", undoRequestId = pending.RequestId, accept = true }, ct)).Ok);
        Assert.Empty(second.Activation!.DoneFigureIds);
        var replacement = Assert.Single(second.Log.SelectMany(l => l.Changes ?? []), c => c.Event == "replace");
        Assert.Equal(first.Activation!.FigureId, replacement.From!.FigureId);
        Assert.Equal(team.FigureIds[1], replacement.To!.FigureId);
        Assert.Null(second.Action.Suspended);
        Assert.Equal(first.Seq + 1, second.Seq);
        await red.Apply(other, ct);
        var last = await red.Apply(start, ct);
        foreach (var view in new[] { last, await blue.View(v => v.Seq == last.Seq, ct) })
        {
            Assert.Null(view.UndoRequest);
            Assert.Equal(team.FigureIds[0], view.Activation!.FigureId);
            Assert.Equal(2, view.Activation.ActionsLeft);
            Assert.Equal(before.UndoPoints, view.UndoPoints.Skip(1));
            Assert.All(view.Log.Where(l => l.Seq >= first.Seq && l.Seq < last.Seq), l => Assert.True(l.Undone));
            Assert.Contains(view.Log, l => l.Seq == last.Seq && !l.Undone && l.Text.Contains("改由") && l.Text.Contains("行动"));
            Assert.All(view.Groups, g => Assert.Equal(0, g.ActivationsUsed));
        }
        var back = await red.Apply(new { type = "undo" }, ct);
        Assert.Null(back.Activation);
        Assert.Equal(before.UndoPoints, back.UndoPoints);
        await red.Apply(start, ct);
        var moved = await red.Apply(new { type = "action.move" }, ct);
        Assert.DoesNotContain(moved.Action.Available, o => o.Reselect);
        Assert.False((await red.Do(other, ct)).Ok);
        var waiting = await red.Apply(new { type = "activation.end" }, ct);
        var next = await red.Apply(new { type = "activation.figure", figureId = team.FigureIds[1] }, ct);
        Assert.Equal([team.FigureIds[2]], Assert.Single(next.Action.Available, o => o.Reselect).TargetIds);
        Assert.False((await red.Do(other, ct)).Ok);
        Assert.False((await red.Do(new { type = "activation.figure", figureId = team.FigureIds[0] }, ct)).Ok);
        var changed = await red.Apply(new { type = "activation.figure", figureId = team.FigureIds[2] }, ct);
        var nextOther = await blue.View(view => view.Seq == next.Seq, ct);
        var changedOther = await blue.View(view => view.Seq == changed.Seq, ct);
        foreach (var view in new[] { waiting, next, changed, nextOther, changedOther })
        {
            var pair = view.Log.Where(line => line.Seq == view.Seq).ToArray();
            Assert.Equal(2, pair.Length);
            Assert.NotEqual("", pair[0].Summary);
            Assert.Equal("", pair[1].Summary);
            Assert.Contains(view == waiting ? "激活结束" : "开始行动", pair[1].Text);
            if (view.Seq != waiting.Seq)
            {
                Assert.StartsWith(view.Seq == next.Seq ? "接着激活" : "改由", pair[0].Summary);
                Assert.EndsWith("（本组第 2/3 个）", pair[0].Summary);
                Assert.Contains(pair[1].Text.Split("开始行动")[0], pair[0].Summary);
            }
        }
        Assert.Equal([team.FigureIds[0]], changed.Activation!.DoneFigureIds);
        Assert.Equal(waiting.UndoPoints, changed.UndoPoints.Skip(1));
    }

    private static async Task<GroupView> CreateGroup(TableSession player, string owner, string unitDefId, CancellationToken token) =>
        (await player.Apply(new { type = "group.create", unitDefId, owner }, token)).Groups[^1];

    private static Task<TableView> Deploy(TableSession player, string figureId, int x, CancellationToken token) =>
        player.Apply(new { type = "figure.move", figureId, x, y = 1 }, token);
}

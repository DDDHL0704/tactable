using Microsoft.Data.Sqlite;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class UndoRangeTests
{
    [Fact]
    public async Task BothSeatsUndoFiveRollsOnceAndReplayTheSameFaces()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = timeout.Token;
        var room = await TableSession.Create(app.CreateClient(), ct);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", ct);
        await blue.Join(room, "蓝方", "p2", ct);
        var first = await red.Apply(new { type = "group.create", owner = "p1", unitDefId = "p1-unit-1" }, ct);

        async Task<TableView> RollFive()
        {
            var view = first;
            foreach (var actor in new[] { red, blue, red, blue, red })
                view = await actor.Apply(new { type = "dice.roll", dice = new[] { "strike", "aim", "guard" } }, ct);
            return view;
        }

        var rolled = await RollFive();
        Assert.Equal(new long[] { 6, 5, 4, 3, 2, 1 }, rolled.UndoPoints.Select(point => point.Seq));
        Assert.Equal(rolled.UndoTarget!.Id, rolled.UndoPoints[0].Id);
        var target = rolled.UndoPoints[4];
        Assert.Equal("requested", (await red.Do(new { type = "undo", undoTargetId = target.Id, rolled.Seq }, ct)).UndoStatus);
        var request = (await blue.View(view => view.UndoRequest != null, ct)).UndoRequest!;
        Assert.Equal(5, request.Steps);
        Assert.Equal(target.Seq, request.Seq);
        Assert.Contains("回到第 2 步之前", request.Summary);
        var accept = new { type = "undo.answer", undoRequestId = request.RequestId, accept = true };
        var back = await blue.Apply(accept, ct);
        Assert.False((await blue.Do(accept, ct)).Ok);
        Assert.Empty(back.Rolls);
        Assert.Equal(first.UndoTarget!.Id, Assert.Single(back.UndoPoints).Id);
        Assert.All(back.Log.Where(row => row.Seq is >= 2 and <= 6), row => Assert.True(row.Undone));
        Assert.Equal(6, back.Log[^1].UndoneSeq);
        Assert.Equal(2, back.Log[^1].UndoneToSeq);
        var accepted = await red.View(view => view.UndoResult?.Status == "accepted", ct);
        Assert.Equal(back.UndoPoints, accepted.UndoPoints);
        Assert.Equal("staleUndoTarget", (await red.Do(new { type = "undo", undoTargetId = target.Id }, ct)).Code);
        var replayed = await RollFive();
        Assert.Equal(rolled.Rolls.SelectMany(roll => roll.Dice), replayed.Rolls.SelectMany(roll => roll.Dice));
        var again = await red.Apply(new { type = "undo", undoTargetId = replayed.UndoPoints[4].Id }, ct);
        Assert.Empty(again.Rolls);
        var empty = await red.Apply(new { type = "undo" }, ct);
        Assert.Empty(empty.Groups);
        Assert.Empty(empty.UndoPoints);
        Assert.Null(empty.UndoTarget);
    }

    [Fact]
    public async Task ResolvingPendingChoiceExpiresRangeEvenAtSameSequence()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = timeout.Token;
        var room = await TableSession.Create(app.CreateClient(), ct, "campaign");
        await using var officer = new TableSession(app);
        await using var hero = new TableSession(app);
        await officer.Join(room, "守卫", "p1", ct);
        await hero.Join(room, "运输队", "p2", ct);
        var status = await officer.Apply(new { type = "round.end" }, ct);
        var ask = new { type = "round.statusDone", askConfirmation = true };
        var waiting = await officer.Apply(ask, ct);
        var undo = new { type = "undo", undoTargetId = status.UndoTarget!.Id };
        Assert.Equal("requested", (await hero.Do(undo, ct)).UndoStatus);
        var request = (await officer.View(view => view.UndoRequest != null, ct)).UndoRequest!;
        var resumed = await officer.Apply(new { type = "choice.resolve", choiceId = waiting.Action.Choice!.Id,
            optionId = "continue", waiting.Seq, requestId = Guid.NewGuid() }, ct);
        Assert.Equal(waiting.Seq, resumed.Seq);
        Assert.Null(resumed.UndoRequest);
        Assert.Equal("expired", (await hero.View(v => v.UndoResult != null, ct)).UndoResult!.Status);
        Assert.False((await officer.Do(new { type = "undo.answer", undoRequestId = request.RequestId, accept = true }, ct)).Ok);
        Assert.NotNull((await officer.Apply(ask, ct)).Action.Choice);
        var back = await hero.Apply(undo, ct);
        Assert.Null(back.Action.Choice);
        Assert.Empty(back.UndoPoints);
        Assert.Equal("activation", back.Phase);
        Assert.All(back.Log.Where(row => row.Seq >= status.Seq && row.Seq < back.Seq), row => Assert.True(row.Undone));
    }

    [Fact]
    public async Task SoloUndoUsesOnlyLastFiftyAndOldDatabaseUpgradesTwice()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = timeout.Token;
        await using var storage = new TactableApp();
        string room, player, dropped, oldest;
        await using (var app = new TactableApp(storage.DataPath))
        {
            room = await TableSession.Create(app.CreateClient(), ct);
            await using var red = new TableSession(app);
            player = red.PlayerId;
            await red.Join(room, "红队", "p1", ct);
            var roll = new { type = "dice.roll", dice = new[] { "strike" } };
            await red.Apply(roll, ct);
            await red.Apply(new { type = "undo" }, ct);
            var view = await red.Apply(roll, ct);
            dropped = view.UndoTarget!.Id;
            for (var i = 0; i < 50; i++)
                view = await red.Apply(roll, ct);
            Assert.Equal(50, view.UndoPoints.Length);
            Assert.Equal(4, view.UndoPoints[^1].Seq);
            oldest = view.UndoPoints[^1].Id;
        }

        using var db = new SqliteConnection($"Data Source={Path.Combine(storage.DataPath, "tactable.db")}");
        db.Open();
        using var sql = db.CreateCommand();
        // 还原旧表结构，保留真实操作生成的旧行和快照。
        sql.CommandText = "ALTER TABLE room_operations DROP COLUMN undone_to_seq";
        sql.ExecuteNonQuery();
        await using (var app = new TactableApp(storage.DataPath))
        {
            await using var red = new TableSession(app, player);
            await red.Connect(room, "红队", ct);
            Assert.Equal("staleUndoTarget", (await red.Do(new { type = "undo", undoTargetId = dropped }, ct)).Code);
            var back = await red.Apply(new { type = "undo", undoTargetId = oldest }, ct);
            Assert.Empty(back.UndoPoints);
            Assert.Single(back.Rolls);
        }
        await using var restarted = new TactableApp(storage.DataPath);
        await using var after = new TableSession(restarted, player);
        Assert.Single((await after.Connect(room, "红队", ct)).Rolls);
        sql.CommandText = "SELECT undone_seq, undone_to_seq FROM room_operations WHERE undone_seq IS NOT NULL ORDER BY seq";
        using var rows = sql.ExecuteReader();
        Assert.True(rows.Read());
        Assert.Equal(1, rows.GetInt64(0));
        Assert.True(rows.IsDBNull(1));
        Assert.True(rows.Read());
        Assert.Equal(53, rows.GetInt64(0));
        Assert.Equal(4, rows.GetInt64(1));
        Assert.False(rows.Read());
    }

    [Fact]
    public async Task PrivateRosterCannotCrossTheOtherSeatsLastChange()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = timeout.Token;
        var room = await TableSession.Create(app.CreateClient(), ct, freeSetup: false);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红队", "p1", ct);
        await blue.Join(room, "蓝队", "p2", ct);
        var add = new { type = "group.create", owner = "p1", unitDefId = "p1-unit-1" };
        var initial = await red.Apply(add, ct);
        await blue.Apply(new { type = "group.create", owner = "p2", unitDefId = "p2-unit-1" }, ct);
        var next = await red.Apply(add, ct);
        var latest = await red.Apply(new { type = "group.create", owner = "p1", unitDefId = "p1-unit-3" }, ct);
        Assert.Equal(2, latest.UndoPoints.Length);
        Assert.Empty((await blue.View(v => v.Seq == latest.Seq, ct)).UndoPoints);
        Assert.False((await red.Do(new { type = "undo", undoTargetId = initial.UndoTarget!.Id }, ct)).Ok);
        var back = await red.Apply(new { type = "undo", undoTargetId = next.UndoTarget!.Id }, ct);
        Assert.Single(back.Groups);
        Assert.Empty(back.UndoPoints);
        Assert.Single((await blue.View(v => v.Seq == back.Seq, ct)).Groups);
    }
}

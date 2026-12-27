using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class SkirmishScoringTests(TactableApp app) : IClassFixture<TactableApp>
{
    [Theory]
    [InlineData("group.setActivated")]
    [InlineData("activation.setActions")]
    [InlineData("tracker.adjust")]
    [InlineData("tracker.set")]
    public async Task BothSeatsSeeTheOptionalCorrectionReason(string type)
    {
        await using var game = new SkirmishOpeningTests.Game();
        await game.Join(await game.Demo());
        var group = await game.Group("p1", 3);
        if (type == "activation.setActions")
        {
            await game.Red.Apply(new { type = "figure.move", figureId = group.FigureIds.Single(), x = 1, y = 1 }, game.Token);
            await game.Red.Apply(new { type = "activation.start", groupId = group.Id }, game.Token);
        }
        const string reason = "补记上一轮结算";
        object change = type switch
        {
            "activation.setActions" => new { type, actionsLeft = 1, reason },
            "group.setActivated" => new { type, groupId = group.Id, activated = true, reason },
            "tracker.adjust" => new { type, trackerId = "vp-p1", delta = 1, reason },
            _ => new { type, trackerId = "vp-p1", value = 1, reason }
        };
        var red = await game.Red.Apply(change, game.Token);
        var blue = await game.Blue.View(v => v.Seq == red.Seq, game.Token);
        Assert.Single(red.Log, entry => entry.Seq == red.Seq && entry.Text.Contains(reason));
        Assert.Single(blue.Log, entry => entry.Seq == red.Seq && entry.Text.Contains(reason));
        var undo = await game.Red.Apply(new { type = "undo" }, game.Token);
        if (type == "activation.setActions")
        {
            Assert.Equal(1, red.Activation!.ActionsLeft);
            Assert.Equal(2, undo.Activation!.ActionsLeft);
        }
        else
            Assert.False(undo.Groups.Single().Activated);
        Assert.Equal(0, undo.Trackers.Single(t => t.Id == "vp-p1").Value);
    }

    [Theory]
    [InlineData(0, "elimination")]
    [InlineData(35, "points")]
    [InlineData(0, "elimination", true)]
    [InlineData(35, "points", true)]
    public async Task ScoresOnlyTheLastFigureAndUndoesTheResult(int initialScore, string reason, bool skipRound = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var room = await TableSession.Create(http, token);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红队", "p1", token);
        await blue.Join(room, "蓝队", "p2", token);
        var redTeam = await red.Apply(new { type = "group.create", owner = "p1", unitDefId = "p1-unit-3" }, token);
        await red.Apply(new { type = "figure.move", figureId = redTeam.Figures.Single().Id, x = 1, y = 1 }, token);
        var blueTeam = await blue.Apply(new { type = "group.create", owner = "p2", unitDefId = "p2-unit-1" }, token);
        var ids = blueTeam.Groups.Single(g => g.Owner == "p2").FigureIds;
        for (var i = 0; i < ids.Length; i++)
            await blue.Apply(new { type = "figure.move", figureId = ids[i], x = 2 + i, y = 1 }, token);
        if (initialScore > 0)
        {
            var extra = await blue.Apply(new { type = "group.create", owner = "p2", unitDefId = "p2-unit-3" }, token);
            var reserve = extra.Figures.Single(f => f.UnitDefId == "p2-unit-3");
            await blue.Apply(new { type = "figure.move", figureId = reserve.Id, x = 5, y = 1 }, token);
        }
        if (skipRound)
        {
            var next = await red.Apply(new { type = "round.end" }, token);
            Assert.Equal(2, next.Round);
            var original = await red.Apply(new { type = "undo" }, token);
            Assert.Contains(original.Action.Available, item => item.Type == "skirmish.setupComplete");
            await red.Apply(new { type = "round.end" }, token);
        }
        else if (initialScore == 0)
            await red.Apply(new { type = "skirmish.setupComplete" }, token);
        else
            await red.Apply(new { type = "activation.start", groupId = redTeam.Groups.Single().Id }, token);
        if (initialScore > 0)
            await red.Apply(new { type = "tracker.adjust", trackerId = "vp-p1", delta = initialScore }, token);

        static int Score(TableView v) => v.Trackers.Single(t => t.Id == "vp-p1").Value;
        foreach (var id in ids[..^1])
        {
            var partial = await blue.Apply(new { type = "figure.defeat", figureId = id }, token);
            Assert.Equal(initialScore, Score(partial));
            Assert.Null(partial.SkirmishResult);
        }

        var last = new { type = "figure.defeat", figureId = ids[^1] };
        var ended = await blue.Apply(last, token);
        Assert.Equal(initialScore + 5, Score(ended));
        Assert.Equal(new SkirmishResult("p1", reason, new(5, 0)), ended.SkirmishResult);
        Assert.Equal("ended", ended.Action.Phase);
        Assert.Empty(ended.Action.Available);
        Assert.Equal(ended.SkirmishResult, (await red.View(v => v.Seq == ended.Seq, token)).SkirmishResult);
        Assert.False((await red.Do(new { type = "round.end" }, token)).Ok);

        var undone = await blue.Apply(new { type = "undo" }, token);
        Assert.Null(undone.SkirmishResult);
        Assert.Equal(initialScore, Score(undone));
        Assert.Equal(initialScore + 5, Score(await blue.Apply(last, token)));
    }
}

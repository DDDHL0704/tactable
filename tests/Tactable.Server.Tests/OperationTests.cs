using System.Net.Http.Json;
using Tactable.Server.Content;

namespace Tactable.Server.Tests;

public sealed class OperationTests(TactableApp app) : IClassFixture<TactableApp>
{
    [Fact]
    public async Task UndoRequiresTheOtherSeatEvenAcrossReconnect()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        var room = await TableSession.Create(app.CreateClient(), token);
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var playerId = Guid.NewGuid().ToString();
        await using (var blue = new TableSession(app, playerId))
            await blue.Join(room, "蓝方", "p2", token);
        var start = await red.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        Assert.Equal("requested", (await red.Do(new { type = "undo" }, token)).UndoStatus);
        var pending = await red.View(v => v.UndoRequest != null, token);
        var request = pending.UndoRequest!;
        Assert.Single(pending.Groups);
        Assert.Equal(start.UndoTarget!.Id, request.TargetId);
        var yes = new { type = "undo.answer", undoRequestId = request.RequestId, accept = true };
        Assert.False((await red.Do(yes, token)).Ok);
        await using var blueAgain = new TableSession(app, playerId);
        Assert.Equal(request, (await blueAgain.Connect(room, "蓝方", token)).UndoRequest);
        Assert.False((await blueAgain.Do(new { type = "undo" }, token)).Ok);
        Assert.Equal("undone", (await blueAgain.Do(yes, token)).UndoStatus);
        var back = await red.View(v => v.UndoResult?.Status == "accepted", token);
        Assert.Empty(back.Groups);
        Assert.Null((await blueAgain.View(v => v.Seq == back.Seq, token)).UndoResult);
        Assert.False((await blueAgain.Do(yes, token)).Ok);
    }

    [Theory]
    [InlineData("declined")]
    [InlineData("cancelled")]
    [InlineData("expired")]
    public async Task UnacceptedRequestLeavesTheStepIntact(string outcome)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        var room = await TableSession.Create(app.CreateClient(), token);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var create = new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" };
        await red.Apply(create, token);
        Assert.Equal("requested", (await red.Do(new { type = "undo" }, token)).UndoStatus);
        var request = (await blue.View(v => v.UndoRequest != null, token)).UndoRequest!;
        var undoRequestId = request.RequestId;
        if (outcome == "declined")
            Assert.Equal(outcome, (await blue.Do(new { type = "undo.answer", undoRequestId, accept = false }, token)).UndoStatus);
        else if (outcome == "cancelled")
            Assert.Equal(outcome, (await red.Do(new { type = "undo.cancel", undoRequestId }, token)).UndoStatus);
        else
            Assert.True((await red.Do(create, token)).Ok);
        var kept = await red.View(v => v.UndoResult?.Status == outcome, token);
        Assert.Null(kept.UndoRequest);
        Assert.NotEmpty(kept.Groups);
        Assert.False((await blue.Do(new { type = "undo.answer", undoRequestId, accept = true }, token)).Ok);
        Assert.Null((await red.Apply(create, token)).UndoResult);
    }

    [Theory]
    [InlineData("  巡线队\t", "  急救箱\t", "巡线队", "急救箱")]
    [InlineData(null, null, "Patrol", "Crate")]
    [InlineData(" \t ", "　", "Patrol", "Crate")]
    public async Task NewGroupAndTokenLabelsAndLogsPreferChineseNames(
        string? unitZh, string? tokenZh, string unitLabel, string tokenLabel)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var unit = demo.Units[0] with { Name = "Patrol", NameZh = unitZh };
        var tokenDef = demo.Tokens[0] with { Name = "Crate", NameZh = tokenZh };
        var package = demo with
        {
            Id = "localized-table",
            Units = [unit],
            Tokens = [tokenDef, .. demo.Tokens.Skip(1)]
        };
        using var saved = await http.PutAsJsonAsync("/api/packages/localized-table", package, token);
        saved.EnsureSuccessStatusCode();

        var roomId = await TableSession.Create(http, token, packageId: package.Id);
        await using var red = new TableSession(app);
        var initial = await red.Join(roomId, "小红", "p1", token);
        var scenarioTokens = initial.Tokens.Where(item => item.DefId == tokenDef.Id).ToArray();
        Assert.NotEmpty(scenarioTokens);
        Assert.All(scenarioTokens, item => Assert.Equal(tokenLabel, item.Label));

        var created = await red.Apply(new { type = "group.create", unitDefId = unit.Id, owner = "p1" }, token);
        Assert.Equal(unitLabel, Assert.Single(created.Groups).Label);
        Assert.Equal(Enumerable.Range(1, unit.Figures).Select(index => $"{unitLabel} {index}"),
            created.Figures.Select(figure => figure.Label));
        Assert.Equal($"红方 建立部署组 {unitLabel}，共 {unit.Figures} 个棋子", created.Log[^1].Text);

        var placed = await red.Apply(new { type = "token.place", defId = tokenDef.Id, x = 0, y = 0 }, token);
        Assert.Equal(tokenLabel, Assert.Single(placed.Tokens, item => item.X == 0 && item.Y == 0).Label);
        Assert.Equal($"红方 放置 {tokenLabel}", placed.Log[^1].Text);

        var tokenId = placed.Tokens.Single(item => item.X == 0 && item.Y == 0).Id;
        var moved = await red.Apply(new { type = "token.move", tokenId, x = 1, y = 2 }, token);
        Assert.Equal($"红方 移动 {tokenLabel}", moved.Log[^1].Text);

        var custom = await red.Apply(new { type = "token.place", defId = tokenDef.Id, label = "备用物资", x = 0, y = 1 }, token);
        Assert.Equal("备用物资", Assert.Single(custom.Tokens, item => item.X == 0 && item.Y == 1).Label);
    }

    [Fact]
    public async Task LogsLocalizeStatesDiceAndPublicCards()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var condition = demo.Conditions[0] with { Name = "Resting", NameZh = "休整" };
        var die = demo.Dice[0] with { Name = "Scout Die", NameZh = "侦察骰" };
        var card = demo.Cards[0] with { Name = "Rations", NameZh = "口粮" };
        var package = demo with
        {
            Id = "localized-log",
            Conditions = [condition],
            Dice = [die, .. demo.Dice.Skip(1)],
            Cards = [card]
        };
        using var saved = await http.PutAsJsonAsync("/api/packages/localized-log", package, token);
        saved.EnsureSuccessStatusCode();

        var roomId = await TableSession.Create(http, token, packageId: package.Id);
        await using var red = new TableSession(app);
        await red.Join(roomId, "小红", "p1", token);
        var created = await red.Apply(new { type = "group.create", unitDefId = demo.Units[0].Id, owner = "p1" }, token);
        var figure = created.Figures[0];
        var figureId = figure.Id;
        await red.Apply(new { type = "figure.adjust", figureId, conditionsAdd = new[] { "自填状态" } }, token);
        var adjusted = await red.Apply(new
        {
            type = "figure.adjust", figureId,
            conditionsAdd = new[] { condition.Id }, conditionsRemove = new[] { "自填状态", "未添加的状态" }
        }, token);
        Assert.Equal(condition.Id, Assert.Single(adjusted.Figures[0].Conditions));
        Assert.Equal($"红方 调整 {figure.Label}，添加状态 休整，移除状态 自填状态", adjusted.Log[^1].Text);

        var rolled = await red.Apply(new { type = "dice.roll", dice = new[] { die.Id } }, token);
        Assert.Contains("侦察骰 第", rolled.Log[^1].Text);

        await red.Apply(new { type = "card.add", defId = card.Id, zoneId = "p1-deck" }, token);
        var drawn = await red.Apply(new { type = "card.draw", fromZoneId = "p1-deck", toZoneId = "p1-hand", count = 1 }, token);
        Assert.DoesNotContain(drawn.Log, entry => entry.Text.Contains("口粮") || entry.Text.Contains("Rations"));
        var cardId = Assert.Single(drawn.Zones.Single(zone => zone.Id == "p1-hand").Cards).Id;
        var faceDown = await red.Apply(new { type = "card.move", cardId, toZoneId = "p1-play", faceUp = false }, token);
        Assert.Equal("红方 从 手牌 移动 1 张牌 到 场上", faceDown.Log[^1].Text);
        var revealed = await red.Apply(new { type = "card.move", cardId, toZoneId = "p1-discard" }, token);
        Assert.Equal("红方 从 场上 移动 口粮 到 弃牌堆", revealed.Log[^1].Text);
    }

    [Fact]
    public async Task FigureAdjustmentLogsOnlyChangedValues()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var roomId = await TableSession.Create(http, token);
        await using var red = new TableSession(app);
        await red.Join(roomId, "小红", "p1", token);
        var created = await red.Apply(new { type = "group.create", unitDefId = demo.Units[0].Id, owner = "p1" }, token);
        var figure = created.Figures[0];
        var figureId = figure.Id;
        var logPrefix = $"红方 调整 {figure.Label}";
        var unchanged = await red.Do(new { type = "figure.adjust", figureId, damage = -1 }, token);
        Assert.False(unchanged.Ok);
        Assert.Equal("noChange", unchanged.Code);

        var fatigued = await red.Apply(new { type = "figure.adjust", figureId, damage = -1, strain = 1 }, token);
        Assert.Equal(created.Seq + 1, fatigued.Seq);
        Assert.Equal($"{logPrefix}，疲劳 0 → 1", fatigued.Log[^1].Text);

        var wounded = await red.Apply(new { type = "figure.adjust", figureId, flags = new { wounded = true, withdrawn = false } }, token);
        Assert.Equal($"{logPrefix}，负伤", wounded.Log[^1].Text);

        var withdrawn = await red.Apply(new { type = "figure.adjust", figureId, damage = 2,
            flags = new { wounded = true, withdrawn = true, marked = true } }, token);
        var hurt = Assert.Single(withdrawn.Log[^1].Changes!, change => change.Kind == "damage");
        Assert.Equal(3, hurt.HpBefore);
        Assert.Equal(1, hurt.HpAfter);
        Assert.Contains("生命3→1", withdrawn.Log[^1].Summary);
        Assert.Equal($"{logPrefix}，伤害 0 → 2，退出任务，标记 marked=True", withdrawn.Log[^1].Text);

        var restored = await red.Apply(new { type = "figure.adjust", figureId,
            flags = new { wounded = false, withdrawn = false, marked = true } }, token);
        Assert.Equal($"{logPrefix}，取消负伤，取消退出任务", restored.Log[^1].Text);
    }

    [Fact]
    public async Task HandsAndDecksStayPrivateAndUndoRestoresBothViews()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var roomId = await TableSession.Create(http, token);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        var initial = await red.Join(roomId, "小红", "p1", token);
        Assert.NotEqual(red.PlayerId, initial.Seats["p1"].PlayerId);
        await blue.Join(roomId, "小蓝", "p2", token);

        var added = await red.Apply(new { type = "card.add", defId = "p1-card-01", zoneId = "p1-deck" }, token);
        Assert.Null(Assert.Single(added.Zones.Single(zone => zone.Id == "p1-deck").Cards).DefId);
        var drawn = await red.Apply(new { type = "card.draw", fromZoneId = "p1-deck", toZoneId = "p1-hand", count = 1 }, token);
        var card = Assert.Single(drawn.Zones.Single(zone => zone.Id == "p1-hand").Cards);
        Assert.Equal("p1-card-01", card.DefId);
        var otherView = await blue.View(view => view.Seq == drawn.Seq, token);
        var hidden = Assert.Single(otherView.Zones.Single(zone => zone.Id == "p1-hand").Cards);
        Assert.Null(hidden.DefId);
        Assert.NotEqual(card.Id, hidden.Id);
        Assert.False((await blue.Do(new { type = "card.move", cardId = card.Id, toZoneId = "p2-play" }, token)).Ok);

        var undone = await blue.Apply(new { type = "undo" }, token);
        var redUndone = await red.View(view => view.Seq == undone.Seq, token);
        Assert.Equal(0, redUndone.Zones.Single(zone => zone.Id == "p1-hand").Count);
        Assert.Equal(1, redUndone.Zones.Single(zone => zone.Id == "p1-deck").Count);
        Assert.True(redUndone.Log.Single(entry => entry.Seq == drawn.Seq).Undone);
    }

    [Fact]
    public async Task CanUndoFiftyOperations()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var roomId = await TableSession.Create(http, token);
        await using var red = new TableSession(app);
        await red.Join(roomId, "小红", "p1", token);
        var created = await red.Apply(new { type = "tracker.create", name = "测试计数", value = 0 }, token);
        var trackerId = created.Trackers.Single(tracker => tracker.Name == "测试计数").Id;

        for (var i = 0; i < 50; i++)
            Assert.True((await red.Do(new { type = "tracker.adjust", trackerId, delta = 1 }, token)).Ok);
        for (var i = 0; i < 49; i++)
            Assert.True((await red.Do(new { type = "undo" }, token)).Ok);
        var last = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(0, last.Trackers.Single(tracker => tracker.Id == trackerId).Value);
        Assert.Equal(50, last.Log.Count(entry => entry.Undone));
        Assert.False((await red.Do(new { type = "undo" }, token)).Ok);
    }
}

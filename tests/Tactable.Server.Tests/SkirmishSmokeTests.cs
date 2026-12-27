using System.Net.Http.Json;
using Tactable.Server.Content;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class SkirmishSmokeTests
{
    [Fact]
    public async Task TwoPlayersFinishDemoSkirmishAfterServerRestart()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var redPlayer = Guid.NewGuid().ToString();
        var bluePlayer = Guid.NewGuid().ToString();
        string roomId;
        string secondGuard;
        long savedSeq;

        await using (var server = new TactableApp(storage.DataPath))
        {
            using var http = server.CreateClient();
            var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
            roomId = await TableSession.Create(http, token);
            await using var red = new TableSession(server, redPlayer);
            await using var blue = new TableSession(server, bluePlayer);
            await red.Join(roomId, "小红", "p1", token);
            await blue.Join(roomId, "小蓝", "p2", token);

            var redFigures = await SetUpSide(red, package, "p1", 0, token);
            var blueFigures = await SetUpSide(blue, package, "p2", 10, token);
            var attacker = redFigures[0].Id;
            secondGuard = redFigures[1].Id;
            var transport = blueFigures[^1];
            await Move(red, attacker, 4, 2, token);
            await Move(red, secondGuard, 7, 5, token);
            await Move(blue, transport.Id, 2, 2, token);

            var view = await red.Apply(new { type = "attack.roll", attackerFigureId = attacker, targetFigureId = transport.Id,
                attackDice = new[] { "strike", "aim" }, defenseDice = new[] { "guard" } }, token);
            var roll = Assert.Single(view.Rolls);
            Assert.Equal(1, roll.Measure!.Distance);
            Assert.True(roll.Measure.Los);
            Assert.All(roll.Dice, die => Assert.InRange(die.Face, 0, 5));

            // 演示双方手动决定防护骰无效，并将额外伤害补到足以击败运输机。
            var rollId = roll.Id;
            await red.Apply(new { type = "roll.reroll", rollId, dieIndex = 0 }, token);
            await red.Apply(new { type = "roll.removeDie", rollId, dieIndex = 2 }, token);
            var unit = package.Units.Single(unit => unit.Id == transport.UnitDefId);
            await red.Apply(new { type = "roll.modify", rollId, damage = unit.Health, note = "手动追加演示伤害" }, token);
            view = await red.Apply(new { type = "attack.apply", rollId }, token);
            Assert.True(view.Figures.Single(figure => figure.Id == transport.Id).Damage >= unit.Health);
            await blue.Apply(new { type = "figure.defeat", figureId = transport.Id }, token);
            await AddRedScore(red, unit.Cost, token);
            await FinishRound(red, 6, token);
            view = await FinishRound(blue, 6, token);
            Assert.Equal(19, RedScore(view));
            savedSeq = view.Seq;
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var returnedRed = new TableSession(restarted, redPlayer);
        await using var returnedBlue = new TableSession(restarted, bluePlayer);
        var redView = await returnedRed.Connect(roomId, "小红", token);
        var blueView = await returnedBlue.Connect(roomId, "小蓝", token);
        Assert.Equal("p1", redView.You);
        Assert.Equal("p2", blueView.You);
        Assert.Equal(savedSeq, blueView.Seq);
        Assert.Equal(3, blueView.Round);
        Assert.Equal(19, RedScore(blueView));
        Assert.Equal(8, blueView.Groups.Count);
        Assert.True(Assert.Single(blueView.Rolls).Applied);
        Assert.Contains(blueView.Log, entry => entry.Text.Contains("重掷"));
        Assert.Null(Assert.Single(blueView.Figures, figure => figure.Defeated).X);
        Assert.All(redView.Zones.Single(zone => zone.Id == "p1-hand").Cards, card => Assert.NotNull(card.DefId));
        var hidden = blueView.Zones.Single(zone => zone.Id == "p1-hand");
        Assert.Equal(5, hidden.Count); // 起手打出一张后剩三张，两次轮末各抽一张。
        Assert.All(hidden.Cards, card => Assert.Null(card.DefId));

        // 每个无人争夺的补给箱每回合 3 分。最后一回合只保留一个箱点。
        await FinishRound(returnedRed, 6, token);
        await FinishRound(returnedBlue, 6, token);
        await FinishRound(returnedRed, 6, token);
        await Move(returnedRed, secondGuard, 7, 3, token);
        blueView = await AddRedScore(returnedBlue, 3, token);
        redView = await returnedRed.View(view => view.Seq == blueView.Seq, token);
        Assert.Equal(40, RedScore(redView));
        Assert.Equal(40, RedScore(blueView));
        Assert.Equal(0, blueView.Trackers.Single(tracker => tracker.Id == "vp-p2").Value);
        Assert.Equal(6, blueView.Round);
        Assert.True(blueView.SkirmishResult is { Winner: "p1", Reason: "points", DefeatedCosts: not null });
        Assert.False((await returnedBlue.Do(new { type = "round.end" }, token)).Ok);
    }

    private static async Task<List<FigureView>> SetUpSide(TableSession session, PackageDef package,
        string seat, int x, CancellationToken token)
    {
        var deployed = new List<FigureView>();
        foreach (var unit in package.Units.Where(unit => unit.Side == seat))
        {
            var view = await session.Apply(new { type = "group.create", unitDefId = unit.Id, owner = seat }, token);
            var figure = view.Figures.First(figure => figure.Owner == seat && figure.UnitDefId == unit.Id);
            await Move(session, figure.Id, x, 3 + deployed.Count, token);
            deployed.Add(figure);
        }

        foreach (var card in package.Cards.Where(card => card.Side == seat))
        {
            await session.Apply(new { type = "card.add", defId = card.Id, zoneId = $"{seat}-deck" }, token);
        }

        await session.Apply(new { type = "card.shuffle", zoneId = $"{seat}-deck" }, token);
        var drawn = await session.Apply(new { type = "card.draw", fromZoneId = $"{seat}-deck",
            toZoneId = $"{seat}-hand", count = 4 }, token);
        var hand = drawn.Zones.Single(zone => zone.Id == $"{seat}-hand");
        Assert.Equal(4, hand.Count);
        var played = await session.Apply(new { type = "card.move", cardId = hand.Cards[0].Id,
            toZoneId = $"{seat}-play" }, token);
        Assert.NotNull(Assert.Single(played.Zones.Single(zone => zone.Id == $"{seat}-play").Cards).DefId);
        return deployed;
    }

    private static Task<TableView> Move(TableSession player, string figureId, int x, int y, CancellationToken token) =>
        player.Apply(new { type = "figure.move", figureId, x, y, reason = "布置测试棋子" }, token);

    private static Task<TableView> AddRedScore(TableSession player, int delta, CancellationToken token) =>
        player.Apply(new { type = "tracker.adjust", trackerId = "vp-p1", delta }, token);

    private static int RedScore(TableView view) => view.Trackers.Single(tracker => tracker.Id == "vp-p1").Value;

    private static async Task<TableView> FinishRound(TableSession player, int points, CancellationToken token)
    {
        await AddRedScore(player, points, token);
        return await player.Apply(new { type = "round.end" }, token);
    }
}

using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class SkirmishRoundTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpeningDrawAndControlledTerminalsRespectPrivacyAndUndo(bool implicitSetup)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var package = demo with
        {
            Id = "draw-test",
            Tokens = [.. demo.Tokens, new("panel", "装置", null, null) { Kind = "terminal" },
                new("terminal", "终端", null, null)]
        };
        using var result = await http.PutAsJsonAsync("/api/packages/draw-test", package, token);
        Assert.True(result.IsSuccessStatusCode, await result.Content.ReadAsStringAsync(token));
        var room = await TableSession.Create(http, token, packageId: package.Id);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红队", "p1", token);
        await blue.Join(room, "蓝队", "p2", token);
        var a = await Place(red, "p1", "3", 5, 3, token);
        var b = await Place(blue, "p2", "3", 6, 3, token);
        await Place(red, "p1", "4", 3, 3, token);
        // 同格和相邻的友军只算一次。墙后的敌军不争夺，双方都相邻则无人控制。
        await red.Apply(new { type = "token.place", defId = "panel", x = 5, y = 3 }, token);
        await red.Apply(new { type = "token.place", defId = "terminal", x = 4, y = 4 }, token);
        await red.Apply(new { type = "token.place", defId = "terminal", x = 5, y = 2 }, token);
        await red.Apply(new { type = "token.place", defId = "terminal", x = 4, y = 2, faceUp = false }, token);
        await red.Apply(new { type = "token.place", defId = "terminal", x = 7, y = 3 }, token);
        foreach (var card in package.Cards.Where(c => c.Side == "p1"))
            await red.Apply(new { type = "card.add", defId = card.Id, zoneId = "p1-deck" }, token);
        await blue.Apply(new { type = "card.add", defId = "p2-card-01", zoneId = "p2-deck", count = 2 }, token);
        await blue.Apply(new { type = "card.draw", fromZoneId = "p2-deck", toZoneId = "p2-hand", count = 1 }, token);
        var discarded = await blue.Apply(new { type = "card.add", defId = "p2-card-02", zoneId = "p2-discard" }, token);
        var discardId = Assert.Single(Zone(discarded, "p2-discard").Cards).Id;

        var start = new { type = "activation.start", groupId = a.Id };
        var opening = implicitSetup ? await red.Apply(start, token)
            : await red.Apply(new { type = "skirmish.setupComplete" }, token);
        Assert.Equal(3, Zone(opening, "p1-hand").Count);
        Assert.Equal(1, Zone(opening, "p2-hand").Count);
        Assert.Equal(12, Zone(opening, "p1-deck").Count);
        if (!implicitSetup)
            await red.Apply(start, token);
        await red.Apply(new { type = "activation.end" }, token);
        await blue.Apply(new { type = "activation.start", groupId = b.Id }, token);
        await blue.Apply(new { type = "activation.end" }, token);
        await red.Apply(new { type = "activation.start", groupId = opening.Groups[^1].Id }, token);
        var status = await red.Apply(new { type = "activation.end" }, token);
        Assert.Equal("status", status.Phase);
        Assert.Equal(3, Zone(status, "p1-hand").Count);
        var next = await red.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal(6, Zone(next, "p1-hand").Count);
        Assert.All(Zone(next, "p1-hand").Cards, card => Assert.NotNull(card.DefId));
        var opponent = await blue.View(v => v.Seq == next.Seq, token);
        Assert.All(Zone(opponent, "p1-hand").Cards, card => Assert.Null(card.DefId));
        Assert.Empty(Zone(next, "p2-deck").Cards);
        Assert.Equal(2, Zone(next, "p2-hand").Count);
        AssertUnshuffled(opponent);
        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(3, Zone(undone, "p1-hand").Count);
        Assert.Equal(1, Zone(undone, "p2-deck").Count);
        var replay = await red.Apply(new { type = "round.end" }, token);
        Assert.Equal(Zone(next, "p1-hand").Cards.Select(c => c.Id), Zone(replay, "p1-hand").Cards.Select(c => c.Id));
        var another = await blue.Apply(new { type = "round.end" }, token);
        Assert.Equal(next.Round + 1, another.Round);
        AssertUnshuffled(another);

        void AssertUnshuffled(TableView view)
        {
            Assert.Empty(Zone(view, "p2-deck").Cards);
            Assert.Equal(discardId, Assert.Single(Zone(view, "p2-discard").Cards).Id);
            var hand = Zone(view, "p2-hand").Cards;
            Assert.Equal(2, hand.Length);
            Assert.All(hand, card => Assert.Equal("p2-card-01", card.DefId));
        }
    }

    [Theory]
    [InlineData("keep", 2, 0, "p1")]
    [InlineData("remove", 2, 0, "p1")]
    [InlineData("undo", 2, 0, "p2")]
    [InlineData("none", 1, 0, "p2")]
    [InlineData("none", 0, 0, "p1")]
    public async Task EqualPointsUseDefeatedCostThenLiveDamageThenInitiative(
        string defeat, int redDamage, int blueDamage, string winner)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var redPlayer = Guid.NewGuid().ToString();
        string room;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
            var package = PointsPackage(demo);
            using var result = await http.PutAsJsonAsync("/api/packages/points-test", package, token);
            Assert.True(result.IsSuccessStatusCode, await result.Content.ReadAsStringAsync(token));
            room = await TableSession.Create(http, token, packageId: package.Id);
            await using var red = new TableSession(app, redPlayer);
            await using var blue = new TableSession(app);
            await red.Join(room, "红队", "p1", token);
            await blue.Join(room, "蓝队", "p2", token);
            var a = await Place(red, "p1", "3", 1, 1, token);
            var b = await Place(blue, "p2", "3", 3, 1, token);
            var extra = await Place(blue, "p2", "4", 4, 1, token);
            await red.Apply(new { type = "skirmish.setupComplete" }, token);
            if (defeat != "none")
            {
                var scored = await blue.Apply(new { type = "figure.defeat", figureId = extra.FigureIds[0] }, token);
                Assert.Equal(7, scored.Trackers.Single(t => t.Id == "vp-p1").Value);
                if (defeat == "undo")
                    await blue.Apply(new { type = "undo" }, token);
                if (defeat is "remove" or "undo")
                    await blue.Apply(new { type = "group.remove", groupId = extra.Id }, token);
            }
            if (redDamage > 0)
                await red.Apply(new { type = "figure.adjust", figureId = a.FigureIds[0], damage = redDamage }, token);
            if (blueDamage > 0)
                await blue.Apply(new { type = "figure.adjust", figureId = b.FigureIds[0], damage = blueDamage }, token);
            await red.Apply(new { type = "tracker.adjust", trackerId = "vp-p1", delta = defeat is "keep" or "remove" ? 32 : 39 }, token);
            await blue.Apply(new { type = "tracker.adjust", trackerId = "vp-p2", delta = 39 }, token);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var returned = new TableSession(restarted, redPlayer);
        await returned.Connect(room, "红队", token);
        var ended = await returned.Apply(new { type = "round.end" }, token);
        Assert.All(ended.Trackers, tracker => Assert.Equal(40, tracker.Value));
        Assert.Equal(new SkirmishResult(winner, "points", new(defeat is "keep" or "remove" ? 7 : 0, 0)), ended.SkirmishResult);
        if (defeat == "remove")
            Assert.Contains(ended.Log, entry => entry.Text.Contains("击败费用 7 比 0"));
        Assert.Equal(1, ended.Round);
        Assert.Equal("p1", ended.Initiative);
        Assert.Null((await returned.Apply(new { type = "undo" }, token)).SkirmishResult);
    }

    [Fact]
    public async Task LegacySetupRestoresDefeatedCostExactlyOnceAcrossRestart()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        string room;
        var player = Guid.NewGuid().ToString();
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
            var package = PointsPackage(demo);
            using var result = await http.PutAsJsonAsync($"/api/packages/{package.Id}", package, token);
            result.EnsureSuccessStatusCode();
            room = await TableSession.Create(http, token, packageId: package.Id);
            // 63b37fe2 演示房间的原始桌面。蓝方保留一支全灭组，红方在场伤害较多。
            using var snapshot = typeof(SkirmishRoundTests).Assembly.GetManifestResourceStream(
                "Tactable.Server.Tests.Fixtures.skirmish-before-costs.json")!;
            var board = (await JsonSerializer.DeserializeAsync<BoardState>(snapshot, Database.Json, token))!;
            Assert.True(board.SkirmishSetupCompleted);
            Assert.Null(board.SkirmishDefeatedCosts);
            Assert.All(board.Trackers, tracker => Assert.Equal(39, tracker.Value));
            var store = app.Services.GetRequiredService<RoomStore>();
            store.Save(Assert.Single(store.LoadActive()) with { Board = board });
        }

        await using (var upgraded = new TactableApp(storage.DataPath))
        {
            await using var red = new TableSession(upgraded, player);
            var before = await red.Join(room, "红队", "p1", token);
            var ended = await red.Apply(new { type = "round.end" }, token);
            CheckTie(ended);
            await red.Apply(new { type = "undo" }, token);
            var survivor = Assert.Single(before.Figures, figure => figure.Owner == "p1");
            var adjusted = await red.Apply(new { type = "figure.adjust", figureId = survivor.Id, damage = 1 }, token);
            Assert.All(adjusted.Trackers, tracker => Assert.Equal(39, tracker.Value));
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var returned = new TableSession(restarted, player);
        await returned.Connect(room, "红队", token);
        var saved = Assert.Single(restarted.Services.GetRequiredService<RoomStore>().LoadActive());
        Assert.Equal(7, saved.Board.SkirmishDefeatedCosts!["p1"]);
        Assert.Equal(0, saved.Board.SkirmishDefeatedCosts["p2"]);
        CheckTie(await returned.Apply(new { type = "round.end" }, token));

        static void CheckTie(TableView view)
        {
            Assert.All(view.Trackers, tracker => Assert.Equal(40, tracker.Value));
            Assert.Equal(new SkirmishResult("p1", "points", new(7, 0)), view.SkirmishResult);
            Assert.Contains(view.Log, entry => entry.Seq == view.Seq && entry.Text.Contains("击败费用 7 比 0"));
        }
    }

    private static PackageDef PointsPackage(PackageDef demo)
    {
        static EffectOp Score(string seat) => JsonSerializer.Deserialize<EffectOp>(
            $$"""{"type":"resource","target":"{{seat}}","resourceId":"vp-{{seat}}","delta":1}""", Database.Json)!;
        return demo with
        {
            Id = "points-test",
            Effects = [new("award", 1, new("unit", "p1-unit-3"), "triggered", [RuleTiming.RoundEnd],
                [Score("p1"), Score("p2")])]
        };
    }

    [Fact]
    public async Task PassCountsReadyGroupsAndKeepsTheirActivations()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await TableSession.Create(http, token);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红队", "p1", token);
        await blue.Join(room, "蓝队", "p2", token);
        await Place(red, "p1", "3", 1, 1, token);
        var first = await Place(blue, "p2", "3", 3, 1, token);
        await Place(blue, "p2", "4", 4, 1, token);
        var view = await red.Apply(new { type = "skirmish.setupComplete" }, token);
        Assert.Contains(view.Action.Available, a => a.Type == "activation.pass" && a.Enabled);
        var pass = new { type = "activation.pass" };
        Assert.False((await blue.Do(pass, token)).Ok);
        var passed = await red.Apply(pass, token);
        Assert.Equal("p2", passed.ActivationTurn);
        Assert.Equal("红方 让过，轮到蓝方激活", passed.Log[^1].Text);
        Assert.All(passed.Groups, group => Assert.False(group.Activated));
        Assert.Equal("p1", (await red.Apply(new { type = "undo" }, token)).ActivationTurn);
        await red.Apply(pass, token);
        await blue.Apply(new { type = "activation.start", groupId = first.Id }, token);
        var end = await blue.Apply(new { type = "activation.end" }, token);
        var tied = await red.View(v => v.Seq == end.Seq, token);
        Assert.Equal("p1", tied.ActivationTurn);
        Assert.DoesNotContain(tied.Action.Available, a => a.Type == "activation.pass");
        Assert.False((await red.Do(pass, token)).Ok);
    }

    [Fact]
    public async Task RoundEndResolvesMissionThenInitiativeSeatBeforeOtherSeat()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        static EffectDef Award(string id, string kind, string source, string text) =>
            new(id, 1, new(kind, source), "triggered", [RuleTiming.RoundEnd],
                [JsonSerializer.Deserialize<EffectOp>("""{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""", Database.Json)!])
                { LogZh = text };
        var package = demo with
        {
            Id = "order-test",
            Effects = [Award("red", "unit", "p1-unit-3", "红方计分"), Award("blue", "unit", "p2-unit-3", "蓝方计分"),
                Award("both", "scenario", "supplies", "任务计分")]
        };
        using var result = await http.PutAsJsonAsync("/api/packages/order-test", package, token);
        Assert.True(result.IsSuccessStatusCode, await result.Content.ReadAsStringAsync(token));
        var room = await TableSession.Create(http, token, packageId: package.Id);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红队", "p1", token);
        await blue.Join(room, "蓝队", "p2", token);
        await Place(red, "p1", "3", 1, 1, token);
        await Place(blue, "p2", "3", 3, 1, token);
        await red.Apply(new { type = "skirmish.setupComplete" }, token);
        await red.Apply(new { type = "round.end" }, token);
        var resultView = await blue.Apply(new { type = "round.end" }, token);
        var logs = resultView.Log.Where(entry => entry.Seq == resultView.Seq && entry.Text.Contains("计分")).ToArray();
        Assert.Collection(logs, entry => Assert.Contains("任务计分", entry.Text),
            entry => Assert.Contains("蓝方计分", entry.Text), entry => Assert.Contains("红方计分", entry.Text));
    }

    private static ZoneView Zone(TableView view, string id) => view.Zones.Single(z => z.Id == id);

    private static async Task<GroupView> Place(TableSession player, string owner, string unit, int x, int y, CancellationToken token)
    {
        var created = await player.Apply(new { type = "group.create", owner, unitDefId = $"{owner}-unit-{unit}" }, token);
        var group = created.Groups[^1];
        await player.Apply(new { type = "figure.move", figureId = group.FigureIds[0], x, y }, token);
        return group;
    }
}

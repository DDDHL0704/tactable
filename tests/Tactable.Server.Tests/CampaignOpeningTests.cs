using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Tactable.Server.Table;
using PreparationGame = Tactable.Server.Tests.CampaignAgendaTests.PreparationGame;

namespace Tactable.Server.Tests;

public sealed class CampaignOpeningTests
{
    [Fact]
    public async Task OldOpeningChoiceRestoresOnlyMissingTotalsFromTheRoomPackage()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        string room, player;
        OpenGroupCandidate[] original;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var package = await StoryDataTests.StoryPackage(http);
            var setup = package["scenarios"]![0]!["script"]!["setup"]!;
            setup["openGroupCount"] = 2;
            setup["sharedOpenSlotLimits"] = JsonNode.Parse("""{"p1-unit-1":2}""");
            var units = package["units"]!.AsArray().ToDictionary(u => (string)u!["id"]!, u => u!);
            units["p1-unit-2"]["deploymentCopies"] = 3;
            units["p1-unit-4"]["openGroupEligible"] = false;
            using var imported = await StoryDataTests.Import(http, package);
            imported.EnsureSuccessStatusCode();
            await using var hero = new TableSession(app);
            await using var officer = new TableSession(app);
            player = officer.PlayerId;
            room = await StoryEngineTests.Start(http, hero.PlayerId, token);
            await hero.Connect(room, "英雄方", token);
            var view = await officer.Join(room, "指挥官方", "p1", token);
            original = view.Action.Choice!.OpenGroups!.Candidates;
            Assert.Equal([2, 3, 1], original.Select(c => c.Total));
            Assert.Equal([1, 3, 1], original.Select(c => c.Remaining));
        }

        // 升级前的待选只存了候选、剩余数和共享名额。
        await using (var db = new SqliteConnection($"Data Source={Path.Combine(storage.DataPath, "tactable.db")}"))
        {
            await db.OpenAsync(token);
            using var command = db.CreateCommand();
            command.CommandText = """
                UPDATE rooms SET snapshot = json_remove(snapshot,
                    '$.pendingBatch.choice.openGroups.candidates[0].total',
                    '$.pendingBatch.choice.openGroups.candidates[1].total',
                    '$.pendingBatch.choice.openGroups.candidates[2].total',
                    '$.pendingBatch.choice.openGroups.unavailable')
                WHERE id = $id AND json_extract(snapshot, '$.pendingBatch.choice.openGroups.candidates[0].total') = 2
                """;
            command.Parameters.AddWithValue("$id", room);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(token));
        }
        await using var restarted = new TactableApp(storage.DataPath);
        await using var reader = new TableSession(restarted, player);
        var resumed = await reader.Connect(room, "指挥官方", token);
        var menu = resumed.Action.Choice!.OpenGroups!;
        Assert.Equal(original, menu.Candidates);
        Assert.Empty(menu.Unavailable);
    }

    [Fact]
    public async Task OpeningRosterCombinesCardsAndChargesReservedVariants()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["openGroupCount"] = 1;
        var units = package["units"]!.AsArray().ToDictionary(u => (string)u!["id"]!, u => u!);
        foreach (var id in new[] { "p1-unit-1", "p1-unit-2", "p1-unit-3" })
            units[id]["cardId"] = (string)package["cards"]![0]!["id"]!;
        units["p1-unit-1"]["openGroupEligible"] = false;
        units["p1-unit-2"]["deploymentCopies"] = 2;
        units["p1-unit-4"]["openGroupEligible"] = false;
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "英雄方", token);
        var initial = await officer.Join(room, "指挥官方", "p1", token);
        var candidate = Assert.Single(initial.Action.Choice!.OpenGroups!.Candidates);
        Assert.Equal("p1-unit-2", candidate.UnitDefId);
        Assert.Equal(1, candidate.Remaining);
        Assert.Equal(2, candidate.Total);
        Assert.Empty(initial.Action.Choice.OpenGroups.Unavailable);
    }

    [Fact]
    public async Task CommanderChoosesAvailableCopiesPrivatelyBeforeHeroPlacement()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["chooseOpeningHeroPlacement"] = true;
        script["setup"]!["openGroupCount"] = 2;
        package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p1-unit-1")!["deploymentCopies"] = 2;
        script["regions"]![0]!["cells"] = JsonNode.Parse("[[1,1],[2,1],[3,1]]");
        script["setup"]!["groups"]!.AsArray().Add(JsonNode.Parse("""
            {"ref":"guard-2","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"}
            """));
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var waiting = await hero.Connect(room, "英雄方", token);
        var initial = await officer.Join(room, "指挥官方", "p1", token);
        var choice = initial.Action.Choice!;
        Assert.Equal("story.openGroups", choice.Kind);
        Assert.Equal(2, choice.OpenGroups!.Count);
        Assert.DoesNotContain(choice.OpenGroups.Candidates, c => c.UnitDefId == "p1-unit-1");
        var missing = Assert.Single(choice.OpenGroups.Unavailable);
        Assert.Equal("p1-unit-1", missing.UnitDefId);
        Assert.Equal(2, missing.Total);
        Assert.Contains("已用完 2 张", missing.Reason);
        var definition = package["units"]!.AsArray().Single(u => (string?)u!["id"] == missing.UnitDefId)!;
        Assert.Equal((int)definition["cost"]!, missing.Cost);
        await using var spectator = new TableSession(app);
        Assert.Null((await spectator.Connect(room, "旁观", token)).Action.Choice!.OpenGroups);
        Assert.All(choice.OpenGroups.Candidates, item => Assert.Equal(1, item.Total));
        Assert.Null(waiting.Action.Choice!.OpenGroups);
        Assert.Equal("选开放组", waiting.Action.Choice.WaitText);
        object Answer(params string[] unitDefIds) => new { type = "choice.resolve", choiceId = choice.Id,
            seq = initial.Seq, requestId = Guid.NewGuid(), optionId = "confirm", unitDefIds };
        const string a = "p1-unit-2", b = "p1-unit-3";
        foreach (var invalid in new[] { Answer(a), Answer(a, b, a), Answer(a, a),
                     Answer(a, "p1-unit-1"), Answer(b, "p2-unit-1") })
            Assert.False((await officer.Do(invalid, token)).Ok);
        var selected = await officer.Apply(Answer(a, b), token);
        var seen = await hero.View(v => v.Seq == selected.Seq && v.Action.Choice?.Kind == "story.chooseOpeningHero", token);
        Assert.Equal("story.chooseOpeningHero", seen.Action.Choice!.Kind);
        Assert.Equal(2, selected.Groups.Count(g => g.UnitDefId is a or b));
        Assert.DoesNotContain(seen.Groups, g => g.UnitDefId is a or b);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManualGroupsArePrivateUntilPlaced(bool plan)
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var setup = package["scenarios"]![0]!["script"]!["setup"]!;
        package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p1-unit-3")!["deploymentCopies"] = 2;
        setup["openGroupCount"] = 2;
        setup["sharedOpenSlotLimits"] = JsonNode.Parse("""{"p1-unit-1":2,"p1-unit-2":2}""");
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "英雄方", token);
        var initial = await officer.Join(room, "指挥官方", "p1", token);
        await officer.Apply(new { type = "choice.resolve", choiceId = initial.Action.Choice!.Id,
            seq = initial.Seq, requestId = Guid.NewGuid(), optionId = "confirm", unitDefIds = new[] { "p1-unit-3", "p1-unit-3" } }, token);
        const string unitDefId = "p1-unit-2";
        TableView chosen;
        if (plan)
        {
            using var other = app.CreateClient();
            other.DefaultRequestHeaders.Add("X-Player-Id", officer.PlayerId);
            var planId = Guid.NewGuid().ToString();
            using var saved = await other.PutAsJsonAsync($"/api/plans/{planId}", new
            {
                name = "联合支援", packageId = "story-test",
                groups = new[] { new { unitDefId, count = 1 } }, cards = Array.Empty<object>()
            }, token);
            saved.EnsureSuccessStatusCode();
            chosen = await officer.Apply(new { type = "plan.apply", planId }, token);
        }
        else
            chosen = await officer.Apply(new { type = "group.create", unitDefId, owner = "p1" }, token);

        var added = Assert.Single(chosen.Groups, g => g.UnitDefId == unitDefId);
        Assert.All(chosen.Figures.Where(f => f.GroupId == added.Id), f => Assert.Null(f.X));
        Private(await hero.View(v => v.Seq == chosen.Seq, token));
        var placed = await officer.Apply(new
        {
            type = "figure.move", figureId = added.FigureIds[0], x = 6, y = 4, reason = "手动部署"
        }, token);
        var seen = await hero.View(v => v.Seq == placed.Seq, token);
        Assert.Contains(seen.Groups, g => g.Id == added.Id);
        Assert.Equal(added.FigureIds.Length, seen.Figures.Count(f => f.GroupId == added.Id));
        var undone = await officer.Apply(new { type = "undo" }, token);
        Private(await hero.View(v => v.Seq == undone.Seq, token));
        await using var again = new TableSession(app, hero.PlayerId);
        Private(await again.Connect(room, "英雄方", token));

        void Private(TableView view)
        {
            Assert.DoesNotContain(view.Groups, g => g.Id == added.Id);
            Assert.DoesNotContain(view.Figures, f => f.GroupId == added.Id);
            Assert.DoesNotContain(view.Log, l => l.Seq == chosen.Seq
                && (l.Text.Contains(added.Label) || l.Text.Contains("个部署组")));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UndoAllHeroPlacements(bool restart)
    {
        await using var storage = new TactableApp();
        string room, owner, heroId;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(80));
        var token = timeout.Token;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var game = new PreparationGame(app);
            await game.Setup(configure: p =>
                p["scenarios"]![0]!["script"]!["chooseOpeningHeroPlacement"] = true);
            await game.JoinHero();
            owner = game.OfficerId;
            heroId = game.HeroId;
            room = await game.Open("first");
            await using var hero = new TableSession(app, game.HeroId);
            var view = await hero.Connect(room, "英雄方", token);
            Assert.Equal("story.chooseOpeningHero", view.Action.Choice!.Kind);
            while (view.Action.Choice is { } choice)
            {
                Assert.True(choice.Kind is "story.chooseOpeningHero" or "story.placeCell");
                view = await hero.Apply(new
                {
                    type = "choice.resolve", choiceId = choice.Id, optionId = choice.Options![0].Id,
                    view.Seq, requestId = Guid.NewGuid()
                }, token);
            }
            Assert.All(view.Figures.Where(f => f.Owner == "p2"), f => Assert.NotNull(f.X));
            if (!restart)
            {
                await using var other = new TableSession(app, owner);
                await other.Connect(room, "指挥官方", token);
                Assert.Equal("requested", (await hero.Do(new { type = "undo" }, token)).UndoStatus);
                var request = (await other.View(v => v.UndoRequest != null, token)).UndoRequest!;
                Assert.Equal($"回到第 {request.Seq} 步之前，已摆放 {view.Figures.Count(f => f.Owner == "p2")} 枚英雄棋子，撤销后重新选择先摆哪名英雄", request.Summary);
                var undone = await other.Apply(new { type = "undo.answer", undoRequestId = request.RequestId, accept = true }, token);
                Check(await hero.View(v => v.Seq == undone.Seq, token));
                return;
            }
        }
        await using var reloaded = new TactableApp(storage.DataPath);
        await using var officer = new TableSession(reloaded, owner);
        await officer.Connect(room, "指挥官方", token);
        // 指挥官方可以撤销，但只有英雄方能看到恢复的待选内容。
        await officer.Apply(new { type = "undo" }, token);
        await using var returned = new TableSession(reloaded, heroId);
        Check(await returned.Connect(room, "英雄方", token));

        static void Check(TableView undone)
        {
            Assert.Equal("story.chooseOpeningHero", undone.Action.Choice!.Kind);
            Assert.All(undone.Figures.Where(f => f.Owner == "p2"), f => Assert.Null(f.X));
        }
    }
}

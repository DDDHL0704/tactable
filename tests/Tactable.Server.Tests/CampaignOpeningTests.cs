using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Tactable.Server.Table;
using PreparationGame = Tactable.Server.Tests.CampaignAgendaTests.PreparationGame;

namespace Tactable.Server.Tests;

public sealed class CampaignOpeningTests
{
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
        setup["openGroupCount"] = 2;
        setup["sharedOpenSlotLimits"] = JsonNode.Parse("""{"p1-unit-1":2,"p1-unit-2":2}""");
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "英雄方", token);
        await officer.Join(room, "指挥官方", "p1", token);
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
                Check(await hero.Apply(new { type = "undo" }, token));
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

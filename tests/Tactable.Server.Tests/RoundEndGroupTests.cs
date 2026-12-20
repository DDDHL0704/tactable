using System.Text.Json.Nodes;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class RoundEndGroupTests
{
    [Fact]
    public async Task OffMapRoundEndGroupDoesNotDelayTheNextRound()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["setup"]!["groups"]![0]!["activateAtRoundEnd"] = true;
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        await hero.Apply(new { type = "round.end" }, token);
        var next = await officer.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal(2, next.Round);
        Assert.Equal("p2", next.ActivationTurn);
    }

    [Fact]
    public async Task DeploymentConfirmationOffersOnlyRoundEndGroupsBeforeResolvingTheRound()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!["figures"] = 1;
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["groups"] = JsonNode.Parse("""
            [
              {"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[1,1]]},
              {"ref":"first","unitDefId":"p1-unit-1","seat":"p1","cells":[[2,1]],"activateAtRoundEnd":true},
              {"ref":"second","unitDefId":"p1-unit-1","seat":"p1","cells":[[3,1]],"reserve":true,"activateAtRoundEnd":true},
              {"ref":"absent","unitDefId":"p1-unit-1","seat":"p1","reserve":true,"activateAtRoundEnd":true}
            ]
            """);
        script["events"] = JsonNode.Parse("""
            [
              {"id":"arrive","name":"换岗","when":{"type":"round","timing":"statusStart","rounds":[1]},
                "actions":[{"type":"deploy","groupRef":"second"}]},
              {"id":"finish","name":"收队","when":{"type":"round","timing":"end","rounds":[2]},
                "actions":[{"type":"mission.end","resultId":"done"}]}
            ]
            """);
        package["storybooks"]![0]!["flow"]!["steps"]![0]!["threatLevel"] = 2;
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var first = await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        var regular = first.Figures.Single(f => f.Owner == "p1" && f.X == 1).GroupId;
        var patrol = first.Figures.Single(f => f.Owner == "p1" && f.X == 2).GroupId;
        await hero.Apply(new { type = "activation.start", groupId = first.Groups.First(g => g.Owner == "p2").Id }, token);
        await hero.Apply(new { type = "activation.end" }, token);
        Assert.False((await officer.Do(new { type = "activation.start", groupId = patrol }, token)).Ok);
        await officer.Apply(new { type = "activation.start", groupId = regular }, token);
        await officer.Apply(new { type = "activation.end" }, token);
        for (var round = 1; round <= 2; round++)
        {
            var status = await hero.Apply(new { type = "round.end" }, token);
            var arrived = status.Figures.Single(f => f.Owner == "p1" && f.X == 3).GroupId;
            var window = await officer.Apply(new { type = "round.statusDone" }, token);
            Assert.Equal(round, window.Round);
            Assert.Equal("p1", window.ActivationTurn);
            Assert.Equal(new[] { patrol, arrived }.Order(), Offered(window).Order());
            Assert.False((await officer.Do(new { type = "round.end" }, token)).Ok);
            Assert.False((await officer.Do(new { type = "activation.start", groupId = regular }, token)).Ok);
            await officer.Apply(new { type = "activation.start", groupId = arrived }, token);
            var next = await officer.Apply(new { type = "activation.end" }, token);
            Assert.Equal(patrol, Assert.Single(Offered(next)));
            Assert.Null(next.Story?.Result);
            await using (var reopened = new TactableApp(app.DataPath))
            await using (var reader = new TableSession(reopened, officer.PlayerId))
            {
                var restored = await reader.Connect(room, "守卫", token);
                Assert.Equal(patrol, Assert.Single(Offered(restored)));
            }
            await officer.Apply(new { type = "activation.start", groupId = patrol }, token);
            var end = await officer.Apply(new { type = "activation.end" }, token);
            Assert.Equal(round * 2, end.Trackers.Single(t => t.Id == "threat").Value);
            Assert.Equal(2, end.Round);
            if (round == 1)
                Assert.Equal("p2", end.ActivationTurn);
            else
                Assert.Equal("done", end.Story?.Result?.Id);
        }

        static string[] Offered(TableView view) => Assert.Single(view.Action.Available).TargetIds!;
    }
}

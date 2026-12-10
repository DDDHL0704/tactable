using System.Text.Json.Nodes;

namespace Tactable.Server.Tests;

public sealed class StoryActivationControlTests
{
    [Fact]
    public async Task DefeatingTheActingGroupReleasesTheReplacementAndSpendsTheSourceMarker()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var heroId = Guid.NewGuid().ToString();
        var officerId = Guid.NewGuid().ToString();
        string room;
        string sourceId;
        string actingId;
        string actingFigureId;

        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var package = await StoryDataTests.StoryPackage(http);
            var script = package["scenarios"]![0]!["script"]!;
            script["setup"]!["groups"]![0]!["reserve"] = false;
            script["setup"]!["groups"]![0]!["regionId"] = "depot";
            ((JsonArray)package["units"]!).Single(unit => (string?)unit!["id"] == "p1-unit-1")!["figures"] = 1;
            package["effects"] = JsonNode.Parse("""
                [
                  {"id":"take-over","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
                    "mode":"script","timing":["mission.start"],"operations":[
                      {"type":"setGroupController","groupRef":"guard","seat":"p2"},
                      {"type":"replaceActivation","from":"scout","groupRef":"guard"}]},
                  {"id":"break-down","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
                    "mode":"triggered","timing":["mission.event"],
                    "conditions":{"type":"compare","ref":"mission.eventId","operator":"eq","value":"check"},
                    "operations":[{"type":"defeat","target":{"kind":"region","selector":"depot","objectKind":"figure"}}]},
                  {"id":"get-out","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
                    "mode":"triggered","timing":["figure.defeated"],
                    "operations":[{"type":"replaceActivation","from":"scout"}]}
                ]
                """);
            using var imported = await StoryDataTests.Import(http, package);
            Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

            await using var hero = new TableSession(app, heroId);
            await using var officer = new TableSession(app, officerId);
            room = await StoryEngineTests.Start(http, heroId, token);
            var first = await hero.Connect(room, "运输队", token);
            await officer.Join(room, "守卫", "p1", token);
            sourceId = first.Groups.Single(group => group.Label == "巡线员").Id;
            var source = first.Groups.Single(group => group.Id == sourceId);
            var acting = first.Groups.Single(group => group.UnitDefId == "p1-unit-1");
            actingId = acting.Id;
            actingFigureId = Assert.Single(acting.FigureIds);
            Assert.Equal("p2", acting.Owner);
            Assert.Equal("p2", first.Figures.Single(figure => figure.Id == actingFigureId).Owner);

            var ready = await hero.Apply(new { type = "figure.move", figureId = Assert.Single(source.FigureIds),
                x = (int?)null, y = (int?)null, reason = "由维修车代为行动" }, token);
            var candidates = Assert.Single(ready.Action.Available, option => option.Type == "activation.start").TargetIds!;
            Assert.Contains(sourceId, candidates);
            Assert.DoesNotContain(actingId, candidates);
            var rejected = await officer.Do(new { type = "activation.start", groupId = actingId }, token);
            Assert.False(rejected.Ok);
            Assert.Equal("只能操作本方部署组", rejected.Error);

            var started = await hero.Apply(new { type = "activation.start", groupId = sourceId }, token);
            Assert.Equal(sourceId, started.Activation?.GroupId);
            Assert.Equal(actingId, started.Activation?.ActingGroupId);
            Assert.Equal(actingFigureId, started.Activation?.FigureId);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var reconnected = new TableSession(restarted, officerId);
        var resumed = await reconnected.Connect(room, "守卫", token);
        Assert.Equal(actingId, resumed.Activation?.ActingGroupId);
        var finished = await reconnected.Apply(new { type = "story.trigger", eventId = "check" }, token);
        Assert.Null(finished.Activation);
        Assert.True(finished.Figures.Single(figure => figure.Id == actingFigureId).Defeated);
        Assert.Equal(1, finished.Groups.Single(group => group.Id == sourceId).ActivationsUsed);
        Assert.Equal(0, finished.Groups.Single(group => group.Id == actingId).ActivationsUsed);

        var undone = await reconnected.Apply(new { type = "undo" }, token);
        Assert.Equal(actingFigureId, undone.Activation?.FigureId);
        Assert.Equal(actingId, undone.Activation?.ActingGroupId);
        Assert.False(undone.Figures.Single(figure => figure.Id == actingFigureId).Defeated);
        Assert.Equal(0, undone.Groups.Single(group => group.Id == sourceId).ActivationsUsed);
    }
}

using System.Text.Json.Nodes;

namespace Tactable.Server.Tests;

public sealed class StoryActivationControlTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StoryLetsOneSeatPassTheTurnBackWhileTheOtherCanStillActivate(bool allowed)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!["figures"] = 1;
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[1,1]]}]
            """);
        if (allowed)
            script["passActivationSeat"] = "p2";
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var table = await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        Assert.Equal(allowed, table.Action.Available.Any(option => option.Type == "activation.pass"));
        var pass = await hero.Do(new { type = "activation.pass" }, token);
        Assert.Equal(allowed, pass.Ok);
        if (!allowed)
            return;

        // 对方只有一组，激活完就没有人可以接手，不能再让。
        Assert.False((await officer.Do(new { type = "activation.pass" }, token)).Ok);
        var guard = Assert.Single(table.Groups, group => group.Owner == "p1");
        await officer.Apply(new { type = "activation.start", groupId = guard.Id }, token);
        table = await officer.Apply(new { type = "activation.end" }, token);
        Assert.Equal("p2", table.Action.ActiveSeat);
        Assert.DoesNotContain(table.Action.Available, option => option.Type == "activation.pass");
        Assert.False((await hero.Do(new { type = "activation.pass" }, token)).Ok);
    }

    [Fact]
    public async Task StoryFigureAdjustmentDefeatsFigureAndUndoRestoresTheBatch()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        ((JsonArray)package["units"]!).Single(unit => (string?)unit!["id"] == "p1-unit-1")!["figures"] = 1;
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[1,1]]}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"break-down","name":"补给点失守","mode":"manual","when":{"type":"manual"},"hint":{"text":"确认补给点状况"},
              "actions":[{"type":"figure.adjust","groupRef":"guard","index":1,"damage":99}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        var guard = Assert.Single(initial.Groups, group => group.Owner == "p1");
        var figure = Assert.Single(initial.Figures, item => item.GroupId == guard.Id);

        var defeated = await officer.Apply(new { type = "story.trigger", eventId = "break-down" }, token);
        var defeatedFigure = Assert.Single(defeated.Figures, item => item.Id == figure.Id);
        Assert.True(defeatedFigure.Defeated);
        Assert.Null(defeatedFigure.X);
        Assert.Contains(defeated.Log, entry => entry.Seq == defeated.Seq && entry.Text.Contains("击败"));

        var undone = await officer.Apply(new { type = "undo" }, token);
        var restored = Assert.Single(undone.Figures, item => item.Id == figure.Id);
        Assert.False(restored.Defeated);
        Assert.Equal((figure.X, figure.Y), (restored.X, restored.Y));
        Assert.Equal(0, restored.Damage);
        Assert.DoesNotContain(undone.Story!.Events, entry => entry.Id == "break-down");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DefeatingTheActingGroupReleasesTheReplacementAndSpendsTheSourceMarker(bool useSourceGroup)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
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
            script["events"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"return-driver","name":"驾驶员归队","when":{"type":"all","conditions":[
                  {"type":"timing","timing":"figure.defeated"},{"type":"figure","selector":{"groupRef":"guard"},"state":"defeated"}]},
                 "actions":[{"type":"hero.place","heroId":"scout","offMapOnly":true,"damage":1,
                   "placement":{"seat":"p2","origin":{"kind":"defeatedGroup","ref":"guard"},"within":0}}]}
                """));
            package["effects"] = JsonNode.Parse("""
                [
                  {"id":"take-over","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
                    "mode":"script","timing":["mission.start"],"operations":[
                      {"type":"setGroupController","groupRef":"guard","seat":"p2"},
                      {"type":"replaceActivation","from":"scout","groupRef":"guard"},
                      {"type":"returnGroup","groupRef":"scout"}]},
                  {"id":"break-down","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
                    "mode":"triggered","timing":["mission.event"],
                    "conditions":{"type":"compare","ref":"mission.eventId","operator":"eq","value":"check"},
                    "operations":[{"type":"defeat","target":{"kind":"region","selector":"depot","objectKind":"figure"}}]},
                  {"id":"get-out","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
                    "mode":"triggered","timing":["figure.defeated"],
                    "operations":[{"type":"replaceActivation","from":"scout"}]}
                ]
                """);
            if (useSourceGroup)
            {
                script["chooseOpeningHeroPlacement"] = true;
                package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p2-unit-2")!["figures"] = 1;
                script["regions"]!.AsArray().Add(JsonNode.Parse("""
                    {"id":"entrance","name":"入口","cells":[[5,4]],"deployment":{"seat":"p2","active":true}}
                    """));
                var driverSource = JsonNode.Parse("""{"kind":"unit","ref":"p2-unit-3"}""")!;
                var effects = package["effects"]!;
                effects[0]!["source"] = driverSource;
                effects[0]!["operations"]![1]!["from"] = "source.groupId";
                effects[0]!["operations"]![2]!["groupRef"] = "source.groupId";
                var placement = script["events"]!.AsArray().Last()!["actions"]![0]!.AsObject();
                placement.Remove("heroId");
                placement["unitDefId"] = "p2-unit-3";
                effects[2]!["source"] = driverSource.DeepClone();
                effects[2]!["timing"] = JsonNode.Parse("""["mission.event"]""");
                effects[2]!["conditions"] = JsonNode.Parse("""
                    {"type":"compare","ref":"mission.eventId","operator":"eq","value":"return-driver"}
                    """);
                effects[2]!["operations"]![0]!["from"] = "source.groupId";
            }
            using var imported = await StoryDataTests.Import(http, package);
            Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

            await using var hero = new TableSession(app, heroId);
            await using var officer = new TableSession(app, officerId);
            room = await StoryEngineTests.Start(http, heroId, token, heroes: useSourceGroup ? new[]
            {
                new { id = "saved-driver", unitDefId = "p2-unit-3", name = "巡线员" },
                new { id = "saved-helper", unitDefId = "p2-unit-2", name = "助理" }
            } : null);
            var first = await hero.Connect(room, "运输队", token);
            if (useSourceGroup)
            {
                Assert.Null(first.Action.Choice);
                Assert.Contains(first.Figures, f => f is { UnitDefId: "p2-unit-2", X: 5, Y: 4 });
                var report = Assert.Single(first.Log, e => e.Text.StartsWith("部署英雄 ") && e.Text.Contains("第 5 行第 6 列"));
                var label = first.Groups.Single(g => g.UnitDefId == "p2-unit-2").Label;
                Assert.Equal($"部署 {label} ×1，从入口进场", report.Summary);
            }
            await officer.Join(room, "守卫", "p1", token);
            sourceId = first.Groups.Single(group => group.Label == "巡线员").Id;
            var source = first.Groups.Single(group => group.Id == sourceId);
            var acting = first.Groups.Single(group => group.UnitDefId == "p1-unit-1");
            actingId = acting.Id;
            actingFigureId = Assert.Single(acting.FigureIds);
            Assert.Equal("p2", acting.Owner);
            Assert.Equal("p2", first.Figures.Single(figure => figure.Id == actingFigureId).Owner);

            var driver = first.Figures.Single(figure => figure.Id == Assert.Single(source.FigureIds));
            Assert.Null(driver.X);
            Assert.Null(driver.Y);
            var ready = await hero.Apply(new { type = "figure.adjust", figureId = driver.Id, damage = 1, strain = 1 }, token);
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
        var driverId = Assert.Single(finished.Groups.Single(group => group.Id == sourceId).FigureIds);
        var returned = finished.Figures.Single(figure => figure.Id == driverId);
        var formerPosition = resumed.Figures.Single(figure => figure.Id == actingFigureId);
        Assert.Equal((formerPosition.X, formerPosition.Y), (returned.X, returned.Y));
        Assert.Equal(2, returned.Damage);
        Assert.Equal(1, returned.Strain);
        Assert.True(finished.Figures.Single(figure => figure.Id == actingFigureId).Defeated);
        Assert.Equal(1, finished.Groups.Single(group => group.Id == sourceId).ActivationsUsed);
        Assert.Equal(0, finished.Groups.Single(group => group.Id == actingId).ActivationsUsed);

        var undone = await reconnected.Apply(new { type = "undo" }, token);
        var restoredDriver = undone.Figures.Single(figure => figure.Id == driverId);
        Assert.Null(restoredDriver.X);
        Assert.Equal(1, restoredDriver.Damage);
        Assert.Equal(actingFigureId, undone.Activation?.FigureId);
        Assert.Equal(actingId, undone.Activation?.ActingGroupId);
        Assert.False(undone.Figures.Single(figure => figure.Id == actingFigureId).Defeated);
        Assert.Equal(0, undone.Groups.Single(group => group.Id == sourceId).ActivationsUsed);
    }
}

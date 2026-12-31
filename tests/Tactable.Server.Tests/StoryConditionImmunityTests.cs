using System.Text.Json.Nodes;

namespace Tactable.Server.Tests;

public sealed class StoryConditionImmunityTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScriptImmunityAppliesToOneFigureAndSurvivesUndoAndRestart(bool categoryOnly)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var officerId = Guid.NewGuid().ToString();
        string room;
        string protectedId;
        string otherId;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var package = await StoryDataTests.StoryPackage(http);
            ((JsonArray)package["conditions"]!).Add(new JsonObject { ["id"] = "stun", ["name"] = "眩晕", ["category"] = "harmful", ["color"] = "purple" });
            var script = package["scenarios"]![0]!["script"]!;
            ((JsonArray)script["regions"]!).Add(JsonNode.Parse("""
                {"id":"yard","name":"院子","cells":[[2,1]]}
                """));
            script["setup"]!["groups"] = JsonNode.Parse("""
                [{"ref":"shielded","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"},
                 {"ref":"other","unitDefId":"p1-unit-1","seat":"p1","regionId":"yard"}]
                """);
            ((JsonArray)package["units"]!).Single(unit => (string?)unit!["id"] == "p1-unit-1")!["figures"] = 1;
            package["effects"] = JsonNode.Parse("""
                [
                  {"id":"shield","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
                    "mode":"script","timing":["mission.start"],"operations":[
                      {"type":"setConditionImmunity","enabled":true,
                        "target":{"kind":"region","selector":"depot","objectKind":"figure"}},
                      {"type":"applyCondition","conditionId":"stun","duration":{"type":"round"},
                        "target":{"kind":"region","selector":"depot","objectKind":"figure"}}]},
                  {"id":"release","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
                    "mode":"triggered","timing":["mission.event"],
                    "conditions":{"type":"compare","ref":"mission.eventId","operator":"eq","value":"check"},
                    "operations":[
                      {"type":"setConditionImmunity","enabled":false,
                        "target":{"kind":"region","selector":"depot","objectKind":"figure"}},
                      {"type":"applyCondition","conditionId":"stun",
                        "target":{"kind":"region","selector":"depot","objectKind":"figure"}}]}
                ]
                """);
            if (categoryOnly)
            {
                ((JsonArray)package["conditions"]!).Add(JsonNode.Parse("""
                    {"id":"guarded","name":"警戒","category":"helpful","color":"green"}
                    """));
                foreach (var effect in package["effects"]!.AsArray())
                    effect!["operations"]![0]!["category"] = "harmful";
            }
            using var imported = await StoryDataTests.Import(http, package);
            Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
            await using var hero = new TableSession(app);
            await using var officer = new TableSession(app, officerId);
            room = await StoryEngineTests.Start(http, hero.PlayerId, token);
            await hero.Connect(room, "运输队", token);
            var first = await officer.Join(room, "守卫", "p1", token);
            var guards = first.Figures.Where(figure => figure.UnitDefId == "p1-unit-1").ToArray();
            protectedId = Assert.Single(guards, figure => figure.X == 1).Id;
            otherId = Assert.Single(guards, figure => figure.X == 2).Id;
            Assert.Empty(guards.Single(figure => figure.Id == protectedId).Conditions);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var reconnected = new TableSession(restarted, officerId);
        var restored = await reconnected.Connect(room, "守卫", token);
        var adjustment = new { type = "figure.adjust", figureId = protectedId, conditionsAdd = new[] { "stun" } };
        Assert.Equal("noChange", (await reconnected.Do(adjustment, token)).Code);
        var allowed = await reconnected.Apply(adjustment with { figureId = otherId }, token);
        Assert.Equal(restored.Seq + 1, allowed.Seq);
        Assert.Empty(allowed.Figures.Single(figure => figure.Id == protectedId).Conditions);
        Assert.Contains("stun", allowed.Figures.Single(figure => figure.Id == otherId).Conditions);

        if (categoryOnly)
        {
            var aided = await reconnected.Apply(adjustment with { conditionsAdd = new[] { "guarded" } }, token);
            Assert.Contains("guarded", aided.Figures.Single(figure => figure.Id == protectedId).Conditions);
            await reconnected.Apply(new { type = "undo" }, token);
        }

        var disabled = await reconnected.Apply(new { type = "story.trigger", eventId = "check" }, token);
        Assert.Contains("stun", disabled.Figures.Single(figure => figure.Id == protectedId).Conditions);
        var stillBlocked = await reconnected.Apply(new { type = "undo" }, token);
        Assert.Equal("noChange", (await reconnected.Do(adjustment, token)).Code);
        Assert.Empty(stillBlocked.Figures.Single(figure => figure.Id == protectedId).Conditions);
    }
}

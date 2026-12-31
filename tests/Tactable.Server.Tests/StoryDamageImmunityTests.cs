using System.Text.Json.Nodes;

namespace Tactable.Server.Tests;

public sealed class StoryDamageImmunityTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ManualAttackRespectsCurrentDamageImmunityAndRejectsDepartedTargets(bool removeShield)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"watch","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"}]
            """);
        package["units"]![0]!["figures"] = 1;
        package["effects"] = JsonNode.Parse("""
            [{"id":"shield","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"script","timing":["mission.start"],"operations":[
                {"type":"setDamageImmunity","enabled":true,
                 "target":{"kind":"region","selector":"depot","objectKind":"figure"}}]}]
            """);
        var operations = package["effects"]![0]!["operations"]!.AsArray();
        if (removeShield)
        {
            var remove = operations[0]!.DeepClone();
            remove["enabled"] = false;
            operations.Add(remove);
        }
        var strike = package["dice"]!.AsArray().Single(d => (string?)d!["id"] == "strike")!;
        foreach (var face in strike["faces"]!.AsArray())
        {
            face!["damage"] = 1;
            face["accuracy"] = 8;
        }
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var view = await officer.Join(room, "守卫", "p1", token);
        var target = view.Figures.Single(f => f.Owner == "p1");
        var attacker = view.Figures.First(f => f.Owner == "p2");
        var rolled = await hero.Apply(new { type = "attack.roll", attackerFigureId = attacker.Id,
            targetFigureId = target.Id, attackDice = new[] { "strike" }, defenseDice = Array.Empty<string>() }, token);
        var roll = Assert.Single(rolled.Rolls);
        Assert.Equal(1, roll.Tally!.NetDamage);
        var apply = new { type = "attack.apply", rollId = roll.Id };
        var resolved = await hero.Apply(apply, token);
        Assert.Equal(removeShield ? 1 : 0, resolved.Figures.Single(f => f.Id == target.Id).Damage);
        var rulings = resolved.Log.SelectMany(l => l.Changes ?? []).Where(c => c.Kind == "ruling");
        if (removeShield)
            Assert.Empty(rulings);
        else
        {
            var ruling = Assert.Single(rulings);
            Assert.Equal("immune", ruling.Reason);
            Assert.Equal("damage", ruling.Subject);
            Assert.Equal(target.Id, ruling.FigureId);
            Assert.Equal(1, ruling.Amount);
        }
        await hero.Apply(new { type = "undo" }, token);
        await officer.Apply(new { type = "figure.defeat", figureId = target.Id }, token);
        Assert.Contains("不在场", (await hero.Do(apply, token)).Error);
    }

    [Fact]
    public async Task ScriptDamageImmunityAppliesToOneFigureAndSurvivesRestart()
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
            var script = package["scenarios"]![0]!["script"]!;
            ((JsonArray)script["regions"]!).Add(new JsonObject
            {
                ["id"] = "yard",
                ["name"] = "院子",
                ["cells"] = JsonNode.Parse("[[2,1]]")
            });
            script["setup"]!["groups"] = JsonNode.Parse("""
                [{"ref":"shielded","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"},
                 {"ref":"other","unitDefId":"p1-unit-1","seat":"p1","regionId":"yard"}]
                """);
            ((JsonArray)package["units"]!).Single(unit => (string?)unit!["id"] == "p1-unit-1")!["figures"] = 1;
            package["effects"] = JsonNode.Parse("""
                [
                  {"id":"shield","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
                    "mode":"script","timing":["mission.start"],"operations":[
                      {"type":"setDamageImmunity","enabled":true,
                        "target":{"kind":"region","selector":"depot","objectKind":"figure"}},
                      {"type":"damage","amount":1,
                        "target":{"kind":"region","selector":"depot","objectKind":"figure"}}]}
                ]
                """);
            using var imported = await StoryDataTests.Import(http, package);
            Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
            await using var hero = new TableSession(app);
            await using var officer = new TableSession(app, officerId);
            room = await StoryEngineTests.Start(http, hero.PlayerId, token);
            await hero.Connect(room, "运输队", token);
            var first = await officer.Join(room, "守卫", "p1", token);
            var figures = first.Figures.Where(figure => figure.UnitDefId == "p1-unit-1").ToArray();
            protectedId = Assert.Single(figures, figure => figure.X == 1).Id;
            otherId = Assert.Single(figures, figure => figure.X == 2).Id;
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var reconnected = new TableSession(restarted, officerId);
        var protectedView = await reconnected.Connect(room, "守卫", token);
        Assert.Equal(0, protectedView.Figures.Single(figure => figure.Id == protectedId).Damage);
        var otherView = await reconnected.Apply(new { type = "figure.adjust", figureId = otherId, damage = 2 }, token);
        Assert.Equal(2, otherView.Figures.Single(figure => figure.Id == otherId).Damage);

    }
}

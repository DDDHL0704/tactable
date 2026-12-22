using System.Text.Json.Nodes;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class HeroFaceRecoveryTests
{
    [Theory]
    [InlineData(2, 0, true)]
    [InlineData(3, 0, true)]
    [InlineData(1, 0, false)]
    [InlineData(3, 1, false)]
    public async Task MissionEffectRestoresTheActiveHeroAndChargesStock(int stock, int damage, bool canRestore)
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        scenario["script"]!["setup"]!["trackers"] = JsonNode.Parse($$"""[{"id":"stock","name":"补给","value":{{stock}}}]""");
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p2-unit-3")!;
        unit["health"] = 10;
        unit["strain"] = 5;
        unit["wounded"] = JsonNode.Parse("""{"health":7,"strain":3}""");
        package["effects"] = JsonNode.Parse("""
            [{
              "id":"field-treatment","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"activated","timing":["effect.activate"],"nameZh":"现场治疗",
              "conditions":{"type":"all","all":[
                {"type":"compare","ref":"activation.hero","operator":"eq","value":true},
                {"type":"figureState","ref":"activation.figure","state":"wounded"},
                {"type":"compare","ref":"activation.damage","operator":"eq","value":0},
                {"type":"compare","ref":"activation.tokens","operator":"eq","value":2},
                {"type":"counter","ref":"stock","operator":"gte","value":2}
              ]},
              "cost":{"type":"stock","amount":2},
              "operations":[{"type":"restoreHeroFace","target":{"kind":"self"},"remainingHealth":5}]
            }]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var board = await hero.Connect(room, "运输队", token);
        var figure = board.Figures.First(item => item.Owner == "p2");
        var figureId = figure.Id;
        await hero.Apply(new { type = "figure.move", figureId, x = 1, y = 1, reason = "布置测试棋子" }, token);
        await hero.Apply(new { type = "group.setActivationTokens", groupId = figure.GroupId, tokens = 2 }, token);
        var beforeActivation = await hero.Apply(
            new { type = "figure.adjust", figureId, strain = 4, flags = new { wounded = true } }, token);
        if (damage > 0)
            beforeActivation = await hero.Apply(new { type = "figure.adjust", figureId, damage }, token);
        Assert.True(Current(beforeActivation).IsWounded);
        Assert.DoesNotContain(beforeActivation.Action.Available, item => item.Type == "effect.activate");
        Assert.False((await hero.Do(new { type = "effect.activate", effectId = "field-treatment" }, token)).Ok);

        var active = await hero.Apply(new { type = "activation.start", groupId = figure.GroupId, figureId }, token);
        Assert.True(Current(active).IsWounded);
        Assert.Equal(7, Current(active).Health);
        var choices = active.Action.Available.Where(item => item.Type == "effect.activate").ToArray();
        if (!canRestore)
        {
            Assert.Empty(choices);
            Assert.False((await hero.Do(new { type = "effect.activate", effectId = "field-treatment" }, token)).Ok);
            return;
        }

        var restored = await hero.Apply(new { type = "effect.activate", effectId = Assert.Single(choices).Id }, token);
        Assert.False(Current(restored).IsWounded);
        Assert.Equal(10, Current(restored).Health);
        Assert.Equal(5, Current(restored).Damage);
        Assert.Equal(3, Current(restored).Strain);
        Assert.Equal(2, restored.Action.ActionsLeft);
        Assert.Equal(stock - 2, restored.Trackers.Single(item => item.Id == "stock").Value);
        Assert.DoesNotContain(restored.Action.Available, item => item.Type == "effect.activate");

        var undone = await hero.Apply(new { type = "undo" }, token);
        Assert.True(Current(undone).IsWounded);
        Assert.Equal(7, Current(undone).Health);
        Assert.Equal(0, Current(undone).Damage);
        Assert.Equal(3, Current(undone).Strain);
        Assert.Equal(stock, undone.Trackers.Single(item => item.Id == "stock").Value);
        Assert.Single(undone.Action.Available, item => item.Type == "effect.activate");

        FigureView Current(TableView view) => view.Figures.Single(item => item.Id == figureId);
    }

    [Fact]
    public async Task AllyCanRestoreAWoundedHeroWithExistingDamageOnce()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p2-unit-3")!;
        unit["health"] = 12;
        unit["wounded"] = JsonNode.Parse("""{"health":9}""");
        package["effects"] = JsonNode.Parse("""
            [{
              "id":"assist","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies","activationActor":true},
              "mode":"activated","timing":["effect.activate"],"nameZh":"协助队友",
              "limits":{"perTask":1},"cost":{"type":"action","amount":1},
              "operations":[
                {"type":"choose","choiceId":"aid","required":true,"prompt":"选择协助方式","source":[
                  {"id":"treat","label":"救护","condition":{"type":"hasTargets",
                    "target":{"kind":"ally","objectKind":"hero","woundedOnly":true}}},
                  {"id":"rest","label":"休息"}]},
                {"type":"if","condition":{"type":"compare","ref":"choice.aid","operator":"eq","value":"treat"},
                 "then":[{"type":"restoreHeroFace","target":{"kind":"playerChoice","relation":"ally",
                     "objectKind":"hero","woundedOnly":true},"allowDamaged":true,"remainingHealth":8}],
                 "else":[{"type":"recover","target":{"kind":"self"},"resource":"strain","amount":2}]}
              ]
            }]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var board = await hero.Connect(room, "运输队", token);
        var members = board.Figures.Where(item => item.Owner == "p2").ToArray();
        var figureId = members[1].Id;
        var active = await hero.Apply(new { type = "activation.start", groupId = members[0].GroupId }, token);
        var ability = Assert.Single(active.Action.Available, item => item.Type == "effect.activate");
        var use = new { type = "effect.activate", effectId = ability.Id };
        var healthy = await hero.Apply(use, token);
        Assert.Equal("rest", Assert.Single(healthy.Action.Choice!.Options!).Id);
        await hero.Apply(new { type = "undo" }, token);

        await hero.Apply(new { type = "figure.adjust", figureId, flags = new { wounded = true } }, token);
        await hero.Apply(new { type = "figure.adjust", figureId, damage = 2 }, token);
        var prompt = await hero.Apply(use, token);
        Assert.Equal(2, prompt.Action.Choice!.Options!.Length);
        var target = await Choose(prompt, "treat");
        Assert.Equal(figureId, Assert.Single(target.Action.Choice!.Options!).Id);
        var done = await Choose(target, figureId);
        var restored = done.Figures.Single(f => f.Id == figureId);
        Assert.False(restored.IsWounded);
        Assert.Equal(12, restored.Health);
        Assert.Equal(6, restored.Damage);
        Assert.Equal(1, done.Action.ActionsLeft);
        Assert.DoesNotContain(done.Action.Available, item => item.Type == "effect.activate");

        await hero.Apply(new { type = "activation.end" }, token);
        await hero.Apply(new { type = "round.end" }, token);
        await using var officer = new TableSession(app);
        await officer.Join(room, "守卫", "p1", token);
        await officer.Apply(new { type = "round.statusDone" }, token);
        var next = await hero.Apply(new { type = "activation.start", groupId = members[0].GroupId }, token);
        Assert.DoesNotContain(next.Action.Available, item => item.Type == "effect.activate");
        Assert.False((await hero.Do(use, token)).Ok);

        Task<TableView> Choose(TableView view, string optionId) => hero.Apply(new
        {
            type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId,
            seq = view.Seq, requestId = Guid.NewGuid().ToString()
        }, token);
    }
}

using System.Text.Json.Nodes;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class StoryRecoveryTests
{
    private static async Task<JsonObject> Package(HttpClient http, int count)
    {
        var package = await StoryDataTests.StoryPackage(http);
        package["units"]![0]!["figures"] = count;
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"watch","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot",
              "noReinforce":true,"noRedeploy":true}]
            """);
        script["regions"] = JsonNode.Parse("""
            [{"id":"depot","name":"仓库","cells":[[1,1],[2,1],[3,1]]},
             {"id":"north","name":"北站","cells":[[1,3]],"deployment":{"seat":"p1","active":true}},
             {"id":"south","name":"南站","cells":[[1,6]],"deployment":{"seat":"p1","active":true}}]
            """);
        return package;
    }

    [Theory]
    [InlineData("figure.recover", "watch", 0, null)]
    [InlineData("figure.recover", "unknown", 1, null)]
    [InlineData("deploy.defeated", "watch", null, "p1")]
    [InlineData("deploy.defeated", "watch", 3, "p1")]
    [InlineData("deploy.defeated", "watch", 1, "p2")]
    [InlineData("deploy.defeated", "watch", 1, null)]
    public async Task InvalidRecoveryIsRejectedAtImport(string type, string group, int? index, string? seat)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await Package(http, 2);
        var action = new JsonObject { ["type"] = type, ["groupRef"] = group, ["index"] = index };
        if (seat is not null)
            action["placement"] = new JsonObject { ["seat"] = seat };
        package["scenarios"]![0]!["script"]!["events"]![0]!["actions"] = new JsonArray(action);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, imported.StatusCode);
        Assert.Contains(type, await imported.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RecoveryClearsAllDamageAndOnlyRemovesLimitsOnIncapacitatedFigures(bool lethal)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await Package(http, 1);
        var script = package["scenarios"]![0]!["script"]!;
        script["events"] = JsonNode.Parse("""
            [{"id":"hit","name":"落石","when":{"type":"manual"},"mode":"manual","hint":{"text":"落石"},
              "actions":[{"type":"figure.adjust","groupRef":"watch","damage":1}]},
             {"id":"rescue","name":"救援","when":{"type":"manual"},"mode":"manual","hint":{"text":"救援"},
              "actions":[{"type":"figure.recover","groupRef":"watch","index":1}]}]
            """);
        if (lethal)
            script["events"]![0]!["actions"]![0]!["damage"] = 10;
        package["effects"] = JsonNode.Parse("""
            [{"id":"extra-turn","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"script","timing":["mission.start"],"operations":[
              {"type":"setActivationLimits","target":{"kind":"context","selector":"mission.group.watch"},"actions":3}]},
             {"id":"take-cover","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"replacement","timing":["figure.beforeDefeat"],"operations":[
              {"type":"replaceDefeat","operations":[{"type":"incapacitate","allowedKinds":["move"]}]}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var start = await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        var roll = new { type = "attack.roll", attackerFigureId = start.Figures.First(f => f.Owner == "p2").Id,
            targetFigureId = start.Figures.Single(f => f.Owner == "p1").Id,
            attackDice = new[] { "strike" }, defenseDice = Array.Empty<string>() };
        var rolled = await hero.Apply(roll, token);
        var hit = await officer.Apply(new { type = "story.trigger", eventId = "hit" }, token);
        if (lethal)
        {
            var apply = await hero.Do(new { type = "attack.apply", rollId = rolled.Rolls.Single().Id }, token);
            Assert.Contains("失去行动能力", apply.Error);
            Assert.Contains("失去行动能力", (await hero.Do(roll, token)).Error);
        }
        var figure = hit.Figures.Single(item => item.Owner == "p1");
        Assert.Equal(lethal, figure.Flags.GetValueOrDefault("incapacitated"));
        Assert.True(figure.Damage > 0);
        var first = start.Groups.First(item => item.Owner == "p2");
        await hero.Apply(new { type = "activation.start", groupId = first.Id }, token);
        await hero.Apply(new { type = "activation.end" }, token);
        var active = await officer.Apply(new { type = "activation.start", groupId = figure.GroupId }, token);
        Assert.Equal(lethal ? 1 : 3, active.Action.BaseActions);
        var spent = await officer.Apply(new { type = "action.move" }, token);
        var restored = await officer.Apply(new { type = "story.trigger", eventId = "rescue" }, token);
        var recovered = restored.Figures.Single(item => item.Id == figure.Id);
        Assert.False(recovered.Flags.ContainsKey("incapacitated"));
        Assert.Equal((figure.X, figure.Y, 0), (recovered.X, recovered.Y, recovered.Damage));
        Assert.Equal(lethal ? 2 : 3, restored.Action.BaseActions);
        Assert.Equal(restored.Action.BaseActions - 1, restored.Action.ActionsLeft);
        Assert.Equal(spent.Action.MovementPoints, restored.Action.MovementPoints);
        var undone = await officer.Apply(new { type = "undo" }, token);
        Assert.Equal(spent.Action.BaseActions, undone.Action.BaseActions);
        var previous = undone.Figures.Single(item => item.Id == figure.Id);
        Assert.Equal(figure.Damage, previous.Damage);
        Assert.Equal(lethal, previous.Flags.GetValueOrDefault("incapacitated"));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task LaterEventReturnsOnlyDefeatedMembersAtTheirOriginalIndices(bool wholeGroup, bool exhaustAfter)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var player = Guid.NewGuid().ToString();
        string room;
        GroupView group;
        int threat;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var package = await Package(http, 2);
            var script = package["scenarios"]![0]!["script"]!;
            script["events"] = JsonNode.Parse("""
                [{"id":"loss","name":"遇袭","when":{"type":"manual"},"mode":"manual","hint":{"text":"遇袭"},
                  "actions":[{"type":"figure.adjust","groupRef":"watch","index":1,"damage":1},
                             {"type":"figure.adjust","groupRef":"watch","index":2,"damage":10}]},
                 {"id":"return","name":"归队","when":{"type":"manual"},"mode":"manual","hint":{"text":"归队"},
                  "actions":[{"type":"deploy.defeated","groupRef":"watch","index":1,
                    "placement":{"seat":"p1","origin":{"kind":"deploymentRegions","regionIds":["north"]},"nearest":true}},
                    {"type":"deploy.defeated","groupRef":"watch","index":2,
                    "placement":{"seat":"p1","origin":{"kind":"deploymentRegions","regionIds":["south"]},"nearest":true}},
                    {"type":"group.setActivated","groupRef":"watch","activated":true}]}]
                """);
            if (wholeGroup)
            {
                script["events"]![0]!["actions"]![0]!["damage"] = 10;
                var nextMap = package["maps"]![0]!.DeepClone();
                nextMap["id"] = "annex";
                script["mapStages"] = new JsonArray(new JsonObject
                {
                    ["id"] = "annex", ["map"] = nextMap, ["regions"] = script["regions"]!.DeepClone()
                });
                script["events"]![1]!["actions"]!.AsArray().Insert(0,
                    JsonNode.Parse("""{"type":"map.switch","stageId":"annex"}"""));
            }
            // 先用过本轮激活。返场后只有剧本另有要求才再次耗尽。
            var loss = script["events"]![0]!["actions"]!.AsArray();
            var returning = script["events"]![1]!["actions"]!.AsArray();
            loss.Insert(0, returning.Last()!.DeepClone());
            if (!exhaustAfter)
                returning.RemoveAt(returning.Count - 1);
            // 占住第二个部署点，让返场棋子在最近的合法格间选择。
            script["setup"]!["groups"]!.AsArray().Add(JsonNode.Parse("""
                {"ref":"blocker","unitDefId":"p1-unit-2","seat":"p1","cells":[[1,6]]}
                """));
            package["units"]![1]!["figures"] = 1;
            using var imported = await StoryDataTests.Import(http, package);
            Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
            await using var hero = new TableSession(app);
            room = await StoryEngineTests.Start(http, hero.PlayerId, token);
            await using var officer = new TableSession(app, player);
            var start = await officer.Join(room, "守卫", "p1", token);
            group = start.Groups.Single(item => item.UnitDefId == "p1-unit-1");
            var lost = await officer.Apply(new { type = "story.trigger", eventId = "loss" }, token);
            Assert.True(lost.Figures.Single(item => item.Id == group.FigureIds[1]).Defeated);
            Assert.Equal(wholeGroup, lost.Figures.Single(item => item.Id == group.FigureIds[0]).Defeated);
            threat = lost.Trackers.Single(item => item.Id == "threat").Value;
            var waiting = await officer.Apply(new { type = "story.trigger", eventId = "return" }, token);
            var choice = Assert.IsType<ChoiceView>(waiting.Action.Choice);
            Assert.Equal("story.placeCell", choice.Kind);
            Assert.Equal(group.FigureIds[1], choice.Placement!.FigureId);
            Assert.Contains(choice.Options!, item => item.Id == "0,6");
            Assert.DoesNotContain(choice.Options!, item => item.Id is "1,6" or "0,8");
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var restored = new TableSession(restarted, player);
        var pending = await restored.Connect(room, "守卫", token);
        var ready = await restored.Apply(new { type = "choice.resolve", choiceId = pending.Action.Choice!.Id,
            optionId = "0,6", seq = pending.Seq, requestId = "return-watch" }, token);
        Assert.Null(ready.Action.Choice);
        var returned = ready.Groups.Single(item => item.UnitDefId == group.UnitDefId);
        Assert.Equal(group.Id, returned.Id);
        Assert.Equal(group.FigureIds, returned.FigureIds);
        var exhausted = !wholeGroup || exhaustAfter;
        Assert.Equal(exhausted, returned.Activated);
        Assert.Equal(exhausted ? returned.ActivationTokens : 0, returned.ActivationsUsed);
        Assert.Equal(threat, ready.Trackers.Single(item => item.Id == "threat").Value);
        var first = ready.Figures.Single(item => item.Id == group.FigureIds[0]);
        var second = ready.Figures.Single(item => item.Id == group.FigureIds[1]);
        Assert.False(first.Defeated);
        Assert.Equal(wholeGroup ? (1, 3, 0) : (1, 1, 1), (first.X, first.Y, first.Damage));
        Assert.False(second.Defeated);
        Assert.Equal((0, 6, 0, 0), (second.X, second.Y, second.Damage, second.Strain));
        Assert.Empty(second.Conditions);
        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.Equal(pending.Action.Choice.Id, undone.Action.Choice!.Id);
        Assert.Equal(threat, undone.Trackers.Single(item => item.Id == "threat").Value);
        undone = await restored.Apply(new { type = "undo" }, token);
        Assert.True(undone.Figures.Single(item => item.Id == group.FigureIds[1]).Defeated);
        Assert.Equal(wholeGroup, undone.Figures.Single(item => item.Id == group.FigureIds[0]).Defeated);
        Assert.DoesNotContain(undone.Story!.Events, item => item.Id == "return");
    }

    [Fact]
    public async Task RejectsPartialGroupSetAside()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await Package(http, 2);
        package["scenarios"]![0]!["script"]!["setup"]!["groups"]![0]!["setAsideOnDefeat"] = true;
        using var response = await StoryDataTests.Import(http, package);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("部署组", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SetAsideSurvivesReloadAndReturnsWithoutDefeat(bool manual)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var player = Guid.NewGuid().ToString();
        string room;
        GroupView group;
        int threat;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var package = await Package(http, 1);
            var script = package["scenarios"]![0]!["script"]!;
            script["setup"]!["groups"]![0]!["setAsideOnDefeat"] = true;
            script["events"] = JsonNode.Parse("""
                [{"id":"loss","name":"落石","when":{"type":"manual"},"mode":"manual","hint":{"text":"落石"},
                  "actions":[{"type":"figure.adjust","groupRef":"watch","damage":10}]},
                 {"id":"incorrect","name":"击败","when":{"type":"figure","state":"defeated","selector":{"groupRef":"watch"}},
                  "actions":[{"type":"tracker.adjust","id":"threat","delta":1}]},
                 {"id":"return","name":"归队","mode":"manual","hint":{"text":"归队"},
                  "when":{"type":"figure","state":"setAside","selector":{"groupRef":"watch"}},
                  "actions":[{"type":"deploy","groupRef":"watch","placement":{
                     "seat":"p1","origin":{"kind":"activeDeployment"},"nearest":true}}]}]
                """);
            using var imported = await StoryDataTests.Import(http, package);
            Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
            await using var hero = new TableSession(app);
            room = await StoryEngineTests.Start(http, hero.PlayerId, token);
            await using var officer = new TableSession(app, player);
            var start = await officer.Join(room, "守卫", "p1", token);
            group = start.Groups.Single(item => item.UnitDefId == "p1-unit-1");
            var figureId = Assert.Single(group.FigureIds);
            threat = start.Trackers.Single(item => item.Id == "threat").Value;
            if (manual)
                await officer.Apply(new { type = "figure.adjust", figureId, damage = 10 }, token);
            var lost = manual
                ? await officer.Apply(new { type = "figure.defeatConfirm", figureId }, token)
                : await officer.Apply(new { type = "story.trigger", eventId = "loss" }, token);
            Assert.True(lost.Groups.Single(item => item.Id == group.Id).SetAside);
            var removed = lost.Figures.Single(item => item.Id == figureId);
            Assert.False(removed.Defeated);
            Assert.Null(removed.X);
            Assert.Null(lost.PendingDefeat);
            Assert.Equal(threat, lost.Trackers.Single(item => item.Id == "threat").Value);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var restored = new TableSession(restarted, player);
        var saved = await restored.Connect(room, "守卫", token);
        Assert.True(saved.Groups.Single(item => item.Id == group.Id).SetAside);
        var pending = await restored.Apply(new { type = "story.trigger", eventId = "return" }, token);
        var choice = Assert.IsType<ChoiceView>(pending.Action.Choice);
        Assert.Equal("story.placeCell", choice.Kind);
        var ready = await restored.Apply(new { type = "choice.resolve", choiceId = choice.Id,
            optionId = "1,3", seq = pending.Seq, requestId = "return-group" }, token);
        Assert.False(ready.Groups.Single(item => item.Id == group.Id).SetAside);
        var figure = ready.Figures.Single(item => item.Id == group.FigureIds[0]);
        Assert.Equal((1, 3, 0), (figure.X, figure.Y, figure.Damage));
        Assert.Equal(threat, ready.Trackers.Single(item => item.Id == "threat").Value);
        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.True(undone.Groups.Single(item => item.Id == group.Id).SetAside);
    }
}

using System.Text.Json.Nodes;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class MissionValuesTests
{
    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(1, true)]
    public async Task LowerThreatLevelImmediatelyChecksDefeatAndRestoresSurvivors(int secondDamage, bool rescue)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        Unit(package, "p1-unit-1")["figures"] = 2;
        Unit(package, "p1-unit-1")["health"] = 5;
        package["storybooks"]![0]!["flow"]!["steps"]![0]!["threatLevel"] = 3;
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[1,1],[2,1]],
              "stats":{"health":{"trackerId":"threat-level","multiplier":1}}}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"hit","name":"落石","when":{"type":"manual"},"mode":"manual","hint":{"text":"落石"},
              "actions":[{"type":"figure.adjust","groupRef":"guard","index":1,"damage":2},
                         {"type":"figure.adjust","groupRef":"guard","index":2,"damage":1}]},
             {"id":"lost","name":"失守","story":{"text":"有守卫倒下"},
              "when":{"type":"all","conditions":[{"type":"timing","timing":"figure.defeated"},
                {"type":"figure","selector":{"groupRef":"guard"},"state":"defeated"}]}}]
            """);
        script["events"]![0]!["actions"]![1]!["damage"] = secondDamage;
        script["results"] = JsonNode.Parse("""
            [{"id":"done","winner":"p2","story":{"text":"守卫全部败退"},
              "when":{"type":"figure","selector":{"groupRef":"guard","match":"all"},"state":"defeated"}}]
            """);
        var effects = JsonNode.Parse("""
            [{"id":"reduce","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"triggered","timing":["round.beforeStatus"],
              "operations":[{"type":"modifyThreatLevel","delta":-1,"duration":{"type":"round"}}]}]
            """)!.AsArray();
        if (rescue)
            effects.Add(JsonNode.Parse("""
                {"id":"rescue","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                 "mode":"replacement","timing":["figure.beforeDefeat"],"operations":[
                   {"type":"replaceDefeat","operations":[{"type":"recover","resource":"damage","amount":1}]}]}
                """));
        package["effects"] = effects;
        await Import(http, package, token);

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        var hit = await officer.Apply(new { type = "story.trigger", eventId = "hit" }, token);
        var guards = hit.Figures.Where(f => f.Owner == "p1").ToArray();
        Assert.Equal(2, guards.Length);
        Assert.All(guards, f => Assert.Equal(3, f.Health));
        var status = await hero.Apply(new { type = "round.end" }, token);
        if (secondDamage == 2)
        {
            Assert.All(status.Figures.Where(f => f.Owner == "p1"), f => Assert.True(f.Defeated));
            Assert.Equal("done", status.Story!.Result?.Id);
            Assert.False(status.StatusStarting);
            return;
        }

        var first = guards.Single(f => f.Damage == 2).Id;
        var second = guards.Single(f => f.Damage == 1).Id;
        Assert.Equal(!rescue, status.Figures.Single(f => f.Id == first).Defeated);
        Assert.Equal(rescue ? 0 : 1, status.Story!.Events.Count(item => item.Id == "lost"));
        Assert.Equal(2, status.Figures.Single(f => f.Id == second).Health);
        Assert.Null(status.Story.Result);
        var next = await officer.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal(2, next.Round);
        Assert.Equal(!rescue, next.Figures.Single(f => f.Id == first).Defeated);
        Assert.Equal(3, next.Figures.Single(f => f.Id == second).Health);
        Assert.Equal(1, next.Figures.Single(f => f.Id == second).Damage);
    }

    [Fact]
    public async Task GroupStatsFollowTrackersAcrossDeploymentRestartAndUndo()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var heroId = Guid.NewGuid().ToString();
        var officerId = Guid.NewGuid().ToString();
        string room;
        string boostedId;
        string standardId;
        string reserveId;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var package = await StoryDataTests.StoryPackage(http);
            Unit(package, "p1-unit-1")["figures"] = 1;
            Unit(package, "p1-unit-1")["health"] = 5;
            var script = package["scenarios"]![0]!["script"]!;
            script["regions"]!.AsArray().Add(JsonNode.Parse("""{"id":"yard","name":"演习场","cells":[[4,1]]}"""));
            script["setup"]!["groups"] = JsonNode.Parse("""
                [
                  {"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[1,1]],
                   "stats":{"health":{"trackerId":"threat-level","multiplier":2},"speedBonus":1}},
                  {"ref":"standard","unitDefId":"p1-unit-1","seat":"p1","cells":[[2,1]]},
                  {"ref":"reserve","unitDefId":"p1-unit-1","seat":"p1","reserve":true,"cells":[[4,1]],
                   "stats":{"healthBonus":{"trackerId":"threat-level","multiplier":2}}}
                ]
                """);
            script["events"] = JsonNode.Parse("""
                [
                  {"id":"deploy","name":"增派哨兵","when":{"type":"manual"},"mode":"manual","hint":{"text":"部署哨兵"},
                   "actions":[{"type":"deploy","groupRef":"reserve","placement":{"seat":"p1","regionId":"yard"}}]}
                ]
                """);
            package["storybooks"]![0]!["flow"]!["steps"]![0]!["threatLevel"] = 3;
            package["effects"] = JsonNode.Parse("""
                [{"id":"arrival","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
                  "mode":"triggered","timing":["mission.event"],
                  "conditions":{"type":"compare","ref":"mission.eventId","operator":"eq","value":"deploy"},
                  "operations":[{"type":"damage","target":{"kind":"context","selector":"mission.group.reserve"},
                                 "amount":{"ref":"threat-level","multiplier":2}}]}]
                """);
            await Import(http, package, token);

            await using var hero = new TableSession(app, heroId);
            await using var officer = new TableSession(app, officerId);
            room = await StoryEngineTests.Start(http, heroId, token);
            await hero.Connect(room, "运输队", token);
            var initial = await officer.Join(room, "守卫", "p1", token);
            var boosted = Assert.Single(initial.Figures, figure => figure.Owner == "p1" && figure.X == 1);
            var standard = Assert.Single(initial.Figures, figure => figure.Owner == "p1" && figure.X == 2);
            Assert.Equal(6, boosted.Health);
            Assert.Null(standard.Health);
            boostedId = boosted.Id;
            standardId = standard.Id;
            var deployed = await officer.Apply(new { type = "story.trigger", eventId = "deploy" }, token);
            var reserve = Assert.Single(deployed.Figures, figure => figure.Owner == "p1" && figure.X == 4);
            Assert.Equal(11, reserve.Health);
            Assert.Equal(6, reserve.Damage);
            reserveId = reserve.Id;
            await officer.Apply(new { type = "tracker.set", trackerId = "threat-level", value = 4 }, token);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var restored = new TableSession(restarted, officerId);
        var view = await restored.Connect(room, "守卫", token);
        Assert.Equal(8, view.Figures.Single(figure => figure.Id == boostedId).Health);
        Assert.Equal(13, view.Figures.Single(figure => figure.Id == reserveId).Health);
        Assert.Null(view.Figures.Single(figure => figure.Id == standardId).Health);
        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.Equal(6, undone.Figures.Single(figure => figure.Id == boostedId).Health);
        Assert.Equal(11, undone.Figures.Single(figure => figure.Id == reserveId).Health);
        undone = await restored.Apply(new { type = "undo" }, token);
        Assert.DoesNotContain(undone.Figures, figure => figure.Id == reserveId);
    }

    [Fact]
    public async Task TrackerBlockAllowsDecreasesAndDoorHealthDeltasAccumulate()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["doors"] = JsonNode.Parse("""[{"id":"north","edgeIds":["v:6,4"],"attackable":{"health":5}}]""");
        script["setup"]!["actions"] = JsonNode.Parse("""
            [{"type":"tracker.set","id":"threat","value":3},
             {"type":"tracker.blockIncrease","id":"threat","active":true},
             {"type":"tracker.adjust","id":"threat","delta":4},
             {"type":"object.set","target":{"kind":"door","doorId":"north"},"healthDelta":2}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"reinforce","name":"加固北门","when":{"type":"manual"},"mode":"manual","hint":{"text":"加固北门"},
              "actions":[{"type":"object.set","target":{"kind":"door","doorId":"north"},
                          "healthDelta":{"trackerId":"threat","multiplier":2}}]}]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"rise","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"triggered","timing":["mission.start"],
              "operations":[{"type":"resource","resourceId":"threat","target":"p1","delta":2}]}]
            """);
        await Import(http, package, token);

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var initial = await officer.Join(room, "守卫", "p1", token);
        Assert.Equal(3, Threat(initial));
        Assert.Equal(7, initial.Story!.Doors.Single(door => door.Id == "north").Health);
        Assert.Equal(3, Threat(await officer.Apply(new { type = "tracker.set", trackerId = "threat", value = 12 }, token)));
        Assert.Equal(2, Threat(await officer.Apply(new { type = "tracker.adjust", trackerId = "threat", delta = -1 }, token)));
        var reinforced = await officer.Apply(new { type = "story.trigger", eventId = "reinforce" }, token);
        Assert.Equal(11, reinforced.Story!.Doors.Single(door => door.Id == "north").Health);
        var restored = await officer.Apply(new { type = "undo" }, token);
        Assert.Equal(7, restored.Story!.Doors.Single(door => door.Id == "north").Health);
        Assert.Equal(2, Threat(await hero.Apply(new { type = "round.end" }, token)));
    }

    [Fact]
    public async Task MissionIdCanBeReadOutsideStoryEvents()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["setup"]!["actions"] = JsonNode.Parse(
            """[{"type":"tracker.set","id":"threat","value":0}]""");
        // 激活开始不是剧情事件，也要认得当前任务。写着别的任务的那条不能生效。
        package["effects"] = JsonNode.Parse("""
            [{"id":"here","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"triggered","timing":["activation.start"],
              "conditions":{"type":"compare","ref":"mission.id","operator":"eq","value":"crate-run"},
              "operations":[{"type":"resource","resourceId":"threat","target":"p1","delta":2}]},
             {"id":"elsewhere","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"triggered","timing":["activation.start"],
              "conditions":{"type":"compare","ref":"mission.id","operator":"eq","value":"another-run"},
              "operations":[{"type":"resource","resourceId":"threat","target":"p1","delta":5}]}]
            """);
        await Import(http, package, token);

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var initial = await officer.Join(room, "守卫", "p1", token);
        Assert.Equal(0, Threat(initial));
        var figure = initial.Figures.First(item => item.Owner == "p2" && item.X is not null);
        var started = await hero.Apply(new { type = "activation.start", groupId = figure.GroupId, figureId = figure.Id }, token);
        Assert.Equal(2, Threat(started));
    }

    [Fact]
    public async Task CarryingChangesMovementAndDefenseAndWoundUsesActivationTokens()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"]![0]!["faceUp"] = true;
        scenario["tokens"]![0]!["x"] = 3;
        scenario["tokens"]![0]!["y"] = 2;
        var script = scenario["script"]!;
        script["carrierStats"] = JsonNode.Parse("""{"crate":{"speedBonus":-1,"blockBonus":-1}}""");
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[2,1]]}]
            """);
        script["setup"]!["actions"] = JsonNode.Parse("""[{"type":"tracker.set","id":"threat","value":8}]""");
        var attackerDef = Unit(package, "p1-unit-1");
        attackerDef["figures"] = 1;
        attackerDef["attack"] = JsonNode.Parse("""{"type":"ranged","dice":["strike"]}""");
        var defenderDef = Unit(package, "p2-unit-3");
        defenderDef["health"] = 2;
        defenderDef["speed"] = 4;
        defenderDef["defense"] = new JsonArray("guard");
        defenderDef["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
        defenderDef["wounded"] = JsonNode.Parse("""{"speed":4,"health":4}""");
        SetFaces(package, "strike", damage: 2, accuracy: 3);
        SetFaces(package, "guard", block: 1);
        package["effects"] = JsonNode.Parse("""
            [{"id":"wound","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"triggered","timing":["figure.defeated"],
              "conditions":{"type":"compare","ref":"defeat.kind","operator":"eq","value":"wounded"},
              "operations":[{"type":"resource","resourceId":"threat","target":"p1",
                             "delta":{"ref":"defeat.activationTokens","multiplier":-1}}]}]
            """);
        await Import(http, package, token);

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        var defender = initial.Figures.First(figure => figure.Owner == "p2");
        var attacker = Assert.Single(initial.Figures, figure => figure.Owner == "p1");
        var crate = Assert.Single(initial.Tokens, item => item.X == 3 && item.Y == 2);
        await hero.Apply(new { type = "figure.move", figureId = defender.Id, x = 3, y = 1, reason = "布置演习棋子" }, token);
        await hero.Apply(new { type = "group.setActivationTokens", groupId = defender.GroupId, tokens = 2 }, token);
        await hero.Apply(new { type = "activation.start", groupId = defender.GroupId }, token);
        var carrying = await hero.Apply(new { type = "token.pickup", tokenId = crate.Id, figureId = defender.Id }, token);
        Assert.Equal(3, carrying.Figures.Single(figure => figure.Id == defender.Id).Speed);
        var moving = await hero.Apply(new { type = "action.move" }, token);
        Assert.Equal(3, moving.Action.MovementPoints);
        await hero.Apply(new { type = "activation.end" }, token);
        await officer.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var wounded = await officer.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.Id, target = new { kind = "figure", id = defender.Id }
        }, token);
        Assert.True(wounded.Figures.Single(figure => figure.Id == defender.Id).IsWounded);
        Assert.Equal(-1, Assert.Single(wounded.Rolls).Modifiers.Block);
        Assert.Equal(6, Threat(wounded));
        var retracted = await officer.Apply(new { type = "undo" }, token);
        Assert.Equal(8, Threat(retracted));
        Assert.False(retracted.Figures.Single(figure => figure.Id == defender.Id).IsWounded);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegionSpeedUsesSeatAndCurrentFootprintAfterMoveOrMapSwitch(bool switchMap)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        var map = package["maps"]!.AsArray().Single(item => (string?)item!["id"] == (string?)scenario["mapId"])!;
        map["terrain"] = new JsonArray(Enumerable.Repeat(new string('.', (int)map["width"]!), (int)map["height"]!)
            .Select(row => (JsonNode?)JsonValue.Create(row)).ToArray());
        map["edges"] = new JsonArray();
        scenario["zones"] = JsonNode.Parse("""[{"seat":"p2","name":"入口","cells":[[5,1],[5,2]]}]""");
        Unit(package, "p2-unit-3")["speed"] = 4;
        var guard = Unit(package, "p1-unit-1");
        guard["figures"] = 1;
        guard["speed"] = 4;
        guard["size"] = JsonNode.Parse("""{"w":2,"h":1}""");

        var script = scenario["script"]!;
        script["regions"] = JsonNode.Parse("""
            [
              {"id":"yard","name":"院子","cells":[[1,1],[2,1],[5,1]],"speedBonusBySeat":{"p1":1}},
              {"id":"ramp","name":"坡道","cells":[[2,1]],"speedBonusBySeat":{"p1":2}}
            ]
            """);
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","cells":[[1,1]],"stats":{"speedBonus":1}}]
            """);
        var nextMap = map.DeepClone();
        nextMap["id"] = "east-yard";
        script["mapStages"] = new JsonArray(new JsonObject
        {
            ["id"] = "east-yard", ["map"] = nextMap,
            ["regions"] = JsonNode.Parse("""
                [{"id":"yard","name":"院子","cells":[[2,1]],"speedBonusBySeat":{"p1":4}}]
                """)
        });
        script["events"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"shift","name":"换区","mode":"manual","when":{"type":"manual"},
             "hint":{"text":"换到东区"},"actions":[{"type":"map.switch","stageId":"east-yard"}]}
            """));
        await Import(http, package, token);

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        var traveler = Assert.Single(initial.Figures, figure => figure.Owner == "p2" && figure.X == 5 && figure.Y == 1);
        var inspector = Assert.Single(initial.Figures, figure => figure.Owner == "p1");
        Assert.Equal(4, traveler.Speed);
        Assert.Equal(8, inspector.Speed);
        await hero.Apply(new { type = "activation.start", groupId = traveler.GroupId }, token);
        var heroMove = await hero.Apply(new { type = "action.move" }, token);
        Assert.Equal(4, heroMove.Action.MovementPoints);
        await hero.Apply(new { type = "activation.end" }, token);

        await officer.Apply(new { type = "activation.start", groupId = inspector.GroupId }, token);
        var firstMove = await officer.Apply(new { type = "action.move" }, token);
        Assert.Equal(8, firstMove.Action.MovementPoints);
        var changed = switchMap
            ? await officer.Apply(new { type = "story.trigger", eventId = "shift" }, token)
            : await officer.Apply(new { type = "figure.move", figureId = inspector.Id, x = 1, y = 2 }, token);
        Assert.Equal(switchMap ? 8 : 7, changed.Action.MovementPoints);
        Assert.Equal(switchMap ? 9 : 5, changed.Figures.Single(figure => figure.Id == inspector.Id).Speed);
        var secondMove = await officer.Apply(new { type = "action.move" }, token);
        Assert.Equal(switchMap ? 17 : 12, secondMove.Action.MovementPoints);
    }

    private static int Threat(TableView view) => view.Trackers.Single(tracker => tracker.Id == "threat").Value;

    private static JsonNode Unit(JsonObject package, string id) =>
        package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == id)!;

    private static async Task Import(HttpClient http, JsonObject package, CancellationToken token)
    {
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
    }

    private static void SetFaces(JsonObject package, string id, int damage = 0, int accuracy = 0, int block = 0)
    {
        var die = package["dice"]!.AsArray().Single(item => (string?)item!["id"] == id)!;
        die["faces"] = new JsonArray(Enumerable.Range(0, 6).Select(_ =>
            new JsonObject { ["damage"] = damage, ["accuracy"] = accuracy, ["block"] = block }).ToArray());
    }
}

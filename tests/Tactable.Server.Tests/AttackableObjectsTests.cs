using System.Text.Json.Nodes;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class AttackableObjectsTests
{
    [Theory]
    [InlineData("ranged", 0, null)]
    [InlineData("melee", 0, null)]
    [InlineData("ranged", 1, null)]
    [InlineData("ranged", 1, 5)]
    [InlineData("ranged", 1, 2)]
    public async Task ObjectAttackChecksSightAtDeclarationAndAgainAfterMovement(string type, int distance, int? moveTo)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p2-unit-1")!;
        unit["attack"] = new JsonObject { ["type"] = type, ["dice"] = new JsonArray("strike") };
        package["scenarios"]![0]!["tokens"] = JsonNode.Parse("""
            [{"defId":"crate","ref":"crate","x":5,"y":0,"faceUp":true,"attackable":{"health":8}}]
            """);
        if (moveTo is { } destination)
        {
            // 宣攻后走到目标格，或绕到墙后真正失去视线。
            package["maps"]![0]!["edges"]!.AsArray().Add(JsonNode.Parse("""{"id":"v:4,0","kind":"wall"}"""));
            package["effects"] = JsonNode.Parse($$$"""
                [{"id":"step","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["attack.declare"],
                  "operations":[{"type":"move","target":{"kind":"self"},"points":5,"destination":{"x":{{{destination}}},"y":0}}]}]
                """);
        }
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var view = await hero.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token);
        var group = view.Groups[^1];
        var attacker = group.FigureIds[0];
        var target = new { kind = "token", id = Assert.Single(view.Tokens).Id };
        var x = 5 - distance;
        await hero.Apply(new { type = "figure.move", figureId = attacker, x, y = 0 }, token);
        var active = await hero.Apply(new { type = "activation.start", groupId = group.Id }, token);
        Assert.Contains(target.id, Assert.Single(active.Action.Available, a => a.Type == "attack").TargetIds!);
        var landing = await hero.Invoke<LandingView>("QueryLanding", [new { figureId = attacker, x, y = 0 }], token);
        Assert.Contains(target.id, landing.AttackTargetIds);
        var preview = await hero.Invoke<AttackPreview>("QueryAttackPreview",
            [new { attackerFigureId = attacker, target }], token);
        Assert.True(preview.CanSubmit, preview.Reason);
        // 预览会模拟宣攻后的强制移动。真正失去视线时，仍可宣攻，但不掷骰。
        if (moveTo != 2)
        {
            var expected = moveTo == 5 ? 0 : distance;
            Assert.Equal(expected, preview.Distance);
            Assert.Equal(type == "ranged" ? expected : (int?)null, preview.RequiredAccuracy);
        }
        var attack = await hero.Apply(new { type = "attack.declare", attackerFigureId = attacker, target }, token);
        if (moveTo is not null)
            Assert.Equal(moveTo, attack.Figures.Single(f => f.Id == attacker).X);
        if (moveTo == 2)
        {
            Assert.Empty(attack.Rolls);
            Assert.Contains(attack.Log, line => line.Text.Contains("看不到目标"));
        }
        else
            Assert.Equal(new AttackMeasure(moveTo == 5 ? 0 : distance, true, type == "ranged"), Assert.Single(attack.Rolls).Measure);
    }

    [Theory]
    [InlineData("melee", 5, null, 1)]
    [InlineData("ranged", 5, null, 1)]
    [InlineData("ranged", 4, null, 1)]
    [InlineData("ranged", 4, 5, null)]
    [InlineData("melee", 4, null, 2)]
    [InlineData("ranged", 3, 4, null)]
    public async Task DoorAttackMeasuresFromAttackerToDoor(string attackType, int attackerX, int? otherX, int? distance)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var unit = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
        unit["attack"]!["type"] = attackType;
        package["scenarios"]![0]!["script"]!["doors"] = JsonNode.Parse("""
            [{"id":"north","edgeIds":["v:6,4"],"attackable":{"health":2}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        await using var hero = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(roomId, "英雄", token);
        var view = await hero.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token);
        var figures = view.Figures.Where(figure => figure.UnitDefId == "p2-unit-1").ToArray();
        var attackerFigureId = figures[0].Id;
        await hero.Apply(new { type = "figure.move", figureId = attackerFigureId, x = attackerX, y = 4 }, token);
        if (otherX is { } x)
            await hero.Apply(new { type = "figure.move", figureId = figures[1].Id, x, y = 4 }, token);

        view = await hero.Apply(new { type = "attack.roll", attackerFigureId, target = new { kind = "door", id = "north" },
            attackDice = new[] { "strike" }, defenseDice = Array.Empty<string>() }, token);
        Assert.Equal(new AttackMeasure(distance, distance.HasValue, attackType == "ranged"),
            Assert.Single(view.Rolls).Measure);
    }

    [Theory]
    [InlineData("melee", 1, false, false)]
    [InlineData("melee", 2, false, true)]
    [InlineData("ranged", 1, true, false)]
    [InlineData("ranged", 1, false, true)]
    public async Task DoorTargetsRequireReachOrAnEmptyRangedEndpoint(string type, int reach, bool occupied, bool canAttack)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var unit = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
        unit["attack"] = new JsonObject { ["type"] = type, ["dice"] = new JsonArray("strike") };
        if (type == "melee")
            unit["attack"]!["reach"] = reach;
        package["scenarios"]![0]!["script"]!["doors"] = JsonNode.Parse("""
            [{"id":"north","edgeIds":["v:6,4"],"attackable":{"health":6}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "英雄", token);
        var view = await hero.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token);
        var group = view.Groups[^1];
        var attacker = group.FigureIds[0];
        await hero.Apply(new { type = "figure.move", figureId = attacker, x = 4, y = 4 }, token);
        if (occupied)
            await hero.Apply(new { type = "figure.move", figureId = group.FigureIds[1], x = 5, y = 4 }, token);
        var active = await hero.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var targets = active.Action.Available.Single(item => item.Type == "attack").TargetIds!;
        Assert.Equal(canAttack, targets.Contains("north"));
        var op = new { type = "attack.declare", attackerFigureId = attacker, target = new { kind = "door", id = "north" } };
        Assert.Equal(canAttack, (await hero.Invoke<AttackPreview>("QueryAttackPreview", [op], token)).CanSubmit);
        if (canAttack)
            Assert.Equal(type == "melee" ? 2 : 1, Assert.Single((await hero.Apply(op, token)).Rolls).Measure!.Distance);
        else
            Assert.False((await hero.Do(op, token)).Ok);
    }

    [Theory]
    [InlineData("token", false, false)]
    [InlineData("token", false, true)]
    [InlineData("token", true, false)]
    [InlineData("door", false, false)]
    [InlineData("door", true, false)]
    [InlineData("token", false, false, "p1")]
    [InlineData("token", false, false, "p2")]
    [InlineData("token", false, false, "p1", true)]
    [InlineData("door", false, false, "p1")]
    [InlineData("door", false, false, "p2")]
    public async Task AttackableObjectCanIgnoreFigureSightDuringPreviewAndAttack(
        string targetKind, bool ignoreFigureBlockers, bool onTarget, string? ignoredSeat = null, bool neutral = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        if (neutral)
            package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p1-unit-1")!["ignoreMissionAffiliation"] = true;
        var visible = ignoreFigureBlockers || onTarget || ignoredSeat == "p1" && !neutral;
        var objectTarget = targetKind == "token"
            ? """{"kind":"token","ref":"crate"}"""
            : """{"kind":"door","doorId":"north"}""";
        if (targetKind == "token")
        {
            var targetSetup = scenario["tokens"]![0]!;
            targetSetup["faceUp"] = true;
            targetSetup["ref"] = "crate";
            targetSetup["x"] = 5;
            targetSetup["y"] = 0;
            targetSetup["attackable"] = JsonNode.Parse("""{"health":4}""");
            targetSetup["attackable"]!["ignoreFigureBlockers"] = ignoreFigureBlockers;
            targetSetup["attackable"]!["ignoreFigureBlockerSeat"] = ignoredSeat;
        }
        else
        {
            scenario["script"]!["doors"] = JsonNode.Parse("""
                [{"id":"north","edgeIds":["v:6,4"],"attackable":{"health":4}}]
                """);
            scenario["script"]!["doors"]![0]!["attackable"]!["ignoreFigureBlockers"] = ignoreFigureBlockers;
            scenario["script"]!["doors"]![0]!["attackable"]!["ignoreFigureBlockerSeat"] = ignoredSeat;
        }
        scenario["script"]!["events"] = JsonNode.Parse($$$"""
            [{"id":"reinforce","name":"加固物件","when":{"type":"manual"},"mode":"manual",
              "hint":{"text":"确认加固"},"actions":[{"type":"object.set",
                "target":{{{objectTarget}}},"attackable":{"health":6}}]}]
            """);
        var attackerUnit = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
        attackerUnit["attack"] = JsonNode.Parse("""{"type":"ranged","dice":["strike"],"rerolls":0}""");
        var strike = package["dice"]!.AsArray().First(die => (string?)die!["id"] == "strike")!;
        foreach (var face in strike["faces"]!.AsArray())
        {
            face!["damage"] = 1;
            face["accuracy"] = 8;
            face["surge"] = 0;
        }
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        await using var hero = new TableSession(app);
        await using var commander = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(roomId, "运输队", token);
        await commander.Join(roomId, "守卫", "p1", token);
        var view = await hero.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token);
        var attacker = view.Figures.First(figure => figure.UnitDefId == "p2-unit-1");
        var targetY = targetKind == "token" ? 0 : 4;
        await hero.Apply(new { type = "figure.move", figureId = attacker.Id, x = 2, y = targetY }, token);
        view = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var blocker = view.Figures.First(figure => figure.UnitDefId == "p1-unit-1");
        await commander.Apply(new { type = "figure.move", figureId = blocker.Id, x = onTarget ? 5 : 3, y = targetY, reason = "补记剧本布置" }, token);
        view = await commander.Apply(new { type = "story.trigger", eventId = "reinforce" }, token);
        Assert.Contains(view.Log, entry => entry.Text.EndsWith("可以被攻击，生命 6", StringComparison.Ordinal));

        var targetId = targetKind == "token"
            ? Assert.Single(view.Tokens, item => item.DefId == "crate" && item.X == 5 && item.Y == 0).Id
            : Assert.Single(view.Story!.Doors, item => item.Id == "north").Id;
        var targetHealth = targetKind == "token"
            ? view.Tokens.Single(item => item.Id == targetId).Health
            : view.Story!.Doors.Single(item => item.Id == targetId).Health;
        Assert.Equal(6, targetHealth);
        view = await hero.Apply(new { type = "attack.roll", attackerFigureId = attacker.Id,
            target = new { kind = targetKind, id = targetId }, attackDice = new[] { "strike" },
            defenseDice = Array.Empty<string>() }, token);
        var manual = Assert.Single(view.Rolls);
        Assert.Equal(visible, manual.Measure!.Los);
        if (visible)
        {
            Assert.Equal(3, manual.Measure.Distance);
            Assert.True(manual.Tally!.Hit);
            view = await hero.Apply(new { type = "roll.modify", rollId = manual.Id, accuracy = -7 }, token);
            Assert.False(Assert.Single(view.Rolls).Tally!.Hit);
            await hero.Apply(new { type = "undo" }, token);
        }
        await hero.Apply(new { type = "undo" }, token);
        view = await hero.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var targetIds = view.Action.Available.Single(item => item.Type == "attack").TargetIds!;
        var preview = await hero.Invoke<AttackPreview>("QueryAttackPreview",
            [new { attackerFigureId = attacker.Id, target = new { kind = targetKind, id = targetId } }], token);
        Assert.Equal(visible, preview.CanSubmit);
        if (visible)
        {
            Assert.Contains(targetId, targetIds);
            view = await hero.Apply(new { type = "attack.declare", attackerFigureId = attacker.Id,
                target = new { kind = targetKind, id = targetId } }, token);
            Assert.Equal(targetId, Assert.Single(view.Rolls).Target!.Id);
        }
        else
        {
            Assert.DoesNotContain(targetId, targetIds);
            var result = await hero.Do(new { type = "attack.declare", attackerFigureId = attacker.Id,
                target = new { kind = targetKind, id = targetId } }, token);
            Assert.False(result.Ok);
            Assert.Equal(targetKind == "door" ? "看不到这扇门，换个位置再瞄准" : "看不到目标，换个位置或目标", result.Error);
        }
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(2, false)]
    public async Task DoorMarkersStackOnAttackAndOpeningAndUndoTogether(int count, bool destroyed)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["doors"] = JsonNode.Parse("""[{"id":"north","edgeIds":["v:6,4"],"attackable":{"health":1}}]""");
        var events = new JsonArray();
        var effects = new JsonArray();
        // 两枚标记用不同引用绑定同一扇门。未放置的标记既不反击，也不触发开门奖励。
        for (var i = 1; i <= 2; i++)
        {
            events.Add(JsonNode.Parse($$$"""
                {"id":"arm-{{{i}}}","name":"加固","mode":"manual","when":{"type":"manual"},"hint":{"text":"放置警报器"},
                 "actions":[{"type":"token.place","ref":"alarm-{{{i}}}","defId":"beacon","x":6,"y":4,"faceUp":true},
                   {"type":"object.set","target":{"kind":"door","doorId":"north"},"healthDelta":1}]}
                """));
            events.Add(JsonNode.Parse($$$"""
                {"id":"alarm-open-{{{i}}}","name":"开门警报","when":{"type":"all","conditions":[
                  {"type":"door","doorId":"north","state":"opened"},
                  {"type":"token","refs":["alarm-{{{i}}}"],"state":"present"}]},
                 "actions":[{"type":"tracker.adjust","id":"threat","delta":1}]}
                """));
            effects.Add(JsonNode.Parse($$$"""
                {"id":"response-{{{i}}}","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
                 "mode":"script","timing":["attack.after"],"conditions":{"type":"all","all":[
                   {"type":"compare","ref":"attack.targetKind","operator":"eq","value":"door"},
                   {"type":"compare","ref":"attack.target","operator":"eq","value":"north"},
                   {"type":"hasTargets","target":{"kind":"context","selector":"mission.token.alarm-{{{i}}}","objectKind":"token"}}]},
                 "operations":[{"type":"damage","amount":1,"target":{"kind":"attacker"}}]}
                """));
        }
        script["events"] = events;
        package["effects"] = effects;
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p2-unit-1")!;
        unit["attack"] = JsonNode.Parse("""{"type":"ranged","dice":["strike"],"rerolls":0}""");
        var die = package["dice"]!.AsArray().Single(item => (string?)item!["id"] == "strike")!;
        foreach (var face in die["faces"]!.AsArray())
        {
            face!["damage"] = destroyed ? 3 : 0;
            face["accuracy"] = 8;
            face["surge"] = 0;
        }
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        for (var i = 1; i <= count; i++)
            Assert.Contains((await officer.Apply(new { type = "story.trigger", eventId = $"arm-{i}" }, token)).Log,
                entry => entry.Text.EndsWith($"门生命改为 {i + 1}", StringComparison.Ordinal));

        var view = await hero.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token);
        var attacker = view.Figures.First(figure => figure.UnitDefId == "p2-unit-1");
        await hero.Apply(new { type = "figure.move", figureId = attacker.Id, x = 5, y = 4 }, token);
        var active = await hero.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        Assert.Equal(1 + count, Assert.Single(active.Story!.Doors).Health);
        var result = await hero.Apply(new { type = "attack.declare", attackerFigureId = attacker.Id,
            target = new { kind = "door", id = "north" } }, token);
        Assert.Equal(count, result.Figures.Single(figure => figure.Id == attacker.Id).Damage);
        Assert.Equal(Threat(active) + (destroyed ? count : 0), Threat(result));

        var restored = await hero.Apply(new { type = "undo" }, token);
        Assert.Equal(0, restored.Figures.Single(figure => figure.Id == attacker.Id).Damage);
        Assert.Equal(Threat(active), Threat(restored));
        Assert.Equal(1 + count, Assert.Single(restored.Story!.Doors).Health);

        static int Threat(TableView table) => table.Trackers.Single(tracker => tracker.Id == "threat").Value;
    }

    [Fact]
    public async Task LethalAttackAutomaticallyDestroysAndOpensDoor()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["doors"] = JsonNode.Parse("""
            [{"id":"north","edgeIds":["v:6,4"],"name":"North gate","nameZh":"北门",
              "locked":true,"attackable":{"health":2}}]
            """);
        script["events"] = JsonNode.Parse("""
            [
              {"id":"breach","name":"门已受重创","when":{"type":"objectDamage",
                "target":{"kind":"door","doorId":"north"},"op":"gte","value":"health"}},
              {"id":"open","name":"北门已开","story":{"text":"北门已开"},"when":{"type":"door","doorId":"north","state":"opened"}},
              {"id":"removed","name":"北门已拆","story":{"text":"北门已拆"},"when":{"type":"door","doorId":"north","state":"removed"}}
            ]
            """);
        var die = package["dice"]!.AsArray().First(die => (string?)die!["id"] == "strike")!;
        foreach (var face in die["faces"]!.AsArray())
        {
            face!["damage"] = 3;
            face["accuracy"] = 8;
        }
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        await using var hero = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var view = await hero.Connect(roomId, "英雄", token);
        Assert.True(Assert.Single(view.Story!.Doors).Locked);
        var doorTarget = new { kind = "door", id = "north" };
        var noChange = await hero.Do(new { type = "object.adjust", target = doorTarget, damage = -1 }, token);
        Assert.Equal("noChange", noChange.Code);
        var adjusted = await hero.Apply(new { type = "object.adjust", target = doorTarget, damage = 1 }, token);
        Assert.Equal(view.Seq + 1, adjusted.Seq);
        var hit = Assert.Single(adjusted.Log.Last().Changes!);
        Assert.Equal("north", hit.DoorId);
        Assert.Equal(2, hit.HpBefore);
        Assert.Equal(1, hit.HpAfter);
        var repaired = await hero.Apply(new { type = "object.adjust", target = doorTarget, damage = -5 }, token);
        var heal = Assert.Single(repaired.Log.Last().Changes!);
        Assert.Equal("heal", heal.Kind);
        Assert.Equal(1, heal.Amount);
        Assert.Equal(2, heal.HpAfter);
        Assert.Equal("门已锁", (await hero.Do(new { type = "door.toggle", doorId = "north" }, token)).Error);
        Assert.Equal("门已锁", (await hero.Do(new { type = "door.toggle", edgeId = "v:6,4" }, token)).Error);
        view = await hero.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token);
        var attackerFigureId = view.Figures.First(figure => figure.UnitDefId == "p2-unit-1").Id;
        view = await hero.Apply(new { type = "figure.move", figureId = attackerFigureId, x = 5, y = 4 }, token);

        var target = new { kind = "door", id = "north" };
        view = await hero.Apply(new { type = "attack.roll", attackerFigureId, target,
            attackDice = new[] { "strike" }, defenseDice = Array.Empty<string>() }, token);
        var roll = Assert.Single(view.Rolls);
        Assert.Equal(3, roll.Tally!.NetDamage);
        Assert.Equal("north", roll.Target!.Id);
        Assert.Null(roll.TargetFigureId);
        var rollId = roll.Id;
        view = await hero.Apply(new { type = "attack.apply", rollId }, token);
        Assert.Contains(view.Log, row => row.Summary?.Contains("生命2→0") == true);
        Assert.Null(Assert.Single(view.Story!.Doors).Health);
        Assert.DoesNotContain(view.Map.Edges, edge => edge.Id == "v:6,4");
        Assert.Equal(new[] { "open", "removed" }, view.Story.Events.Select(item => item.Id));
        Assert.Contains(view.Log, entry => entry.Seq == view.Seq && entry.Text.Contains("北门"));

        view = await hero.Apply(new { type = "undo" }, token);
        Assert.Contains(view.Map.Edges, edge => edge.Id == "v:6,4" && !edge.Open);
        Assert.Equal(0, Assert.Single(view.Story!.Doors).Damage);
        Assert.Empty(view.Story.Events);
    }

    [Theory]
    [InlineData(6, 1)]
    [InlineData(5, 1)]
    [InlineData(5, 6)]
    public async Task ObjectAttackGrantsAttackerKeywordOnlyAfterDamage(int distance, int accuracy)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        var targetSetup = scenario["tokens"]!.AsArray()[1]!;
        scenario["tokens"]!.AsArray()[0]!["ref"] = null;
        targetSetup["ref"] = "crate";
        targetSetup["faceUp"] = true;
        targetSetup["y"] = 0;
        targetSetup["attackable"] = JsonNode.Parse("""{"health":6}""");
        package["effects"] = JsonNode.Parse("""
            [{"id":"training","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
              "mode":"activated","timing":["attack.surgeResolve"],"nameZh":"演习","textZh":"演习",
              "cost":{"type":"surge","amount":1},"operations":[
                {"type":"applyCondition","conditionId":"stalled","target":{"kind":"self"},"requiresAttackDamage":true},
                {"type":"applyCondition","conditionId":"stalled","target":{"kind":"target"}}]}]
            """);
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p2-unit-1")!;
        unit["attack"] = JsonNode.Parse("""{"type":"ranged","dice":["strike"],"rerolls":0}""");
        var die = package["dice"]!.AsArray().First(die => (string?)die!["id"] == "strike")!;
        foreach (var face in die["faces"]!.AsArray())
        {
            face!["damage"] = 1;
            face["accuracy"] = accuracy;
            face["surge"] = 2;
        }
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        await using var hero = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var view = await hero.Connect(roomId, "英雄", token);
        view = await hero.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token);
        var attacker = view.Figures.First(figure => figure.UnitDefId == "p2-unit-1");
        var crate = Assert.Single(view.Tokens, item => item.DefId == "crate" && item.Health == 6);
        await hero.Apply(new { type = "figure.move", figureId = attacker.Id, x = crate.X - distance, y = crate.Y }, token);

        var target = new { kind = "token", id = crate.Id };
        await hero.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        view = await hero.Apply(new { type = "attack.declare", attackerFigureId = attacker.Id, target }, token);
        var first = Assert.IsType<ChoiceView>(view.Action.Choice);
        var option = Assert.Single(first.Options!, item => item.Label.Contains("演习"));
        view = await hero.Apply(new { type = "choice.resolve", choiceId = first.Id, optionId = option.Id,
            seq = view.Seq, requestId = "pay" }, token);
        Assert.DoesNotContain("stalled", view.Figures.Single(f => f.Id == attacker.Id).Conditions);
        view = await hero.Apply(new { type = "choice.resolve", choiceId = view.Action.Choice!.Id,
            optionId = "finish", seq = view.Seq, requestId = "finish" }, token);
        var hit = accuracy >= distance;
        Assert.Equal(hit ? 1 : 0, Assert.Single(view.Rolls).DamageSuffered);
        Assert.Equal(hit, view.Figures.Single(f => f.Id == attacker.Id).Conditions.Contains("stalled"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false, 6, 5, 3)]
    [InlineData(true, false, 6, 2, 5)]
    [InlineData(true, false, 8, 7, 3)]
    [InlineData(true, false, 8, 7, 4)]
    public async Task LethalAttackRemovesOrIncapacitatesTokenAccordingToRules(
        bool automatic, bool retain, int health = 2, int previous = 0, int damage = 3)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        var targetSetup = scenario["tokens"]!.AsArray()[1]!;
        scenario["tokens"]!.AsArray()[0]!["ref"] = null;
        targetSetup["ref"] = "crate";
        targetSetup["faceUp"] = true;
        var neutral = previous > 0;
        var block = neutral ? 2 : 0;
        if (neutral)
            package["tokens"]!.AsArray().Single(t => (string?)t!["id"] == "crate")!["neutralFigure"] = true;
        targetSetup["attackable"] = new JsonObject { ["health"] = health, ["defense"] = new JsonObject { ["block"] = block } };
        if (retain)
            targetSetup["attackable"]!["retainOnDefeat"] = true;
        scenario["script"]!["events"] = JsonNode.Parse("""
            [{"id":"destroyed","name":"标记物摧毁","story":{"text":"标记物摧毁"},"when":{"type":"token","refs":["crate"],"state":"removed","reason":"destroyed"}},
             {"id":"disabled","name":"补给箱失能","story":{"text":"补给箱失能"},"when":{"type":"objectDamage","target":{"kind":"token","ref":"crate"},"op":"gte","value":"health"}}]
            """);
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p2-unit-1")!;
        unit["attack"] = JsonNode.Parse("""{"type":"ranged","dice":["strike"],"rerolls":0}""");
        var die = package["dice"]!.AsArray().First(die => (string?)die!["id"] == "strike")!;
        foreach (var face in die["faces"]!.AsArray())
        {
            face!["damage"] = damage + block;
            face["accuracy"] = 8;
            face["surge"] = 0;
        }
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        await using var hero = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var view = await hero.Connect(roomId, "英雄", token);
        view = await hero.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token);
        var attacker = view.Figures.First(figure => figure.UnitDefId == "p2-unit-1");
        var crate = Assert.Single(view.Tokens, item => item.DefId == "crate" && item.Health == health);
        await hero.Apply(new { type = "figure.move", figureId = attacker.Id, x = crate.X - 1, y = crate.Y }, token);

        var target = new { kind = "token", id = crate.Id };
        if (neutral)
        {
            await using var commander = new TableSession(app);
            await commander.Join(roomId, "指挥官", "p1", token);
            await commander.Apply(new { type = "object.adjust", target, damage = previous }, token);
        }
        var manualAttack = new { type = "attack.roll", attackerFigureId = attacker.Id,
            target, attackDice = new[] { "strike" }, defenseDice = Array.Empty<string>() };
        if (automatic)
        {
            await hero.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
            view = await hero.Apply(new { type = "attack.declare", attackerFigureId = attacker.Id, target }, token);
        }
        else
        {
            view = await hero.Apply(manualAttack, token);
            view = await hero.Apply(new { type = "attack.apply", rollId = Assert.Single(view.Rolls).Id }, token);
        }

        if (automatic)
        {
            var roll = Assert.Single(view.Rolls);
            var suffered = neutral || retain ? health - previous : damage;
            Assert.Equal(suffered, roll.DamageSuffered);
            Assert.Contains($"实受{suffered}，生命{health - previous}→0",
                Assert.Single(view.Log, row => row.Kind == "attack.result").Summary);
            Assert.Contains($"主目标实际受到 {suffered} 点伤害。", roll.AttackDetails!);
        }
        if (retain)
        {
            var disabled = Assert.Single(view.Tokens, item => item.Id == crate.Id);
            Assert.Equal(crate.X, disabled.X);
            Assert.Equal(crate.Y, disabled.Y);
            Assert.Equal(2, disabled.Damage);
            Assert.True(disabled.Incapacitated);
            Assert.Equal("disabled", Assert.Single(view.Story!.Events).Id);
            if (!automatic)
                Assert.Equal("物件已失去行动能力", (await hero.Do(manualAttack, token)).Error);
        }
        else
        {
            Assert.DoesNotContain(view.Tokens, item => item.Id == crate.Id);
            Assert.Equal("destroyed", Assert.Single(view.Story!.Events).Id);
        }

        view = await hero.Apply(new { type = "undo" }, token);
        var restored = Assert.Single(view.Tokens, item => item.Id == crate.Id);
        Assert.Equal(previous, restored.Damage);
        Assert.False(restored.Incapacitated);
        Assert.Empty(view.Story!.Events);
    }

    [Theory]
    [InlineData("token", 2, "pay", 0, 1)]
    [InlineData("token", 2, "skip", 2, 3)]
    [InlineData("token", 1, null, 1, 3)]
    [InlineData("door", 2, "pay", 0, 1)]
    public async Task CommanderCanPayForObjectDefenseBeforeRolling(
        string targetKind, int threat, string? option, int remainingThreat, int damage)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        var attackable = JsonNode.Parse("""{"health":7,"defense":{"threatResponse":{"cost":2,"block":2}}}""")!;
        if (targetKind == "door")
        {
            var door = JsonNode.Parse("""{"id":"north","edgeIds":["v:6,4"]}""")!;
            door["attackable"] = attackable;
            scenario["script"]!["doors"] = new JsonArray(door);
        }
        else
        {
            var crateSetup = scenario["tokens"]!.AsArray()[1]!;
            crateSetup["faceUp"] = true;
            crateSetup["attackable"] = attackable;
        }
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p2-unit-1")!;
        unit["attack"] = JsonNode.Parse("""{"type":"ranged","dice":["strike"],"rerolls":0}""");
        var die = package["dice"]!.AsArray().Single(item => (string?)item!["id"] == "strike")!;
        foreach (var face in die["faces"]!.AsArray())
        {
            face!["damage"] = 3;
            face["accuracy"] = 8;
            face["surge"] = 0;
        }
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        await using var hero = new TableSession(app);
        await using var commander = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(roomId, "英雄", token);
        await commander.Join(roomId, "指挥官", "p1", token);
        await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = threat }, token);
        var view = await hero.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token);
        var attacker = view.Figures.First(figure => figure.UnitDefId == "p2-unit-1");
        var crate = view.Tokens.SingleOrDefault(item => item.Health == 7);
        var target = new { kind = targetKind, id = crate?.Id ?? "north" };
        await hero.Apply(new { type = "figure.move", figureId = attacker.Id, x = crate?.X - 1 ?? 5, y = crate?.Y ?? 4 }, token);
        await hero.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        view = await hero.Apply(new { type = "attack.declare", attackerFigureId = attacker.Id, target }, token);
        if (option is not null)
        {
            Assert.Empty(view.Rolls);
            Assert.Null(view.Action.Choice!.Options);
            await using var reconnected = new TableSession(app, commander.PlayerId);
            var pending = await reconnected.Connect(roomId, "指挥官", token);
            var choice = Assert.IsType<ChoiceView>(pending.Action.Choice);
            Assert.Equal("attack.objectDefense", choice.Kind);
            Assert.Equal(new[] { "skip", "pay" }, choice.Options!.Select(item => item.Id));
            Assert.Equal(threat, pending.Trackers.Single(item => item.Id == "threat").Value);
            var resolved = await reconnected.Do(new { type = "choice.resolve", choiceId = choice.Id, optionId = option,
                seq = pending.Seq, requestId = "object-defense-response" }, token);
            Assert.True(resolved.Ok, resolved.Error);
            Assert.NotNull(resolved.Seq);
            view = await hero.View(update => update.Seq == resolved.Seq && update.Action.Choice is null, token);
        }

        Assert.Null(view.Action.Choice);
        var roll = Assert.Single(view.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal("p2", roll.Seat);
        Assert.Equal(damage, roll.DamageSuffered);
        Assert.Equal(remainingThreat, view.Trackers.Single(item => item.Id == "threat").Value);
        view = await hero.Apply(new { type = "undo" }, token);
        Assert.Equal(threat, view.Trackers.Single(item => item.Id == "threat").Value);
        Assert.Empty(view.Rolls);
        Assert.Equal(2, view.Action.ActionsLeft);
        Assert.Equal(0, crate is null ? Assert.Single(view.Story!.Doors).Damage : view.Tokens.Single(item => item.Id == crate.Id).Damage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AttackingObjectOnBlockingCellNeedsExplicitSightEndpoint(bool enabled)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        var marker = scenario["tokens"]![0]!;
        marker["faceUp"] = true;
        marker["attackable"] = JsonNode.Parse("""{"health":6}""");
        package["maps"]![0]!["terrain"]![2] = ".....#......";
        scenario["script"]![enabled ? "objectSightEndpointRefs" : "mobileDistanceEndpointRefs"] = new JsonArray("crate");
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p2-unit-1")!;
        unit["attack"] = JsonNode.Parse("""{"type":"ranged","dice":["strike"],"rerolls":0}""");
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var view = await hero.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token);
        var attacker = view.Figures.First(f => f.UnitDefId == "p2-unit-1");
        var crate = Assert.Single(view.Tokens, t => t.Health == 6);
        var target = new { kind = "token", id = crate.Id };
        await hero.Apply(new { type = "figure.move", figureId = attacker.Id, x = 3, y = 2 }, token);
        view = await hero.Apply(new { type = "attack.roll", attackerFigureId = attacker.Id, target,
            attackDice = new[] { "strike" }, defenseDice = Array.Empty<string>() }, token);
        Assert.Equal(new AttackMeasure(enabled ? 2 : null, enabled, true), Assert.Single(view.Rolls).Measure);
        await hero.Apply(new { type = "undo" }, token);
        view = await hero.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        Assert.Equal(enabled, view.Action.Available.Any(a => a.Type == "attack" && a.TargetIds?.Contains(crate.Id) == true));
        if (enabled)
        {
            view = await hero.Apply(new { type = "attack.declare", attackerFigureId = attacker.Id, target }, token);
            Assert.Equal(crate.Id, Assert.Single(view.Rolls).Target!.Id);
            Assert.Equal('#', view.Map.Terrain[2][5]);
        }
    }

    [Fact]
    public async Task TokenOnlyDamageSkipsFiguresInTheSameMission()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"]![0]!["faceUp"] = true;
        scenario["tokens"]![0]!["attackable"] = JsonNode.Parse("""{"health":4}""");
        scenario["script"]!["setup"]!["groups"]![0]!["reserve"] = false;
        scenario["script"]!["setup"]!["groups"]![0]!["regionId"] = "depot";
        package["effects"] = JsonNode.Parse("""
            [{"id":"wear","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"triggered","timing":["mission.start"],"operations":[
                {"type":"forEachTarget","limit":8,"target":{"kind":"playerChoice","objectKind":"damageable","tokensOnly":true},
                 "operations":[{"type":"damage","amount":1}]}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var view = await hero.Connect(roomId, "英雄", token);
        Assert.Contains(view.Figures, figure => figure.X != null);
        Assert.All(view.Figures, figure => Assert.Equal(0, figure.Damage));
        Assert.Equal(1, Assert.Single(view.Tokens, item => item.Health == 4).Damage);
    }

    [Theory]
    [InlineData("object.set")]
    [InlineData("token.flip")]
    [InlineData("token.remove")]
    public async Task StoryBatchSkipsDestroyedTokenButSingleTargetStillWarnsCommander(string operation)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        var targets = scenario["tokens"]!.AsArray();
        targets[1]!["ref"] = "second";
        foreach (var item in targets.Take(2))
        {
            item!["faceUp"] = true;
            item["attackable"] = JsonNode.Parse("""{"health":4}""");
        }
        string ActionFor(string id) => operation == "object.set"
            ? $$$"""{"type":"object.set","target":{"kind":"token","ref":"{{{id}}}"},"attackable":{"health":7}}"""
            : $$$"""{"type":"{{{operation}}}","ref":"{{{id}}}"}""";
        scenario["script"]!["events"] = JsonNode.Parse($$$"""
            [{"id":"alarm","name":"仓库警报","when":{"type":"token","refs":["crate"],"state":"removed","reason":"destroyed"},
              "choice":{"seat":"p1","options":["all"],"optional":true}},
             {"id":"all","name":"处理所有补给箱","mode":"manual","when":{"type":"manual"},"hint":{"text":"全选"},
              "actions":[{{{ActionFor("crate")}}},{{{ActionFor("second")}}}]},
             {"id":"single","name":"处理第一箱","mode":"manual","when":{"type":"manual"},"hint":{"text":"单选"},
              "actions":[{{{ActionFor("crate")}}}]}]
            """);
        // 同一事件给不同标记设不同生命，也要保留单独点名时的提醒。
        if (operation == "object.set")
            scenario["script"]!["events"]![2]!["actions"]!.AsArray().Add(JsonNode.Parse("""
                {"type":"object.set","target":{"kind":"token","ref":"second"},"attackable":{"health":5}}
                """));
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var commander = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var initial = await commander.Join(room, "守卫", "p1", token);
        var boxes = initial.Tokens.Where(item => item.Health == 4).ToArray();
        Assert.Equal(2, boxes.Length);
        var pending = await commander.Apply(new { type = "token.remove", tokenId = boxes[0].Id, reason = "destroyed" }, token);
        Assert.Equal("story.event", pending.Action.Choice!.Kind);
        var done = await commander.Apply(new { type = "choice.resolve", choiceId = pending.Action.Choice.Id,
            optionId = "all", seq = pending.Seq, requestId = "all-boxes" }, token);
        const string missing = "标记物当前不在桌上";
        Assert.DoesNotContain(done.Log, entry => entry.Text.Contains(missing));
        Assert.DoesNotContain(done.Tokens, item => item.Id == boxes[0].Id);
        var remaining = done.Tokens.SingleOrDefault(item => item.Id == boxes[1].Id);
        if (operation == "object.set")
        {
            Assert.Equal(7, remaining!.Health);
            Assert.Single(done.Log, entry => entry.Seq == done.Seq && entry.Text.Contains("生命 7"));
        }
        else if (operation == "token.flip")
            Assert.False(remaining!.FaceUp);
        else
            Assert.Null(remaining);

        var single = await commander.Apply(new { type = "story.trigger", eventId = "single" }, token);
        Assert.Single(single.Log, entry => entry.Seq == single.Seq && entry.Text.Contains(missing));
        if (operation == "object.set")
            Assert.Equal(5, single.Tokens.Single(item => item.Id == boxes[1].Id).Health);
        var publicView = await hero.View(view => view.Seq == single.Seq, token);
        Assert.DoesNotContain(publicView.Log, entry => entry.Text.Contains(missing));
    }

    [Fact]
    public async Task EffectDamageDestroysBothObjectsAndTriggersTheirSharedEventOnce()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        var targets = scenario["tokens"]!.AsArray();
        targets[1]!["ref"] = "second";
        foreach (var item in targets.Take(2))
        {
            item!["faceUp"] = true;
            item["attackable"] = JsonNode.Parse("""{"health":8}""");
        }
        scenario["script"]!["events"] = JsonNode.Parse("""
            [{"id":"cleared","name":"清理完毕","story":{"text":"通道已打通"},
              "when":{"type":"token","refs":["crate","second"],"state":"removed","reason":"destroyed","minCount":2}}]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"wear","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"triggered","timing":["mission.start"],"operations":[
                {"type":"forEachTarget","limit":2,"target":{"kind":"playerChoice","objectKind":"damageable","tokensOnly":true},
                 "operations":[{"type":"damage","amount":7},{"type":"damage","amount":2}]}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var view = await hero.Connect(roomId, "英雄", token);
        Assert.DoesNotContain(view.Tokens, item => item.Health == 8);
        Assert.Equal("cleared", Assert.Single(view.Story!.Events).Id);
    }

    [Fact]
    public async Task RemovedTokenChangeUsesVisibilityBeforeRemoval()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"]![0]!["audience"] = "p1";
        scenario["tokens"]![0]!["attackable"] = JsonNode.Parse("""{"health":4}""");
        scenario["script"]!["events"] = JsonNode.Parse("""
            [{"id":"collect","name":"回收器材","when":{"type":"manual"},"mode":"manual",
              "hint":{"text":"回收器材"},"actions":[{"type":"token.remove","ref":"crate"}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        await using var hero = new TableSession(app);
        await using var commander = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(roomId, "英雄", token);
        var view = await commander.Join(roomId, "指挥官", "p1", token);
        var hidden = view.Tokens[0];
        await using var observer = new TableSession(app);
        await observer.Connect(roomId, "看客", token);
        var taken = await commander.Apply(new { type = "story.trigger", eventId = "collect" }, token);
        Assert.Contains(taken.Log.SelectMany(e => e.Changes ?? []), c => c.Kind == "token.remove" && c.TokenId == hidden.Id);
        foreach (var other in new[] { hero, observer })
        {
            var visible = await other.View(v => v.Seq == taken.Seq, token);
            Assert.DoesNotContain(visible.Log.SelectMany(e => e.Changes ?? []), c => c.TokenId == hidden.Id);
        }
    }

    [Fact]
    public async Task SecretTokenDamageAndRollAreVisibleOnlyToCommander()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"]![0]!["audience"] = "p1";
        scenario["tokens"]![0]!["attackable"] = JsonNode.Parse("""{"health":4}""");
        scenario["script"]!["events"] = JsonNode.Parse("""
            [{"id":"harden","name":"加固物件","when":{"type":"manual"},"mode":"manual","audience":"p1",
              "hint":{"text":"确认加固"},"actions":[{"type":"object.set",
                "target":{"kind":"token","ref":"crate"},"attackable":{"health":7}}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        await using var hero = new TableSession(app);
        await using var commander = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(roomId, "英雄", token);
        var view = await commander.Join(roomId, "指挥官", "p1", token);
        var hidden = view.Tokens[0];
        var target = new { kind = "token", id = hidden.Id };
        Assert.False((await hero.Do(new { type = "object.adjust", target, damage = 2 }, token)).Ok);
        await commander.Apply(new { type = "object.adjust", target, damage = 2 }, token);
        view = await commander.Apply(new { type = "story.trigger", eventId = "harden" }, token);
        Assert.Equal(7, view.Tokens[0].Health);
        Assert.Equal(2, view.Tokens[0].Damage);
        view = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        view = await commander.Apply(new { type = "attack.roll", attackerFigureId = view.Figures.Last().Id,
            target, label = "秘密物件", attackDice = new[] { "strike" }, defenseDice = Array.Empty<string>() }, token);
        var hiddenRoll = Assert.Single(view.Rolls);
        Assert.Contains("暗面标记", hiddenRoll.Label);
        Assert.Equal("暗面标记", hiddenRoll.TargetLabel);
        Assert.False(hiddenRoll.TargetMultiCell);
        var publicView = await hero.View(update => update.Seq == view.Seq, token);
        Assert.Empty(publicView.Rolls);
        Assert.DoesNotContain(publicView.Tokens, item => item.Id == hidden.Id);
        Assert.DoesNotContain(publicView.Log, item => item.Seq == view.Seq);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task AdditionalTargetCellUsesSharedHealthAndRecordsTheAimedCell(bool blocking, bool destroyed)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var tokens = package["scenarios"]![0]!["tokens"]!.AsArray();
        var main = tokens[0]!;
        var health = destroyed ? 2 : 6;
        main["x"] = 5;
        main["y"] = 0;
        main["faceUp"] = true;
        main["attackable"] = new JsonObject { ["health"] = health, ["defense"] = new JsonObject { ["block"] = 1 } };
        tokens.Add(JsonNode.Parse("""{"defId":"wing","x":4,"y":0,"attackTargetRef":"crate"}"""));
        // 爆破从选中的格起算。旁边的物件占两格，也只能受一次伤害。
        tokens.Add(JsonNode.Parse("""{"defId":"crate","ref":"near","x":3,"y":0,"attackable":{"health":4}}"""));
        tokens.Add(JsonNode.Parse("""{"defId":"crate","x":3,"y":1,"attackTargetRef":"near"}"""));
        package["effects"] = JsonNode.Parse("""
            [{"id":"wave","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
              "mode":"triggered","timing":["attack.declare"],"operations":[{"type":"addBlast","amount":1}]}]
            """);
        var wing = package["tokens"]![0]!.DeepClone();
        wing["id"] = "wing";
        if (blocking)
            wing["terrain"] = "#";
        package["tokens"]!.AsArray().Add(wing);
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p2-unit-1")!;
        unit["attack"] = JsonNode.Parse("""{"type":"ranged","dice":["strike"],"rerolls":0}""");
        var die = package["dice"]!.AsArray().Single(item => (string?)item!["id"] == "strike")!;
        foreach (var face in die["faces"]!.AsArray())
        {
            face!["damage"] = 3;
            face["accuracy"] = 8;
            face["surge"] = 0;
        }
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();
        await using var hero = new TableSession(app);
        await using var commander = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(roomId, "英雄", token);
        await commander.Join(roomId, "指挥官", "p1", token);
        var view = await hero.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token);
        var attacker = view.Figures.First(f => f.UnitDefId == "p2-unit-1");
        var crate = Assert.Single(view.Tokens, t => t.Health == health);
        var part = Assert.Single(view.Tokens, t => t.DefId == "wing");
        Assert.Equal(crate.Id, part.AttackTargetId);
        await hero.Apply(new { type = "figure.move", figureId = attacker.Id, x = 2, y = 0 }, token);
        var target = new { kind = "token", id = crate.Id };
        view = await hero.Apply(new { type = "attack.roll", attackerFigureId = attacker.Id, target,
            attackDice = new[] { "strike" }, defenseDice = Array.Empty<string>() }, token);
        var manual = Assert.Single(view.Rolls);
        Assert.Equal(4, manual.TargetCell!.Value.X);
        Assert.Equal(crate.Label, manual.TargetLabel);
        Assert.True(manual.TargetMultiCell);
        await hero.Apply(new { type = "undo" }, token);
        view = await hero.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var ids = view.Action.Available.Single(a => a.Type == "attack").TargetIds!;
        Assert.Contains(crate.Id, ids);
        Assert.DoesNotContain(part.Id, ids);
        view = await hero.Apply(new { type = "attack.declare", attackerFigureId = attacker.Id, target }, token);
        if (!blocking)
        {
            var choice = Assert.IsType<ChoiceView>(view.Action.Choice);
            Assert.Equal("attack.cell", choice.Kind);
            Assert.Equal(new[] { 5, 4 }, choice.Options!.Select(o => o.Cell!.Value.X));
            view = await hero.Apply(new { type = "choice.resolve", choiceId = choice.Id,
                optionId = choice.Options![1].Id, seq = view.Seq, requestId = "select-part" }, token);
        }
        var roll = Assert.Single(view.Rolls);
        Assert.Equal(crate.Id, roll.Target!.Id);
        Assert.Equal(4, roll.TargetCell!.Value.X);
        Assert.Equal(2, roll.Measure!.Distance);
        Assert.Equal(crate.Label, roll.TargetLabel);
        Assert.True(roll.TargetMultiCell);
        if (destroyed)
        {
            Assert.DoesNotContain(view.Tokens, t => t.Id == crate.Id);
            await using var restarted = new TactableApp(app.DataPath);
            await using var restored = new TableSession(restarted, commander.PlayerId);
            var resumed = await restored.Connect(roomId, "指挥官", token);
            Assert.DoesNotContain(resumed.Tokens, t => t.Id == crate.Id);
            var saved = Assert.Single(resumed.Rolls);
            Assert.Equal(roll.Id, saved.Id);
            Assert.Equal(crate.Label, saved.TargetLabel);
            Assert.True(saved.TargetMultiCell);
            Assert.Equal(roll.TargetCell, saved.TargetCell);
            return;
        }
        Assert.Equal(2, view.Tokens.Single(t => t.Id == crate.Id).Damage);
        Assert.Null(view.Tokens.Single(t => t.Id == part.Id).Damage);
        Assert.Equal(1, Assert.Single(view.Tokens, t => t.Health == 4).Damage);
        view = await hero.Apply(new { type = "undo" }, token);
        Assert.Equal(0, view.Tokens.Single(t => t.Id == crate.Id).Damage);
    }

    [Theory]
    [InlineData("missing", true)]
    [InlineData("crate", false)]
    public async Task AdditionalCellRequiresPublicExistingTarget(string reference, bool faceUp)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var tokens = package["scenarios"]![0]!["tokens"]!.AsArray();
        tokens[0]!["faceUp"] = faceUp;
        tokens.Add(new JsonObject { ["defId"] = "crate", ["x"] = 4, ["y"] = 0, ["attackTargetRef"] = reference });
        using var response = await StoryDataTests.Import(http, package);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task RejectUnknownObjectSightSeat()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["tokens"]![0]!["attackable"] =
            JsonNode.Parse("""{"health":4,"ignoreFigureBlockerSeat":"p3"}""");
        using var response = await StoryDataTests.Import(http, package);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
    }
}

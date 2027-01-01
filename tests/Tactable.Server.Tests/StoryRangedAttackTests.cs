using System.Text.Json.Nodes;
using Tactable.Geometry;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class StoryRangedAttackTests
{
    [Theory]
    [InlineData("west", null, 2, 5, 9, true)]
    [InlineData(null, "east", -2, 5, 6, false)]
    [InlineData("west", "east", -1, 2, 6, true)]
    public async Task RangedAttackUsesLinkedCellsWithoutMovingFigures(string? from, string? to, int accuracy,
        int distance, int targetX, bool hit)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var app = new TactableApp();
        var (_, _, view) = await Attack(app, from, to, accuracy, false, timeout.Token);
        var roll = Assert.Single(view.Rolls);
        Assert.Equal(distance, roll.Measure!.Distance);
        Assert.Equal(new Cell(targetX, 1), roll.TargetCell);
        Assert.Equal(accuracy, roll.Modifiers.Accuracy);
        Assert.Equal(hit, roll.Tally!.Hit);
        Assert.Equal(1, view.Figures.Single(item => item.Id == roll.AttackerFigureId).X);
        var defender = view.Figures.Single(item => item.Id == roll.TargetFigureId);
        Assert.Equal(9, defender.X);
        Assert.Equal(hit ? 1 : 0, defender.Damage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SameTargetCellKeepsBothChoicesAcrossRestart(bool borrow)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        string room, player;
        await using (var app = new TactableApp(storage.DataPath))
        {
            var pending = await Attack(app, "west", null, 2, true, token);
            room = pending.Room;
            player = pending.Player;
            Assert.Empty(pending.View.Rolls);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var guard = new TableSession(restarted, player);
        var view = await guard.Connect(room, "守卫", token);
        var choice = view.Action.Choice!;
        Assert.Equal(2, choice.Options!.Length);
        var option = choice.Options.Single(item => item.Label.Contains("借位") == borrow);
        var done = await guard.Apply(new
        {
            type = "choice.resolve", choiceId = choice.Id, optionId = option.Id, view.Seq,
            requestId = Guid.NewGuid().ToString()
        }, token);
        var roll = Assert.Single(done.Rolls);
        Assert.Equal(borrow ? 5 : 8, roll.Measure!.Distance);
        Assert.True(roll.Measure.Los);
        Assert.Equal(borrow ? 2 : 0, roll.Modifiers.Accuracy);
        Assert.Equal(borrow, roll.Tally!.Hit);
    }

    [Fact]
    public async Task OnlyTheVisibleRouteIsOffered()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var app = new TactableApp();
        var (_, _, view) = await Attack(app, "west", null, 2, true, timeout.Token, wall: true);
        var roll = Assert.Single(view.Rolls);
        Assert.Equal(5, roll.Measure!.Distance);
        Assert.True(roll.Tally!.Hit);
    }

    [Theory]
    [InlineData(5, true, true)]
    [InlineData(6, false, true)]
    [InlineData(5, true, false)]
    public async Task InsertedShotIgnoresSightForLegalityButReportsActualSight(int required, bool hit, bool wall)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var app = new TactableApp();
        var (_, _, view) = await Attack(app, null, null, 0, false, timeout.Token, wall: wall, required: required);
        var roll = Assert.Single(view.Rolls);
        Assert.Equal(new Cell(9, 1), roll.TargetCell);
        // 绕过墙端要数 9 格，命中门槛单独取本次攻击配置。
        Assert.Equal(wall ? 9 : 8, roll.Measure!.Distance);
        Assert.Equal(!wall, roll.Measure.Los);
        Assert.Equal(required, roll.RequiredAccuracy);
        // 距离 3 加 2 刚好达到 5，要求 6 时这项加成没有用，保留原骰面和余电。
        Assert.True(roll.Applied);
        Assert.Equal(hit ? 1 : 0, roll.Modifiers.SurgeSpent);
        Assert.Equal(hit ? 5 : 3, roll.Tally!.Accuracy);
        if (!hit)
            Assert.Contains("剩 1 电，花了也不改变结果", roll.AttackDetails!);
        Assert.Equal(hit, roll.Tally!.Hit);
    }

    [Fact]
    public async Task HiddenMarkerLeavesOnlyTheOriginalAttack()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var app = new TactableApp();
        var (_, _, view) = await Attack(app, "west", null, 2, true, timeout.Token, hidden: true);
        var roll = Assert.Single(view.Rolls);
        Assert.Equal(8, roll.Measure!.Distance);
        Assert.True(roll.Measure.Los);
        Assert.Equal(0, roll.Modifiers.Accuracy);
        Assert.DoesNotContain("借位", roll.Label);
    }

    // 任务忽略精度减值时，状态和单位的减值不算，任务自己写的减值和各种加值照算。
    [Theory]
    [InlineData(false, -4)]
    [InlineData(true, 0)]
    public async Task MissionCanIgnoreAccuracyPenaltiesFromOtherSources(bool ignore, int expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var app = new TactableApp();
        var (_, _, view) = await Attack(app, null, null, 0, false, timeout.Token, condition: "hidden", customize: package =>
        {
            var scenario = package["scenarios"]![0]!;
            var script = scenario["script"]!.AsObject();
            script.Remove("rangedAttackLinks");
            if (ignore)
                script["ignoreAccuracyPenalties"] = true;
            var effects = new JsonArray();
            foreach (var (id, kind, reference, delta) in new[]
                     {
                         ("shaky", "unit", "p1-unit-1", -2), ("steady", "unit", "p1-unit-1", 1),
                         ("night", "scenario", (string)scenario["id"]!, -1)
                     })
                effects.Add(new JsonObject
                {
                    ["id"] = id, ["schemaVersion"] = 1, ["mode"] = "triggered", ["timing"] = new JsonArray("attack.roll"),
                    ["source"] = new JsonObject { ["kind"] = kind, ["ref"] = reference },
                    ["operations"] = new JsonArray(new JsonObject
                    {
                        ["type"] = "modifyRoll", ["roll"] = "current", ["field"] = "accuracy", ["delta"] = delta
                    })
                });
            package["effects"] = effects;
        });
        Assert.Equal(expected, Assert.Single(view.Rolls).Modifiers.Accuracy);
    }

    [Theory]
    [InlineData("crate", null)]
    [InlineData("missing", 0)]
    public async Task ImportRequiresKnownMarkerAndExplicitAccuracy(string reference, int? accuracy)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"]!.AsArray().Add(JsonNode.Parse("""{"id":"deck","name":"平台","cells":[[9,1]]}"""));
        script["rangedAttackLinks"] = new JsonArray(new JsonObject
        {
            ["fromRegionId"] = "depot", ["toRegionId"] = "deck", ["attackerRef"] = reference, ["accuracy"] = accuracy
        });
        using var rejected = await StoryDataTests.Import(http, package);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Contains("跨区远程攻击", await rejected.Content.ReadAsStringAsync());
    }

    private static async Task<(string Room, string Player, TableView View)> Attack(TactableApp app, string? from,
        string? to, int accuracy, bool optional, CancellationToken token, bool wall = false, bool hidden = false,
        int? required = null, string? condition = null, Action<JsonNode>? customize = null)
    {
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var map = package["maps"]![0]!;
        map["terrain"] = new JsonArray(Enumerable.Repeat("............", 10).Select(row => (JsonNode)row).ToArray());
        map["edges"] = wall ? JsonNode.Parse("""
            [{"id":"v:3,0","kind":"wall"},{"id":"v:3,1","kind":"wall"},{"id":"v:3,2","kind":"wall"}]
            """) : new JsonArray();
        var scenario = package["scenarios"]![0]!;
        scenario["zones"]!.AsArray().Single(item => (string?)item!["seat"] == "p2")!["cells"] =
            JsonNode.Parse("[[9,1],[9,4]]");
        scenario["tokens"] = JsonNode.Parse("""
            [{"ref":"west","defId":"beacon","x":4,"y":1},{"ref":"east","defId":"beacon","x":6,"y":1}]
            """);
        scenario["tokens"]![0]!["faceUp"] = !hidden;
        var script = scenario["script"]!;
        script["regions"]!.AsArray().Add(JsonNode.Parse("""{"id":"deck","name":"平台","cells":[[9,1]]}"""));
        var group = script["setup"]!["groups"]![0]!;
        group["reserve"] = false;
        group["regionId"] = "depot";
        script["rangedAttackLinks"] = new JsonArray(new JsonObject
        {
            ["fromRegionId"] = "depot", ["toRegionId"] = "deck",
            ["attackerRef"] = from, ["defenderRef"] = to, ["accuracy"] = accuracy, ["optional"] = optional
        });
        if (required.HasValue)
        {
            script.AsObject().Remove("rangedAttackLinks");
            if (wall)
                map["edges"]!.AsArray().Add(JsonNode.Parse("""{"id":"v:3,3","kind":"wall"}"""));
            package["effects"] = JsonNode.Parse($$$"""
                [{"id":"platform-shot","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"activated","timing":["effect.activate"],
                  "conditions":{"type":"hasTargets","target":{"kind":"region","selector":"depot",
                    "objectKind":"figure","relation":"self"}},
                  "cost":{"type":"action","amount":2,"countsAsAttack":true},
                  "operations":[{"type":"insertAction","target":{"kind":"self"},"actionKind":"attack",
                    "attack":{"type":"ranged","dice":["aim"]},
                    "attackModifiers":{"figureSightRegionId":"deck","fixedAccuracy":{{{required}}},"suppressAttackerAbilities":true,
                      "surges":[{"cost":1,"accuracy":2,"textZh":"校准"}]}
                  }]}]
                """);
        }
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p1-unit-1")!;
        unit["figures"] = 1;
        unit["attack"]!["dice"] = new JsonArray("aim");
        foreach (var die in package["dice"]!.AsArray())
            foreach (var face in die!["faces"]!.AsArray())
            {
                var aim = (string?)die["id"] == "aim";
                face!["accuracy"] = aim ? 3 : 0;
                face["damage"] = aim ? 1 : 0;
                face["surge"] = aim && required.HasValue ? 1 : 0;
                face["evade"] = 0;
                face["block"] = 0;
                face["dodge"] = 0;
            }
        customize?.Invoke(package);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var start = await hero.Connect(room, "运输队", token);
        await guard.Join(room, "守卫", "p1", token);
        var defender = start.Figures.Single(item => item.Owner == "p2" && item.Y == 1);
        var attacker = start.Figures.Single(item => item.Owner == "p1");
        await hero.Apply(new { type = "activation.start", groupId = defender.GroupId }, token);
        await hero.Apply(new { type = "activation.end" }, token);
        if (condition is not null)
            await hero.Apply(new { type = "figure.adjust", figureId = defender.Id, conditionsAdd = new[] { condition } }, token);
        var active = await guard.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        if (required.HasValue)
        {
            var action = Assert.Single(active.Action.Available, option => option.Type == "effect.activate");
            var inserted = await guard.Apply(new { type = "effect.activate", effectId = action.Id }, token);
            var choice = inserted.Action.Choice!;
            Assert.Equal("action.inserted", choice.Kind);
            var shot = await guard.Apply(new
            {
                type = "choice.resolve", choiceId = choice.Id, optionId = "attack", inserted.Seq,
                requestId = Guid.NewGuid().ToString()
            }, token);
            // 没有墙时另一个目标也可选，仍向同一格开火。
            if (shot.Action.Choice is { Kind: "attack.target" } target)
                shot = await guard.Apply(new
                {
                    type = "choice.resolve", choiceId = target.Id,
                    optionId = target.Options!.Single(option => option.Target?.Id == defender.Id).Id, shot.Seq,
                    requestId = Guid.NewGuid().ToString()
                }, token);
            var surge = shot.Action.Choice;
            if (surge is null)
                return (room, guard.PlayerId, shot);
            Assert.Equal("surge", surge.Kind);
            var only = Assert.Single(surge.Options!, option => option.Id != "finish");
            var result = await guard.Apply(new
            {
                type = "choice.resolve", choiceId = surge.Id, optionId = only.Id, shot.Seq,
                requestId = Guid.NewGuid().ToString()
            }, token);
            return (room, guard.PlayerId, result);
        }
        var done = await guard.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.Id, target = new { kind = "figure", id = defender.Id }
        }, token);
        return (room, guard.PlayerId, done);
    }
}

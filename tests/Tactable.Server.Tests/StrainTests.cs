using System.Text.Json.Nodes;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class StrainTests
{
    [Theory]
    [InlineData(2, 3, "recover")]
    [InlineData(2, 0, "discard")]
    [InlineData(2, 3, "skip")]
    [InlineData(2, 0, null)]
    [InlineData(0, 3, null)]
    public async Task ActivationRecoveryOptionsUseStockOnlyWhenSelected(int stock, int strain, string? decision)
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        scenario["script"]!["setup"]!["trackers"] = JsonNode.Parse($$"""[{"id":"stock","name":"Stock","value":{{stock}}}]""");
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p2-unit-3")!;
        unit["strain"] = 4;
        package["conditions"]!.AsArray().Add(JsonNode.Parse("""{"id":"rattled","name":"慌乱","color":"#555555"}"""));
        package["effects"] = JsonNode.Parse("""
            [{
                "id":"training-recovery","schemaVersion":1,"source":{"kind":"scenario","ref":"placeholder"},
                "mode":"script","timing":["activation.start"],
                "conditions":{"type":"all","all":[
                    {"type":"compare","ref":"activation.hero","operator":"eq","value":true},
                    {"type":"counter","ref":"stock","operator":"gt","value":0}
                ]},
                "operations":[
                    {"type":"choose","choiceId":"recovery","required":false,"prompt":"选择补给用途","source":[
                        {"id":"recover","label":"恢复疲劳","condition":{"type":"compare","ref":"activation.strain","operator":"gt","value":0}},
                        {"id":"discard","label":"弃置状态","condition":{"type":"compare","ref":"activation.conditionCount","operator":"gt","value":0}}
                    ]},
                    {"type":"if","condition":{"type":"compare","ref":"choice.recovery","operator":"eq","value":"recover"},"then":[
                        {"type":"resource","resourceId":"stock","target":"owner","delta":-1},
                        {"type":"recover","resource":"strain","amount":2,"target":{"kind":"self"}}
                    ]},
                    {"type":"if","condition":{"type":"compare","ref":"choice.recovery","operator":"eq","value":"discard"},"then":[
                        {"type":"removeCondition","target":{"kind":"self"}},
                        {"type":"resource","resourceId":"stock","target":"owner","delta":-1}
                    ]}
                ]
            }]
            """);
        package["effects"]![0]!["source"]!["ref"] = (string?)scenario["id"];
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var view = await hero.Connect(roomId, "运输队", token);
        var figure = view.Figures.First(item => item.Owner == "p2");
        var figureId = figure.Id;
        await hero.Apply(new { type = "figure.move", figureId, x = 1, y = 1, reason = "布置测试棋子" }, token);
        var conditions = decision is "discard" or "skip" ? new[] { "stalled", "rattled" } : [];
        if (strain != 0 || conditions.Length > 0)
            await hero.Apply(new { type = "figure.adjust", figureId, strain, conditionsAdd = conditions }, token);
        view = await hero.Apply(new { type = "activation.start", groupId = figure.GroupId, figureId }, token);
        if (decision is null)
            Assert.Null(view.Action.Choice);
        else
        {
            var pending = Assert.IsType<ChoiceView>(view.Action.Choice);
            var skip = pending.Options!.Single(option => option.Label == "跳过").Id;
            Assert.Equal(strain > 0, pending.Options!.Any(option => option.Id == "recover"));
            Assert.Equal(conditions.Length > 0, pending.Options!.Any(option => option.Id == "discard"));
            view = await Resolve(view, decision == "skip" ? skip : decision);
            if (decision == "discard")
            {
                Assert.Equal(stock, view.Trackers.Single(item => item.Id == "stock").Value);
                Assert.Equal(conditions, view.Action.Choice!.Options!.Select(option => option.Id));
                view = await Resolve(view, "rattled");
            }
        }
        Assert.Null(view.Action.Choice);
        var result = view.Figures.Single(item => item.Id == figureId);
        Assert.Equal(decision == "recover" ? 1 : strain, result.Strain);
        Assert.Equal(decision == "discard" ? ["stalled"] : conditions, result.Conditions);
        Assert.Equal(stock - (decision is "recover" or "discard" ? 1 : 0), view.Trackers.Single(item => item.Id == "stock").Value);

        if (decision is "recover" or "discard")
        {
            var restored = await hero.Apply(new { type = "undo" }, token);
            var restoredFigure = restored.Figures.Single(item => item.Id == figureId);
            Assert.Equal(strain, restoredFigure.Strain);
            Assert.Equal(conditions, restoredFigure.Conditions);
            Assert.Equal(stock, restored.Trackers.Single(item => item.Id == "stock").Value);
        }

        Task<TableView> Resolve(TableView current, string optionId) =>
            hero.Apply(new { type = "choice.resolve", choiceId = current.Action.Choice!.Id, optionId, current.Seq,
                requestId = $"training-recovery-{optionId}" }, token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissionRestChargesTrackerAndUndoRestoresTheCostAndRecovery(bool privateCost)
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package.Remove("effects");
        var definition = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-3")!;
        definition["strain"] = 4;
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["trackers"] = JsonNode.Parse("""[{"id":"stock","name":"Stock","value":2}]""");
        if (privateCost)
            script["setup"]!["trackers"]![0]!["owner"] = "p2";
        script["restCost"] = JsonNode.Parse("""{"trackerId":"stock","amount":2}""");
        script["events"] = JsonNode.Parse("""
            [{
              "id":"rest-watch","name":"记录休息","repeat":"eachMatch",
              "when":{"type":"all","conditions":[
                {"type":"timing","timing":"rest.after"},
                {"type":"tracker","id":"stock","op":"eq","value":0}
              ]},
              "actions":[{"type":"tracker.adjust","id":"threat","delta":1}]
            }]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var view = await hero.Connect(roomId, "运输队", token);
        var figure = view.Figures.First(item => item.Owner == "p2");
        var figureId = figure.Id;
        var rest = new { type = "figure.rest", figureId };
        await hero.Apply(new { type = "figure.move", figureId, x = 1, y = 1, reason = "布置测试棋子" }, token);
        await hero.Apply(new { type = "figure.adjust", figureId, strain = 2, damage = 3 }, token);
        await hero.Apply(new { type = "activation.start", groupId = figure.GroupId, figureId }, token);

        var rested = await hero.Apply(rest, token);
        AssertState(rested, actions: 1, strain: 0, damage: 1, stock: 0, threat: 1);
        Assert.Contains(rested.Log, line => line.Text.Contains("Stock 2 → 0"));
        await using var officer = new TableSession(app);
        var other = await officer.Join(roomId, "守卫", "p1", token);
        Assert.Equal(!privateCost, other.Log.Any(line => line.Text.Contains("Stock 2 → 0")));
        Assert.Contains(other.Log, line => line.Text.Contains("休息"));
        var option = Assert.Single(rested.Action.Available, item => item.Type == "rest");
        Assert.False(option.Enabled);
        var denied = await hero.Do(rest, token);
        Assert.False(denied.Ok);
        Assert.Equal(option.Reason, denied.Error);

        var undone = await hero.Apply(new { type = "undo" }, token);
        AssertState(undone, actions: 2, strain: 2, damage: 3, stock: 2, threat: 0);
        Assert.True(Assert.Single(undone.Action.Available, item => item.Type == "rest").Enabled);

        void AssertState(TableView table, int actions, int strain, int damage, int stock, int threat)
        {
            var current = table.Figures.Single(item => item.Id == figureId);
            Assert.Equal(actions, table.Action.ActionsLeft);
            Assert.Equal(strain, current.Strain);
            Assert.Equal(damage, current.Damage);
            Assert.Equal(stock, table.Trackers.Single(item => item.Id == "stock").Value);
            Assert.Equal(threat, table.Trackers.Single(item => item.Id == "threat").Value);
        }
    }

    [Fact]
    public async Task MissionRestEventsRepeatAndDamageRecoveryStopsAfterConfiguredRound()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package.Remove("effects");
        var definition = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-3")!;
        definition["strain"] = 4;
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["round"] = 4;
        script["restDamageRecoveryThroughRound"] = 4;
        script["events"] = JsonNode.Parse("""
            [{
              "id":"rest-watch","name":"岗哨发现休整","repeat":"eachMatch",
              "when":{"type":"timing","timing":"rest.after"},
              "actions":[{"type":"tracker.adjust","id":"threat","delta":2}]
            }]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var view = await hero.Connect(roomId, "运输队", token);
        await officer.Join(roomId, "守卫", "p1", token);
        var figure = view.Figures.First(item => item.Owner == "p2");
        var figureId = figure.Id;
        var rest = new { type = "figure.rest", figureId };
        var activation = new { type = "activation.start", groupId = figure.GroupId, figureId };

        Assert.Equal(4, view.Round);
        Assert.False((await hero.Do(rest, token)).Ok);
        await hero.Apply(new { type = "figure.move", figureId, x = 1, y = 1, reason = "布置测试棋子" }, token);
        await hero.Apply(new { type = "figure.adjust", figureId, strain = 2, damage = 3 }, token);
        await hero.Apply(activation, token);
        var recovered = await hero.Apply(rest, token);
        AssertRestState(recovered, strain: 0, damage: 1, threat: 2);
        var restedAgain = await hero.Apply(rest, token);
        AssertRestState(restedAgain, strain: 0, damage: 0, threat: 4);
        Assert.Equal(0, restedAgain.Activation?.ActionsLeft);
        var undone = await hero.Apply(new { type = "undo" }, token);
        AssertRestState(undone, strain: 0, damage: 1, threat: 2);
        Assert.Equal(1, undone.Activation?.ActionsLeft);

        await hero.Apply(new { type = "activation.end" }, token);
        await hero.Apply(new { type = "round.end" }, token);
        var nextRound = await officer.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal(5, nextRound.Round);
        var nextRoundThreat = nextRound.Trackers.Single(item => item.Id == "threat").Value;
        await hero.Apply(new { type = "figure.adjust", figureId, strain = 2, damage = 2 }, token);
        await hero.Apply(activation, token);
        AssertRestState(await hero.Apply(rest, token), strain: 0, damage: 3, threat: nextRoundThreat + 2);
        AssertRestState(await hero.Apply(new { type = "figure.strain", figureId, amount = 1, mode = "recover" }, token),
            strain: 0, damage: 2, threat: nextRoundThreat + 2);

        void AssertRestState(TableView table, int strain, int damage, int threat)
        {
            var current = table.Figures.Single(item => item.Id == figureId);
            Assert.Equal(strain, current.Strain);
            Assert.Equal(damage, current.Damage);
            Assert.Equal(threat, table.Trackers.Single(item => item.Id == "threat").Value);
        }
    }

    [Theory]
    [InlineData(3, "pay", 0)]
    [InlineData(3, "pay", 4)]
    [InlineData(3, "@skip", 0)]
    [InlineData(4, null, 0)]
    public async Task AttackEffectCanOfferAStrainCostBeforeApplyingBlast(int initialStrain, string? option, int block)
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var unit = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-3")!;
        unit["strain"] = 4;
        unit["attack"] = JsonNode.Parse("""{"type":"ranged","dice":["strike"]}""");
        unit["surges"] = new JsonArray();
        foreach (var die in package["dice"]!.AsArray())
        foreach (var face in die!["faces"]!.AsArray())
        {
            face!["accuracy"] = 6;
            face["damage"] = 2;
            face["surge"] = 0;
            face["block"] = (string?)die["pool"] == "defense" ? block : 0;
            face["evade"] = 0;
            face["dodge"] = 0;
        }
        package["effects"] = JsonNode.Parse("""
            [{
              "id":"training-blast","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-3"},
              "mode":"triggered","timing":["attack.declare"],"cost":{"strain":1,"optional":true},
              "hint":{"text":"Training blast","textZh":"使用演习爆破？"},
              "conditions":{"type":"all","all":[
                {"type":"compare","ref":"source.figure","operator":"eq","value":{"ref":"attack.attacker"}},
                {"type":"compare","ref":"attack.weaponType","operator":"eq","value":"ranged"}
              ]},
              "operations":[{"type":"blast","target":{"kind":"target"},"radius":1,"amount":1}]
            }]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var opponent = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(roomId, "巡线员", token);
        await opponent.Join(roomId, "守卫", "p1", token);
        var figure = initial.Figures.First(item => item.Owner == "p2");
        await hero.Apply(new { type = "figure.move", figureId = figure.Id, x = 1, y = 1, reason = "布置测试棋子" }, token);
        var target = await PlaceEnemy(3, 1);
        var nearby = await PlaceEnemy(3, 2);
        await hero.Apply(new { type = "figure.strain", figureId = figure.Id, amount = initialStrain, mode = "pay" }, token);
        await hero.Apply(new { type = "activation.start", groupId = figure.GroupId }, token);

        var view = await hero.Apply(new
        {
            type = "attack.declare", attackerFigureId = figure.Id, target = new { kind = "figure", id = target }
        }, token);
        if (option is not null)
        {
            var choice = Assert.IsType<ChoiceView>(view.Action.Choice);
            Assert.Equal("effect", choice.Kind);
            Assert.Equal("使用演习爆破？", choice.Prompt);
            Assert.Empty(view.Rolls);
            Assert.Equal(initialStrain, view.Figures.Single(item => item.Id == figure.Id).Strain);
            view = await hero.Apply(new
            {
                type = "choice.resolve", choiceId = choice.Id, optionId = option, view.Seq, requestId = "pay-for-blast"
            }, token);
        }

        Assert.Null(view.Action.Choice);
        Assert.True(Assert.Single(view.Rolls).Applied);
        var paid = option == "pay";
        Assert.Equal(initialStrain + (paid ? 1 : 0), view.Figures.Single(item => item.Id == figure.Id).Strain);
        Assert.Equal(paid && block == 0 ? 1 : 0, view.Figures.Single(item => item.Id == nearby).Damage);

        var undone = await hero.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Rolls);
        Assert.Equal(initialStrain, undone.Figures.Single(item => item.Id == figure.Id).Strain);
        Assert.Equal(0, undone.Figures.Single(item => item.Id == nearby).Damage);

        async Task<string> PlaceEnemy(int x, int y)
        {
            var created = await opponent.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
            var id = created.Groups[^1].FigureIds[0];
            await opponent.Apply(new { type = "figure.move", figureId = id, x, y, reason = "补记剧本布置" }, token);
            return id;
        }
    }

    [Theory]
    [InlineData(true, "pay")]
    [InlineData(true, "@skip")]
    [InlineData(false, null)]
    public async Task CampaignHeroCanPayToRemoveAChosenDefenseDie(bool hasDefense, string? decision)
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var heroUnit = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-3")!;
        heroUnit["strain"] = 4;
        heroUnit["attack"] = JsonNode.Parse("""{"type":"melee","dice":["strike"]}""");
        var dice = package["dice"]!.AsArray();
        foreach (var die in dice)
            die!["faces"] = JsonNode.Parse("""[{},{},{},{},{},{}]""");
        var shieldDie = dice.Single(die => (string?)die!["id"] == "guard")!.DeepClone();
        shieldDie["id"] = "shield";
        shieldDie["name"] = "盾牌骰";
        dice.Add(shieldDie);

        package["effects"] = JsonNode.Parse("""
            [{
              "id":"training-dice-pool","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"triggered","timing":["attack.declare"],"operations":[]
            },{
              "id":"training-disarm","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-3"},
              "mode":"triggered","timing":["attack.declare"],"cost":{"strain":2,"optional":true},
              "conditions":{"type":"all","all":[
                {"type":"compare","ref":"source.figure","operator":"eq","value":{"ref":"attack.attacker"}},
                {"type":"compare","ref":"attack.weaponType","operator":"eq","value":"melee"},
                {"type":"compare","ref":"attack.dicePool.defense","operator":"gt","value":0}
              ]},
              "operations":[{"type":"removeDie","pool":"defense","count":1,"choose":"required"}]
            }]
            """);
        package["effects"]![0]!["operations"] = JsonNode.Parse(hasDefense
            ? """[{"type":"addDie","pool":"defense","die":"shield","count":1}]"""
            : """[{"type":"removeDie","pool":"defense","count":1}]""");
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(roomId, "巡线员", token);
        await guard.Join(roomId, "守卫", "p1", token);
        var attacker = initial.Figures.First(item => item.Owner == "p2");
        await hero.Apply(new { type = "figure.move", figureId = attacker.Id, x = 1, y = 1, reason = "布置测试棋子" }, token);
        var created = await guard.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var defender = created.Groups[^1].FigureIds[0];
        await guard.Apply(new { type = "figure.move", figureId = defender, x = 2, y = 1, reason = "补记剧本布置" }, token);
        await hero.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var view = await hero.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.Id, target = new { kind = "figure", id = defender }
        }, token);
        if (decision is not null)
        {
            Assert.Empty(view.Rolls);
            Assert.Equal(0, view.Figures.Single(figure => figure.Id == attacker.Id).Strain);
            view = await hero.Apply(Choose(view, decision), token);
            if (decision == "pay")
            {
                Assert.Empty(view.Rolls);
                var remove = Assert.IsType<ChoiceView>(view.Action.Choice);
                Assert.Equal(new[] { "第 1 颗，防护骰", "第 2 颗，盾牌骰" }, remove.Options!.Select(option => option.Label));
                Assert.Equal(new[] { "guard", "shield" }, remove.Options!.Select(option => option.DieId));
                Assert.All(remove.Options!, option => Assert.Null(option.DieIndex));
                Assert.Equal("removeDie", remove.Purpose);
                view = await hero.Apply(Choose(view, remove.Options![1].Id), token);
            }
        }

        Assert.Null(view.Action.Choice);
        var roll = Assert.Single(view.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(decision == "pay" ? (string[])["guard"] : hasDefense ? ["guard", "shield"] : [],
            roll.Dice.Where(die => die.Pool == "defense").Select(die => die.DieId));
        Assert.Equal(decision == "pay" ? 2 : 0, view.Figures.Single(figure => figure.Id == attacker.Id).Strain);
        var undone = await hero.Apply(new { type = "undo" }, token);
        Assert.Equal(0, undone.Figures.Single(figure => figure.Id == attacker.Id).Strain);
        Assert.Empty(undone.Rolls);

        static object Choose(TableView view, string optionId) => new
        {
            type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId, view.Seq, requestId = $"training-dice-{optionId}"
        };
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CampaignHeroCanSpendOneSurgeToRecoverStrainWithoutAWeaponAbility(bool noStrain, bool blocked)
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var unit = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-3")!;
        if (blocked)
            package["effects"] = JsonNode.Parse("""
                [{"id":"pause-healing","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-3"},
                  "mode":"passive","timing":["damage.recoverCheck"],"operations":[{"type":"blockDamageRecovery"}]}]
                """);
        unit["strain"] = 4;
        unit["attack"] = JsonNode.Parse("""{"type":"ranged","dice":["strike"]}""");
        unit["surges"] = new JsonArray();
        var strike = package["dice"]!.AsArray().Single(die => (string?)die!["id"] == "strike")!;
        foreach (var face in strike["faces"]!.AsArray())
        {
            face!["accuracy"] = 0;
            face["surge"] = 2;
        }
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        await using var hero = new TableSession(app);
        await using var opponent = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(roomId, "巡线员", token);
        await opponent.Join(roomId, "守卫", "p1", token);
        var figure = initial.Figures.First(item => item.Owner == "p2");
        var created = await opponent.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var target = created.Groups[^1].FigureIds[0];
        await hero.Apply(new { type = "figure.move", figureId = figure.Id, x = 1, y = 1, reason = "布置测试棋子" }, token);
        await opponent.Apply(new { type = "figure.move", figureId = target, x = 3, y = 1, reason = "补记剧本布置" }, token);
        if (noStrain)
            await hero.Apply(new { type = "figure.adjust", figureId = figure.Id, damage = 1 }, token);
        else
            await hero.Apply(new { type = "figure.strain", figureId = figure.Id, amount = 2, mode = "pay" }, token);
        await hero.Apply(new { type = "activation.start", groupId = figure.GroupId }, token);

        var attack = await hero.Apply(new
        {
            type = "attack.declare", attackerFigureId = figure.Id, target = new { kind = "figure", id = target }
        }, token);
        var choice = attack.Action.Choice!;
        Assert.Equal("surge", choice.Kind);
        var recovery = Assert.Single(choice.Options!, option => option.Label.Contains("恢复 1 点疲劳"));
        // 即使没有疲劳，剩余的恢复额度也会治伤。
        Assert.Equal(blocked, recovery.NoEffect);
        Assert.Equal(blocked ? "没有可恢复的疲劳" : null, recovery.NoEffectReason);
        var settled = await hero.Apply(new
        {
            type = "choice.resolve", choiceId = choice.Id, optionId = recovery.Id, attack.Seq,
            requestId = Guid.NewGuid().ToString()
        }, token);
        var roll = Assert.Single(settled.Rolls);
        Assert.True(roll.Applied);
        Assert.False(roll.Tally!.Hit);
        Assert.Equal(1, roll.Modifiers.SurgeSpent);
        Assert.Null(settled.Action.Choice);
        var observed = await opponent.View(v => v.Seq == settled.Seq && v.Rolls.Any(r => r.Applied), token);
        foreach (var seat in new[] { settled, observed })
        {
            var after = seat.Figures.Single(item => item.Id == figure.Id);
            Assert.Equal((blocked ? 1 : 0, noStrain ? 0 : 1), (after.Damage, after.Strain));
            if (blocked)
                continue;
            var expected = noStrain ? "攻击者恢复 1 点伤害" : "攻击者恢复 1 点疲劳";
            Assert.Contains(seat.Log, line => line.Text.Contains(expected));
        }
    }

    [Fact]
    public async Task StrainOverflowExplainsPartialDamageThenBleedingBeforeWounding()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var definition = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-3")!;
        definition["strain"] = 4;
        definition["health"] = 5;
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        await using var hero = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var view = await hero.Connect(roomId, "巡线员", token);
        var figure = view.Figures.First(item => item.Owner == "p2");
        var figureId = figure.Id;
        await hero.Apply(new { type = "figure.move", figureId, x = 1, y = 1, reason = "布置测试棋子" }, token);
        var health = figure.Health ?? 5;
        await hero.Apply(new { type = "figure.adjust", figureId, strain = 3, damage = health - 2, conditionsAdd = new[] { "bleed" } }, token);

        var split = await hero.Apply(new { type = "figure.strain", figureId, mode = "suffer", amount = 2 }, token);
        var hurt = split.Figures.Single(f => f.Id == figureId);
        Assert.Equal(4, hurt.Strain);
        Assert.Equal(health - 1, hurt.Damage);
        Assert.Contains(split.Log, l => l.Seq == split.Seq && l.Text.Contains("疲劳已满，其中 1 点改扣生命"));

        await hero.Apply(new { type = "activation.start", groupId = figure.GroupId, figureId }, token);
        var result = await hero.Apply(new { type = "action.move" }, token);
        Assert.True(result.Figures.Single(f => f.Id == figureId).IsWounded);
        var text = result.Log.Where(l => l.Seq == result.Seq).Select(l => l.Text).ToList();
        var bleed = text.FindIndex(line => line.Contains("因流血承受 1 点疲劳"));
        var converted = text.FindIndex(line => line.Contains("疲劳已满，1 点改扣生命"));
        var wound = text.FindIndex(line => line.Contains("负伤"));
        Assert.True(bleed >= 0 && bleed < converted && converted < wound, string.Join(" / ", text));
        var damage = Assert.Single(result.Log.Where(l => l.Seq == result.Seq).SelectMany(l => l.Changes ?? []),
            c => c.FigureId == figureId && c.Kind == "damage");
        Assert.Equal("condition", damage.Reason);
        Assert.Equal("bleed", damage.ConditionId);
        Assert.Equal(1, damage.Amount);
    }

    [Fact]
    public async Task CampaignStrainSeparatesPaymentSufferingAndRecoveryAndRestSpendsAnAction()
    {
        await using var app = new TactableApp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var definition = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-3")!;
        definition["strain"] = 4;
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        await using var hero = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var view = await hero.Connect(roomId, "巡线员", token);
        var figure = view.Figures.First(item => item.Owner == "p2");
        var figureId = figure.Id;

        Assert.False((await hero.Do(new { type = "figure.rest", figureId }, token)).Ok);
        view = await Strain("pay", 3);
        Check(view, strain: 3, damage: 0);
        Assert.False((await hero.Do(new { type = "figure.strain", figureId, amount = 2, mode = "pay" }, token)).Ok);
        Assert.False((await hero.Do(new { type = "figure.strain", figureId, amount = -1, mode = "suffer" }, token)).Ok);

        view = await Strain("suffer", 3);
        Check(view, strain: 4, damage: 2);
        var name = view.Groups.Single(group => group.Id == figure.GroupId).Label;
        Assert.Contains(view.Log, entry => entry.Seq == view.Seq && entry.Text.Contains($"{name}承受 3 点疲劳，疲劳 3 → 4，伤害 0 → 2"));
        Check(await Strain("recover", 5), strain: 0, damage: 1);
        Check(await hero.Apply(new { type = "undo" }, token), strain: 4, damage: 2);

        await hero.Apply(new { type = "figure.adjust", figureId, strain = -2, damage = 1 }, token);
        await hero.Apply(new { type = "figure.move", figureId, x = 1, y = 1, reason = "布置测试棋子" }, token);
        view = await hero.Apply(new { type = "activation.start", groupId = figure.GroupId, figureId }, token);
        Assert.Equal(figureId, view.Activation?.FigureId);
        var otherHeroId = view.Figures.First(item => item.Owner == "p2" && item.GroupId != figure.GroupId).Id;
        Assert.False((await hero.Do(new { type = "figure.rest", figureId = otherHeroId }, token)).Ok);
        view = await hero.Apply(new { type = "figure.rest", figureId }, token);
        Check(view, strain: 0, damage: 1);
        Assert.Contains(view.Log, entry => entry.Seq == view.Seq && entry.Text.Contains($"{name}休息（花费 1 个行动）"));
        Assert.Equal(figure.Label, view.Figures.Single(item => item.Id == figureId).Label);
        Assert.Equal(1, view.Activation?.ActionsLeft);
        var undone = await hero.Apply(new { type = "undo" }, token);
        Check(undone, strain: 2, damage: 3);
        Assert.Equal(2, undone.Activation?.ActionsLeft);

        view = await hero.Apply(new { type = "group.create", unitDefId = figure.UnitDefId, owner = "p2" }, token);
        var ally = view.Figures[^1];
        view = await hero.Apply(new { type = "figure.strain", figureId = ally.Id, amount = 2, mode = "suffer" }, token);
        var hurtAlly = view.Figures.Single(item => item.Id == ally.Id);
        Assert.Equal(2, hurtAlly.Damage);
        Assert.Equal(0, hurtAlly.Strain);
        Assert.Contains(view.Log, l => l.Seq == view.Seq && l.Text.Contains("没有耐力，2 点疲劳按伤害算"));
        Assert.DoesNotContain(view.Log, l => l.Seq == view.Seq && l.Text.Contains("疲劳已满"));

        Task<TableView> Strain(string mode, int amount) =>
            hero.Apply(new { type = "figure.strain", figureId, amount, mode }, token);

        void Check(TableView table, int strain, int damage)
        {
            var current = table.Figures.Single(item => item.Id == figureId);
            Assert.Equal(strain, current.Strain);
            Assert.Equal(damage, current.Damage);
        }
    }
}

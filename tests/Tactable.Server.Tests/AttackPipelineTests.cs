using Microsoft.AspNetCore.SignalR.Client;
using System.Threading.Channels;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Geometry;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Tests;

public sealed partial class AttackPipelineTests
{
    [Fact]
    public async Task OnlyPublicTurnActivityReachesSpectatorsWithoutAdvancingTheRoom()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 1);
        await using var player = new TableSession(app);
        await using var other = new TableSession(app);
        await using var viewer = TableClient.ConnectTo(app);
        var messages = Channel.CreateUnbounded<string>();
        viewer.On<JsonElement>("ActivityChanged", data => messages.Writer.TryWrite(
            $"{data.GetProperty("seat")}:{data.GetProperty("seq")}:{data.GetProperty("kind")}"));
        // 标点走同一条推送队列，用来确认之前的消息已经到齐。
        viewer.On<JsonElement>("Pinged", _ => messages.Writer.TryWrite("ping"));
        await viewer.StartAsync(token);
        await viewer.InvokeAsync<TableView>("JoinRoom", room, Guid.NewGuid().ToString(), "旁观", token);
        await player.Join(room, "红方", "p1", token);
        await other.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(other, "p2-unit-1", "p2", 3, 1, token);
        var active = await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        await other.Invoke<object?>("Activity", ["move"], token);
        await player.Invoke<object?>("Activity", ["attack"], token);
        await player.Invoke<object?>("Activity", ["attack"], token);
        await Task.Delay(TimeSpan.FromMilliseconds(1050), token);
        await player.Invoke<object?>("Activity", ["attack"], token);
        await player.Invoke<object?>("Activity", ["move"], token);
        await player.Invoke<object?>("Activity", ["none"], token);
        var pending = await player.Apply(Attack(attacker.Id, target.Id), token);
        Assert.Equal(active.Seq + 1, pending.Seq);
        Assert.NotNull(pending.Action.Choice);
        await using var fresh = new TableSession(app, player.PlayerId);
        await fresh.Connect(room, "红方", token);
        await fresh.Invoke<object?>("Activity", ["move"], token);
        await fresh.Invoke<object?>("Ping", [0, 0], token);
        Assert.Equal($"p1:{active.Seq}:attack", await messages.Reader.ReadAsync(token));
        Assert.Equal($"p1:{active.Seq}:attack", await messages.Reader.ReadAsync(token));
        Assert.Equal($"p1:{active.Seq}:move", await messages.Reader.ReadAsync(token));
        Assert.Equal($"p1:{active.Seq}:none", await messages.Reader.ReadAsync(token));
        Assert.Equal("ping", await messages.Reader.ReadAsync(token));
    }

    [Fact]
    public async Task UndoRestoresCombatFacesAcrossTargetsWithoutExposingRandomState()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var id = await CreateRoom(app, token, rerolls: 0, blastObjects: true);
        await using var player = new TableSession(app);
        await using var other = new TableSession(app);
        await using var viewer = new TableSession(app);
        await player.Join(id, "红方", "p1", token);
        await other.Join(id, "蓝方", "p2", token);
        await viewer.Connect(id, "旁观", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var first = await Deploy(other, "p2-unit-1", "p2", 3, 1, token);
        var second = await Deploy(other, "p2-unit-1", "p2", 3, 2, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var rolled = await player.Apply(Attack(attacker.Id, first.Id), token);
        var store = app.Services.GetRequiredService<RoomStore>();
        var stored = Assert.Single(store.LoadActive());
        Assert.Equal(1, stored.Board.RandomPositions["combat:strike"]);
        void Check(object message)
        {
            var json = JsonSerializer.Serialize(message, Database.Json);
            foreach (var key in new[] { "randomKey", "randomPositions", "seed", Convert.ToBase64String(stored.RandomKey) })
                Assert.DoesNotContain(key, json, StringComparison.OrdinalIgnoreCase);
        }
        Check(rolled);
        Check(await other.View(v => v.Seq == rolled.Seq, token));
        Check(await viewer.View(v => v.Seq == rolled.Seq, token));
        Check(await viewer.Do(new { type = "undo" }, token));
        await player.Apply(new { type = "undo" }, token);
        var restored = Assert.Single(store.LoadActive());
        Assert.False(restored.Board.RandomPositions.ContainsKey("combat:strike"));
        Assert.Equal(stored.RandomKey, restored.RandomKey);
        foreach (var stream in new[] { "free:", "test:", "initiative:" })
            restored.Next(restored.Board, stream + "strike", 6);
        var dice = Assert.Single(rolled.Rolls).Dice;
        Assert.Equal(Assert.Single(dice, d => d.Pool == "attack").Face,
            restored.Next(restored.Board, "combat:strike", 6));
        var repeated = await player.Apply(Attack(attacker.Id, second.Id), token);
        Assert.Equal(dice, Assert.Single(repeated.Rolls).Dice);
    }

    [Fact]
    public void PrivateDiceOptionsStayWithTheChooserAndFreeSurgesHaveAnExplicitCost()
    {
        var choice = new PendingChoice("pick", "p1", "effect", "改骰",
            [new("0", "第一颗") { DieIndex = 0 }], "pick", null) { Purpose = "reroll" };
        var changed = choice with { Purpose = "setFace", Options = [new("1", "第二颗") { DieIndex = 1 }] };
        foreach (var seat in new string?[] { "p2", null })
        {
            Assert.Equal(new ChoiceView(1), choice.View(seat));
            Assert.Equal(choice.View(seat), changed.View(seat));
        }
        var old = JsonSerializer.Deserialize<ChoiceOptionView>("""{"id":"finish","label":"结束"}""", Database.Json)!;
        Assert.Null(old.SurgeCost);
        Assert.Null(old.Face);
        Assert.Null(old.SurgeLabel);
        Assert.Null(old.SurgeOnly);
        Assert.Equal("pierce", BoardActions.SoleSurgeBenefit(new(Pierce: 1)));
        Assert.Equal("accuracy", BoardActions.SoleSurgeBenefit(new(Accuracy: 2)));
        Assert.Equal("accuracyPierce", BoardActions.SoleSurgeBenefit(new(Accuracy: 2, Pierce: 1)));
        Assert.Null(BoardActions.SoleSurgeBenefit(new(Accuracy: 2, Damage: 1)));
        Assert.DoesNotContain("surgeCost", JsonSerializer.Serialize(old, Database.Json));
        Assert.Contains("\"surgeCost\":0", JsonSerializer.Serialize(new ChoiceOptionView("0", "试用") { SurgeCost = 0 }, Database.Json));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AttackPreviewIsPrivateAndLeavesDeclarationUntouched(bool chooseDice)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, chooseDice: chooseDice);
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 3, 1, token);
        var before = await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var request = new { attackerFigureId = attacker.Id, target = new { kind = "figure", id = target.Id }, cell = new { x = 3, y = 1 } };
        Assert.False((await opponent.Invoke<AttackPreview>("QueryAttackPreview", [request], token)).CanSubmit);
        var preview = await player.Invoke<AttackPreview>("QueryAttackPreview", [request], token);
        Assert.True(preview.CanSubmit, preview.Reason);
        Assert.Equal(before.ViewOrder, preview.ViewOrder);
        Assert.Equal(2, preview.RequiredAccuracy);
        Assert.Equal(3, preview.TargetHealth?.Left);
        if (chooseDice)
        {
            Assert.Null(preview.Odds);
            Assert.Equal(3, preview.NeedsDiceChoice?.Count);
            var invalid = await player.Invoke<AttackPreview>("QueryAttackPreview",
                [new { request.attackerFigureId, request.target, request.cell, attackDice = new[] { "green", "green", "green" } }], token);
            Assert.False(invalid.CanSubmit);
            Assert.Equal("这种攻击骰最多选 2 颗", invalid.Reason);
            preview = await player.Invoke<AttackPreview>("QueryAttackPreview",
                [new { request.attackerFigureId, request.target, request.cell, attackDice = new[] { "green", "strike", "green" } }], token);
            Assert.True(preview.CanSubmit, preview.Reason);
            Assert.Equal(3, preview.AttackDice.Length);
        }
        Assert.NotNull(preview.Odds);
        Assert.Equal(3, preview.Odds.DamageMean);
        Assert.Equal(1, preview.Odds.Hit);
        var declared = await player.Apply(Attack(attacker.Id, target.Id), token);
        Assert.Equal(before.Seq + 1, declared.Seq);
        Assert.Equal("attack.cell", declared.Action.Choice?.Kind);
        await player.Apply(new { type = "undo" }, token);
        var direct = await player.Apply(new { type = "attack.declare", request.attackerFigureId, request.target, request.cell }, token);
        Assert.NotEqual("attack.cell", direct.Action.Choice?.Kind);
        Assert.NotEqual("attack.confirm", direct.Action.Choice?.Kind);
    }

    [Theory]
    [InlineData("p1", false)]
    [InlineData("p2", false)]
    [InlineData("p1", true)]
    public async Task RequiredAttackChoiceIsAssumedOnlyForPreview(string chooser, bool pickFigure)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            var chooseSeat = pickFigure ? "" : $"\"chooseSeat\":\"{chooser}\",";
            var options = pickFigure
                ? """{"kind":"enemy","objectKind":"figure"}"""
                : """[{"id":"gain","label":"增加两点伤害"},{"id":"hold","label":"保留原值"}]""";
            package["effects"] = JsonNode.Parse($$$"""
                [{"id":"range-drill","schemaVersion":1,"nameZh":"校射演练","source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["attack.declare"],"operations":[
                    {"type":"choose","choiceId":"method","required":true,{{{chooseSeat}}}
                     "prompt":"选择演练项目","source":{{{options}}}},
                    {"type":"if","condition":{"type":"compare","ref":"choice.method","operator":"eq","value":"gain"},
                     "then":[{"type":"modifyRoll","field":"damage","delta":2,"roll":"attack"}]}]}]
                """);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 3, 1, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var request = new { type = "attack.declare", attackerFigureId = attacker.Id,
            target = new { kind = "figure", id = target.Id }, cell = new { x = 3, y = 1 } };
        var preview = await player.Invoke<AttackPreview>("QueryAttackPreview", [request], token);
        Assert.True(preview.CanSubmit, preview.Reason);
        Assert.NotNull(preview.Odds);
        Assert.NotEmpty(preview.AttackDice);
        var assumed = Assert.Single(preview.Assumed!);
        Assert.Equal("校射演练", assumed.Source);
        Assert.Equal(chooser, assumed.Seat);

        var declared = await player.Apply(request, token);
        Assert.Empty(declared.Rolls);
        var offered = chooser == "p1" ? declared : await opponent.View(v => v.Seq == declared.Seq, token);
        var first = offered.Action.Choice!.Options![0];
        Assert.Equal(pickFigure ? target.Id : "gain", first.Id);
        Assert.Equal(chooser == "p1" ? first.Label : null, assumed.Option);
        var answered = await (chooser == "p1" ? player : opponent).Apply(Choose(offered, first.Id), token);
        var view = chooser == "p1" ? answered : await player.View(v => v.ViewOrder > declared.ViewOrder, token);
        while (view.Action.Choice?.Kind == "surge")
            view = await player.Apply(Choose(view, "finish"), token);
        Assert.Null(view.Action.Choice);
        Assert.Equal(pickFigure ? 0 : 2, Assert.Single(view.Rolls).Modifiers.Damage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SurgeFollowUpRequiresMeleeCandidate(bool adjacent)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p2-unit-1")!["size"] =
                JsonNode.Parse("""{"w":1,"h":1}""");
            package["effects"] = JsonNode.Parse("""
                [{"id":"short-strike","textZh":"近身追击","schemaVersion":1,
                  "source":{"kind":"unit","ref":"p1-unit-1"},"mode":"activated",
                  "timing":["attack.surgeResolve"],"cost":{"type":"surge","amount":1},
                  "operations":[{"type":"extraAttack","requireCandidate":true,"attacker":{"kind":"self"},
                    "attack":{"type":"melee","dice":["green"]}}]}]
                """);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", adjacent ? 2 : 4, 1, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var preview = await player.Invoke<AttackPreview>("QueryAttackPreview", [Attack(attacker.Id, target.Id)], token);
        Assert.True(preview.CanSubmit, preview.Reason);
        Assert.Equal(adjacent, preview.Surges.Any(s => s.Label.Contains("近身追击")));
        var offered = await player.Apply(Attack(attacker.Id, target.Id), token);
        Assert.Equal("surge", offered.Action.Choice?.Kind);
        Assert.Null(offered.Action.Choice!.WaitText);
        var waiting = await opponent.View(view => view.Seq == offered.Seq, token);
        Assert.Equal("用电", waiting.Action.Choice?.WaitText);
        Assert.Equal(0, waiting.Action.Choice?.OptionCount);
        Assert.Null(waiting.Action.Choice?.Options);
        Assert.Equal(adjacent, offered.Action.Choice!.Options!.Any(option => option.Label.Contains("近身追击")));
    }

    [Theory]
    [InlineData("none")]
    [InlineData("scenario")]
    [InlineData("effect")]
    [InlineData("pool")]
    public async Task EmptyPrintedPoolRequiresAnotherSourceOfAttackDice(string source)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, scenarioAttack: source == "scenario", blastObjects: true, customize: package =>
        {
            var unit = package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p1-unit-1")!;
            unit["attack"] = JsonNode.Parse("""{"type":"melee","dice":[]}""");
            if (source == "effect")
                package["effects"] = JsonNode.Parse("""
                    [{"id":"choose-dice","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                      "mode":"triggered","timing":["attack.declare"],"target":{"kind":"self"},
                      "operations":[{"type":"setAttackDiceChoice","choice":{"count":1,"limits":{"strike":1,"green":1}}}]}]
                    """);
            if (source == "pool")
                package["effects"] = JsonNode.Parse("""
                    [{"id":"bonus-die","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                      "mode":"triggered","timing":["attack.dicePool"],"target":{"kind":"self"},
                      "operations":[{"type":"addDie","pool":"attack","die":"strike","count":1}]}]
                    """);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 2, 1, token);
        await player.Apply(new { type = "token.place", defId = "beacon", x = 1, y = 2 }, token);
        var view = await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var attack = Assert.Single(view.Action.Available, action => action.Type == "attack");
        if (source == "none")
        {
            Assert.Empty(attack.TargetIds ?? []);
            Assert.False(attack.Enabled);
            Assert.Equal("没有可用的攻击", (await player.Do(Attack(attacker.Id, target.Id), token)).Error);
            Assert.Equal("没有可用的攻击", (await player.Do(new { type = "attack.declare", attackerFigureId = attacker.Id }, token)).Error);
            return;
        }
        Assert.True(attack.Enabled);
        Assert.Equal(2, attack.TargetIds!.Length);
        var declared = await player.Apply(Attack(attacker.Id, target.Id), token);
        if (source == "effect")
            Assert.Equal("attack.dice", declared.Action.Choice!.Kind);
    }

    [Fact]
    public async Task AttackModifierChoiceCanExtendMeleeReachBeforeTargetValidation()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, melee: true, customize: package =>
        {
            package["effects"] = JsonNode.Parse("""
                [{"id":"practice-attack-modifier","schemaVersion":1,
                  "source":{"kind":"unit","ref":"p1-unit-1"},"mode":"activated",
                  "timing":["attack.targeting"],
                  "operations":[{"type":"modifyAttack","options":[
                    {"id":"reach","label":"延伸攻击","reach":2},
                    {"id":"cleave","label":"顺劈","cleave":2}]}]}]
                """);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 3, 1, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var available = await player.Invoke<TableView>("JoinRoom", [room, player.PlayerId, "红方"], token);
        Assert.Contains(target.Id, Assert.Single(available.Action.Available, item => item.Type == "attack").TargetIds!);

        var view = await player.Apply(Attack(attacker.Id, target.Id), token);
        Assert.Equal("effect", view.Action.Choice?.Kind);
        view = await player.Apply(Choose(view, "activate"), token);

        Assert.Contains(view.Log, entry => entry.Text.Contains("延伸攻击"));
        while (view.Action.Choice?.Kind == "surge")
            view = await player.Apply(Choose(view, "finish"), token);

        Assert.Equal(2, Assert.Single(view.Rolls).Measure!.Distance);
    }

    [Fact]
    public async Task MeleeModifierHidesExtendedReachWhenAdjacentTargetHasNoSight()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, melee: true, customize: package =>
        {
            package["settings"] = JsonNode.Parse("""{"geometry":{"allowLosGrazing":false}}""");
            package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!["size"] =
                JsonNode.Parse("""{"w":1,"h":1}""");
            package["effects"] = JsonNode.Parse("""
                [{"id":"practice-attack-modifier","schemaVersion":1,
                  "source":{"kind":"unit","ref":"p1-unit-1"},"mode":"activated",
                  "timing":["attack.targeting"],
                  "operations":[{"type":"modifyAttack","options":[
                    {"id":"reach","label":"延伸攻击","reach":2},
                    {"id":"damage","label":"额外伤害","damage":1}]}]}]
                """);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 2, 2, token);
        await Deploy(player, "p1-unit-2", "p1", 1, 2, token);
        await Deploy(player, "p1-unit-2", "p1", 2, 1, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var measure = await player.Invoke<MeasureResult>("QueryMeasure",
            [new { figureId = attacker.Id }, new { figureId = target.Id }], token);
        Assert.True(measure.Adjacent);
        Assert.False(measure.Los);

        var view = await player.Apply(Attack(attacker.Id, target.Id), token);
        view = await player.Apply(Choose(view, "activate"), token);
        Assert.NotEqual("effect", view.Action.Choice?.Kind);
        while (view.Action.Choice?.Kind == "surge")
            view = await player.Apply(Choose(view, "finish"), token);

        Assert.Equal(1, Assert.Single(view.Rolls).Measure!.Distance);
    }

    [Fact]
    public async Task AttackModifierChoiceCanAddPierceToTheCurrentAttack()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, melee: true, customize: package =>
        {
            package["effects"] = JsonNode.Parse("""
                [{"id":"practice-pierce-modifier","schemaVersion":1,
                  "source":{"kind":"unit","ref":"p1-unit-1"},"mode":"activated",
                  "timing":["attack.targeting"],
                  "operations":[{"type":"modifyAttack","options":[
                    {"id":"pierce","label":"穿透修正","pierce":1}]}]}]
                """);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 2, 1, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var view = await player.Apply(Attack(attacker.Id, target.Id), token);
        view = await player.Apply(Choose(view, "activate"), token);
        Assert.NotEqual("effect", view.Action.Choice?.Kind);
        while (view.Action.Choice?.Kind == "surge")
            view = await player.Apply(Choose(view, "finish"), token);

        Assert.Equal(1, Assert.Single(view.Rolls).Modifiers.Pierce);
    }

    [Theory]
    [InlineData(1, 2, true)]
    [InlineData(-2, -1, false)]
    public async Task PassiveAllyTagCanModifySpeedAndAttackAccuracyDuringActivation(int accuracyDelta, int expectedAccuracy, bool hit)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, accuracy: 1, rerolls: 0, customize: package =>
        {
            var units = package["units"]!.AsArray();
            var robot = units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
            robot["speed"] = 2;
            robot["tags"] = new JsonArray("robot");
            package["effects"] = JsonNode.Parse($$$"""
                [{"id":"ally-trait-stat-bonus","schemaVersion":1,
                  "source":{"kind":"unit","ref":"p1-unit-2"},
                  "mode":"passive","timing":["activation.start"],
                  "operations":[
                    {"type":"modifyStat","stat":"speed","delta":1,
                     "target":{"kind":"context","selector":"activation.figure","objectKind":"figure",
                               "relation":"ally","tagsAny":["robot"]},
                     "duration":{"type":"activation"}},
                    {"type":"modifyStat","stat":"accuracy","delta":{{{accuracyDelta}}},
                     "target":{"kind":"context","selector":"activation.figure","objectKind":"figure",
                               "relation":"ally","tagsAny":["robot"]},
                     "duration":{"type":"activation"}}]}]
                """);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var robot = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        await Deploy(player, "p1-unit-2", "p1", 5, 4, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 3, 1, token);
        await player.Apply(new { type = "activation.start", groupId = robot.GroupId }, token);

        var movement = await player.Apply(new { type = "action.move", figureId = robot.Id }, token);
        Assert.Equal(3, movement.Action.MovementPoints);

        var attack = await player.Apply(Attack(robot.Id, target.Id), token);
        if (attack.Action.Choice?.Kind == "attack.cell")
            attack = await player.Apply(Choose(attack, attack.Action.Choice.Options!.First().Id), token);
        while (attack.Action.Choice?.Kind == "surge")
            attack = await player.Apply(Choose(attack, "finish"), token);

        var roll = Assert.Single(attack.Rolls);
        Assert.Equal(accuracyDelta, roll.Modifiers.Accuracy);
        Assert.Equal(expectedAccuracy, roll.Tally!.Accuracy);
        Assert.Equal(hit, roll.Tally.Hit);
    }

    [Fact]
    public async Task RangedAttackModifierIsAvailableAtThreeSpaces()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            package["effects"] = JsonNode.Parse("""
                [{"id":"practice-ranged-pierce","schemaVersion":1,
                  "source":{"kind":"unit","ref":"p1-unit-1"},"mode":"activated",
                  "timing":["attack.targeting"],"operations":[{"type":"modifyAttack","options":[
                    {"id":"pierce","label":"穿透修正","pierce":1}]}]}]
                """);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 4, 1, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var view = await player.Apply(Attack(attacker.Id, target.Id), token);
        if (view.Action.Choice?.Kind == "attack.cell")
            view = await player.Apply(Choose(view, "0"), token);
        view = await player.Apply(Choose(view, "activate"), token);
        Assert.NotEqual("effect", view.Action.Choice?.Kind);
        while (view.Action.Choice?.Kind == "surge")
            view = await player.Apply(Choose(view, "finish"), token);

        Assert.Equal(3, Assert.Single(view.Rolls).Measure!.Distance);
        Assert.Equal(1, Assert.Single(view.Rolls).Modifiers.Pierce);
    }

    [Fact]
    public async Task AttackModifierPreviewIncludesFollowUpExhaustAndUndoRestoresCard()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, melee: true, customize: package =>
        {
            package["effects"] = JsonNode.Parse("""
                [{"id":"practice-card-reach","schemaVersion":1,
                  "source":{"kind":"card","ref":"p1-card-01"},"mode":"activated",
                  "timing":["attack.targeting"],"operations":[
                    {"type":"modifyAttack","options":[{"id":"reach","label":"延伸攻击","reach":2}]},
                    {"type":"exhaust","card":"source.card"}]}]
                """);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 3, 1, token);
        var added = await player.Apply(new { type = "card.add", zoneId = "p1-play", defId = "p1-card-01" }, token);
        var cardId = Assert.Single(added.Zones.Single(zone => zone.Id == "p1-play").Cards).Id;
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var available = await player.Invoke<TableView>("JoinRoom", [room, player.PlayerId, "红方"], token);
        Assert.Contains(target.Id, Assert.Single(available.Action.Available, item => item.Type == "attack").TargetIds!);
        var view = await player.Apply(Attack(attacker.Id, target.Id), token);
        view = await player.Apply(Choose(view, "activate"), token);
        Assert.NotEqual("effect", view.Action.Choice?.Kind);
        while (view.Action.Choice?.Kind == "surge")
            view = await player.Apply(Choose(view, "finish"), token);
        Assert.True(view.Zones.Single(zone => zone.Id == "p1-play").Cards.Single(card => card.Id == cardId).Exhausted);

        var undone = await player.Apply(new { type = "undo" }, token);
        Assert.False(undone.Zones.Single(zone => zone.Id == "p1-play").Cards.Single(card => card.Id == cardId).Exhausted);
    }

    [Theory]
    [InlineData(2, "focus", true)]
    [InlineData(3, "reach", false)]
    public async Task RequiredAttackModifierOffersOnlyLegalOptionsBeforeDeclaration(int targetX, string selected, bool gainsFocus)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, melee: true, customize: package =>
        {
            package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!["size"] =
                JsonNode.Parse("""{"w":1,"h":1}""");
            package["effects"] = JsonNode.Parse("""
                [{"id":"patrol-attack-modifier","schemaVersion":1,
                  "source":{"kind":"unit","ref":"p1-unit-1"},"mode":"triggered",
                  "timing":["attack.targeting"],
                  "operations":[{"type":"modifyAttack","options":[
                    {"id":"reach","label":"延伸攻击","reach":2,"cleave":2},
                    {"id":"focus","label":"获得专注","conditionId":"focus"}]}]}]
                """);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "巡逻队", "p1", token);
        await opponent.Join(room, "运输队", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", targetX, 1, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var view = await player.Apply(Attack(attacker.Id, target.Id), token);
        if (gainsFocus)
        {
            Assert.Empty(view.Rolls);
            Assert.Equal(new[] { "reach", "focus" }, view.Action.Choice!.Options!.Select(option => option.Id));
            view = await player.Apply(Choose(view, selected), token);
        }
        var roll = Assert.Single(view.Rolls);
        Assert.Equal(targetX - 1, roll.Measure!.Distance);
        Assert.Equal(gainsFocus, roll.Dice.Any(die => die.DieId == "green"));

        while (view.Action.Choice?.Kind == "surge")
            view = await player.Apply(Choose(view, "finish"), token);

        Assert.DoesNotContain("focus", view.Figures.Single(figure => figure.Id == attacker.Id).Conditions);
    }

    [Theory]
    [InlineData(3, false, false, false, 0)]
    [InlineData(2, true, false, false, 0)]
    [InlineData(2, false, true, false, 0)]
    [InlineData(2, false, false, false, 2)]
    [InlineData(2, false, false, true, 3)]
    [InlineData(3, false, false, true, 0)]
    [InlineData(2, true, false, true, 0)]
    public async Task AttackModifierCleaveRequiresActualDamageAndHonorsSuppression(int guardBlock, bool suppress,
        bool replaceDamage, bool addOnDeclare, int expectedAdjacentDamage)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, melee: true, customize: package =>
        {
            // 保留顺劈目标，避免击败清伤后读不到本次累计值。
            package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!["health"] = 5;
            SetFaces(package["dice"]!.AsArray().Single(die => (string?)die!["id"] == "guard")!, block: guardBlock);
            var effects = new JsonArray(JsonNode.Parse("""
                {"id":"practice-cleave","schemaVersion":1,
                  "source":{"kind":"unit","ref":"p1-unit-1"},"mode":"activated",
                  "timing":["attack.targeting"],"operations":[{"type":"modifyAttack","options":[
                    {"id":"cleave","label":"顺劈","cleave":2}]}]}
                """)!);
            if (addOnDeclare)
                effects.Add(JsonNode.Parse("""
                    {"id":"practice-bonus","schemaVersion":1,
                      "source":{"kind":"unit","ref":"p1-unit-1"},"mode":"triggered",
                      "timing":["attack.declare"],"operations":[{"type":"addCleave","amount":1}]}
                    """)!);
            if (suppress)
                effects.Add(JsonNode.Parse("""
                    {"id":"practice-suppress","schemaVersion":1,
                      "source":{"kind":"unit","ref":"p2-unit-1"},"mode":"triggered",
                      "timing":["defense.resolve"],"operations":[{"type":"suppressAttackKeyword","keyword":"cleave"}]}
                    """)!);
            if (replaceDamage)
                effects.Add(JsonNode.Parse("""
                    {"id":"practice-replace","schemaVersion":1,
                      "source":{"kind":"unit","ref":"p1-unit-1"},"mode":"triggered",
                      "timing":["attack.damage"],"conditions":{"type":"compare","ref":"attack.netDamage","operator":"eq","value":1},
                      "operations":[{"type":"replaceDamage","resource":"zero"}]}
                    """)!);
            package["effects"] = effects;
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var primary = await Deploy(opponent, "p2-unit-1", "p2", 2, 1, token);
        var adjacent = await Deploy(opponent, "p2-unit-1", "p2", 1, 2, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var view = await player.Apply(Attack(attacker.Id, primary.Id), token);
        view = await player.Apply(Choose(view, "activate"), token);
        Assert.NotEqual("effect", view.Action.Choice?.Kind);
        while (view.Action.Choice?.Kind == "surge")
            view = await player.Apply(Choose(view, "finish"), token);
        if (view.Action.Choice?.Kind == "attack.cleave")
            view = await player.Apply(Choose(view, "0"), token);

        Assert.Equal(expectedAdjacentDamage, view.Figures.Single(figure => figure.Id == adjacent.Id).Damage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResultCardCanCancelDodgeAfterDefenseReroll(bool held)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, melee: true, rerolls: 0, customize: package =>
        {
            var card = package["cards"]!.AsArray().Single(c => (string?)c!["id"] == "p1-card-01")!;
            card["commandUser"] = JsonNode.Parse("""{"anyFigure":true}""");
            var guard = package["dice"]!.AsArray().Single(d => (string?)d!["id"] == "guard")!;
            SetFaces(guard, dodge: 1);
            var unit = package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p1-unit-1")!;
            unit["surges"] = new JsonArray();
            package["effects"] = JsonNode.Parse("""
                [{"id":"guard-again","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["attack.roll"],
                  "operations":[{"type":"rerollDie","pool":"defense","count":1,"choose":"required"}]},
                 {"id":"adjust-result","schemaVersion":1,
                  "source":{"kind":"card","ref":"p1-card-01","commandResponse":"attacker"},
                  "mode":"triggered","timing":["attack.beforeSurges"],
                  "operations":[{"type":"modifyRoll","roll":"current","field":"dodge","delta":-1}]}]
                """);
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(red, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(blue, "p2-unit-1", "p2", 2, 1, token);
        if (held)
            await red.Apply(new { type = "card.add", defId = "p1-card-01", zoneId = "p1-hand" }, token);
        await red.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var rolled = await red.Apply(Attack(attacker.Id, target.Id), token);
        Assert.True(Assert.Single(rolled.Rolls).Dice.Single(d => d.Pool == "defense").Rerolled);
        if (held)
        {
            Assert.Equal("p1", rolled.Action.ActiveSeat);
            Assert.Equal("effect", rolled.Action.Choice?.Kind);
            // 尚未决定是否打出的牌不能提前抵消大防御，也不能出现在对席的骰卡里。
            var waiting = await blue.View(v => v.Seq == rolled.Seq, token);
            var guard = Assert.Single(waiting.Rolls);
            Assert.Equal(1, guard.Estimate!.Dodge);
            Assert.False(guard.Estimate.Hit);
            Assert.Equal(guard.Estimate, Assert.Single(rolled.Rolls).Estimate);
            Assert.DoesNotContain(guard.Steps!.Modifiers, m => m.Field == "dodge");
            rolled = await red.Apply(Choose(rolled, "play"), token);
        }
        Assert.Null(rolled.Action.Choice);
        Assert.Equal(held, Assert.Single(rolled.Rolls).Tally!.NetDamage > 0);
    }

    [Theory]
    [InlineData("split", 1, 2)]
    [InlineData("late", 1, 2)]
    [InlineData("same", 0, 3)]
    [InlineData("skipFirst", 0, 2)]
    [InlineData("skipLast", 0, 1)]
    [InlineData("combined", 2, 4)]
    [InlineData("blocked", 0, 0)]
    [InlineData("suppressed", 0, 0)]
    public async Task SeparateCleaveChoicesAreIndependentAndUndoTogether(string mode, int low, int high)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, melee: true, rerolls: 0, customize: package =>
        {
            var defender = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            defender["health"] = 8;
            defender["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            if (mode == "blocked")
                SetFaces(package["dice"]!.AsArray().Single(die => (string?)die!["id"] == "guard")!, block: 3);
            var effects = new JsonArray(JsonNode.Parse("""
                {"id":"sweep","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                 "mode":"triggered","timing":["attack.declare"],"operations":[
                  {"type":"addCleave","amount":1,"separate":true},
                  {"type":"addCleave","amount":2,"separate":true}]}
                """)!);
            if (mode == "late")
                effects[0]!["timing"]![0] = "attack.resolve";
            if (mode == "combined")
                effects[0]!["operations"]!.AsArray().Add(JsonNode.Parse("""{"type":"addCleave","amount":3}"""));
            if (mode == "suppressed")
                effects.Add(JsonNode.Parse("""
                    {"id":"shield","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                     "mode":"triggered","timing":["defense.resolve"],
                     "operations":[{"type":"suppressAttackKeyword","keyword":"cleave"}]}
                    """));
            package["effects"] = effects;
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var primary = await Deploy(opponent, "p2-unit-1", "p2", 2, 1, token);
        var first = await Deploy(opponent, "p2-unit-1", "p2", 1, 2, token);
        var other = await Deploy(opponent, "p2-unit-1", "p2", 1, 0, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var view = await player.Apply(Attack(attacker.Id, primary.Id), token);
        while (view.Action.Choice?.Kind == "surge")
            view = await player.Apply(Choose(view, "finish"), token);
        if (mode == "combined")
        {
            Assert.Contains("3伤害", view.Action.Choice!.Prompt);
            view = await player.Apply(Choose(view, "0"), token);
        }
        if (high > 0)
        {
            Assert.Equal("attack.cleave", view.Action.Choice?.Kind);
            Assert.Contains("1伤害", view.Action.Choice!.Prompt);
            var targets = view.Action.Choice.Options!;
            Assert.Contains(targets, o => o.Cell is { X: 1, Y: 2 } && o.Label.EndsWith("（第 3 行第 2 列）"));
            Assert.Contains(targets, o => o.Cell is { X: 1, Y: 0 } && o.Label.EndsWith("（第 1 行第 2 列）"));
            view = await player.Apply(Choose(view, mode == "skipFirst" ? "finish" : "0"), token);
            Assert.All(view.Figures, f => Assert.Equal(0, f.Damage));
            Assert.Equal("attack.cleave", view.Action.Choice?.Kind);
            Assert.Contains("2伤害", view.Action.Choice!.Prompt);
            view = await player.Apply(Choose(view, mode switch
            {
                "skipLast" => "finish", "same" => "0", _ => "1"
            }), token);
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(mode == "blocked" ? 0 : 1, view.Figures.Single(f => f.Id == primary.Id).Damage);
        Assert.Equal(new[] { low, high }, view.Figures.Where(f => f.Id == first.Id || f.Id == other.Id)
            .Select(f => f.Damage).Order());
        var undone = await player.Apply(new { type = "undo" }, token);
        Assert.All(undone.Figures, f => Assert.Equal(0, f.Damage));
        Assert.Empty(undone.Rolls);
    }

    [Theory]
    [InlineData(4, 2, false, 1)]
    [InlineData(4, 2, false, 2)]
    [InlineData(3, 1, false, null)]
    [InlineData(4, 2, true, null)]
    public async Task AdjacentUnitsShareAnOptionalStrainResponseAtTheSelectedCell(
        int cellX, int cellY, bool targetIsGuardian, int? skipsBeforeActivation)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, accuracy: 6, rerolls: 0, customize: package =>
        {
            var units = package["units"]!.AsArray();
            units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!["surges"] = new JsonArray();
            var defender = units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            defender["size"] = JsonNode.Parse("""{"w":2,"h":2}""");
            if (targetIsGuardian)
                defender["tags"] = new JsonArray("guardian");
            SetFaces(package["dice"]!.AsArray().Single(die => (string?)die!["id"] == "guard")!, block: 3);
            package["effects"] = JsonNode.Parse("""
                [{"id":"protect-neighbor","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-2",
                    "attackScope":{"kind":"attacker","relation":"enemy"}},
                  "mode":"activated","timing":["attack.beforeDeclare"],"conditions":{"type":"all","all":[
                    {"type":"hasTargets","target":{"kind":"adjacent","relation":"self","anchor":"attack.targetCell"}},
                    {"type":"not","not":{"type":"hasTargets","target":{"kind":"range","range":0,
                      "anchor":"attack.targetCell","objectKind":"figure","relation":"ally","tags":["guardian"]}}}]},
                  "operations":[
                    {"type":"markOnce","key":"protect-neighbor","scope":"attack","per":"shared","limit":1},
                    {"type":"strain","target":{"kind":"self"},"amount":1},
                    {"type":"strain","target":{"kind":"attacker"},"amount":1}]}]
                """);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 3, 1, token);
        var left = await Deploy(opponent, "p2-unit-2", "p2", 4, 3, token);
        var right = await Deploy(opponent, "p2-unit-2", "p2", 5, 2, token);
        var corner = await Deploy(opponent, "p2-unit-2", "p2", 5, 3, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var selecting = await player.Apply(Attack(attacker.Id, target.Id), token);
        var selected = Assert.Single(selecting.Action.Choice!.Options!, option =>
            option.Label.Contains($"第 {cellY + 1} 行第 {cellX + 1} 列，", StringComparison.Ordinal));
        var result = await player.Apply(Choose(selecting, selected.Id), token);
        if (skipsBeforeActivation is { } skips)
        {
            Assert.Equal("p2", result.Action.WaitingFor);
            var response = await opponent.View(view => view.Seq == result.Seq
                && view.Action.Choice?.Kind == "effect", token);
            for (var i = 0; i < skips; i++)
            {
                var skipped = await opponent.Apply(Choose(response, "@skip"), token);
                Assert.Equal("effect", skipped.Action.Choice?.Kind);
                Assert.NotEqual(response.Action.Choice!.Id, skipped.Action.Choice!.Id);
                Assert.All(skipped.Figures, figure => Assert.Equal(0, figure.Damage));
                response = skipped;
            }
            result = await opponent.Apply(Choose(response, "activate"), token);
        }

        Assert.Null(result.Action.Choice);
        Assert.Single(result.Rolls);
        int Damage(FigureView figure) => result.Figures.Single(item => item.Id == figure.Id).Damage;
        var expectedDamage = skipsBeforeActivation.HasValue ? 1 : 0;
        Assert.Equal(expectedDamage, Damage(attacker));
        Assert.Equal(0, Damage(target));
        Assert.Equal(expectedDamage, Damage(left) + Damage(right) + Damage(corner));
    }

    [Theory]
    [InlineData(3, 1, 0)]
    [InlineData(4, 2, 1)]
    public async Task SpatialTargetsUseCellSelectedForMultiCellAttackTarget(int cellX, int cellY, int expectedDamage)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, accuracy: 5, rerolls: 0, customize: package =>
        {
            package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!["surges"] = new JsonArray();
            package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!["size"] =
                JsonNode.Parse("""{"w":2,"h":2}""");
            package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-2")!["size"] =
                JsonNode.Parse("""{"w":1,"h":1}""");
            package["effects"] = JsonNode.Parse("""
                [{"id":"selected-cell-neighbor","schemaVersion":1,
                  "source":{"kind":"unit","ref":"p1-unit-1"},"mode":"triggered",
                  "timing":["attack.resolve"],
                  "target":{"kind":"adjacent","anchor":"attack.targetCell","objectKind":"figure","seat":"p2"},
                  "operations":[{"type":"damage","amount":1}]}]
                """);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 3, 1, token);
        var neighbor = await Deploy(opponent, "p2-unit-2", "p2", 4, 3, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var selecting = await player.Apply(Attack(attacker.Id, target.Id), token);
        var cellChoice = selecting.Action.Choice!;
        var selectedCell = Assert.Single(cellChoice.Options!, option =>
            option.Label.Contains($"第 {cellY + 1} 行第 {cellX + 1} 列，", StringComparison.Ordinal));
        var resolved = await player.Apply(Choose(selecting, selectedCell.Id), token);
        while (resolved.Action.Choice?.Kind == "surge")
            resolved = await player.Apply(Choose(resolved, "finish"), token);

        Assert.Equal(expectedDamage, resolved.Figures.Single(figure => figure.Id == neighbor.Id).Damage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RangedAttackCanTargetFigureAdjacentToVisibleEmptySpace(bool allowTarget)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!["size"] =
                JsonNode.Parse("""{"w":1,"h":1}""");
            package["effects"] = allowTarget ? JsonNode.Parse("""
                [{"id":"visible-space-target","schemaVersion":1,
                  "source":{"kind":"unit","ref":"p1-unit-1"},"mode":"passive",
                  "timing":["attack.targetCheck"],
                  "operations":[{"type":"attackTargetAdjacentToVisibleSpace"}]}]
                """) : new JsonArray();
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var blocker = await Deploy(player, "p1-unit-2", "p1", 3, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 5, 1, token);

        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        if (!allowTarget)
        {
            var rejected = await player.Do(Attack(attacker.Id, target.Id), token);
            Assert.False(rejected.Ok);
            return;
        }

        var declared = await player.Apply(Attack(attacker.Id, target.Id), token);
        if (declared.Action.Choice is { } choice)
            declared = await player.Apply(Choose(declared, choice.Options![0].Id), token);

        Assert.Single(declared.Rolls);
        Assert.Equal(target.Id, declared.Rolls.Single().TargetFigureId);
        Assert.Equal(0, blocker.Damage);
    }

    [Theory]
    [InlineData(null, false, false, 4)]
    [InlineData(false, false, false, 4)]
    [InlineData(true, true, false, 4)]
    [InlineData(true, false, false, 3)]
    [InlineData(true, false, false, 4)]
    [InlineData(true, false, true, 4)]
    public async Task RangedAttackCanTargetObjectAdjacentToVisibleEmptySpace(
        bool? includeObjects, bool restricted, bool blocking, int accuracy)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, accuracy: accuracy, rerolls: 0, customize: package =>
        {
            var beacon = package["tokens"]!.AsArray().Single(t => (string?)t!["id"] == "beacon")!;
            beacon["attackable"] = JsonNode.Parse("""{"health":8}""");
            if (restricted)
                beacon["attackable"]!["attackerSeats"] = new JsonArray("p2");
            if (blocking)
                beacon["terrain"] = "#";
            package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p1-unit-1")!["surges"] = new JsonArray();
            package["effects"] = JsonNode.Parse("""
                [{"id":"indirect","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"passive","timing":["attack.targetCheck"],
                  "operations":[{"type":"attackTargetAdjacentToVisibleSpace"}]}]
                """);
            if (includeObjects.HasValue)
                package["effects"]![0]!["operations"]![0]!["includeObjects"] = includeObjects.Value;
        });
        await using var player = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        await Deploy(player, "p1-unit-2", "p1", 3, 1, token);
        var placed = await player.Apply(new { type = "token.place", defId = "beacon", x = 5, y = 1 }, token);
        var id = placed.Tokens.Single(t => t.X == 5 && t.Y == 1).Id;
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var attack = new { type = "attack.declare", attackerFigureId = attacker.Id, target = new { kind = "token", id } };
        if (includeObjects != true || restricted)
        {
            Assert.False((await player.Do(attack, token)).Ok);
            return;
        }

        var settled = await player.Apply(attack, token);
        var roll = Assert.Single(settled.Rolls);
        Assert.Equal(new Cell(5, 1), roll.TargetCell);
        Assert.Equal(4, roll.Measure!.Distance);
        Assert.Equal(accuracy >= 4, roll.Tally!.Hit);
        Assert.Equal(accuracy >= 4 ? 3 : 0, settled.Tokens.Single(t => t.Id == id).Damage);
    }

    [Theory]
    [InlineData(false, "ordinary")]
    [InlineData(true, "ordinary")]
    [InlineData(true, "massive")]
    [InlineData(true, "mobile")]
    public async Task AttackCanChooseSightOriginWithinRangeWhenActivated(bool activate, string movement)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, accuracy: 4, rerolls: 0, customize: package =>
        {
            var attacker = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
            attacker["attack"]!["dice"] = JsonNode.Parse("""["strike"]""");
            package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!["size"] =
                JsonNode.Parse("""{"w":1,"h":1}""");
            package["effects"] = JsonNode.Parse("""
                [{"id":"sight-choice","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"activated","timing":["attack.targeting"],
                  "operations":[{"type":"modifyAttackSight","originRange":3},
                                 {"type":"modifyRoll","roll":"attack","field":"accuracy","delta":2}]}]
                """);
            if (movement != "ordinary")
                package["maps"]![0]!["terrain"]![1] = ".#..........";
            if (movement == "massive")
                attacker["massive"] = true;
            if (movement == "mobile")
                package["effects"]!.AsArray().Add(JsonNode.Parse("""
                    {"id":"fly","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                     "mode":"triggered","timing":["activation.start"],"operations":[
                       {"type":"grantMobile","groupRef":"activation.groupId","duration":{"type":"activation"}}]}
                    """));
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, movement == "mobile" ? 0 : 1, token);
        await Deploy(player, "p1-unit-2", "p1", 3, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 5, 1, token);
        var ready = await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        if (movement == "mobile")
        {
            await player.Apply(new { type = "action.move" }, token);
            ready = await player.Apply(new { type = "figure.move", figureId = attacker.Id, x = 1, y = 1 }, token);
        }
        Assert.Contains(target.Id, ready.Action.Available.Single(item => item.Type == "attack").TargetIds!);

        var offered = await player.Apply(Attack(attacker.Id, target.Id), token);
        Assert.Equal("effect", offered.Action.Choice!.Kind);
        if (!activate)
        {
            var skipped = await player.Apply(Choose(offered, "@skip"), token);
            Assert.Empty(skipped.Rolls);
            Assert.Equal(2, skipped.Action.ActionsLeft);
            return;
        }

        var targeting = await player.Apply(Choose(offered, "activate"), token);
        if (targeting.Action.Choice is { } originChoice)
        {
            var origin = Assert.Single(originChoice.Options!, option => option.Cell == new Cell(4, 1));
            targeting = await player.Apply(Choose(targeting, origin.Id), token);
        }

        var roll = Assert.Single(targeting.Rolls);
        Assert.Equal(4, roll.Measure!.Distance);
        Assert.Equal(2, roll.Modifiers.Accuracy);
    }

    [Fact]
    public async Task ActivatedSightCanIgnoreFigureBlockersForActivation()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, accuracy: 4, rerolls: 0, customize: package =>
        {
            var attacker = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
            attacker["attack"]!["dice"] = JsonNode.Parse("""["strike"]""");
            foreach (var id in new[] { "p2-unit-1", "p2-unit-2" })
                package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == id)!["size"] =
                    JsonNode.Parse("""{"w":1,"h":1}""");
            package["effects"] = JsonNode.Parse("""
                [{"id":"ignore-figure-sight","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"activated","timing":["attack.targeting"],
                  "operations":[{"type":"modifyAttackSight","ignoreFigures":true,"forActivation":true}]},
                 {"id":"allow-followup-attacks","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["activation.start"],
                  "operations":[{"type":"allowMultipleAttacks","target":{"kind":"context","selector":"activation.figure"}}]}]
                """);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        await Deploy(player, "p1-unit-2", "p1", 3, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 5, 1, token);
        var followupTarget = await Deploy(opponent, "p2-unit-2", "p2", 5, 2, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var offered = await player.Apply(Attack(attacker.Id, target.Id), token);
        Assert.Equal("effect", offered.Action.Choice!.Kind);
        var resolved = await player.Apply(Choose(offered, "activate"), token);
        while (resolved.Action.Choice is { } choice)
            resolved = await player.Apply(Choose(resolved, choice.Options![0].Id), token);

        var roll = Assert.Single(resolved.Rolls);
        Assert.True(roll.Measure!.Los);
        Assert.Equal(4, roll.Measure.Distance);

        var followup = await player.Apply(Attack(attacker.Id, followupTarget.Id), token);
        Assert.True(followup.Rolls[^1].Measure!.Los);
    }

    [Fact]
    public async Task FollowUpUsesOnlyTheActiveFiguresPreviousTargets()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, accuracy: 6, rerolls: 0, customize: package =>
        {
            var units = package["units"]!.AsArray();
            var source = units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
            source["surges"] = new JsonArray();
            var ally = units.Single(unit => (string?)unit!["id"] == "p1-unit-2")!;
            SetFaces(package["dice"]!.AsArray().Single(die => (string?)die!["id"] == "strike")!,
                damage: 3, accuracy: 6);
            ally["attack"] = source["attack"]!.DeepClone();
            ally["surges"] = new JsonArray();
            var defender = units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            defender["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            defender["health"] = 20;
            package["effects"] = JsonNode.Parse("""
                [{"id":"follow-up","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"activated","timing":["effect.activate"],"cost":{"type":"action","amount":0},
                  "operations":[{"type":"extraAttack","requireCandidate":true,
                    "attacker":{"kind":"range","relation":"ally","excludeRef":"source.figure","objectKind":"figure","range":3},
                    "target":{"kind":"enemy","objectKind":"figure","attackedByThisActivation":"source.figure"}}]}]
                """);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var helper = await Deploy(player, "p1-unit-2", "p1", 1, 2, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 3, 1, token);
        await Deploy(opponent, "p2-unit-2", "p2", 3, 2, token);
        var active = await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        Assert.DoesNotContain(active.Action.Available, item => item.Type == "effect.activate");
        var after = await player.Apply(Attack(attacker.Id, target.Id), token);
        Assert.Null(after.Action.Choice);
        var special = Assert.Single(after.Action.Available, item => item.Type == "effect.activate");
        var result = await player.Apply(new { type = "effect.activate", effectId = special.Id }, token);
        Assert.Equal(helper.Id, result.Rolls[^1].AttackerFigureId);
        Assert.Equal(target.Id, result.Rolls[^1].TargetFigureId);
        await player.Apply(new { type = "undo" }, token);
        var restored = await player.Apply(new { type = "undo" }, token);
        Assert.DoesNotContain(restored.Action.Available, item => item.Type == "effect.activate");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task SpecialAttackIgnoresFigureBlockersForThatAttackOnly(bool wall, bool queued)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, accuracy: 6, rerolls: 0, customize: package =>
        {
            var units = package["units"]!.AsArray();
            units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!["surges"] = new JsonArray();
            units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            var action = queued
                ? """{"type":"insertAction","target":{"kind":"self"},"actionKind":"attack"}"""
                : """{"type":"extraAttack","attacker":{"kind":"self"},"target":{"kind":"enemy"},"requireCandidate":true}""";
            var step = JsonNode.Parse(action)!;
            step["attackModifiers"] = JsonNode.Parse("""{"ignoreFigureBlockers":true}""");
            package["effects"] = JsonNode.Parse($$"""
                [{"id":"special-strike","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"activated","timing":["effect.activate"],"cost":{"type":"action","amount":1},
                  "operations":[{{step.ToJsonString()}}]}]
                """);
            if (wall)
                package["maps"]![0]!["edges"] = JsonNode.Parse("""
                    [{"id":"v:4,0","kind":"wall"},{"id":"v:4,1","kind":"wall"},{"id":"v:4,2","kind":"wall"}]
                    """);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        await Deploy(player, "p1-unit-2", "p1", 3, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 5, 1, token);
        var active = await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        Assert.DoesNotContain(active.Action.Available, item => item.Type == "attack"
            && item.TargetIds?.Contains(target.Id) == true);
        if (wall)
        {
            Assert.DoesNotContain(active.Action.Available, item => item.Type == "effect.activate");
            return;
        }

        var special = Assert.Single(active.Action.Available, item => item.Type == "effect.activate");
        var resolved = await player.Apply(new { type = "effect.activate", effectId = special.Id }, token);
        if (queued)
        {
            Assert.Equal("action.inserted", resolved.Action.Choice?.Kind);
            resolved = await player.Apply(Choose(resolved, "attack"), token);
        }
        var roll = Assert.Single(resolved.Rolls);
        Assert.Equal(target.Id, roll.Target?.Id);
        Assert.True(roll.Measure!.Los);
        Assert.True(roll.Applied);
        Assert.Equal(1, resolved.Action.ActionsLeft);
        Assert.DoesNotContain(resolved.Action.Available, item => item.Type == "attack"
            && item.TargetIds?.Contains(target.Id) == true);
        Assert.False((await player.Do(Attack(attacker.Id, target.Id), token)).Ok);
    }

    [Theory]
    [InlineData(5, false)]
    [InlineData(6, true)]
    public async Task TargetFigureCanBlockAttackFromItsOwnRangeLimit(int targetX, bool blocked)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!["size"] =
                JsonNode.Parse("""{"w":1,"h":1}""");
            package["effects"] = JsonNode.Parse("""
                [{"id":"distance-based-target-rule","schemaVersion":1,
                  "source":{"kind":"unit","ref":"p2-unit-1"},"mode":"passive",
                  "timing":["attack.targetCheck"],
                  "conditions":{"type":"compare","ref":"attack.distance","operator":"gte","value":5},
                  "operations":[{"type":"blockAttackTarget"}]}]
                """);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", targetX, 1, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var result = await player.Do(Attack(attacker.Id, target.Id), token);

        Assert.Equal(blocked, !result.Ok);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public async Task PassiveSightRuleCanIgnoreItsSourceFigureAtRangeLimit(int sourceX, bool sightIsClear)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!["size"] =
                JsonNode.Parse("""{"w":1,"h":1}""");
            package["effects"] = JsonNode.Parse("""
                [{"id":"source-sight-rule","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-2"},
                  "mode":"passive","timing":["attack.targetCheck"],
                  "conditions":{"type":"compare","ref":"attack.sourceDistance","operator":"gte","value":2},
                  "operations":[{"type":"modifyAttackSight","ignoreSourceFigure":true}]}]
                """);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        await Deploy(opponent, "p2-unit-2", "p2", sourceX, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 5, 1, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        if (sightIsClear)
        {
            var result = await player.Apply(Attack(attacker.Id, target.Id), token);
            Assert.True(Assert.Single(result.Rolls).Measure!.Los);
        }
        else
        {
            var result = await player.Do(Attack(attacker.Id, target.Id), token);
            Assert.False(result.Ok);
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    public async Task SightChangesApplyToAttacksAndOtherAbilities(bool activate, bool distant, bool wall)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            foreach (var unit in package["units"]!.AsArray())
                unit!["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!["attack"] =
                JsonNode.Parse("""{"type":"ranged","dice":["strike"]}""");
            if (wall)
                package["maps"]![0]!["edges"] = JsonNode.Parse("""
                    [{"id":"v:4,0","kind":"wall"},{"id":"v:4,1","kind":"wall"},{"id":"v:4,2","kind":"wall"}]
                    """);
            package["effects"] = JsonNode.Parse("""
                [{"id":"spot","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"activated","timing":["effect.activate"],
                  "conditions":{"type":"hasTargets","target":{"kind":"range","range":5,"relation":"enemy",
                    "objectKind":"figure","lineOfSight":true,"minRange":4}},
                  "operations":[{"type":"damage","amount":1,"target":{"kind":"self"}}]},
                 {"id":"look-through","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"activated","timing":["effect.activate"],"limits":{"perActivation":1},
                  "operations":[{"type":"ignoreFiguresForActivation"}]},
                 {"id":"hidden","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-2"},
                  "mode":"passive","timing":["visibility.check"],
                  "conditions":{"type":"all","all":[
                    {"type":"compare","ref":"visibility.observer.owner","operator":"neq","value":{"ref":"visibility.subject.owner"}},
                    {"type":"compare","ref":"visibility.distance","operator":"gte","value":2}]},
                  "operations":[{"type":"blockFigureSight","transparent":true}]}]
                """);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var blocker = await Deploy(opponent, "p2-unit-2", "p2", distant ? 3 : 2, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 5, 1, token);
        var active = await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        Assert.Equal(!distant, active.Action.Available.Any(action => action.Type == "attack"
            && action.TargetIds?.Contains(blocker.Id) == true));
        Assert.Equal(distant, active.Action.Available.Any(action => action.Id?.Contains("spot") == true));
        if (activate)
        {
            var option = Assert.Single(active.Action.Available, action => action.Id?.Contains("look-through") == true);
            active = await player.Apply(new { type = "effect.activate", effectId = option.Id }, token);
        }

        var visible = distant || activate && !wall;
        Assert.Equal(visible, active.Action.Available.Any(action => action.Id?.Contains("spot") == true));
        Assert.Equal(visible, active.Action.Available.Any(action => action.Type == "attack"
            && action.TargetIds?.Contains(target.Id) == true));
        if (visible)
        {
            var result = await player.Apply(Attack(attacker.Id, target.Id), token);
            Assert.True(Assert.Single(result.Rolls).Measure!.Los);
            while (result.Action.Choice is { } choice)
                result = await player.Apply(Choose(result, choice.Options![0].Id), token);
        }
        await player.Apply(new { type = "activation.end" }, token);
        var reverse = await opponent.Apply(new { type = "activation.start", groupId = target.GroupId }, token);
        Assert.DoesNotContain(reverse.Action.Available, action => action.Type == "attack"
            && action.TargetIds?.Contains(attacker.Id) == true);
    }

    [Theory]
    [InlineData("p1-unit-1", false, true)]
    [InlineData("p1-unit-2", false, false)]
    [InlineData("p1-unit-1", true, false)]
    public async Task PassiveSightIgnoresFiguresForItsSourceOnly(string sourceId, bool wall, bool visible)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, accuracy: 4, rerolls: 0, customize: package =>
        {
            foreach (var id in new[] { "p2-unit-1", "p2-unit-2" })
                package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == id)!["size"] =
                    JsonNode.Parse("""{"w":1,"h":1}""");
            package["effects"] = JsonNode.Parse($$"""
                [{"id":"clear-figure-sight","schemaVersion":1,"source":{"kind":"unit","ref":"{{sourceId}}"},
                  "mode":"passive","timing":["attack.targetCheck"],
                  "operations":[{"type":"modifyAttackSight","ignoreFigures":true}]}]
                """);
            if (wall)
                package["maps"]![0]!["edges"] = JsonNode.Parse("""
                    [{"id":"v:4,0","kind":"wall"},{"id":"v:4,1","kind":"wall"},{"id":"v:4,2","kind":"wall"}]
                    """);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        await Deploy(player, "p1-unit-2", "p1", 2, 1, token);
        await Deploy(opponent, "p2-unit-2", "p2", 3, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 5, 1, token);
        var active = await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var attack = active.Action.Available.SingleOrDefault(item => item.Type == "attack");
        Assert.Equal(visible, attack?.TargetIds?.Contains(target.Id) == true);
        if (visible)
        {
            var resolved = await player.Apply(Attack(attacker.Id, target.Id), token);
            Assert.True(Assert.Single(resolved.Rolls).Measure!.Los);
        }
        else
        {
            var result = await player.Do(Attack(attacker.Id, target.Id), token);
            Assert.False(result.Ok);
        }
    }

    [Theory]
    [InlineData(true, 5, true)]
    [InlineData(false, 5, false)]
    [InlineData(true, 6, false)]
    public async Task ScopedCardCanIgnoreFiguresForAnAlliedAttackerAgainstMatchingTargets(
        bool playCard, int targetX, bool visible)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, accuracy: 5, rerolls: 0, customize: package =>
        {
            foreach (var id in new[] { "p2-unit-1", "p2-unit-2" })
                package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == id)!["size"] =
                    JsonNode.Parse("""{"w":1,"h":1}""");
            package["effects"] = JsonNode.Parse("""
                [{"id":"shared-figure-sight","schemaVersion":1,
                  "source":{"kind":"card","ref":"p1-card-01",
                            "attackScope":{"kind":"context","selector":"attack.attacker","relation":"ally","includeSelf":true}},
                  "mode":"passive","timing":["attack.targetCheck"],
                  "conditions":{"type":"compare","ref":"attack.distance","operator":"lte","value":4},
                  "operations":[{"type":"modifyAttackSight","ignoreFigures":true}]}]
                """);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        await Deploy(opponent, "p2-unit-2", "p2", 3, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", targetX, 1, token);
        if (playCard)
            await player.Apply(new { type = "card.add", zoneId = "p1-play", defId = "p1-card-01" }, token);
        var active = await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var attack = active.Action.Available.SingleOrDefault(item => item.Type == "attack");
        Assert.Equal(visible, attack?.TargetIds?.Contains(target.Id) == true);
        if (visible)
        {
            var resolved = await player.Apply(Attack(attacker.Id, target.Id), token);
            Assert.True(Assert.Single(resolved.Rolls).Measure!.Los);
        }
        else
        {
            var result = await player.Do(Attack(attacker.Id, target.Id), token);
            Assert.False(result.Ok);
        }
    }

    [Fact]
    public async Task TargetCanRequireVisibilityOfTheAttacker()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            package["effects"] = JsonNode.Parse("""
                [{"id":"visible-target-rule","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"passive","timing":["attack.targetCheck"],
                  "conditions":{"type":"compare","ref":"attack.targetCanSeeAttacker","operator":"eq","value":true},
                  "operations":[{"type":"blockAttackTarget"}]}]
                """);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 5, 1, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var result = await player.Do(Attack(attacker.Id, target.Id), token);

        Assert.False(result.Ok);
    }

    [Theory]
    [InlineData(4, false, false, true, true)]
    [InlineData(3, false, false, true, false)]
    [InlineData(4, true, false, true, false)]
    [InlineData(4, true, true, true, true)]
    [InlineData(4, false, false, false, false)]
    [InlineData(3, false, false, false, false)]
    [InlineData(4, true, false, false, false)]
    public async Task FigureVisibilityRulesApplyInBothAttackDirections(
        int distance, bool wounded, bool blocker, bool attackWithScout, bool offersPierce)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, accuracy: 8, rerolls: 0, mode: "campaign", customize: package =>
        {
            var units = package["units"]!.AsArray();
            var scout = units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            scout["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            scout["attack"] = JsonNode.Parse("""{"type":"ranged","dice":["strike"]}""");
            scout["strain"] = 4;
            scout["wounded"] = JsonNode.Parse("""{"health":6,"strain":4,"speed":4,"defense":["guard"]}""");
            units.Single(unit => (string?)unit!["id"] == "p2-unit-2")!["size"] =
                JsonNode.Parse("""{"w":1,"h":1}""");
            package["effects"] = JsonNode.Parse("""
                [{"id":"scout-sight","schemaVersion":1,
                  "source":{"kind":"unit","ref":"p2-unit-1","face":"healthy"},
                  "mode":"passive","timing":["visibility.check"],"conditions":{"type":"all","all":[
                    {"type":"compare","ref":"visibility.observer.owner","operator":"neq","value":{"ref":"visibility.subject.owner"}},
                    {"type":"compare","ref":"visibility.distance","operator":"gte","value":4}]},
                  "operations":[{"type":"blockFigureSight"}]},
                 {"id":"scout-aim","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"passive","timing":["attack.targetCheck"],
                  "operations":[{"type":"modifyAttackSight","ignoreFigures":true}]},
                 {"id":"scout-pierce","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["attack.declare"],
                  "conditions":{"type":"all","all":[
                    {"type":"compare","ref":"source.figure","operator":"eq","value":{"ref":"attack.attacker"}},
                    {"type":"compare","ref":"attack.targetCanSeeAttacker","operator":"eq","value":false}]},
                  "cost":{"amount":0,"strain":1,"optional":true},
                  "operations":[{"type":"pierce","amount":2,"roll":"attack"}]}]
                """);
        });
        await using var first = new TableSession(app);
        await using var second = new TableSession(app);
        await first.Join(room, "红方", "p1", token);
        await second.Join(room, "蓝方", "p2", token);
        var scout = await Deploy(second, "p2-unit-1", "p2", 1, 1, token);
        var guard = await Deploy(first, "p1-unit-1", "p1", 1 + distance, 1, token);
        if (wounded)
            await second.Apply(new { type = "figure.adjust", figureId = scout.Id, flags = new { wounded = true } }, token);
        if (blocker)
            await Deploy(second, "p2-unit-2", "p2", 3, 1, token);

        if (!attackWithScout)
        {
            await second.Apply(new { type = "activation.start", groupId = scout.GroupId }, token);
            await second.Apply(new { type = "activation.end" }, token);
        }
        var player = attackWithScout ? second : first;
        var (attacker, target) = attackWithScout ? (scout, guard) : (guard, scout);
        var active = await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var canAttack = attackWithScout || wounded || distance < 4;
        Assert.Equal(canAttack, active.Action.Available.SingleOrDefault(item => item.Type == "attack")
            ?.TargetIds?.Contains(target.Id) == true);
        if (!canAttack)
        {
            Assert.False((await player.Do(Attack(attacker.Id, target.Id), token)).Ok);
            return;
        }

        var view = await player.Apply(Attack(attacker.Id, target.Id), token);
        Assert.Equal(offersPierce, view.Action.Choice?.Kind == "effect");
        if (offersPierce)
            view = await player.Apply(Choose(view, "pay"), token);
        while (view.Action.Choice?.Kind == "surge")
            view = await player.Apply(Choose(view, "finish"), token);

        Assert.Equal(offersPierce ? 2 : 0, Assert.Single(view.Rolls).Modifiers.Pierce);
        Assert.Equal(offersPierce ? 1 : 0, view.Figures.Single(figure => figure.Id == scout.Id).Strain);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task SurgeDamageReachesAttackResult(bool automatic, bool fromEffect, bool accuracyAndPierce)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, accuracy: accuracyAndPierce ? 1 : 3, customize: package =>
        {
            var attacker = package["units"]!.AsArray().Single(unit => unit!["id"]!.GetValue<string>() == "p1-unit-1")!;
            attacker["surges"] = JsonNode.Parse(fromEffect ? "[]" : """[{"cost":1,"damage":1}]""");
            var defender = package["units"]!.AsArray().Single(unit => unit!["id"]!.GetValue<string>() == "p2-unit-1")!;
            defender["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            defender["health"] = 6;
            if (!fromEffect)
                return;

            package["effects"] = JsonNode.Parse("""
                    [{"id":"training-strike","nameZh":"+1【伤害】","schemaVersion":1,
                      "source":{"kind":"unit","ref":"p1-unit-1"},"mode":"activated",
                      "timing":["attack.surgeResolve"],"cost":{"type":"surge","amount":1},
                      "operations":[{"type":"modifyRoll","roll":"attack","field":"damage","delta":1}]}]
                    """);
            if (accuracyAndPierce)
            {
                var operations = package["effects"]![0]!["operations"]!.AsArray();
                operations.Add(JsonNode.Parse("""{"type":"modifyRoll","roll":"attack","field":"accuracy","delta":1}"""));
                operations.Add(JsonNode.Parse("""{"type":"pierce","roll":"attack","amount":1}"""));
            }
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", accuracyAndPierce ? 3 : 2, 1, token);
        var netDamage = accuracyAndPierce ? 3 : 2;

        TableView resolved;
        if (automatic)
        {
            await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
            var offered = await player.Apply(Attack(attacker.Id, target.Id), token);
            Assert.Equal(accuracyAndPierce ? 0 : 1, Assert.Single(offered.Rolls).Tally!.NetDamage);
            var option = Assert.Single(offered.Action.Choice!.Options!, item => item.Label == "花 1 点：+1【伤害】");
            resolved = await player.Apply(Choose(offered, option.Id), token);
            Assert.Contains(resolved.Rolls.Single().AttackDetails!, line => line.Contains($"结算 {netDamage} 点伤害"));
            Assert.Contains($"命中，造成 {netDamage} 点伤害", option.Preview);
        }
        else
        {
            var rolled = await player.Apply(new { type = "attack.roll", attackerFigureId = attacker.Id,
                targetFigureId = target.Id, attackDice = new[] { "strike" }, defenseDice = new[] { "guard" } }, token);
            var roll = Assert.Single(rolled.Rolls);
            Assert.Equal(1, roll.Tally!.NetDamage);
            // 手动入口由玩家读取牌面并提交电带来的修正。
            var adjusted = await player.Apply(new { type = "roll.modify", rollId = roll.Id, damage = 1, surgeSpent = 1 }, token);
            Assert.Equal(2, Assert.Single(adjusted.Rolls).Tally!.NetDamage);
            resolved = await player.Apply(new { type = "attack.apply", rollId = roll.Id }, token);
        }

        var final = Assert.Single(resolved.Rolls);
        Assert.True(final.Applied);
        Assert.Equal(4, final.Tally!.Damage);
        Assert.Equal(netDamage, final.Tally.NetDamage);
        if (accuracyAndPierce)
        {
            Assert.Equal(2, final.Tally.Accuracy);
            Assert.Equal(1, final.Modifiers.Pierce);
        }
        Assert.Equal(netDamage, resolved.Figures.Single(figure => figure.Id == target.Id).Damage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TargetingOptionOnlyGrantsTheSelectedSurgeAndRequiresPayment(bool spend)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, melee: true, customize: package =>
        {
            var units = package["units"]!.AsArray();
            units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!["surges"] = new JsonArray();
            units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!["health"] = 10;
            package["effects"] = JsonNode.Parse("""
                [{"id":"attack-options","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"activated","timing":["attack.targeting"],
                  "operations":[{"type":"modifyAttack","options":[
                    {"id":"strike","label":"强化","ability":{"cost":1,"damage":3,"textZh":"强化打击"}},
                    {"id":"pierce","label":"穿透","ability":{"cost":1,"pierce":1,"textZh":"穿透打击"}}]}]}]
                """);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 2, 1, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var view = await player.Apply(Attack(attacker.Id, target.Id), token);
        view = await player.Apply(Choose(view, "activate"), token);
        view = await player.Apply(Choose(view, "strike"), token);
        Assert.Equal("surge", view.Action.Choice!.Kind);
        var option = Assert.Single(view.Action.Choice.Options!, item => item.Id != "finish");
        Assert.Contains("强化打击", option.Label);
        view = await player.Apply(Choose(view, spend ? option.Id : "finish"), token);
        var roll = Assert.Single(view.Rolls);
        Assert.Equal(spend ? 1 : 0, roll.Modifiers.SurgeSpent);
        Assert.Equal(spend ? 4 : 1, view.Figures.Single(figure => figure.Id == target.Id).Damage);
    }

    [Fact]
    public async Task ConditionalCombinedSurgeAppliesAllEffectsAsOnePurchase()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, accuracy: 2, rerolls: 0, customize: package =>
        {
            var units = package["units"]!.AsArray();
            units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!["surges"] = new JsonArray();
            units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!["health"] = 10;
            package["effects"] = JsonNode.Parse("""
                [{"id":"combined-surge","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["attack.beforeDeclare"],
                  "operations":[{"type":"addSurge","ability":{"cost":1,"damage":1,"accuracy":2,
                    "textZh":"组合修正"}}]}]
                """);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 4, 1, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var offered = await player.Apply(Attack(attacker.Id, target.Id), token);
        Assert.Equal("surge", offered.Action.Choice!.Kind);
        var option = Assert.Single(offered.Action.Choice.Options!, item => item.Label.Contains("组合修正"));
        Assert.Contains("命中，造成 2 点伤害", option.Preview);

        var resolved = await player.Apply(Choose(offered, option.Id), token);
        var roll = Assert.Single(resolved.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(2, roll.Tally!.NetDamage);
        Assert.Equal(4, roll.Tally.Accuracy);
        Assert.Equal(2, resolved.Figures.Single(figure => figure.Id == target.Id).Damage);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, true, "attack.dicePool")]
    [InlineData(false, true, "attack.beforeSurges")]
    [InlineData(true, true, "attack.beforeSurges")]
    [InlineData(false, true, "attack.beforeDeclare", true)]
    public async Task ConfiguredOrGrantedSurgeUsesAllowRepeatedPurchases(bool fromEffect, bool grantBonus,
        string timing = "attack.beforeDeclare", bool overlappingLimits = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 1, customize: package =>
        {
            var defender = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            defender["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            defender["health"] = 10;
            var attacker = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
            attacker["surges"] = JsonNode.Parse(fromEffect ? "[]" : """[{"cost":1,"damage":1}]""");
            if (!grantBonus)
                attacker["surges"]![0]!["maxUses"] = 2;
            package["effects"] = JsonNode.Parse("""
                [{"id":"repeatable-surge","schemaVersion":1,
                  "source":{"kind":"unit","ref":"p1-unit-1"},"mode":"triggered",
                  "timing":["attack.beforeDeclare"],
                  "operations":[{"type":"modifySurgeUses","amount":1}]}]
                """);
            package["effects"]![0]!["timing"]![0] = timing;
            if (overlappingLimits)
            {
                var first = package["effects"]![0]!;
                first["operations"]![0] = JsonNode.Parse("""{"type":"modifySurgeUses","maxUses":2}""");
                var second = first.DeepClone();
                second["id"] = "late-limit";
                second["timing"]![0] = "attack.beforeSurges";
                package["effects"]!.AsArray().Add(second);
                SetFaces(package["dice"]!.AsArray().Single(d => (string?)d!["id"] == "strike")!,
                    damage: 3, surge: 4, accuracy: 3);
            }
            if (!grantBonus)
                package["effects"] = new JsonArray();
            if (fromEffect)
                package["effects"]!.AsArray().Add(JsonNode.Parse("""
                    {"id":"training-strike","schemaVersion":1,
                     "source":{"kind":"unit","ref":"p1-unit-1"},"mode":"activated",
                     "timing":["attack.surgeResolve"],"cost":{"type":"surge","amount":1},
                     "operations":[{"type":"modifyRoll","roll":"attack","field":"damage","delta":1}]}
                    """));
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 2, 1, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var offered = await player.Apply(Attack(attacker.Id, target.Id), token);
        Assert.Equal("attack.reroll", offered.Action.Choice?.Kind);
        if (fromEffect || timing == "attack.beforeSurges" || overlappingLimits)
            Assert.All(offered.Action.Choice!.Options!, o => Assert.Null(o.MaxDamage));
        else
            Assert.Equal(3, offered.Action.Choice!.Options![0].MaxDamage);
        offered = await player.Apply(Choose(offered, "finish"), token);
        Assert.Single(offered.Action.Choice!.Options!, option => option.Id == "0");
        var repeated = await player.Apply(Choose(offered, "0"), token);
        Assert.Single(repeated.Action.Choice!.Options!, option => option.Id == "0");
        var resolved = await player.Apply(Choose(repeated, "0"), token);

        var roll = Assert.Single(resolved.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(5, roll.Tally!.Damage);
        Assert.Equal(3, roll.Tally.NetDamage);
    }

    [Theory]
    [InlineData("ready")]
    [InlineData("exhausted")]
    [InlineData("task-used")]
    [InlineData("face-down")]
    [InlineData("exhausted", "attack.surgeAfter")]
    [InlineData("task-used", "attack.surgeAfter")]
    [InlineData("face-down", "attack.surgeAfter")]
    public async Task CardSurgeCanReadyOnlyTheEligibleExhaustedCard(string readiness, string timing = "attack.surgeResolve")
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            var units = package["units"]!.AsArray();
            units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!["surges"] = new JsonArray();
            var defender = units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            defender["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            defender["health"] = 10;
            var reset = JsonNode.Parse("""
                {"id":"ready-after-surge","schemaVersion":1,
                 "source":{"kind":"card","ref":"p1-card-01","allowExhausted":true},
                 "mode":"activated","timing":["attack.surgeResolve"],"cost":{"type":"surge","amount":1},
                 "conditions":{"type":"cardState","state":"exhausted"},
                 "operations":[{"type":"readyCard","card":"source.card"}]}
                """)!;
            reset["timing"] = new JsonArray(timing);
            if (readiness == "task-used")
                reset.AsObject().Remove("conditions");
            var ordinary = reset.DeepClone();
            ordinary["id"] = "ordinary-card-surge";
            ordinary["source"]!.AsObject().Remove("allowExhausted");
            package["effects"] = new JsonArray(reset, ordinary);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 2, 1, token);
        var added = await player.Apply(new { type = "card.add", zoneId = "p1-play", defId = "p1-card-01" }, token);
        var cardId = Assert.Single(added.Zones.Single(zone => zone.Id == "p1-play").Cards).Id;
        if (readiness != "ready")
            await player.Apply(new { type = "card.exhaust", cardId, forTask = readiness == "task-used" }, token);
        if (readiness == "face-down")
            await player.Apply(new { type = "card.move", cardId, toZoneId = "p1-play", faceUp = false }, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var view = await player.Apply(Attack(attacker.Id, target.Id), token);
        if (readiness == "exhausted")
        {
            var choice = Assert.IsType<ChoiceView>(view.Action.Choice);
            Assert.Equal("surge", choice.Kind);
            var option = Assert.Single(choice.Options!, option => option.Id != "finish");
            view = await player.Apply(Choose(view, option.Id), token);
            Assert.False(view.Zones.Single(zone => zone.Id == "p1-play").Cards.Single(card => card.Id == cardId).Exhausted);
        }
        Assert.Null(view.Action.Choice);
        Assert.True(Assert.Single(view.Rolls).Applied);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task PurchasedSurgesUseRolledIconsForRecoveryAndCleave(int block)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 1, customize: package =>
        {
            var units = package["units"]!.AsArray();
            units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!["surges"] = new JsonArray();
            var guard = units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            guard["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            guard["health"] = 10;
            var dice = package["dice"]!.AsArray();
            SetFaces(dice.Single(die => (string?)die!["id"] == "guard")!, block: block);
            package["effects"] = JsonNode.Parse("""
                [{"id":"bonus-surge","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["attack.beforeSurges"],
                  "operations":[{"type":"modifyRoll","roll":"current","field":"surge","delta":1}]},
                 {"id":"recover-from-dice","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "nameZh":"临场修复","logZh":"结算「临场修复」。",
                  "mode":"activated","timing":["attack.surgeSpend"],"cost":{"type":"surge","amount":1},
                  "operations":[{"type":"recover","resource":"damage","target":{"kind":"self"},
                                 "amount":{"ref":"attack.rolled.attack.surge"}}]},
                 {"id":"cleave-from-dice","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"activated","timing":["attack.surgeResolve"],"cost":{"type":"surge","amount":1},
                  "operations":[{"type":"addCleave","amount":{"ref":"attack.rolled.attack.surge"}}]}]
                """);
        });
        await using var player = new TableSession(app);
        await using var enemy = new TableSession(app);
        await player.Join(room, "巡逻队", "p1", token);
        await enemy.Join(room, "运输队", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(enemy, "p2-unit-1", "p2", 2, 1, token);
        var adjacent = await Deploy(enemy, "p2-unit-1", "p2", 1, 2, token);
        await player.Apply(new { type = "figure.adjust", figureId = attacker.Id, damage = 3 }, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var view = await player.Apply(Attack(attacker.Id, target.Id), token);
        Assert.Equal("attack.reroll", view.Action.Choice?.Kind);
        Assert.NotNull(view.Action.Choice!.Options![0].MaxDamage);
        Assert.Null(view.Action.Choice!.Options![^1].MaxDamage);
        view = await player.Apply(Choose(view, "0"), token);
        Assert.Equal(1, Assert.Single(view.Rolls).Dice[0].RerollCount);
        Assert.Equal("surge", view.Action.Choice?.Kind);
        view = await player.Apply(Choose(view, "0"), token);
        var steps = Assert.Single(view.Rolls).Steps!;
        Assert.Equal(1, Assert.Single(steps.SurgesSpent).Cost);
        Assert.Equal(new StepSurge(Dice: 2, Modifiers: 1, Evaded: 0, Spent: 1, Left: 2), steps.Surge);
        view = await player.Apply(Choose(view, "1"), token);
        if (view.Action.Choice?.Kind == "surge")
            view = await player.Apply(Choose(view, "finish"), token);
        if (block == 2)
        {
            Assert.Equal("attack.cleave", view.Action.Choice?.Kind);
            view = await player.Apply(Choose(view, "0"), token);
        }
        Assert.Null(view.Action.Choice);
        Assert.Single(view.Log, line => line.Text.Contains("临场修复") && line.Text.Contains("恢复上限"));
        Assert.DoesNotContain(view.Log, line => line.Text.Contains("生效，结算「临场修复」"));
        Assert.Equal(1, view.Figures.Single(figure => figure.Id == attacker.Id).Damage);
        Assert.Equal(3 - block, view.Figures.Single(figure => figure.Id == target.Id).Damage);
        Assert.Equal(block == 2 ? 2 : 0, view.Figures.Single(figure => figure.Id == adjacent.Id).Damage);
    }

    [Theory]
    [InlineData("p2-unit-1", false)]
    [InlineData("p2-unit-2", true)]
    [InlineData("p2-unit-2", true, "owner")]
    [InlineData("p2-unit-2", true, "all", true)]
    [InlineData("p2-unit-2", true, "owner", true)]
    public async Task SurgeCanExcludeOneTargetUnit(string excluded, bool offered, string visibility = "all",
        bool oppositeVisibilityCopy = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, accuracy: 3, rerolls: 0, customize: package =>
        {
            var units = package["units"]!.AsArray();
            units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!["surges"] = new JsonArray();
            var guard = units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            guard["health"] = 10;
            guard["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            SetFaces(package["dice"]!.AsArray().Single(die => (string?)die!["id"] == "strike")!,
                damage: 3, surge: 1, accuracy: 3);
            package["effects"] = JsonNode.Parse("""
                [{"id":"tag-target","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["attack.surgeResolve"],"cost":{"type":"surge","amount":1},
                  "conditions":{"type":"not","not":{"type":"compare","ref":"attack.target.unitDefId","operator":"eq","value":"p2-unit-1"}},
                  "operations":[{"type":"changeMarker","markerId":"tagged","label":"已标记","delta":1,
                                 "target":{"kind":"context","selector":"attack.target","objectKind":"figure"}}]}]
                """);
            package["effects"]![0]!["conditions"]!["not"]!["value"] = excluded;
            package["effects"]![0]!["nameZh"] = "打标记";
            package["effects"]![0]!["visibility"] = visibility;
            if (oppositeVisibilityCopy)
            {
                var copy = package["effects"]![0]!.DeepClone();
                copy["id"] = "tag-target-copy";
                copy["visibility"] = visibility == "all" ? "owner" : "all";
                package["effects"]!.AsArray().Add(copy);
            }
        });
        await using var player = new TableSession(app);
        await using var enemy = new TableSession(app);
        await player.Join(room, "巡逻队", "p1", token);
        await enemy.Join(room, "运输队", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(enemy, "p2-unit-1", "p2", 3, 1, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var view = await player.Apply(Attack(attacker.Id, target.Id), token);
        Assert.Equal(offered, view.Action.Choice?.Kind == "surge");
        if (offered)
        {
            if (oppositeVisibilityCopy)
                Assert.Equal(2, view.Action.Choice!.Options!.Count(o => o.Label.Contains("打标记（第 ")));
            view = await player.Apply(Choose(view, "0"), token);
            Assert.Equal(visibility == "all" ? "打标记" : "电能力",
                Assert.Single(Assert.Single(view.Rolls).Steps!.SurgesSpent).Label);
            // 公开的同名项只有一个，不能从编号推知有暗牌。
            Assert.Contains($"花 1 点电，使用「{(visibility == "all" ? "打标记" : "电能力")}」。",
                Assert.Single(view.Rolls).AttackDetails!);
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(offered, view.Figures.Single(figure => figure.Id == target.Id).Markers?.Any(marker => marker.Id == "tagged") == true);
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(0, false)]
    public async Task PurchasedSurgeUsesRolledIconsAfterAttackEvenOnMiss(int accuracy, bool hit)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, accuracy: accuracy, rerolls: 1, customize: package =>
        {
            var units = package["units"]!.AsArray();
            var patrol = units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
            patrol["surges"] = new JsonArray();
            patrol["health"] = 8;
            units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            var strike = package["dice"]!.AsArray().Single(die => (string?)die!["id"] == "strike")!;
            strike["faces"]![0]!["surge"] = 3;
            package["effects"] = JsonNode.Parse("""
                [{"id":"practice-die-face","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["attack.roll"],
                  "operations":[{"type":"chooseDieFace","pool":"attack","choose":"required"}]},
                 {"id":"bonus-surge","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["attack.beforeSurges"],
                  "operations":[{"type":"modifyRoll","roll":"current","field":"surge","delta":1}]},
                 {"id":"patrol-backlash","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["attack.after"],
                  "operations":[{"type":"damage","target":{"kind":"self"},"amount":2}]},
                 {"id":"recover-from-dice","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"activated","timing":["attack.surgeAfter"],"cost":{"type":"surge","amount":1},
                  "conditions":{"type":"compare","ref":"attack.rolled.attack.surge","operator":"gte","value":2},
                  "operations":[{"type":"recover","resource":"damage","target":{"kind":"self"},
                                 "amount":{"ref":"attack.rolled.attack.surge"}}]}]
                """);
        });
        await using var player = new TableSession(app);
        await player.Join(room, "巡逻队", "p1", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(player, "p2-unit-1", "p2", 2, 1, token);
        await player.Apply(new { type = "figure.adjust", figureId = attacker.Id, damage = 2 }, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var view = await player.Apply(Attack(attacker.Id, target.Id), token);
        var initialFace = Assert.Single(Assert.Single(view.Rolls).Dice, die => die.Pool == "attack").Face;
        var newFace = initialFace == 0 ? "1" : "0";
        var rolledSurges = initialFace == 0 ? 2 : 3;
        Assert.Equal("effect", view.Action.Choice?.Kind);
        Assert.Equal(6, view.Action.Choice!.Options!.Length);
        view = await player.Apply(Choose(view, newFace), token);
        var roll = Assert.Single(view.Rolls);
        Assert.True(Assert.Single(roll.Dice, die => die.Pool == "attack").Rerolled);
        Assert.Equal(rolledSurges + 1, roll.Tally!.Surge);
        Assert.Equal("surge", view.Action.Choice?.Kind);
        view = await player.Apply(Choose(view, "0"), token);
        if (view.Action.Choice?.Kind == "surge")
            view = await player.Apply(Choose(view, "finish"), token);

        roll = Assert.Single(view.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(hit, roll.Tally!.Hit);
        Assert.Equal(1, roll.Modifiers.SurgeSpent);
        Assert.Equal(4 - rolledSurges, view.Figures.Single(figure => figure.Id == attacker.Id).Damage);
        Assert.Equal(hit ? 1 : 0, view.Figures.Single(figure => figure.Id == target.Id).Damage);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(1, false)]
    public async Task PurchasedSurgesGrantMovementAfterAttack(int purchases, bool duringActivation)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            var units = package["units"]!.AsArray();
            units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!["surges"] = new JsonArray();
            units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            package["effects"] = JsonNode.Parse("""
                [{"id":"repeatable-surge","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["attack.beforeDeclare"],
                  "operations":[{"type":"modifySurgeUses","amount":1}]},
                 {"id":"advance-after-attack","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"activated","timing":["attack.surgeAfter"],"cost":{"type":"surge","amount":1},
                  "operations":[{"type":"if","condition":{"type":"compare","ref":"attack.damageSuffered","operator":"eq","value":1},
                    "then":[{"type":"extraMovement","target":{"kind":"self"},"points":2,"immediateOutsideActivation":true}]}]},
                 {"id":"independent-attack","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"activated","timing":["effect.activate"],
                  "operations":[{"type":"insertAction","target":{"kind":"self"},"actionKind":"attack"}]}]
                """);
        });
        await using var player = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var defender = await Deploy(player, "p2-unit-1", "p2", 2, 1, token);

        TableView view;
        if (duringActivation)
        {
            await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
            view = await player.Apply(Attack(attacker.Id, defender.Id), token);
        }
        else
        {
            var available = await player.Invoke<TableView>("JoinRoom", [room, player.PlayerId, "红方"], token);
            var action = Assert.Single(available.Action.Available, option => option.Type == "effect.activate");
            var inserted = await player.Apply(new { type = "effect.activate", effectId = action.Id }, token);
            Assert.Equal("action.inserted", inserted.Action.Choice?.Kind);
            view = await player.Apply(Choose(inserted, "attack"), token);
            if (view.Action.Choice?.Kind == "attack.target")
                view = await player.Apply(Choose(view, defender.Id), token);
        }

        for (var index = 0; index < purchases; index++)
        {
            Assert.Equal("surge", view.Action.Choice?.Kind);
            Assert.False(Assert.Single(view.Rolls).Applied);
            Assert.Equal(0, view.Action.MovementPoints);
            view = await player.Apply(Choose(view, "0"), token);
        }
        if (view.Action.Choice?.Kind == "surge")
            view = await player.Apply(Choose(view, "finish"), token);

        var roll = Assert.Single(view.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(purchases, roll.Modifiers.SurgeSpent);
        Assert.Equal(1, view.Figures.Single(figure => figure.Id == defender.Id).Damage);
        if (!duringActivation)
        {
            Assert.Contains(view.Action.Choice!.Options!, option => option.Id == "cell:1:2");
            view = await player.Apply(Choose(view, "cell:1:2"), token);
            Assert.Equal(2, view.Figures.Single(figure => figure.Id == attacker.Id).Y);
        }

        Assert.Null(view.Action.Choice);
        Assert.Equal(duringActivation ? purchases * 2 : 0, view.Action.MovementPoints);
    }

    [Fact]
    public async Task RepeatableAfterAttackSurgeLeavesOtherPurchaseLimitsIntact()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            var units = package["units"]!.AsArray();
            units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!["surges"] =
                JsonNode.Parse("""[{"cost":1,"accuracy":1}]""");
            units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            var die = package["dice"]!.AsArray().Single(item => (string?)item!["id"] == "strike")!;
            SetFaces(die, damage: 3, surge: 4, accuracy: 3);
            package["effects"] = JsonNode.Parse("""
                [{"id":"advance","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"activated","timing":["attack.surgeAfter"],"cost":{"type":"surge","amount":1,"repeatable":true},
                  "operations":[{"type":"extraMovement","target":{"kind":"self"},"points":1}]}]
                """);
        });
        await using var player = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var defender = await Deploy(player, "p2-unit-1", "p2", 2, 1, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var view = await player.Apply(Attack(attacker.Id, defender.Id), token);
        view = await player.Apply(Choose(view, "0"), token);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal("surge", view.Action.Choice?.Kind);
            Assert.DoesNotContain(view.Action.Choice!.Options!, option => option.Id == "0");
            Assert.Equal(0, view.Action.MovementPoints);
            view = await player.Apply(Choose(view, "1"), token);
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(4, Assert.Single(view.Rolls).Modifiers.SurgeSpent);
        Assert.Equal(3, view.Action.MovementPoints);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyPurchasedSurgeRecordsItsSourcesAttackFlag(bool purchase)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            var units = package["units"]!.AsArray();
            units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!["surges"] = new JsonArray();
            units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            package["effects"] = JsonNode.Parse("""
                [{"id":"purchase-boost","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"activated","timing":["attack.surgeResolve"],"cost":{"type":"surge","amount":1},
                  "operations":[{"type":"recordAttackFlag","key":"boost"}]},
                 {"id":"pay-boost","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["attack.after"],
                  "conditions":{"type":"compare","ref":"attack.flag.boost","operator":"eq","value":true},
                  "operations":[{"type":"damage","target":{"kind":"self"},"amount":1}]}]
                """);
        });
        await using var player = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(player, "p2-unit-1", "p2", 2, 1, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var offered = await player.Apply(Attack(attacker.Id, target.Id), token);
        Assert.Equal("surge", offered.Action.Choice!.Kind);
        if (purchase)
            offered = await player.Apply(Choose(offered, "0"), token);
        var resolved = offered.Action.Choice is null
            ? offered : await player.Apply(Choose(offered, "finish"), token);

        Assert.Null(resolved.Action.Choice);
        Assert.True(Assert.Single(resolved.Rolls).Applied);
        Assert.Equal(purchase ? 1 : 0, resolved.Figures.Single(figure => figure.Id == attacker.Id).Damage);
    }

    [Theory]
    [InlineData(3, 1)]
    [InlineData(0, 0)]
    public async Task AttackResultLockReplacesIconsAndSkipsLaterResultChanges(int accuracy, int expectedDamage)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, accuracy: accuracy, rerolls: 0, customize: package =>
        {
            var defender = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            defender["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            defender["health"] = 10;
            var guard = package["dice"]!.AsArray().Single(die => (string?)die!["id"] == "guard")!;
            SetFaces(guard, block: 2, evade: 1, dodge: 1);
            package["effects"] = JsonNode.Parse("""
                [{"id":"set-result","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["attack.beforeSurges"],"operations":[
                    {"type":"lockAttackResults","results":{"damage":1,"surge":0,"block":0,"evade":0,"dodge":0}},
                    {"type":"applyCondition","conditionId":"stun","target":{"kind":"target"},"requiresAttackDamage":true}]},
                 {"id":"late-defense","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"activated","timing":["attack.beforeSurges"],"operations":[
                    {"type":"modifyRoll","roll":"current","field":"block","delta":2}]},
                 {"id":"grant-marker","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["activation.start"],"operations":[
                    {"type":"changeMarker","markerId":"charge","label":"充能标记","delta":1,
                      "target":{"kind":"enemy","objectKind":"figure"}}]},
                 {"id":"late-marker","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["attack.beforeSurges"],"operations":[
                    {"type":"spendMarkerForRoll","markerId":"charge","figure":"attack.target","fields":["block"]}]},
                 {"id":"late-reroll","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["defense.resolve"],"operations":[
                    {"type":"rerollDie","pool":"defense","count":1,"choose":"required"}]},
                 {"id":"late-conversion","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["attack.resolve"],"operations":[
                    {"type":"convertRoll","pool":"attack","from":"damage","to":"accuracy","count":1}]}]
                """);
        });
        await using var attacker = new TableSession(app);
        await using var defender = new TableSession(app);
        await attacker.Join(room, "红方", "p1", token);
        await defender.Join(room, "蓝方", "p2", token);
        var source = await Deploy(attacker, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(defender, "p2-unit-1", "p2", 2, 1, token);
        await attacker.Apply(new { type = "activation.start", groupId = source.GroupId }, token);

        var resolved = await attacker.Apply(Attack(source.Id, target.Id), token);

        var roll = Assert.Single(resolved.Rolls);
        Assert.True(roll.Applied);
        Assert.Null(resolved.Action.Choice);
        Assert.All(roll.Dice, die => Assert.False(die.Rerolled));
        Assert.Equal((1, 0, accuracy, 0, 0, 0), (roll.Tally!.Damage, roll.Tally.Surge, roll.Tally.Accuracy,
            roll.Tally.Block, roll.Tally.Evade, roll.Tally.Dodge));
        var hit = resolved.Figures.Single(figure => figure.Id == target.Id);
        Assert.Equal(expectedDamage, hit.Damage);
        Assert.Equal(expectedDamage > 0, hit.Conditions.Contains("stun"));
        // 结果锁定后标记换不来加值，不再询问，也不扣标记。
        Assert.Equal(1, InstanceMarkers.Count(hit.Markers, "charge"));
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(1, 1)]
    [InlineData(2, 0)]
    public async Task EvadeBoughtWithMarkersCancelsSurgesBeforeTheyAreSpent(int evades, int surgesLeft)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            var guarded = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            guarded["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            guarded["health"] = 10;
            var attackerUnit = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
            attackerUnit["surges"] = JsonNode.Parse("""[{"cost":1,"damage":1,"maxUses":2}]""");
            package["effects"] = JsonNode.Parse("""
                [{"id":"grant-marker","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["activation.start"],"operations":[
                    {"type":"changeMarker","markerId":"charge","label":"充能标记","delta":2,
                      "target":{"kind":"enemy","objectKind":"figure"}}]},
                 {"id":"shield","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["attack.beforeSurges"],"operations":[
                    {"type":"spendMarkerForRoll","markerId":"charge","figure":"attack.target","fields":["evade"]}]},
                 {"id":"match-evade","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["attack.beforeSurges"],"operations":[
                    {"type":"modifyRoll","roll":"current","field":"block","delta":{"ref":"attack.result.defense.evade"}}]}]
                """);
        });
        await using var attacker = new TableSession(app);
        await using var defender = new TableSession(app);
        await attacker.Join(room, "指挥官方", "p1", token);
        await defender.Join(room, "英雄方", "p2", token);
        var source = await Deploy(attacker, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(defender, "p2-unit-1", "p2", 2, 1, token);
        await attacker.Apply(new { type = "activation.start", groupId = source.GroupId }, token);

        // 攻击方还没花电，先问防守方要不要花标记。
        var waiting = await attacker.Apply(Attack(source.Id, target.Id), token);
        Assert.Equal("p2", waiting.Action.WaitingFor);
        var defending = await defender.View(view => view.Seq == waiting.Seq && view.Action.Choice?.Options is not null, token);
        for (var paid = 0; paid < evades; paid++)
            defending = await defender.Apply(Choose(defending, "evade"), token);
        if (evades < 2)
            defending = await defender.Apply(Choose(defending, "finish"), token);

        // 一批内连续花标记共用序号。等防守方结束选择再看电。
        var current = await attacker.View(view => view.Seq == defending.Seq && view.Action.WaitingFor != "p2", token);
        if (surgesLeft > 0)
        {
            Assert.Equal("surge", current.Action.Choice!.Kind);
            Assert.Contains($"剩 {surgesLeft} 电", current.Action.Choice.Prompt);
            for (var i = 0; i < surgesLeft; i++)
                current = await attacker.Apply(Choose(current, "0"), token);
        }
        Assert.Null(current.Action.Choice);
        var roll = Assert.Single(current.Rolls);
        Assert.True(roll.Applied);
        // 后面按抗电数加格挡的效果，读到的是花完标记以后的数。
        Assert.Equal((evades, evades), (roll.Modifiers.Evade, roll.Modifiers.Block));
        var hit = current.Figures.Single(figure => figure.Id == target.Id);
        Assert.Equal(surgesLeft, roll.Modifiers.SurgeSpent);
        Assert.Equal(Math.Max(0, 3 + surgesLeft - 2 - evades), hit.Damage);
        Assert.Equal(2 - evades, InstanceMarkers.Count(hit.Markers, "charge"));
    }

    [Fact]
    public async Task AttackRollConvertsCurrentSymbolsInSequence()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!["size"] =
                JsonNode.Parse("""{"w":1,"h":1}""");
            package["effects"] = JsonNode.Parse("""
                [{"id":"symbol-conversion","schemaVersion":1,
                  "source":{"kind":"unit","ref":"p1-unit-1"},"mode":"triggered",
                  "timing":["attack.roll"],"operations":[
                    {"type":"convertRoll","pool":"attack","from":"damage","to":"surge","count":1},
                    {"type":"convertRoll","pool":"attack","from":"surge","to":"accuracy","count":3},
                    {"type":"modifyRoll","roll":"attack","field":"block","delta":1},
                    {"type":"convertRoll","pool":"defense","from":"block","to":"evade","count":3}]}]
                """);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 2, 1, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var resolved = await player.Apply(Attack(attacker.Id, target.Id), token);

        var roll = Assert.Single(resolved.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(2, roll.Tally!.Damage);
        Assert.Equal(0, roll.Tally.Surge);
        Assert.Equal(6, roll.Tally.Accuracy);
        Assert.Equal(0, roll.Tally.Block);
        Assert.Equal(3, roll.Tally.Evade);
        Assert.Equal(2, roll.Tally.NetDamage);
        Assert.Equal(2, resolved.Figures.Single(figure => figure.Id == target.Id).Damage);
    }

    [Theory]
    [InlineData("ranged", 3, 0, 0)]
    [InlineData("melee", 2, 1, 1)]
    [InlineData("none", 2, 1, 1)]
    public async Task DefenseRerollCanExpandAnEvadeAndCheckTargetMelee(string targetAttackType, int expectedBlock,
        int expectedNetDamage, int expectedTargetDamage)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            var units = package["units"]!.AsArray();
            var defender = units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            defender["health"] = 10;
            defender["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            defender["attack"] = targetAttackType == "none"
                ? JsonNode.Parse("""{"type":"ranged","dice":[]}""")
                : JsonNode.Parse($$"""
                {"type":"{{targetAttackType}}","dice":["strike"],"rerolls":0}
                """);
            SetFaces(package["dice"]!.AsArray().Single(die => (string?)die!["id"] == "strike")!, damage: 3, accuracy: 3);
            SetFaces(package["dice"]!.AsArray().Single(die => (string?)die!["id"] == "aim")!, damage: 1, accuracy: 3);
            SetFaces(package["dice"]!.AsArray().Single(die => (string?)die!["id"] == "guard")!, evade: 1);
            package["effects"] = JsonNode.Parse("""
                [{"id":"defensive-conversion","schemaVersion":1,
                  "source":{"kind":"unit","ref":"p2-unit-1"},"mode":"triggered",
                  "timing":["attack.roll"],"operations":[
                    {"type":"rerollDie","pool":"defense","count":1,"choose":"required"},
                    {"type":"resource","target":"p1","resourceId":"vp-p1","delta":1},
                    {"type":"convertRoll","pool":"defense","from":"evade","to":["block","block","evade"],"count":1},
                    {"type":"if","condition":{"type":"all","all":[
                       {"type":"compare","ref":"attack.targetHasMelee","operator":"eq","value":false},
                       {"type":"compare","ref":"attack.targetHasRanged","operator":"eq","value":true}]},
                     "then":[{"type":"modifyRoll","roll":"current","field":"block","delta":1}]}] }]
                """);
        });
        await using var attacker = new TableSession(app);
        await using var defender = new TableSession(app);
        await attacker.Join(room, "红方", "p1", token);
        await defender.Join(room, "蓝方", "p2", token);
        var source = await Deploy(attacker, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(defender, "p2-unit-1", "p2", 2, 1, token);
        await attacker.Apply(new { type = "activation.start", groupId = source.GroupId }, token);

        var reroll = await attacker.Apply(Attack(source.Id, target.Id), token);
        Assert.Equal(1, reroll.Trackers.Single(t => t.Id == "vp-p1").Value);
        while (reroll.Action.Choice?.Kind == "surge")
            reroll = await attacker.Apply(Choose(reroll, "finish"), token);
        var roll = Assert.Single(reroll.Rolls);
        Assert.True(roll.Dice.Single(die => die.Pool == "defense").Rerolled);
        Assert.Equal(expectedBlock, roll.Tally!.Block);
        Assert.Equal(1, roll.Tally.Evade);
        Assert.Equal(expectedNetDamage, roll.Tally.NetDamage);
        Assert.Equal(expectedTargetDamage, reroll.Figures.Single(figure => figure.Id == target.Id).Damage);

        var undone = await attacker.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Rolls);
        Assert.Equal(0, undone.Figures.Single(figure => figure.Id == target.Id).Damage);
    }

    [Theory]
    [InlineData("melee", 0, false, 1, false)]
    [InlineData("melee", 0, true, 1, true)]
    [InlineData("melee", 0, false, null, true)]
    [InlineData("ranged", 2, false, null, true)]
    [InlineData("ranged", 1, false, null, false)]
    public async Task MinimumAccuracyUsesFinalAccuracyAndKeepsTheRangedDistance(
        string weaponType, int accuracy, bool buySurge, int? requiredAccuracy, bool hit)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var distance = weaponType == "ranged" ? 2 : 1;
        var useEffect = requiredAccuracy.HasValue || weaponType == "ranged";
        var room = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            var units = package["units"]!.AsArray();
            var striker = units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
            striker["attack"] = JsonNode.Parse($$"""
                {"type":"{{weaponType}}","dice":["strike"],"rerolls":0}
                """);
            striker["surges"] = JsonNode.Parse("""[{"cost":1,"accuracy":1}]""");
            var target = units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            target["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            var dice = package["dice"]!.AsArray();
            SetFaces(dice.Single(die => (string?)die!["id"] == "strike")!,
                damage: 2, surge: 1, accuracy: accuracy);
            SetFaces(dice.Single(die => (string?)die!["id"] == "guard")!);
            if (useEffect)
                package["effects"] = JsonNode.Parse("""
                    [{"id":"accuracy-floor","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                      "mode":"triggered","timing":["attack.resolve"],
                      "operations":[{"type":"requireAttackAccuracy","amount":1}]},
                     {"id":"on-positive","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                      "mode":"activated","timing":["attack.resolve"],
                      "conditions":{"type":"compare","ref":"attack.netDamage","operator":"gt","value":0},
                      "operations":[{"type":"addBlast","amount":1}]}]
                    """);
        });
        await using var attacker = new TableSession(app);
        await using var defender = new TableSession(app);
        await attacker.Join(room, "红方", "p1", token);
        await defender.Join(room, "蓝方", "p2", token);
        var source = await Deploy(attacker, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(defender, "p2-unit-1", "p2", 1 + distance, 1, token);
        await attacker.Apply(new { type = "activation.start", groupId = source.GroupId }, token);

        var resolved = await attacker.Apply(Attack(source.Id, target.Id), token);
        if (useEffect)
            Assert.Equal("surge", resolved.Action.Choice?.Kind);
        else
        {
            // 普通近战不需要距离，唯一的距离加成无需询问。
            Assert.Null(resolved.Action.Choice);
            Assert.Contains("剩 1 电，花了也不改变结果", Assert.Single(resolved.Rolls).AttackDetails!);
        }
        if (buySurge)
            resolved = await attacker.Apply(Choose(resolved, "0"), token);
        if (resolved.Action.Choice?.Kind == "surge")
            resolved = await attacker.Apply(Choose(resolved, "finish"), token);

        if (useEffect && hit)
        {
            Assert.Equal("effect", resolved.Action.Choice?.Kind);
            resolved = await attacker.Apply(Choose(resolved, "@skip"), token);
        }
        Assert.Null(resolved.Action.Choice);
        var roll = Assert.Single(resolved.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(requiredAccuracy, roll.RequiredAccuracy);
        Assert.Equal(hit, roll.Tally!.Hit);
        Assert.Equal(accuracy + (buySurge ? 1 : 0), roll.Tally.Accuracy);
        Assert.Equal(hit ? 2 : 0, resolved.Figures.Single(figure => figure.Id == target.Id).Damage);
    }

    [Theory]
    [InlineData(false, 2, false, 0, 0, 1)]
    [InlineData(true, 1, false, 0, 0, 3)]
    [InlineData(true, 2, true, -2, 1, 2)]
    [InlineData(true, 5, true, -2, 0, 1)]
    public async Task PierceReductionIncludesPurchasedSurgesAndCanConvertTheRemainder(bool purchase, int reduction,
        bool convert, int pierceModifier, int damageModifier, int damage)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            var defender = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            defender["health"] = 10;
            defender["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            var basePierce = purchase ? 1 : 0;
            var attackResolution = convert ? """
                ,{"id":"convert-pierce","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["attack.resolve"],
                  "operations":[{"type":"reducePierce","convertTo":"damage"}]}
                """ : "";
            package["effects"] = JsonNode.Parse($$"""
                [{"id":"add-pierce","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["attack.roll"],
                  "operations":[{"type":"pierce","roll":"current","amount":{{basePierce}}}]},
                 {"id":"reduce-pierce","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["defense.resolve"],
                  "operations":[{"type":"reducePierce","amount":{{reduction}}}]}{{attackResolution}}]
                """);
        });
        await using var attacker = new TableSession(app);
        await using var defender = new TableSession(app);
        await attacker.Join(room, "红方", "p1", token);
        await defender.Join(room, "蓝方", "p2", token);
        var source = await Deploy(attacker, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(defender, "p2-unit-1", "p2", 2, 1, token);
        await attacker.Apply(new { type = "activation.start", groupId = source.GroupId }, token);

        var resolved = await attacker.Apply(Attack(source.Id, target.Id), token);
        Assert.Equal("surge", resolved.Action.Choice?.Kind);
        if (purchase)
            resolved = await attacker.Apply(Choose(resolved, "0"), token);
        resolved = await attacker.Apply(Choose(resolved, "finish"), token);

        var roll = Assert.Single(resolved.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(pierceModifier, roll.Modifiers.Pierce);
        Assert.Equal(damageModifier, roll.Modifiers.Damage);
        Assert.Equal(damage, roll.Tally!.NetDamage);
        Assert.Equal(purchase ? 1 : 0, roll.Modifiers.SurgeSpent);
        var wounded = resolved.Figures.Single(figure => figure.Id == target.Id);
        Assert.Equal(damage, wounded.Damage);
        Assert.Equal(purchase, wounded.Conditions.Contains("stun"));

        var undone = await attacker.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Rolls);
        Assert.Equal(0, undone.Figures.Single(figure => figure.Id == target.Id).Damage);
    }

    [Theory]
    [InlineData("attack.roll", 0, 2)]
    [InlineData("attack.roll", 1, 0)]
    [InlineData("attack.beforeSurges", 0, 2)]
    [InlineData("attack.beforeSurges", 1, 0)]
    public async Task DefenseEffectCountsOnlyBlankDefenseFaces(string timing, int block, int expectedBlankCount)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            var dice = package["dice"]!.AsArray();
            var guard = dice.Single(die => (string?)die!["id"] == "guard")!;
            SetFaces(guard, block: block);
            var units = package["units"]!.AsArray();
            var defender = units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            defender["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            defender["defense"] = JsonNode.Parse("""["guard","guard"]""");
            units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!["attack"]!["dice"] =
                JsonNode.Parse("""["strike","green"]""");
            package["effects"] = JsonNode.Parse("""
                [{"id":"practice-roll-check","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["attack.roll"],
                  "conditions":{"type":"compare","ref":"attack.blankDice.defense","operator":"gt","value":0},
                  "operations":[{"type":"modifyRoll","roll":"current","field":"evade",
                    "delta":{"ref":"attack.blankDice.defense"}}]}]
                """);
            package["effects"]![0]!["timing"] = new JsonArray(timing);
        });
        await using var attacker = new TableSession(app);
        await using var defender = new TableSession(app);
        await attacker.Join(room, "红方", "p1", token);
        await defender.Join(room, "蓝方", "p2", token);
        var source = await Deploy(attacker, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(defender, "p2-unit-1", "p2", 2, 1, token);
        await attacker.Apply(new { type = "activation.start", groupId = source.GroupId }, token);

        var view = await attacker.Apply(Attack(source.Id, target.Id), token);
        Assert.Equal(expectedBlankCount, Assert.Single(view.Rolls).Modifiers.Evade);
    }

    [Theory]
    [InlineData("defense.resolve", 0, 0)]
    [InlineData("defense.resolve", 1, 2)]
    [InlineData("attack.beforeSurges", 0, 0)]
    [InlineData("attack.beforeSurges", 1, 2)]
    public async Task DefenseEffectCountsIconsOnlyOnSpecifiedDice(string timing, int evade, int expectedBlock)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            var dice = package["dice"]!.AsArray();
            var guard = dice.Single(die => (string?)die!["id"] == "guard")!;
            SetFaces(guard, evade: evade);
            var spare = guard.DeepClone();
            spare["id"] = "spare-guard";
            SetFaces(spare, evade: 1);
            dice.Add(spare);
            var target = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            target["health"] = 10;
            target["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            target["defense"] = new JsonArray("guard", "spare-guard", "guard");
            package["effects"] = JsonNode.Parse("""
                [{"id":"practice-guard","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["attack.roll"],
                  "operations":[{"type":"modifyRoll","roll":"current","field":"evade","delta":1}]},
                 {"id":"practice-read-face","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["defense.resolve"],
                  "conditions":{"type":"compare","ref":"attack.defenseDie.guard.evade","operator":"gt","value":0},
                  "operations":[{"type":"modifyRoll","roll":"current","field":"block",
                    "delta":{"ref":"attack.defenseDie.guard.evade"}}]}]
                """);
            package["effects"]![1]!["timing"] = new JsonArray(timing);
        });
        await using var attacker = new TableSession(app);
        await using var defender = new TableSession(app);
        await attacker.Join(room, "红方", "p1", token);
        await defender.Join(room, "蓝方", "p2", token);
        var source = await Deploy(attacker, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(defender, "p2-unit-1", "p2", 2, 1, token);
        await attacker.Apply(new { type = "activation.start", groupId = source.GroupId }, token);

        var view = await attacker.Apply(Attack(source.Id, target.Id), token);
        var roll = Assert.Single(view.Rolls);

        Assert.True(roll.Applied);
        Assert.Equal(1, roll.Modifiers.Evade);
        Assert.Equal(expectedBlock, roll.Modifiers.Block);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task BeforeSurgeEffectsReadCurrentResultsAndRunOnceAfterRerolls(int block)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 1, customize: package =>
        {
            var guard = package["dice"]!.AsArray().Single(die => (string?)die!["id"] == "guard")!;
            SetFaces(guard, block: block);
            foreach (var face in guard["faces"]!.AsArray())
                face!["evade"] = 1;
            var defender = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            defender["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            defender["health"] = 10;
            package["conditions"]!.AsArray().Add(JsonNode.Parse("""{"id":"weakened","name":"虚弱","color":"gray"}"""));
            package["effects"] = JsonNode.Parse("""
                [{"id":"trade-damage-for-surge","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["attack.beforeSurges"],"operations":[
                    {"type":"convertRoll","pool":"attack","from":"damage","to":"surge","count":1},
                    {"type":"convertRoll","pool":"attack","from":"accuracy","to":"block","count":1}]},
                 {"id":"convert-block","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["attack.beforeSurges"],
                  "conditions":{"type":"compare","ref":"attack.result.defense.block","operator":"gt","value":0},
                  "operations":[
                    {"type":"choose","choiceId":"blocks","source":["1"],"required":false,"prompt":"选择转换数量"},
                    {"type":"convertRoll","pool":"defense","from":"block","to":"evade","count":{"ref":"choice.blocks"}}]},
                 {"id":"match-evade","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["attack.beforeSurges"],
                  "operations":[{"type":"modifyRoll","roll":"current","field":"block","delta":{"ref":"attack.result.evade"}}]},
                 {"id":"guard-blank-block","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["attack.beforeSurges"],
                  "conditions":{"type":"compare","ref":"attack.rolled.defense.block","operator":"eq","value":0},
                  "operations":[{"type":"modifyRoll","roll":"current","field":"block","delta":1}]},
                 {"id":"read-rolled-block","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["attack.beforeSurges"],
                  "operations":[{"type":"modifyRoll","roll":"current","field":"accuracy","delta":{"ref":"attack.rolled.defense.block"}}]}]
                """);
        });
        await using var attacker = new TableSession(app);
        await using var defender = new TableSession(app);
        await attacker.Join(room, "红方", "p1", token);
        await defender.Join(room, "蓝方", "p2", token);
        var source = await Deploy(attacker, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(defender, "p2-unit-1", "p2", 2, 1, token);
        await defender.Apply(new { type = "figure.adjust", figureId = target.Id, conditionsAdd = new[] { "weakened" } }, token);
        await attacker.Apply(new { type = "activation.start", groupId = source.GroupId }, token);

        var reroll = await attacker.Apply(Attack(source.Id, target.Id), token);
        Assert.Equal("attack.reroll", reroll.Action.Choice?.Kind);
        Assert.Equal(0, Assert.Single(reroll.Rolls).Modifiers.Surge);
        var afterReroll = await attacker.Apply(Choose(reroll, "0"), token);
        Assert.Equal(1, Assert.Single(afterReroll.Rolls).Dice[0].RerollCount);
        var surge = afterReroll;
        if (block > 0)
        {
            Assert.Equal("p2", afterReroll.Action.WaitingFor);
            var conversion = await defender.View(view => view.Seq == afterReroll.Seq
                && view.Action.Choice?.Kind == "effect", token);
            var options = conversion.Action.Choice!.Options!;
            Assert.NotNull(options.Single(o => o.Id == "1").MaxDamage);
            Assert.Null(options.Single(o => o.Id == "@skip").MaxDamage);
            await defender.Apply(Choose(conversion, "1"), token);
            surge = await attacker.View(view => view.Action.Choice?.Kind == "surge", token);
        }
        Assert.Equal("surge", surge.Action.Choice?.Kind);
        var tally = Assert.Single(surge.Rolls).Tally!;
        Assert.Equal(2, tally.Damage);
        Assert.Equal(block == 0 ? 2 : block + 1, tally.Block);
        // 攻击骰已经把 1 点精度转换成格挡，再加上防御骰面的格挡数。
        Assert.Equal(block - 1, Assert.Single(surge.Rolls).Modifiers.Accuracy);
        Assert.Equal(block > 0 ? 1 : 0, tally.Evade);
        Assert.Equal(3 - tally.Evade, tally.NetSurge);
        var purchase = surge.Action.Choice!.Options!.First(option => option.Id != "finish");
        var next = await attacker.Apply(Choose(surge, purchase.Id), token);
        Assert.Equal("surge", next.Action.Choice?.Kind);
        var settled = await attacker.Apply(Choose(next, "finish"), token);
        var result = Assert.Single(settled.Rolls).Tally!;
        Assert.Equal(tally.Damage, result.Damage);
        Assert.Equal(tally.Block, result.Block);
        Assert.Equal(tally.Evade, result.Evade);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task LateAreaChoiceChecksDamageAfterPierce(bool pierce, bool extraBlast)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            var unit = package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p2-unit-1")!;
            unit["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            unit["health"] = 10;
            SetFaces(package["dice"]!.AsArray().Single(d => (string?)d!["id"] == "guard")!, block: 3);
            package["effects"] = JsonNode.Parse("""
                [{"id":"late-pierce","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"activated","timing":["defense.resolve"],"operations":[{"type":"pierce","roll":"attack","amount":1}]},
                 {"id":"late-area","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"activated","timing":["attack.resolve"],
                  "conditions":{"type":"compare","ref":"attack.netDamage","operator":"gt","value":0},
                  "operations":[{"type":"addBlast","amount":1},{"type":"addCleave","amount":1}]}]
                """);
            if (extraBlast)
                package["effects"]![1]!["operations"]!.AsArray().Add(JsonNode.Parse("""{"type":"addBlast","amount":1}"""));
        });
        await using var player = new TableSession(app);
        await using var other = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await other.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var primary = await Deploy(other, "p2-unit-1", "p2", 2, 1, token);
        var nearby = await Deploy(other, "p2-unit-1", "p2", 1, 2, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var view = await player.Apply(Attack(attacker.Id, primary.Id), token);
        Assert.Equal("surge", view.Action.Choice?.Kind);
        view = await player.Apply(Choose(view, "finish"), token);
        Assert.Equal("effect", view.Action.Choice?.Kind);
        view = await player.Apply(Choose(view, pierce ? "activate" : "@skip"), token);
        if (pierce)
        {
            var choice = view.Action.Choice!.Options!.Single(o => o.Id == "activate");
            Assert.Null(choice.MaxDamage);
            Assert.Contains(new AttackTarget("figure", nearby.Id), choice.BlastTargets!);
            Assert.Contains($"各增加{(extraBlast ? 2 : 1)}点伤害", view.Action.Choice.Prompt);
            Assert.Equal(nearby.Id, Assert.Single(choice.CleaveTargets!).Id);
            Assert.Null(view.Action.Choice.Options!.Single(o => o.Id == "@skip").BlastTargets);
            view = await player.Apply(Choose(view, "activate"), token);
            Assert.Equal("attack.cleave", view.Action.Choice?.Kind);
            view = await player.Apply(Choose(view, "0"), token);
        }
        Assert.Null(view.Action.Choice);
        Assert.True(Assert.Single(view.Rolls).Applied);
        Assert.Equal(pierce ? 1 : 0, view.Figures.Single(f => f.Id == primary.Id).Damage);
        Assert.Equal(!pierce ? 0 : extraBlast ? 3 : 2, view.Figures.Single(f => f.Id == nearby.Id).Damage);
    }

    [Fact]
    public async Task BlastPromptExplainsWhenNoVisibleTargetsAreNearby()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p2-unit-1")!["size"] =
                JsonNode.Parse("""{"w":1,"h":1}""");
            package["effects"] = JsonNode.Parse("""
                [{"id":"area-hint","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"activated","timing":["attack.resolve"],"operations":[{"type":"addBlast","amount":1}]}]
                """);
        });
        await using var player = new TableSession(app);
        await using var other = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await other.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(other, "p2-unit-1", "p2", 3, 1, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var view = await player.Apply(Attack(attacker.Id, target.Id), token);
        view = await player.Apply(Choose(view, "finish"), token);
        var choice = view.Action.Choice!;
        Assert.Empty(choice.Options!.Single(o => o.Id == "activate").BlastTargets!);
        Assert.Contains("当前看不到会受爆炸波及的对象", choice.Prompt);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BeforeSurgesCanRecordAttackFlagOnlyWhenActivated(bool activate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 1, customize: package =>
        {
            package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!["size"] =
                JsonNode.Parse("""{"w":1,"h":1}""");
            package["effects"] = JsonNode.Parse("""
                [{"id":"reduce-damage","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"activated","timing":["attack.beforeSurges"],"operations":[
                    {"type":"modifyRoll","roll":"current","field":"damage","delta":-1},
                    {"type":"recordAttackFlag","key":"reduced"}]},
                 {"id":"after-reducing","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["attack.after"],
                  "conditions":{"type":"compare","ref":"attack.flag.reduced","operator":"eq","value":true},
                  "operations":[{"type":"damage","target":{"kind":"self"},"amount":1}]}]
                """);
        });
        await using var player = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(player, "p2-unit-1", "p2", 2, 1, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var reroll = await player.Apply(Attack(attacker.Id, target.Id), token);
        Assert.Equal("attack.reroll", reroll.Action.Choice?.Kind);
        var offered = await player.Apply(Choose(reroll, "0"), token);
        Assert.Equal("effect", offered.Action.Choice?.Kind);
        Assert.Equal(1, Assert.Single(offered.Rolls).Dice[0].RerollCount);
        Assert.Equal(3, Assert.Single(offered.Rolls).Estimate!.Damage);
        Assert.Equal(3, offered.Action.Choice!.Options!.Single(o => o.Id == "activate").MaxDamage);
        Assert.Null(offered.Action.Choice.Options!.Single(o => o.Id == "@skip").MaxDamage);
        var surge = await player.Apply(Choose(offered, activate ? "activate" : "@skip"), token);
        Assert.Equal("surge", surge.Action.Choice?.Kind);
        Assert.Equal(activate ? 2 : 3, Assert.Single(surge.Rolls).Tally!.Damage);

        var settled = await player.Apply(Choose(surge, "finish"), token);
        Assert.True(Assert.Single(settled.Rolls).Applied);
        Assert.Equal(activate ? 1 : 0, settled.Figures.Single(figure => figure.Id == attacker.Id).Damage);
    }

    [Fact]
    public async Task ConversionCountCanUseAnOptionalNumericChoice()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, melee: true, dodge: 1, customize: package =>
        {
            package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!["health"] = 10;
            package["effects"] = JsonNode.Parse("""
                [{"id":"choose-conversion-count","schemaVersion":1,
                  "source":{"kind":"unit","ref":"p2-unit-1"},"mode":"triggered",
                  "timing":["defense.resolve"],"operations":[
                    {"type":"choose","choiceId":"conversion-count","source":["1"],
                     "required":false,"prompt":"选择转换数量"},
                    {"type":"convertRoll","pool":"defense","from":"dodge","to":"evade",
                     "count":{"ref":"choice.conversion-count"}}]}]
                """);
        });
        await using var attacker = new TableSession(app);
        await using var defender = new TableSession(app);
        await attacker.Join(room, "红方", "p1", token);
        await defender.Join(room, "蓝方", "p2", token);
        var attackerFigure = await Deploy(attacker, "p1-unit-1", "p1", 1, 1, token);
        var defenderFigure = await Deploy(defender, "p2-unit-1", "p2", 2, 1, token);
        await attacker.Apply(new { type = "activation.start", groupId = attackerFigure.GroupId }, token);

        var offered = await attacker.Apply(Attack(attackerFigure.Id, defenderFigure.Id), token);
        while (offered.Action.Choice?.Kind == "surge")
            offered = await attacker.Apply(Choose(offered, "finish"), token);

        var defenseChoice = await defender.View(view => view.Action.Choice?.Kind == "effect", token);
        Assert.Equal("effect", defenseChoice.Action.Choice!.Kind);
        Assert.Contains(defenseChoice.Action.Choice.Options!, option => option.Id == "1");
        var selected = await defender.Apply(Choose(defenseChoice, "1"), token);
        while (selected.Action.Choice?.Kind == "surge")
            selected = await attacker.Apply(Choose(selected, "finish"), token);

        var roll = Assert.Single(selected.Rolls);
        Assert.Equal(0, roll.Tally!.Dodge);
        Assert.Equal(1, roll.Tally.Evade);
    }

    [Fact]
    public async Task SymbolConversionsSurviveRestartAcrossWindowsAndUndo()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var playerId = Guid.NewGuid().ToString();
        string room;
        string targetId;
        TableView offered;
        await using (var app = new TactableApp(storage.DataPath))
        {
            room = await CreateRoom(app, token, rerolls: 0, melee: true, dodge: 1, customize: package =>
            {
                package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!["health"] = 10;
                package["effects"] = JsonNode.Parse("""
                    [{"id":"convert-early","schemaVersion":1,
                      "source":{"kind":"unit","ref":"p1-unit-1"},"mode":"triggered",
                      "timing":["attack.roll"],"operations":[
                        {"type":"convertRoll","pool":"attack","from":"damage","to":"accuracy","count":3},
                        {"type":"convertRoll","pool":"defense","from":"dodge","to":"evade","count":1}]},
                     {"id":"convert-defense","schemaVersion":1,
                      "source":{"kind":"unit","ref":"p1-unit-1"},"mode":"triggered",
                      "timing":["defense.resolve"],"operations":[
                        {"type":"convertRoll","pool":"attack","from":"damage","to":"block","count":3},
                        {"type":"convertRoll","pool":"attack","from":"accuracy","to":"damage","count":6}]},
                     {"id":"convert-late","schemaVersion":1,
                      "source":{"kind":"unit","ref":"p1-unit-1"},"mode":"triggered",
                      "timing":["attack.resolve"],"operations":[
                        {"type":"convertRoll","pool":"attack","from":"accuracy","to":"block","count":1}]}]
                    """);
            });
            await using var player = new TableSession(app, playerId);
            await using var opponent = new TableSession(app);
            await player.Join(room, "红方", "p1", token);
            await opponent.Join(room, "蓝方", "p2", token);
            var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
            var target = await Deploy(opponent, "p2-unit-1", "p2", 2, 1, token);
            targetId = target.Id;
            await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
            offered = await player.Apply(Attack(attacker.Id, target.Id), token);
            Assert.Equal("surge", offered.Action.Choice!.Kind);
            Assert.Equal(0, Assert.Single(offered.Rolls).Tally!.Dodge);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var restored = new TableSession(restarted, playerId);
        var current = await restored.Connect(room, "红方", token);
        Assert.Equal(offered.Action.Choice!.Id, current.Action.Choice!.Id);
        var resolved = await restored.Apply(Choose(current, "finish"), token);
        var roll = Assert.Single(resolved.Rolls);
        Assert.Equal(6, roll.Tally!.Damage);
        Assert.Equal(0, roll.Tally.Accuracy);
        Assert.Equal(2, roll.Tally.Block);
        Assert.Equal(1, roll.Tally.Evade);
        Assert.Equal(0, roll.Tally.Dodge);
        Assert.Equal(4, roll.Tally.NetDamage);
        Assert.Equal(4, resolved.Figures.Single(figure => figure.Id == targetId).Damage);

        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Rolls);
        Assert.Equal(0, undone.Figures.Single(figure => figure.Id == targetId).Damage);
        Assert.Equal(2, undone.Action.ActionsLeft);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnarmedHeroTargetsAdjacentHostilesAndTestsBeforeRolling(bool passes)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]!.AsArray().First()!;
        var scenarioId = (string)scenario["id"]!;
        scenario["attackOverrides"] = JsonNode.Parse("""
            [{"unitDefId":"p2-unit-3","unarmed":true,"attack":{"type":"melee","dice":["green","yellow"]}}]
            """);
        var units = package["units"]!.AsArray();
        var heroDef = units.Single(unit => (string?)unit!["id"] == "p2-unit-3")!;
        heroDef["attributes"] = JsonNode.Parse("""{"strength":["strike"]}""");
        heroDef["surges"] = JsonNode.Parse("""[{"cost":1,"damage":10}]""");
        var patrolDef = units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
        patrolDef["defense"] = new JsonArray();
        patrolDef["health"] = 8;
        var dice = package["dice"]!.AsArray();
        SetFaces(dice.Single(die => (string?)die!["id"] == "strike")!, surge: passes ? 1 : 0);
        foreach (var id in new[] { "green", "yellow" })
        {
            var die = new JsonObject { ["id"] = id, ["name"] = id, ["color"] = id, ["pool"] = "attack" };
            SetFaces(die, damage: 1, surge: id == "yellow" ? 1 : 0);
            dice.Add(die);
        }
        package["effects"] = JsonNode.Parse($$$"""
            [{"id":"unarmed-strength","schemaVersion":1,"source":{"kind":"scenario","ref":"{{{scenarioId}}}"},
              "mode":"triggered","timing":["attack.beforeDeclare"],
              "conditions":{"type":"compare","ref":"attack.unarmed","operator":"eq","value":true},
              "operations":[{"type":"test","target":{"kind":"attacker"},"attribute":"strength","difficulty":1,
                "onSuccess":[{"type":"addSurge","ability":{"cost":1,"damage":2}}]}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var heroes = new TableSession(app);
        await using var commander = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, heroes.PlayerId, token);
        var initial = await heroes.Connect(roomId, "运输队", token);
        await commander.Join(roomId, "巡逻队", "p1", token);
        var hero = initial.Figures.First(figure => figure.Owner == "p2");
        await heroes.Apply(new { type = "figure.move", figureId = hero.Id, x = 3, y = 2, reason = "布置测试棋子" }, token);
        var adjacent = await Deploy(commander, "p1-unit-1", "p1", 2, 1, token);
        var distant = await Deploy(commander, "p1-unit-1", "p1", 1, 1, token);
        var active = await heroes.Apply(new { type = "activation.start", groupId = hero.GroupId }, token);
        var option = Assert.Single(active.Action.Available, item => item.Type == "attack");
        Assert.Equal("徒手攻击", option.Label);
        Assert.Equal(adjacent.Id, Assert.Single(option.TargetIds!));
        Assert.Equal("目标不相邻，先靠近再攻击", (await heroes.Do(Attack(hero.Id, distant.Id), token)).Error);
        Assert.Equal("徒手攻击只能指定敌对棋子", (await heroes.Do(new
        {
            type = "attack.declare", attackerFigureId = hero.Id, target = new { kind = "door", id = "not-a-figure" }
        }, token)).Error);

        var rolled = await heroes.Apply(Attack(hero.Id, adjacent.Id), token);
        Assert.Collection(rolled.Rolls,
            test => Assert.Equal("strike", Assert.Single(test.Dice).DieId),
            attack => Assert.Equal(new[] { "green", "yellow" }, attack.Dice.Select(die => die.DieId)));
        Assert.Equal("surge", rolled.Action.Choice!.Kind);
        Assert.Equal(passes ? 3 : 2, rolled.Action.Choice.OptionCount);
        var resolved = await heroes.Apply(Choose(rolled, passes ? "0" : "finish"), token);
        Assert.Null(resolved.Action.Choice);
        Assert.Equal(passes ? 4 : 2, resolved.Figures.Single(figure => figure.Id == adjacent.Id).Damage);
        Assert.Equal(1, resolved.Action.ActionsLeft);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task AttributeTestGrantsSurgeOnlyOnSuccess(int testSurge)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var roomId = await CreateRoom(app, token, rerolls: 0, scenarioAttack: true, testSurge: testSurge);
        await using var attacker = new TableSession(app);
        await using var defender = new TableSession(app);
        await attacker.Join(roomId, "巡逻队", "p1", token);
        await defender.Join(roomId, "运输队", "p2", token);
        var patrol = await Deploy(attacker, "p1-unit-1", "p1", 1, 1, token);
        var transport = await Deploy(defender, "p2-unit-1", "p2", 2, 1, token);
        await attacker.Apply(new { type = "activation.start", groupId = patrol.GroupId }, token);

        var preview = await attacker.Invoke<AttackPreview>("QueryAttackPreview", [Attack(patrol.Id, transport.Id)], token);
        Assert.True(preview.CanSubmit, preview.Reason);
        Assert.Null(preview.Odds);
        Assert.Equal(1, preview.Distance);
        Assert.NotNull(preview.TargetHealth);

        var rolled = await attacker.Apply(Attack(patrol.Id, transport.Id), token);
        Assert.Equal(2, rolled.Rolls.Count());
        if (testSurge == 0)
        {
            Assert.Null(rolled.Action.Choice);
            Assert.Equal(1, rolled.Figures.Single(figure => figure.Id == transport.Id).Damage);
        }
        else
        {
            Assert.Equal("surge", rolled.Action.Choice!.Kind);
            var resolved = await attacker.Apply(Choose(rolled, "0"), token);
            Assert.Equal(3, resolved.Figures.Single(figure => figure.Id == transport.Id).Damage);
        }
    }

    [Fact]
    public async Task AdjacentHeroCanReplaceTargetAndUndoStrain()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        foreach (var scenario in package["scenarios"]!.AsArray())
            scenario!["attackRedirects"] = JsonNode.Parse("""[{"unitDefId":"p2-unit-1","strain":1,"healthyOnly":true}]""");
        var units = package["units"]!.AsArray();
        var patrolDef = units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
        patrolDef["attack"] = JsonNode.Parse("""{"type":"ranged","dice":["strike"]}""");
        patrolDef["surges"] = new JsonArray();
        var heroDef = units.Single(unit => (string?)unit!["id"] == "p2-unit-3")!;
        heroDef["strain"] = 3;
        heroDef["health"] = 20;
        SetFaces(package["dice"]!.AsArray().Single(die => (string?)die!["id"] == "strike")!, damage: 1, accuracy: 5);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var heroes = new TableSession(app);
        await using var commander = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, heroes.PlayerId, token);
        var initial = await heroes.Connect(roomId, "运输队", token);
        await commander.Join(roomId, "巡逻队", "p1", token);
        var hero = initial.Figures.First(figure => figure.Owner == "p2");
        await heroes.Apply(new { type = "figure.move", figureId = hero.Id, x = 3, y = 2, reason = "布置测试棋子" }, token);
        var protectedFigure = await Deploy(heroes, "p2-unit-1", "p2", 3, 1, token);
        var patrol = await Deploy(commander, "p1-unit-1", "p1", 2, 1, token);
        await heroes.Apply(new { type = "activation.start", groupId = hero.GroupId }, token);
        await heroes.Apply(new { type = "activation.end" }, token);
        await commander.Apply(new { type = "activation.start", groupId = patrol.GroupId }, token);

        var waiting = await commander.Apply(Attack(patrol.Id, protectedFigure.Id), token);
        Assert.Equal("p2", waiting.Action.WaitingFor);
        Assert.Empty(waiting.Rolls);
        var choosing = await heroes.View(view => view.Seq == waiting.Seq, token);
        Assert.Equal("attack.redirect", choosing.Action.Choice!.Kind);
        Assert.Equal(2, choosing.Action.Choice.OptionCount);
        var replacement = Assert.Single(choosing.Action.Choice.Options!, option => option.Id == "0");
        Assert.Equal($"{initial.Groups.Single(g => g.Id == hero.GroupId).Label}（第 3 行第 4 列）", replacement.Label);
        Assert.Equal(new Cell(3, 2), replacement.Cell);
        var rolled = await heroes.Apply(Choose(choosing, "0"), token);

        Assert.Equal(hero.Id, Assert.Single(rolled.Rolls).Target!.Id);
        Assert.Equal(1, rolled.Figures.Single(figure => figure.Id == hero.Id).Strain);
        Assert.Equal(0, rolled.Figures.Single(figure => figure.Id == protectedFigure.Id).Damage);
        var undone = await heroes.Apply(new { type = "undo" }, token);
        Assert.Equal(0, undone.Figures.Single(figure => figure.Id == hero.Id).Strain);
        Assert.Empty(undone.Rolls);

        // 只限健康英雄时，负伤后不再询问，直接打原目标。
        await heroes.Apply(new { type = "figure.adjust", figureId = hero.Id, flags = new { wounded = true } }, token);
        var direct = await commander.Apply(Attack(patrol.Id, protectedFigure.Id), token);
        Assert.Null(direct.Action.Choice);
        Assert.Equal(protectedFigure.Id, Assert.Single(direct.Rolls).Target!.Id);
    }

    [Theory]
    [InlineData("all", null)]
    [InlineData("p2", null)]
    [InlineData("all", "p1-unit-1")]
    [InlineData("all", "p2-unit-1")]
    [InlineData("all", "p1-unit-2")]
    [InlineData("owner", "p1-unit-1")]
    [InlineData("all", "p1-unit-1", false)]
    public async Task RemovedDiceUseOnlyPublicSourcesInPreviewAndBothRollViews(string visibility, string? unit, bool named = true)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            var scenario = package["scenarios"]!.AsArray().First()!;
            scenario["nameZh"] = "演练任务";
            package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p2-unit-1")!["size"] =
                JsonNode.Parse("""{"w":1,"h":1}""");
            package["effects"] = JsonNode.Parse($$"""
                [{"id":"adjust-pool","schemaVersion":1,"source":{"kind":"scenario","ref":"{{scenario["id"]}}"},
                  "mode":"triggered","visibility":"{{visibility}}","timing":["attack.dicePool"],"operations":[
                    {"type":"removeDie","pool":"defense","count":2},
                    {"type":"replaceDie","pool":"attack","from":"strike","to":"green"}]}]
                """);
            if (unit is not null)
            {
                var effect = package["effects"]![0]!;
                if (named)
                    effect["nameZh"] = "协同瞄准";
                effect["source"] = new JsonObject { ["kind"] = "unit", ["ref"] = unit };
            }
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 2, 1, token);
        var support = unit == "p1-unit-2" ? await Deploy(player, unit, "p1", 1, 2, token) : null;
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var request = Attack(attacker.Id, target.Id);
        var preview = await player.Invoke<AttackPreview>("QueryAttackPreview", [request], token);
        Assert.True(preview.CanSubmit, preview.Reason);
        var label = unit is null ? "演练任务" : !named ? attacker.Label
            : support is null ? "协同瞄准" : $"{support.Label}「协同瞄准」";
        var expected = new PreviewDie("guard", visibility == "all" ? label : null);
        Assert.Equal(expected, Assert.Single(preview.RemovedDefenseDice!));
        Assert.Null(preview.RemovedAttackDice);
        Assert.Empty(preview.DefenseDice);
        var replacement = Assert.Single(preview.AttackDice);
        Assert.Equal("green", replacement.DieId);
        Assert.Equal(expected.Source ?? "攻击效果", replacement.Source);

        var view = await player.Apply(request, token);
        var other = await opponent.View(v => v.Seq == view.Seq, token);
        foreach (var roll in new[] { Assert.Single(view.Rolls), Assert.Single(other.Rolls) })
        {
            Assert.Equal(expected, Assert.Single(roll.Steps!.RemovedDefenseDice!));
            Assert.Null(roll.Steps.RemovedAttackDice);
            Assert.Equal(replacement.Source, Assert.Single(roll.Steps.AttackSources).Source);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InsertedAttackCanClearOnlyItsDefenseDice(bool removeAttackDie)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var roomId = await CreateRoom(app, token, accuracy: 8, rerolls: 0, customize: package =>
        {
            var units = package["units"]!.AsArray();
            var target = units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            target["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            target["health"] = 10;
            units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!["surges"] = new JsonArray();
            package["effects"] = JsonNode.Parse($$"""
                [{"id":"repeat-strike","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["attack.after"],"limits":{"oncePerAttackChain":true},
                  "operations":[
                    {"type":"extraAttack","attacker":{"kind":"self"},"target":{"kind":"target"},
                     "attackModifiers":{"clearDefenseDice":true,"defenseDice":["guard"],
                                        "removeAttackDie":{{(removeAttackDie ? "true" : "false")}}
                     }
                    }
                  ]},
                 {"id":"adjust-guard-dice","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["attack.dicePool"],"operations":[
                    {"type":"addDie","pool":"defense","die":"guard","count":1},
                    {"type":"removeDie","pool":"defense","count":1,"choose":"required"}
                  ]},
                 {"id":"fixed-guard","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["defense.resolve"],
                  "operations":[{"type":"modifyRoll","roll":"current","field":"block","delta":1}]}]
                """);
        });
        await using var attacker = new TableSession(app);
        await using var defender = new TableSession(app);
        await attacker.Join(roomId, "巡逻队", "p1", token);
        await defender.Join(roomId, "运输队", "p2", token);
        var patrol = await Deploy(attacker, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(defender, "p2-unit-1", "p2", 3, 1, token);
        await attacker.Apply(new { type = "activation.start", groupId = patrol.GroupId }, token);

        await attacker.Apply(Attack(patrol.Id, target.Id), token);
        var choosing = await defender.View(view => view.Action.Choice?.Kind == "effect", token);
        var options = choosing.Action.Choice!.Options!;
        Assert.Equal(2, options.Length);
        var settled = await defender.Apply(Choose(choosing, options[0].Id), token);
        attacker.ConfirmAttacks = false;
        var confirm = await attacker.View(view => view.Action.Choice?.Kind == "attack.confirm", token);
        settled = await attacker.Apply(Choose(confirm, "attack"), token);
        if (removeAttackDie)
        {
            var removing = settled;
            var removed = Assert.Single(removing.Action.Choice!.Options!);
            settled = await attacker.Apply(Choose(removing, removed.Id), token);
        }

        Assert.Null(settled.Action.Choice);
        Assert.Equal(2, settled.Rolls.Count);
        var normal = settled.Rolls[0];
        var inserted = settled.Rolls[1];
        Assert.Equal(target.Id, normal.Target?.Id);
        Assert.Equal(target.Id, inserted.Target?.Id);
        Assert.Single(normal.Dice, die => die.Pool == "defense");
        Assert.DoesNotContain(inserted.Dice, die => die.Pool == "defense");
        Assert.Equal(removeAttackDie ? 0 : 1, inserted.Dice.Length);
        Assert.Equal(1, normal.Modifiers.Block);
        Assert.Equal(1, inserted.Modifiers.Block);
        Assert.Empty(inserted.Steps!.AttackSources);
        Assert.Single(normal.Steps!.RemovedDefenseDice!);
        // 清空包含目标基础骰和追加攻击自带的骰，不含被禁止加入的效果骰。
        var cleared = inserted.Steps.RemovedDefenseDice!;
        Assert.Equal(2, cleared.Length);
        Assert.All(cleared, die =>
        {
            Assert.Equal("guard", die.DieId);
            Assert.NotNull(die.Source);
        });
        if (removeAttackDie)
            Assert.Equal(new PreviewDie("strike", cleared[0].Source), Assert.Single(inserted.Steps.RemovedAttackDice!));
        else
            Assert.Null(inserted.Steps.RemovedAttackDice);
        Assert.Contains(inserted.Steps.Modifiers, m => m.Field == "block" && m.Amount == 1 && m.Source != null);
        Assert.True(inserted.Applied);
    }

    [Theory]
    [InlineData(1, true, 0, 2)]
    [InlineData(1, true, 7, 1)]
    [InlineData(1, true, 7, 2)]
    [InlineData(2, false, 0, 2)]
    public async Task CoverUnderTheAttackSightAddsADefenseDieAndTakesItsBlocks(int row, bool covered, int previous, int block)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var roomId = await CreateRoom(app, token, accuracy: 8, rerolls: 0, customize: package =>
        {
            SetFaces(package["dice"]!.AsArray().Single(die => (string?)die!["id"] == "guard")!, block: block);
            var units = package["units"]!.AsArray();
            units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!["surges"] = new JsonArray();
            var target = units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            target["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            target["health"] = 10;
            target["defense"] = new JsonArray();
            package["tokens"]!.AsArray().Single(item => (string?)item!["id"] == "beacon")!["attackable"]
                = JsonNode.Parse("""{"health":8}""");
            package["effects"] = JsonNode.Parse("""
                [{"id":"take-cover","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["attack.dicePool"],"operations":[
                    {"type":"choose","choiceId":"cover","required":true,"prompt":"选择掩体",
                     "source":{"kind":"playerChoice","objectKind":"token","tokenDefIds":["beacon"],"attackSightThrough":true}},
                    {"type":"addDie","pool":"defense","die":"guard","count":1},
                    {"type":"recordAttackFlag","key":"cover"}],
                  "conditions":{"type":"hasTargets","target":{"kind":"playerChoice","objectKind":"token",
                    "tokenDefIds":["beacon"],"attackSightThrough":true}}},
                 {"id":"wear-cover","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["defense.resolve"],
                  "conditions":{"type":"compare","ref":"attack.flag.cover","operator":"eq","value":true},
                  "operations":[{"type":"damage","amount":{"ref":"attack.defenseDie.guard.block"},
                    "target":{"kind":"playerChoice","objectKind":"damageable","tokensOnly":true,"attackSightThrough":true}}]}]
                """);
        });
        await using var attacker = new TableSession(app);
        await using var defender = new TableSession(app);
        await attacker.Join(roomId, "巡逻队", "p1", token);
        await defender.Join(roomId, "运输队", "p2", token);
        var patrol = await Deploy(attacker, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(defender, "p2-unit-1", "p2", 5, 1, token);
        var placed = await attacker.Apply(new { type = "token.place", defId = "beacon", x = 3, y = row }, token);
        var cover = Assert.Single(placed.Tokens, item => item.DefId == "beacon");
        if (previous > 0)
            await attacker.Apply(new { type = "object.adjust", target = new { kind = "token", id = cover.Id }, damage = previous }, token);
        await attacker.Apply(new { type = "activation.start", groupId = patrol.GroupId }, token);

        var view = await attacker.Apply(Attack(patrol.Id, target.Id), token);
        if (covered)
        {
            Assert.Equal(0, view.Action.Choice!.OptionCount);
            Assert.Null(view.Action.Choice.Options);
            var choosing = await defender.View(current => current.Seq == view.Seq, token);
            Assert.Equal("选择掩体", choosing.Action.Choice!.Prompt);
            Assert.Equal(cover.Id, Assert.Single(choosing.Action.Choice.Options!).Id);
            choosing = await defender.Apply(Choose(choosing, cover.Id), token);

            // 掷骰后再确认承伤物件，两次选择都不能让等待席推断标记数量。
            var waiting = await attacker.View(current => current.Seq == choosing.Seq, token);
            Assert.Equal(0, waiting.Action.Choice!.OptionCount);
            Assert.Null(waiting.Action.Choice.Options);
            Assert.Equal(cover.Id, Assert.Single(choosing.Action.Choice!.Options!).Id);
            view = await defender.Apply(Choose(choosing, cover.Id), token);
        }
        Assert.Null(view.Action.Choice);
        Assert.True(Assert.Single(view.Rolls).Applied);
        Assert.Equal(covered ? 1 : 0, view.Rolls[0].Dice.Count(die => die.Pool == "defense"));
        var damage = previous + (covered ? block : 0);
        if (damage >= cover.Health)
            Assert.DoesNotContain(view.Tokens, item => item.Id == cover.Id);
        else
            Assert.Equal(damage, Assert.Single(view.Tokens, item => item.Id == cover.Id).Damage ?? 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AttackDicePoolCanBeReplacedWithTheAttackerAttributeDice(bool focused)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var roomId = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!["attributes"] =
                JsonNode.Parse("""{"insight":["aim","strike"]}""");
            package["effects"] = JsonNode.Parse("""
                [{"id":"attribute-pool","schemaVersion":1,
                  "source":{"kind":"unit","ref":"p1-unit-1"},"mode":"triggered",
                  "timing":["attack.dicePool"],"operations":[
                    {"type":"setDiceFromAttribute","pool":"attack","attribute":"insight"}
                  ]}]
                """);
            if (focused)
            {
                var effects = package["effects"]!.AsArray();
                effects.Add(JsonNode.Parse("""
                    {"id":"prepare","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                     "mode":"triggered","timing":["activation.start"],
                     "operations":[{"type":"applyCondition","conditionId":"focus","target":{"kind":"self"}}]}
                    """));
                effects[0]!["operations"]!.AsArray().Insert(0, JsonNode.Parse("""
                    {"type":"addDie","pool":"attack","die":"aim","count":1}
                    """));
            }
        });
        await using var attacker = new TableSession(app);
        await using var defender = new TableSession(app);
        await attacker.Join(roomId, "巡逻队", "p1", token);
        await defender.Join(roomId, "运输队", "p2", token);
        var patrol = await Deploy(attacker, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(defender, "p2-unit-1", "p2", 3, 1, token);
        await attacker.Apply(new { type = "activation.start", groupId = patrol.GroupId }, token);

        var rolled = await attacker.Apply(Attack(patrol.Id, target.Id), token);
        while (rolled.Rolls.Count == 0 && rolled.Action.Choice is { } choice)
            rolled = await attacker.Apply(Choose(rolled, choice.Options![0].Id), token);

        string[] expected = focused ? ["aim", "strike", "green", "aim"] : ["aim", "strike"];
        Assert.Equal(expected,
            Assert.Single(rolled.Rolls).Dice.Where(die => die.Pool == "attack").Select(die => die.DieId));
    }

    [Fact]
    public async Task ScenarioAttackChangesBothTargetProjectionAndRoll()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var roomId = await CreateRoom(app, token, rerolls: 0, scenarioAttack: true);
        await using var attacker = new TableSession(app);
        await using var defender = new TableSession(app);
        await attacker.Join(roomId, "巡逻队", "p1", token);
        await defender.Join(roomId, "运输队", "p2", token);
        var patrol = await Deploy(attacker, "p1-unit-1", "p1", 1, 1, token);
        var near = await Deploy(defender, "p2-unit-1", "p2", 2, 1, token);
        var far = await Deploy(defender, "p2-unit-1", "p2", 4, 3, token);
        var active = await attacker.Apply(new { type = "activation.start", groupId = patrol.GroupId }, token);
        Assert.Equal(new[] { near.Id }, active.Action.Available.Single(item => item.Type == "attack").TargetIds);
        Assert.Equal("目标不相邻，先靠近再攻击", (await attacker.Do(Attack(patrol.Id, far.Id), token)).Error);

        var rolled = await attacker.Apply(Attack(patrol.Id, near.Id), token);
        var roll = Assert.Single(rolled.Rolls);
        Assert.False(roll.Measure!.Ranged);
        Assert.Equal(new[] { "green", "strike" }, roll.Dice.Where(die => die.Pool == "attack").Select(die => die.DieId));
        Assert.Null(rolled.Action.Choice);
    }

    [Fact]
    public async Task TargetRestrictionUsesTheWholeFigureAndFiltersBothAttackEntries()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var roomId = await CreateRoom(app, token, accuracy: 8, rerolls: 0, blockAdjacent: true);
        await using var player = new TableSession(app);
        await using var enemy = new TableSession(app);
        await player.Join(roomId, "巡逻队", "p1", token);
        await enemy.Join(roomId, "运输队", "p2", token);
        var patrol = await Deploy(player, "p1-unit-1", "p1", 2, 2, token);
        var near = await Deploy(enemy, "p2-unit-1", "p2", 0, 3, token);
        var east = await Deploy(enemy, "p2-unit-1", "p2", 4, 1, token);
        var south = await Deploy(enemy, "p2-unit-1", "p2", 2, 4, token);
        var active = await player.Apply(new { type = "activation.start", groupId = patrol.GroupId }, token);
        Assert.Equal(new[] { east.Id, south.Id }, active.Action.Available.Single(item => item.Type == "attack").TargetIds);
        Assert.Equal("攻击者的效果禁止选择该目标", (await player.Do(Attack(patrol.Id, near.Id), token)).Error);
        var choosing = await player.Apply(new { type = "attack.declare", attackerFigureId = patrol.Id }, token);
        Assert.Equal("attack.target", choosing.Action.Choice!.Kind);
        Assert.Equal(2, choosing.Action.Choice.OptionCount);
        var position = await player.Apply(Choose(choosing, "0"), token);
        Assert.Equal("attack.cell", position.Action.Choice!.Kind);
        Assert.All(choosing.Action.Choice.Options!, option => Assert.NotNull(option.Cell));
        Assert.Equal(choosing.Action.Choice.Options![0].Cell, position.Action.Choice.Options![0].Cell);
    }

    [Theory]
    [InlineData(RuleTiming.AttackDeclare, false)]
    [InlineData(RuleTiming.AttackDicePool, false)]
    [InlineData(RuleTiming.AttackDeclare, true)]
    public async Task AttackHandlesLethalStrainBeforeRolling(string timing, bool saveTarget)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var roomId = await CreateRoom(app, token, rerolls: 0, chooseDice: timing == RuleTiming.AttackDeclare,
            customize: package =>
            {
                var defender = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
                defender["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
                package["effects"] = JsonNode.Parse($$"""
                    [{"id":"training-pressure","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                      "mode":"triggered","timing":["{{timing}}"],"operations":[
                        {"type":"strain","target":{"kind":"target"},"amount":3}
                      ],"logZh":"训练压制"}]
                    """);
            });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(roomId, "巡逻队", "p1", token);
        await opponent.Join(roomId, "运输队", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var defender = await Deploy(opponent, "p2-unit-1", "p2", 3, 1, token);
        var hooks = app.Services.GetRequiredService<RuleHooks>();
        if (saveTarget)
            hooks.Register(RuleTiming.FigureBeforeDefeat, RuleHookScope.Mission, 0, "test.aid",
                (rules, _) => FigureDamage.RecoverDamage(rules, defender.Id, 1));

        var stages = new List<string>();
        foreach (var stage in new[] { RuleTiming.FigureDefeated, RuleTiming.AttackAfter, RuleTiming.AfterAction })
            hooks.Register(stage, RuleHookScope.Mission, 0, $"test.observe-{stage}", (rules, trigger) =>
            {
                stages.Add(trigger.Timing);
                if (trigger.Timing != RuleTiming.AttackAfter)
                    return;
                var values = EffectRuntime.ReadWindow(rules, trigger).Values!;
                Assert.Equal(defender.Id, values["attack.target"].GetString());
                Assert.True(values["attack.defeated"].GetBoolean());
                Assert.False(values["attack.hit"].GetBoolean());
                Assert.Equal(0, values["attack.damageSuffered"].GetInt32());
                Assert.Equal(0, values["attack.damagedFigures"].GetArrayLength());
            });

        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var result = await player.Apply(Attack(attacker.Id, defender.Id), token);
        Assert.Empty(result.Rolls);
        var target = result.Figures.Single(figure => figure.Id == defender.Id);
        if (saveTarget)
        {
            Assert.False(target.Defeated);
            Assert.Equal(2, target.Damage);
            Assert.Equal("attack.dice", result.Action.Choice!.Kind);
            Assert.Empty(stages);
            return;
        }

        Assert.True(target.Defeated);
        Assert.Null(target.X);
        Assert.Null(result.Action.Choice);
        Assert.Equal(1, result.Action.ActionsLeft);
        Assert.Equal(new[] { RuleTiming.FigureDefeated, RuleTiming.AttackAfter, RuleTiming.AfterAction }, stages);

        var undone = await player.Apply(new { type = "undo" }, token);
        Assert.False(undone.Figures.Single(figure => figure.Id == defender.Id).Defeated);
        Assert.Equal(2, undone.Action.ActionsLeft);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChosenAttackPoolEnforcesLimitsAndSurvivesRestart(bool limitColor)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var roomId = await CreateRoom(app, token, rerolls: 0, chooseDice: true, customize: package =>
        {
            if (!limitColor)
                return;
            var dice = package["dice"]!.AsArray();
            var variant = dice.Single(die => (string?)die!["id"] == "green")!.DeepClone();
            variant["id"] = "training";
            variant["name"] = "训练绿骰";
            variant["color"] = "GREEN";
            dice.Add(variant);
            var secondVariant = variant.DeepClone();
            secondVariant["id"] = "drill";
            secondVariant["name"] = "演练绿骰";
            dice.Add(secondVariant);
            var unit = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
            unit["attack"]!["diceChoice"] = JsonNode.Parse("""
                {"count":3,"limits":{"strike":2,"green":2,"training":2,"drill":2,"aim":2},"maxPerColor":2}
                """);
        });
        await using var attacker = new TableSession(app);
        await using var defender = new TableSession(app);
        await attacker.Join(roomId, "巡逻队", "p1", token);
        await defender.Join(roomId, "运输队", "p2", token);
        var patrol = await Deploy(attacker, "p1-unit-1", "p1", 1, 1, token);
        var transport = await Deploy(defender, "p2-unit-1", "p2", 3, 1, token);
        await attacker.Apply(new { type = "activation.start", groupId = patrol.GroupId }, token);

        var request = new { attackerFigureId = patrol.Id, target = new { kind = "figure", id = transport.Id }, cell = new { x = 3, y = 1 } };
        var preview = await attacker.Invoke<AttackPreview>("QueryAttackPreview", [request], token);
        var rule = Assert.IsType<DiceSelection>(preview.NeedsDiceChoice);
        Assert.Equal(3, rule.Count);
        Assert.Equal(limitColor ? 2 : (int?)null, rule.MaxPerColor);
        Assert.Equal(2, rule.Limits["green"]);
        var targetCell = await attacker.Apply(Attack(patrol.Id, transport.Id), token);
        var choosing = await attacker.Apply(Choose(targetCell, "0"), token);
        Assert.Equal("attack.dice", choosing.Action.Choice!.Kind);
        Assert.Equal(limitColor ? 5 : 2, choosing.Action.Choice.OptionCount);
        Assert.Equal(rule.Options, choosing.Action.Choice.Options!.Select(option => option.Id));
        Assert.Empty(choosing.Rolls);

        var next = await attacker.Apply(Choose(choosing, "green"), token);
        Assert.Equal("attack.dice", next.Action.Choice!.Kind);
        if (limitColor)
            Assert.Equal(new[] { "strike", "green", "training", "drill", "aim" },
                next.Action.Choice.Options!.Select(option => option.Id));
        await using var restarted = new TactableApp(app.DataPath);
        await using var restored = new TableSession(restarted, attacker.PlayerId);
        var resumed = await restored.Connect(roomId, "巡逻队", token);
        Assert.Equal(next.Action.Choice.Id, resumed.Action.Choice!.Id);
        var secondDie = limitColor ? "training" : "green";
        var rolled = await restored.Apply(Choose(resumed, secondDie), token);
        if (limitColor)
        {
            Assert.Equal(["strike", "aim"], rolled.Action.Choice!.Options!.Select(option => option.Id));
            var invalid = await restored.Invoke<AttackPreview>("QueryAttackPreview",
                [new { request.attackerFigureId, request.target, request.cell, attackDice = new[] { "green", "training", "drill" } }], token);
            Assert.False(invalid.CanSubmit);
            Assert.Equal("同一颜色最多选 2 颗", invalid.Reason);
            Assert.Equal(invalid.Reason, (await restored.Do(Choose(rolled, "drill"), token)).Error);
            var valid = await restored.Invoke<AttackPreview>("QueryAttackPreview",
                [new { request.attackerFigureId, request.target, request.cell, attackDice = new[] { "green", "training", "strike" } }], token);
            Assert.True(valid.CanSubmit, valid.Reason);
            rolled = await restored.Apply(Choose(rolled, "strike"), token);
        }
        Assert.Equal(new[] { "green", secondDie, "strike" },
            Assert.Single(rolled.Rolls).Dice.Where(die => die.Pool == "attack").Select(die => die.DieId));
        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Rolls);
        Assert.Equal(2, undone.Action.ActionsLeft);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AttackDeclarationCanReplaceTheDiceChoiceRules(bool inserted)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var roomId = await CreateRoom(app, token, rerolls: 0, chooseDice: true, customize: package =>
        {
            package["effects"] = new JsonArray(new JsonObject
            {
                ["id"] = "unit-dice-selection",
                ["schemaVersion"] = 1,
                ["source"] = new JsonObject { ["kind"] = "unit", ["ref"] = "p1-unit-1" },
                ["mode"] = "triggered",
                ["timing"] = new JsonArray("attack.declare"),
                ["target"] = new JsonObject { ["kind"] = "self" },
                ["operations"] = new JsonArray(JsonNode.Parse("""
                    {"type":"setAttackDiceChoice","choice":{"count":2,"limits":{"strike":2,"green":2},"maxPerColor":1}}
                    """))
            });
            if (inserted)
                package["effects"]!.AsArray().Add(JsonNode.Parse("""
                    {"id":"early-shot","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                     "mode":"triggered","timing":["activation.start"],
                     "operations":[{"type":"insertAction","target":{"kind":"self"},"actionKind":"attack"}]}
                    """));
        });
        await using var attacker = new TableSession(app);
        await using var defender = new TableSession(app);
        await attacker.Join(roomId, "巡逻队", "p1", token);
        await defender.Join(roomId, "运输队", "p2", token);
        var patrol = await Deploy(attacker, "p1-unit-1", "p1", 1, 1, token);
        var transport = await Deploy(defender, "p2-unit-1", "p2", 3, 1, token);
        attacker.ConfirmAttacks = false;
        var start = await attacker.Apply(new { type = "activation.start", groupId = patrol.GroupId }, token);
        var request = new { attackerFigureId = patrol.Id, target = new { kind = "figure", id = transport.Id }, cell = new { x = 3, y = 1 } };
        if (inserted)
        {
            var cells = await attacker.Apply(Choose(start, "attack"), token);
            start = await attacker.Apply(Choose(cells, "0"), token);
            Assert.Equal("attack.confirm", start.Action.Choice?.Kind);
        }
        var preview = await attacker.Invoke<AttackPreview>("QueryAttackPreview", [request], token);
        var rule = Assert.IsType<DiceSelection>(preview.NeedsDiceChoice);
        Assert.Equal(2, rule.Count);
        Assert.Equal(1, rule.MaxPerColor);
        Assert.Equal(2, rule.Limits["strike"]);
        Assert.Equal(2, rule.Limits["green"]);
        var invalid = await attacker.Invoke<AttackPreview>("QueryAttackPreview",
            [new { request.attackerFigureId, request.target, request.cell, attackDice = new[] { "strike", "strike" } }], token);
        Assert.False(invalid.CanSubmit);
        Assert.Equal("同一颜色最多选 1 颗", invalid.Reason);
        var valid = await attacker.Invoke<AttackPreview>("QueryAttackPreview",
            [new { request.attackerFigureId, request.target, request.cell, attackDice = new[] { "strike", "green" } }], token);
        Assert.True(valid.CanSubmit, valid.Reason);
        var choosing = await attacker.Apply(inserted ? Choose(start, "attack") :
            new { type = "attack.declare", request.attackerFigureId, request.target, request.cell }, token);
        Assert.Equal("attack.dice", choosing.Action.Choice!.Kind);
        Assert.Equal(new[] { "strike", "green" }, choosing.Action.Choice.Options!.Select(option => option.Id));
        Assert.Equal(rule.Options, choosing.Action.Choice.Options!.Select(option => option.Id));

        var next = await attacker.Apply(Choose(choosing, "strike"), token);
        Assert.Equal("surge", next.Action.Choice!.Kind);
        Assert.Equal(new[] { "strike", "green" },
            Assert.Single(next.Rolls).Dice.Where(die => die.Pool == "attack").Select(die => die.DieId));
    }

    [Fact]
    public async Task ImportRejectsAttackPoolWithoutEnoughCapacityAcrossColors()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<JsonObject>("/api/packages/demo"))!;
        package["id"] = "attack-pool-test";
        var dice = package["dice"]!.AsArray();
        var variant = dice.Single(die => (string?)die!["id"] == "strike")!.DeepClone();
        variant["id"] = "training";
        dice.Add(variant);
        var unit = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
        unit["attack"]!["diceChoice"] = JsonNode.Parse("""
            {"count":3,"limits":{"strike":2,"training":2},"maxPerColor":2}
            """);

        using var imported = await StoryDataTests.Import(http, package);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, imported.StatusCode);
        Assert.Contains("单位 p1-unit-1 的座位、棋子或骰子无效", await imported.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task TaggedAlliedAttackerCanBuySurgesFromNearbyUnit(bool tagged, bool nearby)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var roomId = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            var units = package["units"]!.AsArray();
            if (tagged)
                units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!["tags"] = new JsonArray("Support");
            units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!["health"] = 10;
            units.Single(unit => (string?)unit!["id"] == "p1-unit-2")!["surges"] = JsonNode.Parse("""
                [{"cost":1,"damage":2,"textZh":"精确打击"},
                 {"cost":1,"condition":"focus","conditionOnAttacker":true,"textZh":"集中精神"},
                 {"cost":2,"accuracy":2,"textZh":"调整准星"}]
                """);
            SetFaces(package["dice"]!.AsArray().Single(die => (string?)die!["id"] == "strike")!,
                damage: 3, surge: 3, accuracy: 3);
            package["effects"] = JsonNode.Parse("""
                [{"id":"spotter-abilities","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-2"},
                  "mode":"triggered","timing":["attack.beforeSurges"],
                  "operations":[{"type":"shareFigureSurges","target":{"kind":"attacker",
                    "relation":"ally","range":1,"tagsAny":["Support","Scout"]}}]}]
                """);
        });
        await using var attacker = new TableSession(app);
        await using var defender = new TableSession(app);
        await attacker.Join(roomId, "巡逻队", "p1", token);
        await defender.Join(roomId, "运输队", "p2", token);
        var patrol = await Deploy(attacker, "p1-unit-1", "p1", 1, 1, token);
        var spotter = await Deploy(attacker, "p1-unit-2", "p1", 1, nearby ? 2 : 3, token);
        var transport = await Deploy(defender, "p2-unit-1", "p2", 3, 1, token);
        await attacker.Apply(new { type = "activation.start", groupId = patrol.GroupId }, token);

        var cell = await attacker.Apply(Attack(patrol.Id, transport.Id), token);
        var view = await attacker.Apply(Choose(cell, "0"), token);
        Assert.Equal("surge", view.Action.Choice?.Kind);
        Assert.Equal(tagged && nearby ? new[] { "0", "2", "3", "4", "finish", "1" } : new[] { "0", "finish", "1" },
            view.Action.Choice!.Options!.Select(option => option.Id));
        if (!tagged || !nearby)
            return;

        view = await attacker.Apply(Choose(view, "2"), token);
        Assert.Equal(new[] { "0", "3", "4", "finish", "1" }, view.Action.Choice!.Options!.Select(option => option.Id));
        view = await attacker.Apply(Choose(view, "3"), token);
        Assert.DoesNotContain(view.Action.Choice!.Options!, option => option.Id is "2" or "3" or "4");
        view = await attacker.Apply(Choose(view, "finish"), token);

        Assert.Equal(3, view.Figures.Single(figure => figure.Id == transport.Id).Damage);
        Assert.Contains("focus", view.Figures.Single(figure => figure.Id == patrol.Id).Conditions);
        Assert.Empty(view.Figures.Single(figure => figure.Id == spotter.Id).Conditions);
    }

    [Fact]
    public async Task DefenderMayReplaceOnceAndCannotRerollTheReplacement()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            var unit = package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p2-unit-1")!;
            unit["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            unit["canReplaceRerollDie"] = true;
            var die = new JsonObject { ["id"] = "cover", ["name"] = "掩体", ["color"] = "gray", ["pool"] = "defense" };
            SetFaces(die, block: 1);
            package["dice"]!.AsArray().Add(die);
            package["effects"] = JsonNode.Parse("""
                [{"id":"defensive-rerolls","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["attack.roll"],"operations":[
                    {"type":"rerollDie","pool":"defense","count":1,"choose":"required"},
                    {"type":"rerollDie","pool":"defense","count":1,"choose":"required"}]}]
                """);
        });
        await using var attacker = new TableSession(app);
        await using var defender = new TableSession(app);
        await attacker.Join(room, "红方", "p1", token);
        await defender.Join(room, "蓝方", "p2", token);
        var source = await Deploy(attacker, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(defender, "p2-unit-1", "p2", 3, 1, token);
        await attacker.Apply(new { type = "activation.start", groupId = source.GroupId }, token);
        var attack = await attacker.Apply(Attack(source.Id, target.Id), token);
        Assert.Equal("p2", attack.Action.WaitingFor);
        var offered = await defender.View(view => view.Action.Choice?.Kind == "effect", token);
        Assert.DoesNotContain(offered.Action.Choice!.Options!, o => o.Id == "1:green");
        var result = await defender.Apply(Choose(offered, "1:cover"), token);
        Assert.NotEqual("p2", result.Action.WaitingFor);
        var replaced = Assert.Single(Assert.Single(result.Rolls).Dice, d => d.Pool == "defense");
        Assert.Equal("cover", replaced.DieId);
        Assert.True(replaced.Rerolled);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChosenAllyLimitsRerollsAndOnlySamePoolCanReplace(bool contributes)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var roomId = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            var units = package["units"]!.AsArray();
            var source = units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
            source["canReplaceRerollDie"] = true;
            source["attack"]!["dice"] = new JsonArray("strike", "strike");
            var ally = units.Single(unit => (string?)unit!["id"] == "p1-unit-2")!;
            ally["attributes"] = new JsonObject { ["strength"] = new JsonArray("green", contributes ? "strike" : "green") };
            package["effects"] = JsonNode.Parse("""
                [{"id":"ally-reroll","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1",
                    "attackScope":{"kind":"attacker","relation":"self"}},
                  "mode":"triggered","timing":["attack.roll"],
                  "operations":[{"type":"choose","choiceId":"helper","required":true,"prompt":"选择协助者",
                    "source":{"kind":"range","range":3,"relation":"ally","objectKind":"figure","excludeRef":"source.figure"}},
                    {"type":"rerollDie","pool":"attack","choose":"optional","countAttribute":"strength",
                     "attributeOwner":{"kind":"context","selector":"choice.helper"},"excludeDie":"green"}]}]
                """);
        });
        await using var attacker = new TableSession(app);
        await using var defender = new TableSession(app);
        await attacker.Join(roomId, "巡逻队", "p1", token);
        await defender.Join(roomId, "运输队", "p2", token);
        var patrol = await Deploy(attacker, "p1-unit-1", "p1", 1, 1, token);
        var helper = await Deploy(attacker, "p1-unit-2", "p1", 1, 2, token);
        var transport = await Deploy(defender, "p2-unit-1", "p2", 3, 1, token);
        await attacker.Apply(new { type = "activation.start", groupId = patrol.GroupId }, token);
        var cell = await attacker.Apply(Attack(patrol.Id, transport.Id), token);
        var view = await attacker.Apply(Choose(cell, "0"), token);
        if (view.Action.Choice?.Options?.Any(o => o.Id == helper.Id) == true)
            view = await attacker.Apply(Choose(view, helper.Id), token);
        if (contributes)
        {
            var options = view.Action.Choice!.Options!;
            Assert.Contains(options, o => o.Id == "0:green");
            Assert.DoesNotContain(options, o => o.Id == "0:guard");
            view = await attacker.Apply(Choose(view, "0:green"), token);
        }
        Assert.Equal("surge", view.Action.Choice?.Kind);
        var dice = Assert.Single(view.Rolls).Dice;
        Assert.Equal(contributes ? "green" : "strike", dice[0].DieId);
        Assert.Equal(contributes, dice[0].Rerolled);
        Assert.False(dice[1].Rerolled);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task AdjacentTaggedAllyOffersOptionalAttackReroll(bool tagged, bool reroll, bool isPrivate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var roomId = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            var units = package["units"]!.AsArray();
            units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!["tags"] = new JsonArray("Support");
            if (tagged)
                units.Single(unit => (string?)unit!["id"] == "p1-unit-2")!["tags"] = new JsonArray("Support");
            package["effects"] = JsonNode.Parse("""
                [{"id":"training-reroll","textZh":"稳住准星：可以重掷一颗骰子。","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1",
                    "attackScope":{"kind":"attacker","relation":"self"}},
                  "mode":"triggered","timing":["attack.roll"],
                  "conditions":{"type":"all","all":[
                    {"type":"hasTargets","target":{"kind":"adjacent","relation":"ally","anchor":"attack.attacker",
                      "objectKind":"figure","tags":["Support"],"excludeRef":"source.figure"}},
                    {"type":"compare","ref":"attack.rerollable.attack","operator":"gt","value":0}]},
                  "operations":[{"type":"rerollDie","pool":"attack","count":1,"choose":"optional"}]}]
                """);
            if (isPrivate)
                package["effects"]![0]!["visibility"] = "owner";
        });
        await using var attacker = new TableSession(app);
        await using var defender = new TableSession(app);
        await attacker.Join(roomId, "巡逻队", "p1", token);
        await defender.Join(roomId, "运输队", "p2", token);
        var patrol = await Deploy(attacker, "p1-unit-1", "p1", 1, 1, token);
        await Deploy(attacker, "p1-unit-2", "p1", 1, 2, token);
        var transport = await Deploy(defender, "p2-unit-1", "p2", 3, 1, token);
        await attacker.Apply(new { type = "activation.start", groupId = patrol.GroupId }, token);

        var cell = await attacker.Apply(Attack(patrol.Id, transport.Id), token);
        var view = await attacker.Apply(Choose(cell, "0"), token);
        if (tagged)
        {
            Assert.Equal(new[] { "0", "finish" }, view.Action.Choice!.Options!.Select(option => option.Id));
            var rollId = Assert.Single(view.Rolls).Id;
            Assert.Equal(rollId, view.Action.Choice.RollId);
            Assert.Equal("reroll", view.Action.Choice.Purpose);
            Assert.Equal(0, view.Action.Choice.Options![0].DieIndex);
            Assert.Null(view.Action.Choice.Options[1].DieIndex);
            Assert.Equal("稳住准星", view.Action.Choice.Source?.Ability);
            Assert.Equal(patrol.Label, view.Action.Choice.Source?.Label);
            // 选占格、选重掷和花电沿用同一个操作序号。先等防守方看到本次掷骰。
            var waiting = await defender.View(v => v.Rolls.Any(r => r.Id == rollId), token);
            Assert.Equal(isPrivate ? null : view.Action.Choice.Source, waiting.Action.Choice!.Source);
            Assert.Null(waiting.Action.Choice.Purpose);
            Assert.Null(waiting.Action.Choice.Options);
            view = await attacker.Apply(Choose(view, reroll ? "0" : "finish"), token);
            var other = await defender.View(v => v.ViewOrder > waiting.ViewOrder, token);
            foreach (var result in new[] { view, other })
            {
                var steps = Assert.Single(result.Rolls).Steps!;
                if (reroll)
                    Assert.Equal(isPrivate ? "效果重掷" : "稳住准星", Assert.Single(steps.Rerolls).Source);
                else
                    Assert.Empty(steps.Rerolls);
            }
        }
        Assert.Equal("surge", view.Action.Choice?.Kind);
        Assert.Equal(reroll ? 1 : 0,
            Assert.Single(Assert.Single(view.Rolls).Dice, die => die.Pool == "attack").RerollCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AttackDiceCanRerollAndTurnByCurrentIconCount(bool matchingDie)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var playerId = Guid.NewGuid().ToString();
        string roomId;
        int newFace;
        TableView offered;
        await using (var app = new TactableApp(storage.DataPath))
        {
            roomId = await CreateRoom(app, token, rerolls: 0, customize: package =>
            {
                var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p1-unit-1")!;
                unit["attack"]!["dice"] = new JsonArray("strike", "green");
                var dice = package["dice"]!.AsArray();
                var strike = dice.Single(item => (string?)item!["id"] == "strike")!;
                SetFaces(strike, damage: matchingDie ? 1 : 2, accuracy: 3);
                if (matchingDie)
                {
                    strike["faces"]![0]!["damage"] = 0;
                    strike["faces"]![0]!["surge"] = 1;
                }
                SetFaces(dice.Single(item => (string?)item!["id"] == "green")!, surge: 2, accuracy: 1);
                package["effects"] = JsonNode.Parse("""
                    [{"id":"practice-reroll","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                      "mode":"activated","timing":["attack.roll"],
                      "conditions":{"type":"compare","ref":"attack.rerollable.attack.attackIcons.1","operator":"gt","value":0},
                      "operations":[{"type":"rerollDie","pool":"attack","count":1,"attackIcons":1,"choose":"required"}]},
                     {"id":"practice-turn","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                      "mode":"triggered","timing":["attack.beforeSurges"],
                      "operations":[{"type":"chooseDieFace","pool":"attack","attackIcons":1,"choose":"optional"}]}]
                    """);
            });
            await using var attacker = new TableSession(app, playerId);
            await using var defender = new TableSession(app);
            await attacker.Join(roomId, "巡逻队", "p1", token);
            await defender.Join(roomId, "运输队", "p2", token);
            var patrol = await Deploy(attacker, "p1-unit-1", "p1", 1, 1, token);
            var transport = await Deploy(defender, "p2-unit-1", "p2", 3, 1, token);
            await attacker.Apply(new { type = "activation.start", groupId = patrol.GroupId }, token);
            var cell = await attacker.Apply(Attack(patrol.Id, transport.Id), token);
            var view = await attacker.Apply(Choose(cell, "0"), token);
            if (!matchingDie)
            {
                Assert.Equal("surge", view.Action.Choice?.Kind);
                Assert.All(Assert.Single(view.Rolls).Dice, die => Assert.False(die.Rerolled));
                return;
            }

            view = await attacker.Apply(Choose(view, "activate"), token);
            Assert.Equal(["0", "@skip"], view.Action.Choice!.Options!.Select(option => option.Id));
            var die = Assert.Single(Assert.Single(view.Rolls).Dice, item => item.DieId == "strike");
            Assert.True(die.Rerolled);
            newFace = die.Face == 0 ? 1 : 0;
            offered = await attacker.Apply(Choose(view, "0"), token);
            Assert.Equal(5, offered.Action.Choice!.Options!.Length);
            Assert.DoesNotContain(offered.Action.Choice.Options, option => option.Id == die.Face.ToString());
            Assert.Equal(Assert.Single(offered.Rolls).Id, offered.Action.Choice.RollId);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var restored = new TableSession(restarted, playerId);
        var current = await restored.Connect(roomId, "巡逻队", token);
        Assert.Equal(offered.Action.Choice!.Id, current.Action.Choice!.Id);
        Assert.Equal("setFace", current.Action.Choice.Purpose);
        Assert.All(current.Action.Choice.Options!, option => Assert.Equal("strike", option.DieId));
        var resolved = await restored.Apply(Choose(current, newFace.ToString()), token);
        Assert.Equal("surge", resolved.Action.Choice?.Kind);
        var roll = Assert.Single(resolved.Rolls);
        var turned = Assert.Single(roll.Dice, die => die.DieId == "strike");
        Assert.Equal(newFace, turned.Face);
        Assert.Equal(1, turned.RerollCount);
        Assert.Equal(newFace == 0 ? 0 : 1, roll.Tally!.Damage);
        Assert.Equal(newFace == 0 ? 3 : 2, roll.Tally.Surge);
        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Rolls);
        Assert.Equal(2, undone.Action.ActionsLeft);
    }

    [Fact]
    public async Task AttackCanChooseAnyDieFaceAndConsumeThatDieReroll()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var roomId = await CreateRoom(app, token, rerolls: 1, customize: package =>
        {
            var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p1-unit-1")!;
            unit["attack"]!["dice"] = new JsonArray("strike");
            var strike = package["dice"]!.AsArray().Single(item => (string?)item!["id"] == "strike")!;
            SetFaces(strike, accuracy: 3);
            strike["faces"]![5]!["damage"] = 2;
            package["effects"] = JsonNode.Parse("""
                [{"id":"practice-die-face","schemaVersion":1,
                  "source":{"kind":"unit","ref":"p1-unit-1"},"mode":"triggered",
                  "timing":["attack.roll"],
                  "operations":[{"type":"chooseDieFace","pool":"attack","choose":"required"}]}]
                """);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(roomId, "巡逻队", "p1", token);
        await opponent.Join(roomId, "运输队", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var defender = await Deploy(opponent, "p2-unit-1", "p2", 3, 1, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var view = await player.Apply(Attack(attacker.Id, defender.Id), token);
        view = await player.Apply(Choose(view, "0"), token);
        Assert.Equal(6, view.Action.Choice!.Options!.Length);
        view = await player.Apply(Choose(view, "5"), token);

        var roll = Assert.Single(view.Rolls);
        var die = Assert.Single(roll.Dice, item => item.Pool == "attack");
        Assert.Equal(5, die.Face);
        Assert.True(die.Rerolled);
        Assert.Equal(2, roll.Tally!.Damage);
        Assert.Null(view.Action.Choice);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task AttackRollFaceChoiceExcludesDiceAlreadyRerolled(int dieCount)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var roomId = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p1-unit-1")!;
            unit["attack"]!["dice"] = dieCount == 1
                ? new JsonArray("strike")
                : new JsonArray("strike", "green");
            package["effects"] = JsonNode.Parse("""
                [{"id":"practice-reroll","schemaVersion":1,
                  "source":{"kind":"unit","ref":"p1-unit-1"},"mode":"triggered",
                  "timing":["attack.roll"],
                  "operations":[{"type":"rerollDie","pool":"attack","count":1,"choose":"required"}]},
                 {"id":"practice-face","schemaVersion":1,
                  "source":{"kind":"unit","ref":"p1-unit-1"},"mode":"triggered",
                  "timing":["attack.roll"],
                  "operations":[{"type":"chooseDieFace","pool":"attack","choose":"optional"}]}]
                """);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(roomId, "红方", "p1", token);
        await opponent.Join(roomId, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 3, 1, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var view = await player.Apply(Attack(attacker.Id, target.Id), token);
        view = await player.Apply(Choose(view, "0"), token);
        view = await player.Apply(Choose(view, "0"), token);

        var roll = Assert.Single(view.Rolls);
        if (dieCount == 1)
        {
            Assert.Equal("surge", view.Action.Choice!.Kind);
            return;
        }

        Assert.Equal(["1", "@skip"], view.Action.Choice!.Options!.Select(option => option.Id));
    }

    [Fact]
    public async Task DefeatDropsCarriedTokenFromAnOccupiedCellAfterRestart()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var roomId = await CreateRoom(app, token, rerolls: 0);
        await using var attacker = new TableSession(app);
        await using var carrier = new TableSession(app);
        await attacker.Join(roomId, "巡逻队", "p1", token);
        await carrier.Join(roomId, "运输队", "p2", token);
        var patrol = await Deploy(attacker, "p1-unit-1", "p1", 1, 1, token);
        var transport = await Deploy(carrier, "p2-unit-1", "p2", 3, 1, token);
        var placed = await carrier.Apply(new { type = "token.place", label = "任务标记", x = 3, y = 1 }, token);
        var marker = Assert.Single(placed.Tokens, item => item.Label == "任务标记");
        await carrier.Apply(new { type = "activation.passTurn", seat = "p2", reason = "运输队先拾取标记" }, token);
        await carrier.Apply(new { type = "activation.start", groupId = transport.GroupId }, token);
        await carrier.Apply(new { type = "token.pickup", figureId = transport.Id, tokenId = marker.Id }, token);
        await carrier.Apply(new { type = "activation.end" }, token);
        await attacker.Apply(new { type = "activation.start", groupId = patrol.GroupId }, token);

        var selecting = await attacker.Apply(Attack(patrol.Id, transport.Id), token);
        var surges = await attacker.Apply(Choose(selecting, "0"), token);
        Assert.Equal("surge", surges.Action.Choice?.Kind);
        var surgeOption = Assert.Single(surges.Action.Choice!.Options!, option => option.Id == "0");
        Assert.Equal("花 1 点：穿透并眩晕", surgeOption.Label);
        Assert.Contains("使用 1，剩余", surgeOption.Preview);
        Assert.DoesNotContain("。，", surgeOption.Preview);
        Assert.Null(Assert.Single(surges.Action.Choice.Options!, option => option.Id == "finish").Preview);
        var adjusted = await attacker.Apply(Choose(surges, "0"), token);
        var waiting = await attacker.Apply(Choose(adjusted, "1"), token);
        Assert.Equal(new ChoiceView(2) { RollId = Assert.Single(waiting.Rolls).Id }, waiting.Action.Choice);
        Assert.Equal("p2", waiting.Action.WaitingFor);

        await using var restarted = new TactableApp(app.DataPath);
        await using var restored = new TableSession(restarted, carrier.PlayerId);
        var resumed = await restored.Connect(roomId, "运输队", token);
        Assert.Equal(waiting.Seq, resumed.Seq);
        Assert.Equal("token.chooseDropCell", resumed.Action.Choice?.Kind);
        Assert.Equal(new[] { "第 2 行第 4 列", "第 2 行第 5 列" },
            resumed.Action.Choice!.Options!.Select(option => option.Label));
        var dropped = await restored.Apply(Choose(resumed, "1"), token);
        Assert.Null(dropped.Action.Choice);
        Assert.Equal(resumed.Seq, dropped.Seq);
        Assert.True(dropped.Figures.Single(figure => figure.Id == transport.Id).Defeated);
        var attack = dropped.Log.Where(row => row.Seq == dropped.Seq).ToList();
        var hit = attack.FindIndex(row => row.Kind == "attack.result");
        Assert.True(hit > 0);
        Assert.Equal("attack.primary", attack[hit - 1].Kind);
        Assert.Equal(attack[hit].RollId, attack[hit - 1].RollId);
        var droppedMarker = Assert.Single(dropped.Tokens, item => item.Id == marker.Id);
        Assert.Equal((4, 1), (droppedMarker.X, droppedMarker.Y));

        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.False(undone.Figures.Single(figure => figure.Id == transport.Id).Defeated);
        var stored = Assert.Single(restarted.Services.GetRequiredService<RoomStore>().LoadActive(), room => room.RoomId == roomId);
        Assert.Equal(transport.Id, stored.Board.Interaction.Carriers[marker.Id]);
    }

    [Fact]
    public async Task SelectedCellRerollsSurgesAndDefeatSurviveRestartAndUndoTogether()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var playerId = Guid.NewGuid().ToString();
        string roomId;
        string attacker;
        string defender;
        TableView rolled;
        TableView before;
        var stages = new List<string>();

        await using (var app = new TactableApp(storage.DataPath))
        {
            ObserveStages(app, stages);
            roomId = await CreateRoom(app, token);
            await using var player = new TableSession(app, playerId);
            await using var opponent = new TableSession(app);
            await player.Join(roomId, "巡逻队", "p1", token);
            await opponent.Join(roomId, "运输队", "p2", token);
            var attackFigure = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
            var targetFigure = await Deploy(opponent, "p2-unit-1", "p2", 3, 1, token);
            await Deploy(player, "p1-unit-1", "p1", 1, 2, token);
            attacker = attackFigure.Id;
            defender = targetFigure.Id;
            await player.Apply(new { type = "activation.start", groupId = attackFigure.GroupId }, token);
            before = await player.Apply(new { type = "figure.adjust", figureId = attacker, damage = 1,
                conditionsAdd = new[] { "focus" } }, token);

            var selecting = await player.Apply(Attack(attacker, defender), token);
            var choice = Assert.IsType<ChoiceView>(selecting.Action.Choice);
            Assert.Equal("attack.cell", choice.Kind);
            Assert.StartsWith("第 2 行第 4 列，相距", choice.Options![0].Label);
            Assert.StartsWith("第 2 行第 5 列，相距", choice.Options[1].Label);
            Assert.Equal(2, choice.OptionCount);
            Assert.Equal(1, selecting.Action.ActionsLeft);
            Assert.Empty(selecting.Rolls);
            Assert.Empty(stages);
            var waiting = await opponent.View(view => view.Seq == selecting.Seq, token);
            Assert.Equal(new ChoiceView(2) { Attack = new(attacker, new("figure", defender), null, null), WaitText = "选目标占格" }, waiting.Action.Choice);
            Assert.Equal("p1", waiting.Action.WaitingFor);
            Assert.Equal("这个待选由另一方选择",
                (await opponent.Do(Choose(selecting, "1"), token)).Error);

            rolled = await player.Apply(Choose(selecting, "1"), token);
            var roll = Assert.Single(rolled.Rolls);
            Assert.True(roll.Automatic);
            Assert.Equal(new Cell(4, 1), roll.TargetCell);
            Assert.Equal(3, roll.Measure!.Distance);
            Assert.Equal(new[] { "strike", "green", "guard" }, roll.Dice.Select(die => die.DieId));
            var pending = Assert.IsType<AttackSteps>(roll.Steps);
            Assert.Equal(new DieSource(1, "专注"), Assert.Single(pending.AttackSources));
            Assert.Equal(3, pending.Accuracy.Need);
            Assert.Empty(pending.Rerolls);
            Assert.Equal(pending.Target!.Before, pending.Target.After);
            Assert.All(roll.Dice, die => Assert.InRange(die.Face, 0, 5));
            Assert.Null(roll.Seed);
            Assert.Contains(rolled.Log, entry => entry.Text.Contains("攻击骰") && entry.Text.Contains("伤害"));
            Assert.Contains("focus", rolled.Figures.Single(figure => figure.Id == attacker).Conditions);
            Assert.Equal(new[] { RuleTiming.AttackDeclare, RuleTiming.AttackRoll }, stages);
            Assert.Equal("attack.reroll", rolled.Action.Choice!.Kind);

            await using var reconnected = new TableSession(app, playerId);
            var reconnect = await reconnected.Connect(roomId, "巡逻队", token);
            Assert.Equal(rolled.Action.Choice.Id, reconnect.Action.Choice!.Id);
            Assert.Equal(roll.Dice, Assert.Single(reconnect.Rolls).Dice);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        ObserveStages(restarted, stages);
        await using var restored = new TableSession(restarted, playerId);
        var current = await restored.Connect(roomId, "巡逻队", token);
        Assert.Equal(rolled.Action.Choice!.Id, current.Action.Choice!.Id);
        Assert.Equal(Assert.Single(rolled.Rolls).Dice, Assert.Single(current.Rolls).Dice);
        Assert.Equal(Assert.Single(rolled.Rolls).Steps!.AttackSources, Assert.Single(current.Rolls).Steps!.AttackSources);
        current = await restored.Apply(Choose(current, "0"), token);
        Assert.DoesNotContain(RuleTiming.AfterAction, stages);
        Assert.Equal(1, Assert.Single(current.Rolls).Dice[0].RerollCount);
        Assert.DoesNotContain(current.Action.Choice!.Options!, option => option.Id == "0");
        Assert.Equal("这个待选没有该选项", (await restored.Do(Choose(current, "0"), token)).Error);

        current = await restored.Apply(Choose(current, "finish"), token);
        Assert.Equal("surge", current.Action.Choice!.Kind);
        Assert.DoesNotContain(RuleTiming.AfterAction, stages);
        var restoredSurge = Assert.Single(current.Action.Choice.Options!, option => option.Id == "0");
        Assert.Equal("花 1 点：穿透并眩晕", restoredSurge.Label);
        Assert.Contains("使用 1，剩余 1。", restoredSurge.Preview);
        current = await restored.Apply(Choose(current, "0"), token);
        Assert.DoesNotContain(current.Action.Choice!.Options!, option => option.Id == "0");
        current = await restored.Apply(Choose(current, "1"), token);
        Assert.Null(current.Action.Choice);
        Assert.Equal(rolled.Seq, current.Seq);
        Assert.Equal(new[] { RuleTiming.AttackDeclare, RuleTiming.AttackRoll, RuleTiming.FigureDefeated,
            RuleTiming.AttackAfter, RuleTiming.AfterAction }, stages);
        Assert.Equal(1, current.Action.ActionsLeft);

        var completed = Assert.Single(current.Rolls);
        Assert.True(completed.Applied);
        Assert.Null(completed.Seed);
        Assert.True(completed.Tally!.Hit);
        Assert.Equal(3, completed.Tally.NetDamage);
        var steps = Assert.IsType<AttackSteps>(completed.Steps);
        var rerolled = Assert.Single(steps.Rerolls);
        Assert.Equal(0, rerolled.DieIndex);
        Assert.Equal("p1", rerolled.Seat);
        Assert.Equal(Assert.Single(rolled.Rolls).Dice[0].Face, rerolled.FromFace);
        Assert.Equal(completed.Dice[0].Face, rerolled.ToFace);
        Assert.Equal(completed.Tally.Accuracy, steps.Accuracy.Total);
        Assert.Equal(completed.Tally.NetDamage, steps.Damage.Net);
        Assert.Equal(completed.Tally.NetSurge, steps.Surge.Left);
        Assert.Equal(2, steps.Surge.Spent);
        Assert.Equal(2, steps.SurgesSpent.Sum(s => s.Cost));
        Assert.True(steps.Target!.Defeated);
        Assert.Equal(0, steps.Target.After);
        Assert.Equal("defeated", steps.TargetOutcome);
        var conclusion = Assert.Single(current.Log, line => line.Kind == "attack.result");
        Assert.Equal(completed.Id, conclusion.RollId);
        Assert.NotNull(conclusion.Summary);
        Assert.StartsWith(completed.Label, conclusion.Summary);
        Assert.Contains("攻击", completed.Label);
        Assert.Contains(completed.TargetLabel!, completed.Label);
        Assert.Contains("命中", conclusion.Summary);
        Assert.Contains("生命3→0", conclusion.Summary);
        Assert.Contains("电2→0", conclusion.Summary);
        var firstRoll = rolled.Log.First(line => line.RollId == completed.Id);
        Assert.NotNull(firstRoll.Order);
        Assert.True(firstRoll.Order < Assert.Single(current.Log, line => line.Kind == "attack.result").Order);
        Assert.Equal(completed.Id, Assert.Single(current.Log, line => line.Kind == "attack.primary").RollId);

        Assert.Contains(steps.Conditions, c => c == new StepCondition(attacker, "focus", "removed"));
        Assert.Equal(2, completed.Modifiers.SurgeSpent);
        Assert.Contains(completed.AttackDetails!, line => line.Contains("花费 2，剩余 0"));
        Assert.Equal(2, completed.AttackDetails!.Count(line => line.StartsWith("花 1 点电")));
        var sources = Assert.Single(completed.AttackDetails!, line => line.Contains("攻击骰电"));
        Assert.Contains("防御骰抗电", sources);
        Assert.DoesNotContain("修正  ", sources);
        Assert.Contains(completed.AttackDetails!, line => line.Contains("格挡") && line.Contains("结算 3 点伤害"));
        Assert.Contains(current.Log, entry => entry.Text.Contains(completed.AttackDetails![^1]));
        Assert.True(current.Figures.Single(figure => figure.Id == defender).Defeated);
        Assert.Equal(0, current.Figures.Single(figure => figure.Id == attacker).Damage);
        var currentAttacker = current.Figures.Single(figure => figure.Id == attacker);
        Assert.DoesNotContain("focus", currentAttacker.Conditions);
        Assert.Contains(current.Log, entry => entry.Text.Contains($"{currentAttacker.Label}（第 1 组）弃置专注"));
        Assert.DoesNotContain(current.Log, entry => entry.Text.Contains("获得 眩晕"));
        Assert.Equal("自动攻击由规则批次结算",
            (await restored.Do(new { type = "attack.apply", rollId = completed.Id }, token)).Error);

        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Rolls);
        Assert.DoesNotContain(undone.Log, entry => !entry.Undone && entry.Text.Contains("主目标实际受到"));
        await using var afterUndo = new TableSession(restarted, playerId);
        var reopened = await afterUndo.Connect(roomId, "巡逻队", token);
        Assert.Equal(current.Seq, Assert.Single(reopened.Log, line => line.Kind == "undo").UndoneSeq);
        var oldResult = Assert.Single(reopened.Log, line => line.Kind == "attack.result");
        Assert.True(oldResult.Undone);
        Assert.Equal(conclusion.Summary, oldResult.Summary);
        Assert.Null(oldResult.RollId);
        Assert.Equal(before.Figures.Select(figure => (figure.Id, figure.Damage, figure.Defeated, figure.X, figure.Y)),
            undone.Figures.Select(figure => (figure.Id, figure.Damage, figure.Defeated, figure.X, figure.Y)));
        Assert.Contains("focus", undone.Figures.Single(figure => figure.Id == attacker).Conditions);
        Assert.Null(undone.Action.Choice);
        Assert.Equal(2, undone.Action.ActionsLeft);
    }

    [Fact]
    public async Task AttackDiscardsLateHiddenButKeepsDefenderHiddenAndReappliedFocus()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var roomId = await CreateRoom(app, token, accuracy: 5, testConditionId: "hidden");
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(roomId, "步兵", "p1", token);
        await opponent.Join(roomId, "守卫", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var defender = await Deploy(opponent, "p2-unit-1", "p2", 3, 1, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        await player.Apply(new { type = "figure.adjust", figureId = attacker.Id, conditionsAdd = new[] { "focus" } }, token);
        await opponent.Apply(new { type = "figure.adjust", figureId = defender.Id, conditionsAdd = new[] { "hidden" } }, token);

        app.Services.GetRequiredService<RuleHooks>().Register(RuleTiming.AttackRoll, RuleHookScope.Mission, 0,
            "test.change-conditions", (rules, _) =>
            {
                FigureDamage.RemoveCondition(rules, attacker.Id, "focus");
                FigureDamage.AddCondition(rules, attacker.Id, "focus");
                FigureDamage.AddCondition(rules, attacker.Id, "hidden");
            });

        var current = await player.Apply(Attack(attacker.Id, defender.Id), token);
        current = await player.Apply(Choose(current, "0"), token);
        current = await player.Apply(Choose(current, "finish"), token);
        Assert.Equal("surge", current.Action.Choice?.Kind);
        var rolled = Assert.Single(current.Rolls);
        Assert.Single(rolled.Dice, die => die.DieId == "green");
        Assert.Equal(1, rolled.Modifiers.Surge);
        Assert.Equal(-2, rolled.Modifiers.Accuracy);

        current = await player.Apply(Choose(current, "finish"), token);
        Assert.True(Assert.Single(current.Rolls).Applied);
        Assert.Equal(new[] { "focus" }, current.Figures.Single(figure => figure.Id == attacker.Id).Conditions);
        Assert.Equal(new[] { "hidden" }, current.Figures.Single(figure => figure.Id == defender.Id).Conditions);

        var undone = await player.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Rolls);
        Assert.Equal(new[] { "focus" }, undone.Figures.Single(figure => figure.Id == attacker.Id).Conditions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InsufficientAccuracyAndDodgeLeaveDefenderUntouched(bool dodge)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var roomId = await CreateRoom(app, token, dodge ? 8 : 0, dodge ? 1 : 0, 0);
        await using var player = new TableSession(app);
        await using var enemy = new TableSession(app);
        await player.Join(roomId, "巡逻队", "p1", token);
        await enemy.Join(roomId, "运输队", "p2", token);
        var attacking = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var attacker = attacking.Id;
        var defender = (await Deploy(enemy, "p2-unit-1", "p2", 3, 1, token)).Id;
        await player.Apply(new { type = "activation.start", groupId = attacking.GroupId }, token);
        var declaration = await player.Apply(Attack(attacker, defender), token);
        var current = await player.Apply(Choose(declaration, "0"), token);
        current = await player.Apply(Choose(current, "0"), token);
        current = await player.Apply(Choose(current, "1"), token);
        var roll = Assert.Single(current.Rolls);
        Assert.True(roll.Applied);
        Assert.False(roll.Tally!.Hit);
        Assert.Equal(0, roll.Tally.NetDamage);
        Assert.Contains(roll.AttackDetails!, line => line.Contains(dodge ? "未命中（大防御）" : "未命中（掷出距离 0"));
        Assert.Equal("主目标实际受到 0 点伤害。", roll.AttackDetails![^1]);
        Assert.Equal(0, current.Figures.Single(figure => figure.Id == defender).Damage);
        Assert.Empty(current.Figures.Single(figure => figure.Id == defender).Conditions);
        Assert.Contains(current.Log, entry => entry.Text.Contains(dodge ? "大防御" : "掷出距离 0"));
    }

    [Theory]
    [InlineData("stunned")]
    [InlineData("stun")]
    [InlineData("眩晕")]
    public async Task IllegalDeclarationsKeepManualRollsUsable(string conditionId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var roomId = await CreateRoom(app, token, melee: true, testConditionId: conditionId);
        await using var player = new TableSession(app);
        await using var enemy = new TableSession(app);
        await player.Join(roomId, "巡逻队", "p1", token);
        await enemy.Join(roomId, "运输队", "p2", token);
        var attacking = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var attacker = attacking.Id;
        var defender = (await Deploy(enemy, "p2-unit-1", "p2", 3, 1, token)).Id;

        Assert.Equal("请先开始激活", (await player.Do(Attack(attacker, defender), token)).Error);
        var active = await player.Apply(new { type = "activation.start", groupId = attacking.GroupId }, token);
        Assert.Equal("近战范围内没有敌人，最近的相距 2 格", active.Action.Available.Single(item => item.Type == "attack").Reason);
        Assert.Equal("当前轮到对方", (await enemy.Do(Attack(attacker, defender), token)).Error);
        Assert.Equal("不能攻击自己", (await player.Do(Attack(attacker, attacker), token)).Error);
        Assert.Equal("目标不相邻，先靠近再攻击", (await player.Do(Attack(attacker, defender), token)).Error);
        var stunned = await player.Apply(new { type = "figure.adjust", figureId = attacker, conditionsAdd = new[] { conditionId } }, token);
        var attack = stunned.Action.Available.Single(item => item.Type == "attack");
        Assert.False(attack.Enabled);
        Assert.Equal("眩晕时不能攻击，先解除眩晕", attack.Reason);
        var move = stunned.Action.Available.Single(item => item.Type == "move");
        Assert.False(move.Enabled);
        Assert.Equal("眩晕不能主动离格", move.Reason);
        Assert.Equal("眩晕时不能攻击，先解除眩晕", (await player.Do(Attack(attacker, defender), token)).Error);
        Assert.Equal(2, stunned.Action.ActionsLeft);
        var discard = stunned.Action.Available.Single(item => item.Type == "figure.conditionDiscard");
        Assert.True(discard.Enabled);
        Assert.Equal(conditionId, Assert.Single(discard.TargetIds!));
        var cleared = await player.Apply(new { type = "figure.conditionDiscard", figureId = attacker, conditionId }, token);
        Assert.Equal(1, cleared.Action.ActionsLeft);
        Assert.Contains(cleared.Action.Available, item => item.Type == "move" && item.Enabled);
        Assert.DoesNotContain(cleared.Action.Available, item => item.Type == "figure.conditionDiscard");

        var legacy = await player.Apply(new { type = "dice.roll", dice = new[] { "strike" } }, token);
        Assert.False(Assert.Single(legacy.Rolls).Automatic);
        Assert.Null(legacy.Action.Choice);
        Assert.Null(legacy.Rolls[0].TargetCell);
        Assert.Null(legacy.Rolls[0].Seed);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task LethalAttackDropsCarriedTokenAndWoundsOrRemovesFigure(bool isHero, bool alreadyWounded)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var units = package["units"]!.AsArray();
        var attackerDef = units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
        attackerDef["attack"] = JsonNode.Parse("""{"type":"ranged","dice":["strike"]}""");
        var defenderDef = units.Single(unit => (string?)unit!["id"] == (isHero ? "p2-unit-3" : "p2-unit-1"))!;
        defenderDef["health"] = 3;
        defenderDef["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
        defenderDef["defense"] = new JsonArray();
        if (isHero)
            defenderDef["wounded"] = JsonNode.Parse("""{"health":2}""");
        var strike = package["dice"]!.AsArray().Single(die => (string?)die!["id"] == "strike")!;
        SetFaces(strike, damage: 3, accuracy: 3);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        var defeats = new List<FigureDefeatEvent>();
        var sourceIds = new List<string?>();
        var sourceOwners = new List<string?>();
        var hooks = app.Services.GetRequiredService<RuleHooks>();
        hooks.Register(RuleTiming.FigureDefeated, RuleHookScope.Mission, 0, "test.defeat", (rules, trigger) =>
        {
            defeats.Add(trigger.Data!.Value.Deserialize<FigureDefeatEvent>(Database.Json)!);
            var values = EffectRuntime.ReadWindow(rules, trigger).Values!;
            sourceIds.Add(EffectRuntime.Text(values["defeat.source"]));
            sourceOwners.Add(EffectRuntime.Text(values["defeat.source.owner"]));
        });

        await using var heroes = new TableSession(app);
        await using var commander = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, heroes.PlayerId, token);
        var initial = await heroes.Connect(roomId, "运输队", token);
        await commander.Join(roomId, "巡逻队", "p1", token);
        var attacker = await Deploy(commander, "p1-unit-1", "p1", 2, 1, token);
        var defender = isHero ? initial.Figures.First(figure => figure.Owner == "p2")
            : await Deploy(heroes, "p2-unit-1", "p2", 3, 1, token);
        if (isHero)
            await heroes.Apply(new { type = "figure.move", figureId = defender.Id, x = 3, y = 1, reason = "布置测试棋子" }, token);
        if (alreadyWounded)
            await heroes.Apply(new { type = "figure.adjust", figureId = defender.Id, flags = new { wounded = true } }, token);
        await heroes.Apply(new { type = "figure.adjust", figureId = defender.Id, conditionsAdd = new[] { "bleed" } }, token);
        var placed = await heroes.Apply(new { type = "token.place", label = "任务标记", x = 3, y = 2 }, token);
        var marker = Assert.Single(placed.Tokens, item => item.Label == "任务标记");
        await heroes.Apply(new { type = "activation.start", groupId = defender.GroupId }, token);
        await heroes.Apply(new { type = "token.pickup", figureId = defender.Id, tokenId = marker.Id }, token);
        await heroes.Apply(new { type = "activation.end" }, token);
        await commander.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var settled = await commander.Apply(Attack(attacker.Id, defender.Id), token);
        Assert.True(Assert.Single(settled.Rolls).Applied);
        Assert.Null(settled.PendingDefeat);
        var target = settled.Figures.Single(figure => figure.Id == defender.Id);
        var remainsOnMap = isHero && !alreadyWounded;
        Assert.Equal(remainsOnMap ? "wounded" : alreadyWounded ? "withdrawn" : "defeated",
            Assert.Single(settled.Rolls).Steps!.TargetOutcome);
        Assert.Equal(0, target.Damage);
        Assert.Equal(isHero, target.IsWounded);
        Assert.Equal(alreadyWounded, target.IsWithdrawn);
        Assert.Equal(!remainsOnMap, target.Defeated);
        if (remainsOnMap)
        {
            Assert.Equal(2, target.Health);
            Assert.Equal(3, target.X);
        }
        else
        {
            Assert.Null(target.X);
            Assert.Null(target.Y);
            Assert.Empty(target.Conditions);
        }
        var defeat = Assert.Single(defeats);
        Assert.Equal(defender.Id, defeat.FigureId);
        Assert.Equal(attacker.Id, defeat.SourceFigureId);
        Assert.Equal(attacker.Id, Assert.Single(sourceIds));
        Assert.Equal("p1", Assert.Single(sourceOwners));
        var kind = alreadyWounded ? FigureDefeatKind.Withdrawn
            : isHero ? FigureDefeatKind.Wounded : FigureDefeatKind.Defeated;
        Assert.Equal(kind, defeat.Kind);
        Assert.Equal(new Cell(3, 1), defeat.TokenDropOrigin);
        var dropped = Assert.Single(settled.Tokens, item => item.Id == marker.Id);
        Assert.Equal((3, 1), (dropped.X, dropped.Y));
        var stored = Assert.Single(app.Services.GetRequiredService<RoomStore>().LoadActive(), room => room.RoomId == roomId);
        Assert.DoesNotContain(marker.Id, stored.Board.Interaction.Carriers.Keys);
        Assert.Contains(settled.Log, entry => entry.Seq == settled.Seq && entry.Text.Contains("任务标记 落地"));

        await commander.Apply(new { type = "undo" }, token);
        var restored = Assert.Single(app.Services.GetRequiredService<RoomStore>().LoadActive(), room => room.RoomId == roomId);
        Assert.Equal(defender.Id, restored.Board.Interaction.Carriers[marker.Id]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task HiddenTokenAttackOnlyProjectsToTheCommander(int rerolls)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var hidden = package["scenarios"]![0]!["tokens"]![0]!;
        hidden["audience"] = "p1";
        hidden["attackable"] = JsonNode.Parse("""{"health":4}""");
        var unit = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
        unit["attack"]!["dice"] = new JsonArray("strike");
        unit["attack"]!["rerolls"] = rerolls;
        var strike = package["dice"]!.AsArray().Single(die => (string?)die!["id"] == "strike")!;
        SetFaces(strike, damage: 2, accuracy: 3);
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        await using var hero = new TableSession(app);
        await using var commander = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(roomId, "运输队", token);
        var view = await commander.Join(roomId, "巡逻队", "p1", token);
        var target = new { kind = "token", id = view.Tokens[0].Id };
        var attacker = await Deploy(commander, "p1-unit-1", "p1", 5, 1, token);
        var defender = await Deploy(hero, "p2-unit-1", "p2", 6, 2, token);

        view = await hero.Apply(new { type = "activation.start", groupId = defender.GroupId }, token);
        Assert.DoesNotContain(target.id, view.Action.Available.Single(item => item.Type == "attack").TargetIds!);
        Assert.Equal("找不到标记物", (await hero.Do(new
        {
            type = "attack.declare", attackerFigureId = defender.Id, target
        }, token)).Error);
        await hero.Apply(new { type = "activation.end" }, token);
        view = await commander.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        Assert.Contains(target.id, view.Action.Available.Single(item => item.Type == "attack").TargetIds!);
        view = await commander.Apply(new { type = "attack.declare", attackerFigureId = attacker.Id, target }, token);
        if (rerolls > 0)
        {
            Assert.Equal("attack.reroll", view.Action.Choice?.Kind);
            Assert.Equal(2, Assert.Single(view.Rolls).Estimate!.NetDamage);
            var waiting = await hero.View(update => update.Seq == view.Seq, token);
            Assert.Empty(waiting.Rolls);
            Assert.DoesNotContain(waiting.Tokens, item => item.Id == target.id);
            view = await commander.Apply(Choose(view, "finish"), token);
        }
        Assert.Equal(2, view.Tokens.Single(item => item.Id == target.id).Damage);
        var roll = Assert.Single(view.Rolls);
        Assert.Equal(target.id, roll.Target!.Id);
        Assert.Equal("主目标实际受到 2 点伤害。", roll.AttackDetails![^1]);
        var projected = await hero.View(update => update.Seq == view.Seq, token);
        Assert.Empty(projected.Rolls);
        Assert.DoesNotContain(projected.Tokens, item => item.Id == target.id);
        if (rerolls == 0)
            Assert.DoesNotContain(projected.Log, item => item.Seq == view.Seq);
        else
        {
            // 回答待选会留下通用记录，不能附带私有骰卡或目标。
            var entry = Assert.Single(projected.Log, item => item.Seq == view.Seq);
            Assert.Equal("守卫 完成规则选择", entry.Text);
            Assert.Null(entry.RollId);
            Assert.True(string.IsNullOrEmpty(entry.Summary));
        }
    }

    [Theory]
    [InlineData(2, 2)]
    [InlineData(3, 1)]
    public async Task StoryGroupBlockBonusAppliesOnlyToConfiguredGroup(int targetX, int expectedBlock)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        scenario["script"]!["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"armored","unitDefId":"p1-unit-1","seat":"p1","cells":[[2,1]],"stats":{"blockBonus":1}},
             {"ref":"ordinary","unitDefId":"p1-unit-1","seat":"p1","cells":[[3,1]]}]
            """);
        scenario["attackOverrides"] = JsonNode.Parse("""
            [{"unitDefId":"p2-unit-3","unarmed":true,"attack":{"type":"melee","dice":["strike","green"]}}]
            """);
        var guard = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
        guard["defense"] = new JsonArray("guard");
        guard["health"] = 8;
        guard["figures"] = 1;
        var dice = package["dice"]!.AsArray();
        SetFaces(dice.Single(die => (string?)die!["id"] == "strike")!, damage: 2);
        var secondDie = new JsonObject { ["id"] = "green", ["name"] = "绿骰", ["color"] = "green", ["pool"] = "attack" };
        SetFaces(secondDie, damage: 2);
        dice.Add(secondDie);
        SetFaces(dice.Single(die => (string?)die!["id"] == "guard")!, block: 1);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var commander = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(roomId, "运输队", token);
        await commander.Join(roomId, "守卫", "p1", token);
        var attacker = initial.Figures.First(figure => figure.UnitDefId == "p2-unit-3" && figure.X is not null);
        var target = Assert.Single(initial.Figures, figure => figure.Owner == "p1" && figure.X == targetX);
        await hero.Apply(new { type = "figure.move", figureId = attacker.Id, x = targetX, y = 2, reason = "布置测试棋子" }, token);
        await hero.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var resolved = await hero.Apply(Attack(attacker.Id, target.Id), token);
        Assert.Equal(expectedBlock, Assert.Single(resolved.Rolls).Tally!.Block);
        Assert.Equal(4 - expectedBlock, Assert.Single(resolved.Figures, figure => figure.Id == target.Id).Damage);
    }

    [Theory]
    [InlineData(0, false, false, 1)]
    [InlineData(2, false, false, 2)]
    [InlineData(2, true, false, 3)]
    [InlineData(2, false, true, 3)]
    [InlineData(1, false, false, 1, true, false)]
    [InlineData(1, false, false, 2, true, true)]
    [InlineData(2, false, false, 2, true, true)]
    public async Task ObjectAttackUsesAllowedSeatsAndAutomaticDefense(int guards, bool useDefenseDie, bool perFigure, int block,
        bool onTarget = false, bool includeSameSpace = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        var tokens = scenario["tokens"]!.AsArray();
        var original = tokens[0]!;
        original["faceUp"] = true;
        original["x"] = 6;
        original["y"] = 1;
        original["defId"] = "console";
        package["tokens"]!.AsArray().Add(JsonNode.Parse("""{"id":"console","name":"控制台"}"""));
        original["attackable"] = JsonNode.Parse("""
            {"health":4,"attackerSeats":["p2"],"defense":{"block":1,"adjacentBlock":{"seat":"p1","block":1}}}
            """);
        if (includeSameSpace)
            original["attackable"]!["defense"]!["adjacentBlock"]!["includeSameSpace"] = true;
        if (perFigure)
            original["attackable"]!["defense"]!["adjacentBlock"]!["perFigure"] = true;
        if (useDefenseDie)
            original["attackable"]!["defense"]!["dice"] = new JsonArray("guard");
        tokens[1]!["attackable"] = JsonNode.Parse("""{"health":4}""");
        tokens[1]!["x"] = 3;
        tokens[1]!["y"] = 2;

        scenario["script"]!["events"] = JsonNode.Parse("""
            [{"id":"harden","name":"加固控制台","when":{"type":"manual"},"mode":"manual",
              "hint":{"text":"加固"},"actions":[{"type":"object.set","target":{"kind":"token","ref":"crate"},
              "attackable":{"health":7}}]}]
            """);
        foreach (var unit in package["units"]!.AsArray().Where(unit => (string?)unit!["id"] is "p1-unit-1" or "p2-unit-1"))
            unit!["attack"]!["dice"] = new JsonArray("strike");
        var dice = package["dice"]!.AsArray();
        SetFaces(dice.Single(die => (string?)die!["id"] == "strike")!, damage: 4, accuracy: 8);
        SetFaces(dice.Single(die => (string?)die!["id"] == "guard")!, block: 1);
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        await using var hero = new TableSession(app);
        await using var commander = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(roomId, "运输队", token);
        var view = await commander.Join(roomId, "巡逻队", "p1", token);
        var console = Assert.Single(view.Tokens, item => item.Label == "控制台");
        var target = new { kind = "token", id = console.Id };
        Assert.Null(console.AttackRules);

        view = await commander.Apply(new { type = "story.trigger", eventId = "harden" }, token);
        Assert.Equal(7, view.Tokens.Single(item => item.Id == target.id).Health);
        var stored = Assert.Single(app.Services.GetRequiredService<RoomStore>().LoadActive(), room => room.RoomId == roomId);
        Assert.Equal(new[] { "p2" }, stored.Board.Tokens.Single(item => item.Id == target.id).AttackRules!.AttackerSeats);
        var attacker = await Deploy(hero, "p2-unit-1", "p2", 6, 2, token);
        var opponent = await Deploy(commander, "p1-unit-1", "p1", onTarget ? 6 : guards == 0 ? 3 : 5, 1, token);
        if (guards > 1)
            await Deploy(commander, "p1-unit-1", "p1", 7, 1, token);

        view = await hero.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        Assert.Contains(target.id, view.Action.Available.Single(item => item.Type == "attack").TargetIds!);
        var declared = await hero.Apply(new { type = "attack.declare", attackerFigureId = attacker.Id }, token);
        var choice = Assert.IsType<ChoiceView>(declared.Action.Choice);
        var option = Assert.Single(choice.Options!, item => item.Label.StartsWith("控制台"));
        await using var reconnected = new TableSession(app, hero.PlayerId);
        var waiting = await reconnected.Connect(roomId, "运输队", token);
        Assert.Equal(choice.Id, waiting.Action.Choice!.Id);
        view = await reconnected.Apply(Choose(waiting, option.Id), token);
        var roll = Assert.Single(view.Rolls);
        Assert.Equal(block, roll.Tally!.Block);
        Assert.Equal(useDefenseDie ? 1 : 0, roll.Dice.Count(die => die.Pool == "defense"));
        Assert.Equal(4 - block, roll.Tally.NetDamage);
        Assert.Equal(4 - block, view.Tokens.Single(item => item.Id == target.id).Damage);

        view = await reconnected.Apply(new { type = "undo" }, token);
        Assert.Empty(view.Rolls);
        Assert.Equal(0, view.Tokens.Single(item => item.Id == target.id).Damage);
        await reconnected.Apply(new { type = "activation.end" }, token);

        view = await commander.Apply(new { type = "activation.start", groupId = opponent.GroupId }, token);
        Assert.DoesNotContain(target.id, view.Action.Available.Single(item => item.Type == "attack").TargetIds!);
        Assert.Equal("该阵营不能攻击此物件", (await commander.Do(new
        {
            type = "attack.declare", attackerFigureId = opponent.Id, target
        }, token)).Error);
        Assert.Equal("该阵营不能攻击此物件", (await commander.Do(new
        {
            type = "attack.roll", attackerFigureId = opponent.Id, target,
            attackDice = new[] { "strike" }, defenseDice = Array.Empty<string>()
        }, token)).Error);
        view = await commander.Apply(new { type = "attack.declare", attackerFigureId = opponent.Id }, token);
        var choices = Assert.IsType<ChoiceView>(view.Action.Choice);
        Assert.DoesNotContain(choices.Options!, item => item.Label.StartsWith("控制台"));
        Assert.Equal(0, view.Tokens.Single(item => item.Id == target.id).Damage);
    }

    [Fact]
    public async Task AutomaticAttackRollsDefenseDieFromScriptedDoorLock()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["doors"] = JsonNode.Parse("""
            [{"id":"north","edgeIds":["v:6,4"],"name":"北门"}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"lock","name":"锁上北门","when":{"type":"manual"},"mode":"manual",
              "hint":{"text":"锁门"},"actions":[
                {"type":"door.set","doorId":"north","state":"closed"},
                {"type":"object.set","target":{"kind":"door","doorId":"north"},"locked":true,
                 "attackable":{"health":8,"attackerSeats":["p2"],"defense":{"dice":["guard"]}}}
              ]}]
            """);
        var unit = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
        unit["attack"] = JsonNode.Parse("""{"type":"ranged","dice":["strike"]}""");
        var dice = package["dice"]!.AsArray();
        SetFaces(dice.Single(die => (string?)die!["id"] == "strike")!, damage: 4, accuracy: 8);
        SetFaces(dice.Single(die => (string?)die!["id"] == "guard")!, block: 2);
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        await using var hero = new TableSession(app);
        await using var commander = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var view = await hero.Connect(roomId, "运输队", token);
        Assert.Null(Assert.Single(view.Story!.Doors).Health);
        await commander.Join(roomId, "巡逻队", "p1", token);
        view = await commander.Apply(new { type = "story.trigger", eventId = "lock" }, token);
        var locked = Assert.Single(view.Story!.Doors);
        Assert.True(locked.Locked);
        Assert.Equal(8, locked.Health);

        var attacker = await Deploy(hero, "p2-unit-1", "p2", 5, 4, token);
        await hero.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        view = await hero.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.Id, target = new { kind = "door", id = locked.Id }
        }, token);

        var roll = Assert.Single(view.Rolls);
        Assert.Equal("guard", Assert.Single(roll.Dice, die => die.Pool == "defense").DieId);
        Assert.Equal(2, roll.Tally!.Block);
        Assert.Equal(2, roll.Tally.NetDamage);
        Assert.Equal(2, Assert.Single(view.Story!.Doors).Damage);
    }

    [Fact]
    public async Task LegacySnapshotWithoutAttackFieldsCanResumeAndRoll()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var playerId = Guid.NewGuid().ToString();
        string roomId;

        await using (var app = new TactableApp(storage.DataPath))
        {
            roomId = await CreateRoom(app, token);
            await using var player = new TableSession(app, playerId);
            await player.Join(roomId, "巡逻队", "p1", token);
            await player.Apply(new { type = "dice.roll", dice = new[] { "strike" } }, token);
        }

        await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(storage.DataPath, "tactable.db")
        }.ToString()))
        {
            await connection.OpenAsync(token);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE rooms SET snapshot = json_remove(snapshot,
                  '$.board.attack', '$.board.rolls[0].automatic', '$.board.rolls[0].targetCell',
                  '$.board.rolls[0].seed', '$.board.rolls[0].dice[0].rerollCount')
                WHERE id = $id
                """;
            command.Parameters.AddWithValue("$id", roomId);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(token));
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var reconnected = new TableSession(restarted, playerId);
        var resumed = await reconnected.Connect(roomId, "巡逻队", token);
        var roll = Assert.Single(resumed.Rolls);
        Assert.False(roll.Automatic);
        Assert.Null(roll.TargetCell);
        Assert.Null(roll.Seed);
        Assert.Equal(0, Assert.Single(roll.Dice).RerollCount);
        Assert.Null(resumed.Action.Choice);
        var next = await reconnected.Apply(new { type = "dice.roll", dice = new[] { "strike" } }, token);
        Assert.Equal(2, next.Rolls.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BlastUsesTheSelectedCellAndCleaveAddsPurchasedEffects(bool replaceDamage)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var roomId = await CreateRoom(app, token, accuracy: 8, rerolls: 0, area: true, customize: package =>
        {
            var scenarioId = package["scenarios"]!.AsArray()[0]!["id"]!.GetValue<string>();
            var effects = JsonNode.Parse($$"""
                [{"id":"follow-up-damage","schemaVersion":1,"source":{"kind":"scenario","ref":"{{scenarioId}}"},
                  "mode":"triggered","timing":["attack.after"],"operations":[
                    {"type":"forEachTarget","target":{"kind":"context","selector":"attack.damagedFigures"},"limit":8,
                     "operations":[{"type":"damage","amount":1}]}]}]
                """)!.AsArray();
            if (replaceDamage)
                effects.Add(JsonNode.Parse("""
                    {"id":"practice-guard","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                      "mode":"triggered","timing":["attack.damage"],
                      "conditions":{"type":"compare","ref":"attack.netDamage","operator":"eq","value":1},
                     "operations":[{"type":"replaceDamage","resource":"zero"}]}
                    """));
            package["effects"] = effects;
        });
        var stages = new List<string>();
        ObserveStages(app, stages);
        await using var player = new TableSession(app);
        await using var enemy = new TableSession(app);
        await player.Join(roomId, "巡逻队", "p1", token);
        await enemy.Join(roomId, "运输队", "p2", token);
        var attacking = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var attacker = attacking.Id;
        var primary = (await Deploy(enemy, "p2-unit-1", "p2", 3, 1, token)).Id;
        var adjacent = (await Deploy(enemy, "p2-unit-1", "p2", 4, 0, token)).Id;
        var distant = (await Deploy(enemy, "p2-unit-1", "p2", 0, 3, token)).Id;
        var flank = (await Deploy(player, "p1-unit-1", "p1", 2, 2, token)).Id;
        var active = await player.Apply(new { type = "activation.start", groupId = attacking.GroupId }, token);
        Assert.Equal(new[] { primary, adjacent, distant }, active.Action.Available.Single(item => item.Type == "attack").TargetIds);

        var choosing = await player.Apply(new { type = "attack.declare", attackerFigureId = attacker }, token);
        Assert.Equal("attack.target", choosing.Action.Choice!.Kind);
        Assert.Equal(3, choosing.Action.Choice.OptionCount);
        var abandoned = await player.Apply(new { type = "undo" }, token);
        Assert.Empty(abandoned.Rolls);
        Assert.Null(abandoned.Action.Choice);
        Assert.Equal(2, abandoned.Action.ActionsLeft);
        await player.Apply(new { type = "activation.setActions", actionsLeft = 1 }, token);
        var current = await player.Apply(Attack(attacker, primary), token);
        Assert.Equal(0, current.Action.ActionsLeft);
        Assert.NotNull(current.Activation);
        current = await player.Apply(Choose(current, "1"), token);
        current = await player.Apply(Choose(current, "0"), token);
        current = await player.Apply(Choose(current, "1"), token);
        if (!replaceDamage)
        {
            Assert.Equal("attack.cleave", current.Action.Choice!.Kind);
            Assert.DoesNotContain(RuleTiming.AfterAction, stages);
            current = await player.Apply(Choose(current, "0"), token);
        }
        // 规则参考手册第 7、8 页。主目标的伤害被改为 0，爆破和顺劈都不触发，也不再问顺劈目标。
        Assert.Null(current.Action.Choice);
        Assert.Equal(RuleTiming.AfterAction, stages[^1]);
        Assert.Equal(replaceDamage ? 0 : 2, Damage(primary));
        Assert.Equal(replaceDamage ? 0 : 7, Damage(adjacent));
        Assert.Equal(0, Damage(distant));
        Assert.Equal(0, Damage(flank));
        var roll = Assert.Single(current.Rolls);
        Assert.Equal(1, roll.Tally!.NetDamage);
        Assert.Equal(replaceDamage ? 0 : 1, roll.DamageSuffered);
        var rulings = current.Log.SelectMany(l => l.Changes ?? []).Where(c => c.Kind == "ruling");
        if (replaceDamage)
        {
            var ruling = Assert.Single(rulings);
            Assert.Equal("replace", ruling.Reason);
            Assert.Equal("zero", ruling.ToResource);
            Assert.Equal(primary, ruling.FigureId);
            Assert.Equal(1, ruling.Amount);
        }
        else
            Assert.Empty(rulings);
        var steps = Assert.IsType<AttackSteps>(roll.Steps);
        Assert.Equal(roll.DamageSuffered, steps.Target!.Before - steps.Target.After);
        Assert.Equal(replaceDamage ? 0 : 7, steps.Others.Where(o => o.FigureId == adjacent).Sum(o => o.Damage));
        if (!replaceDamage)
        {
            Assert.Contains(steps.Others, o => o.Reason == "blast");
            Assert.Contains(steps.Others, o => o.Reason == "cleave");
        }
        if (replaceDamage)
            Assert.Contains("主目标的 1 点攻击伤害改为 0。", roll.AttackDetails!);

        Assert.Null(current.Activation);
        Assert.Equal("p2", current.Action.ActiveSeat);
        Assert.Equal("请先开始激活", (await player.Do(Attack(attacker, primary), token)).Error);

        int Damage(string id) => current.Figures.Single(figure => figure.Id == id).Damage;
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(2, 2)]
    [InlineData(5, 3)]
    public async Task DeclarationEffectReadsCurrentTargetStrain(int strain, int bonusDamage)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, mode: "campaign", customize: package =>
        {
            var definition = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            definition["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            definition["strain"] = 6;
            definition["health"] = 10;
            package["effects"] = JsonNode.Parse("""
                [{"id":"practice-fatigue","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["attack.declare"],
                  "conditions":{"type":"hasTargets","target":{"kind":"context","selector":"attack.target","objectKind":"hero"}},
                  "operations":[{"type":"if",
                    "condition":{"type":"compare","ref":"attack.target.strain","operator":"gte","value":3},
                    "then":[{"type":"modifyRoll","roll":"current","field":"damage","delta":3}],
                    "else":[{"type":"modifyRoll","roll":"current","field":"damage","delta":{"ref":"attack.target.strain"}}]}]}]
                """);
        });
        await using var commander = new TableSession(app);
        await using var heroes = new TableSession(app);
        await commander.Join(room, "红方", "p1", token);
        await heroes.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(commander, "p1-unit-1", "p1", 1, 1, token);
        var defender = await Deploy(heroes, "p2-unit-1", "p2", 2, 1, token);
        if (strain != 0)
            await heroes.Apply(new { type = "figure.adjust", figureId = defender.Id, strain }, token);
        await heroes.Apply(new { type = "activation.start", groupId = defender.GroupId }, token);
        await heroes.Apply(new { type = "activation.end" }, token);
        await commander.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var view = await commander.Apply(Attack(attacker.Id, defender.Id), token);
        view = await commander.Apply(Choose(view, "finish"), token);

        Assert.Equal(bonusDamage, Assert.Single(view.Rolls).Modifiers.Damage);
    }

    [Theory]
    [InlineData(4, 10, 3, 0, false)]
    [InlineData(2, 10, 2, 1, false)]
    [InlineData(2, 1, 2, 1, true)]
    public async Task DamageReplacedWithStrainReportsOverflowEvenAfterWounding(
        int endurance, int health, int expectedStrain, int expectedDamage, bool wounded)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, mode: "campaign", customize: package =>
        {
            var defender = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            defender["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            defender["strain"] = endurance;
            defender["health"] = health;
            package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!["surges"]![0]!["blast"] = 1;
            package["effects"] = JsonNode.Parse("""
                [{"id":"practice-fatigue","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["attack.damage"],
                  "conditions":{"type":"compare","ref":"attack.netDamage","operator":"eq","value":3},
                  "operations":[{"type":"replaceDamage","resource":"strain"}]}]
                """);
        });

        await using var commander = new TableSession(app);
        await using var heroes = new TableSession(app);
        await commander.Join(room, "巡逻队", "p1", token);
        await heroes.Join(room, "运输队", "p2", token);
        var attacker = await Deploy(commander, "p1-unit-1", "p1", 1, 1, token);
        var defender = await Deploy(heroes, "p2-unit-1", "p2", 2, 1, token);
        var bystander = await Deploy(heroes, "p2-unit-3", "p2", 3, 1, token);
        await heroes.Apply(new { type = "activation.start", groupId = defender.GroupId }, token);
        await heroes.Apply(new { type = "activation.end" }, token);
        await commander.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var hooks = app.Services.GetRequiredService<RuleHooks>();
        var observed = false;
        hooks.Register(RuleTiming.AttackAfter, RuleHookScope.Mission, 0, "observe-actual-damage", (rules, trigger) =>
        {
            var values = EffectRuntime.ReadWindow(rules, trigger).Values!;
            Assert.Equal(3, values["attack.netDamage"].GetInt32());
            Assert.Equal(expectedDamage, values["attack.damageSuffered"].GetInt32());
            var damagedFigures = values["attack.damagedFigures"];
            if (expectedDamage == 0)
                Assert.Equal(0, damagedFigures.GetArrayLength());
            else
                Assert.Contains(defender.Id, damagedFigures.EnumerateArray().Select(item => item.GetString()));
            observed = true;
        });

        var surge = await commander.Apply(Attack(attacker.Id, defender.Id), token);
        surge = await commander.Apply(Choose(surge, "0"), token);
        var settled = await commander.Apply(Choose(surge, "finish"), token);
        var target = settled.Figures.Single(figure => figure.Id == defender.Id);
        Assert.True(observed);
        Assert.Equal(expectedDamage, Assert.Single(settled.Rolls).DamageSuffered);
        var ruling = Assert.Single(settled.Log.SelectMany(l => l.Changes ?? []), c => c.Kind == "ruling");
        Assert.Equal("replace", ruling.Reason);
        Assert.Equal("strain", ruling.ToResource);
        Assert.Equal(3, ruling.Amount);
        Assert.Equal(expectedStrain, target.Strain);
        Assert.Equal(wounded, target.IsWounded);
        Assert.Equal(wounded ? 0 : expectedDamage, target.Damage);
        // 疲劳没有溢出成伤害时，爆破不触发。
        Assert.Equal(expectedDamage > 0 ? 1 : 0, settled.Figures.Single(figure => figure.Id == bystander.Id).Damage);
        if (!wounded)
            Assert.Equal(expectedDamage > 0, target.Conditions.Contains("stun"));
    }

    [Fact]
    public async Task AttackAfterConditionsCanReferenceOnlyConditionsNewlyAppliedToTheTarget()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, accuracy: 8, rerolls: 0, testConditionId: "hidden", customize: package =>
        {
            var scenarioId = package["scenarios"]!.AsArray()[0]!["id"]!.GetValue<string>();
            package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!["surges"] =
                JsonNode.Parse("""[{"cost":1,"damage":1}]""");
            package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!["size"] =
                JsonNode.Parse("""{"w":1,"h":1}""");
            package["conditions"]!.AsArray().Add(new JsonObject
                { ["id"] = "slow", ["name"] = "状态乙", ["color"] = "blue" });
            package["effects"] = JsonNode.Parse($$"""
                [
                  {"id":"apply-surge-condition","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                   "mode":"triggered","timing":["attack.surgeResolve"],
                   "target":{"kind":"context","selector":"attack.target","objectKind":"figure"},
                   "operations":[{"type":"applyCondition","conditionId":"stun"}]},
                  {"id":"follow-new-condition","schemaVersion":1,"source":{"kind":"scenario","ref":"{{scenarioId}}"},
                   "mode":"triggered","timing":["attack.after"],
                   "conditions":{"type":"compare","ref":"attack.target.conditionApplied.stun","operator":"eq","value":true},
                   "target":{"kind":"context","selector":"attack.target","objectKind":"figure"},
                   "operations":[{"type":"applyCondition","conditionId":"hidden"}]},
                  {"id":"follow-other-condition","schemaVersion":1,"source":{"kind":"scenario","ref":"{{scenarioId}}"},
                   "mode":"triggered","timing":["attack.after"],
                   "conditions":{"type":"compare","ref":"attack.target.conditionApplied.hidden","operator":"eq","value":false},
                   "target":{"kind":"context","selector":"attack.target","objectKind":"figure"},
                   "operations":[{"type":"applyCondition","conditionId":"slow"}]}
                ]
                """);
        });

        await using var attacker = new TableSession(app);
        await using var defender = new TableSession(app);
        await attacker.Join(room, "红方", "p1", token);
        await defender.Join(room, "蓝方", "p2", token);
        var source = await Deploy(attacker, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(defender, "p2-unit-1", "p2", 2, 1, token);
        await attacker.Apply(new { type = "activation.start", groupId = source.GroupId }, token);

        var resolved = await attacker.Apply(Attack(source.Id, target.Id), token);
        if (resolved.Action.Choice?.Kind == "attack.cell")
            resolved = await attacker.Apply(Choose(resolved, "0"), token);
        Assert.Equal("surge", resolved.Action.Choice?.Kind);
        resolved = await attacker.Apply(Choose(resolved, "0"), token);
        if (resolved.Action.Choice?.Kind == "surge")
            resolved = await attacker.Apply(Choose(resolved, "finish"), token);

        var conditions = resolved.Figures.Single(figure => figure.Id == target.Id).Conditions;
        Assert.True(Assert.Single(resolved.Rolls).Applied);
        Assert.True(Assert.Single(resolved.Rolls).DamageSuffered > 0);
        Assert.Equal(1, Assert.Single(resolved.Rolls).Modifiers.SurgeSpent);
        Assert.Contains("stun", conditions);
        Assert.Contains("hidden", conditions);
        Assert.Contains("slow", conditions);
        foreach (var id in new[] { "stun", "hidden", "slow" })
            Assert.Contains(new StepCondition(target.Id, id, "gained"), Assert.Single(resolved.Rolls).Steps!.Conditions);
    }

    [Theory]
    [InlineData(8, 0, 2)]
    [InlineData(3, 0, 2)]
    [InlineData(8, 3, 0)]
    public async Task BlastOnDoorHitsOnlyObjectsAndFiguresAlongItsEdges(int health, int block, int damage)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        const string doorId = "v:6,4";
        var room = await CreateRoom(app, token, accuracy: 8, rerolls: 0, blastObjects: true, customize: package =>
        {
            var door = package["maps"]![0]!["edges"]!.AsArray().Single(e => (string?)e!["id"] == doorId)!;
            door["attackable"] = new JsonObject { ["health"] = health, ["defense"] = new JsonObject { ["block"] = block } };
        });
        await using var player = new TableSession(app);
        await using var enemy = new TableSession(app);
        await player.Join(room, "指挥官方", "p1", token);
        await enemy.Join(room, "英雄方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 5, 4, token);
        var opposite = await Deploy(enemy, "p2-unit-1", "p2", 6, 4, token);
        var outside = await Deploy(enemy, "p2-unit-1", "p2", 4, 4, token);
        var placed = await player.Apply(new { type = "token.place", defId = "beacon", x = 6, y = 4 }, token);
        var beacon = placed.Tokens.Single(t => t.DefId == "beacon");
        await player.Apply(new { type = "token.place", defId = "crate", x = 5, y = 5 }, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var spending = await player.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.Id, target = new { kind = "door", id = doorId }
        }, token);
        Assert.Equal("surge", spending.Action.Choice?.Kind);
        var settled = await player.Apply(Choose(spending, "0"), token);
        Assert.Null(settled.Action.Choice);
        Assert.Equal(damage, settled.Figures.Single(f => f.Id == attacker.Id).Damage);
        Assert.Equal(damage, settled.Figures.Single(f => f.Id == opposite.Id).Damage);
        Assert.Equal(0, settled.Figures.Single(f => f.Id == outside.Id).Damage);
        Assert.Equal(damage, settled.Tokens.Single(t => t.Id == beacon.Id).Damage);
        Assert.Equal(0, settled.Tokens.Single(t => t.X == 5 && t.Y == 5).Damage);
        var others = Assert.Single(settled.Rolls).Steps!.Others;
        if (damage == 0)
            Assert.Empty(others);
        else
            Assert.Equal(new StepOther(null, beacon.Label, damage, "blast"), Assert.Single(others, o => o.FigureId is null));
        if (health == 3)
            Assert.DoesNotContain(settled.Map.Edges, e => e.Id == doorId);
        else
            Assert.Equal(3 - block, settled.Map.Edges.Single(e => e.Id == doorId).Damage);
    }


    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task BlastDamagesObjectsAndFiguresSharingACellAndTheDoorOnItsEdge(bool attackToken, bool covered)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var roomId = await CreateRoom(app, token, accuracy: 8, rerolls: 0, blastObjects: true);
        await using var player = new TableSession(app);
        await using var enemy = new TableSession(app);
        await player.Join(roomId, "巡逻队", "p1", token);
        await enemy.Join(roomId, "运输队", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 4, 4, token);
        var defender = await Deploy(enemy, "p2-unit-1", "p2", 5, 4, token);
        var behindDoor = await Deploy(enemy, "p2-unit-1", "p2", 6, 4, token);
        var placed = await player.Apply(new { type = "token.place", defId = "beacon", x = 5, y = 4, faceUp = !covered }, token);
        var beacon = placed.Tokens.Single(item => item.DefId == "beacon");
        var barrierView = await player.Apply(new { type = "token.place", defId = "crate", x = 5, y = 5 }, token);
        var barrier = barrierView.Tokens.Single(item => item.X == 5 && item.Y == 5);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var request = new
        {
            type = "attack.declare", attackerFigureId = attacker.Id,
            target = new { kind = attackToken ? "token" : "figure", id = attackToken ? beacon.Id : defender.Id }
        };
        Assert.True((await player.Invoke<AttackPreview>("QueryAttackPreview", [request], token)).CanSubmit);
        var spending = await player.Apply(request, token);
        Assert.Equal("surge", spending.Action.Choice!.Kind);
        Assert.Empty(Assert.Single(spending.Rolls).Steps!.Others);
        var settled = await player.Apply(Choose(spending, "0"), token);

        Assert.Null(settled.Action.Choice);
        Assert.Equal(attackToken ? 2 : 1, settled.Figures.Single(item => item.Id == defender.Id).Damage);
        Assert.Equal(attackToken ? 3 : 2, settled.Tokens.Single(item => item.Id == beacon.Id).Damage);
        Assert.Equal(2, settled.Tokens.Single(item => item.Id == barrier.Id).Damage);
        Assert.Equal(2, settled.Map.Edges.Single(edge => edge.Id == "v:6,4").Damage);
        Assert.Equal(2, settled.Figures.Single(item => item.Id == attacker.Id).Damage);
        Assert.Equal(0, settled.Figures.Single(item => item.Id == behindDoor.Id).Damage);
        var otherSeat = await enemy.View(v => v.Seq == settled.Seq && v.Rolls.Any(r => r.Applied), token);
        foreach (var view in new[] { settled, otherSeat })
        {
            var changes = view.Log.SelectMany(entry => entry.Changes ?? []).Where(c => c.Kind == "damage").ToArray();
            Assert.Contains(changes, c => c.Reason == "attack" && (attackToken ? c.TokenId == beacon.Id : c.FigureId == defender.Id));
            Assert.Contains(changes, c => c.FigureId == attacker.Id && c.Amount == 2 && c.Reason == "blast");
            Assert.Contains(changes, c => c.DoorId != null && c.Amount == 2 && c.Reason == "blast");
            Assert.Contains(changes, c => c.TokenId == barrier.Id && c.Amount == 2 && c.Reason == "blast");
            Assert.All(changes, c => Assert.Null(c.Audience));
            var others = Assert.Single(view.Rolls).Steps!.Others;
            Assert.Equal(covered && view.You == "p2" ? 3 : 4, others.Length);
            var attack = view.Log.Where(row => row.Seq == settled.Seq).ToList();
            var hit = attack.FindIndex(row => row.Kind == "attack.result");
            Assert.True(hit > 0);
            Assert.Equal("attack.primary", attack[hit - 1].Kind);
            Assert.Equal(attack[hit].RollId, attack[hit - 1].RollId);
            Assert.True(attack.FindIndex(row => row.Summary?.Contains("受2爆炸伤害") == true) > hit);
            Assert.Contains(others, o => o.FigureId == attacker.Id);
            Assert.Equal(attackToken, others.Any(o => o.FigureId == defender.Id));
            Assert.Contains(others, o => o.FigureId is null && o.Label == barrier.Label);
            Assert.Contains(others, o => o.FigureId is null && o.Label.Contains("门"));
            Assert.Equal(!attackToken && !covered, others.Any(o => o.Label == beacon.Label));
            Assert.All(others, o =>
            {
                Assert.Equal(("blast", 2), (o.Reason, o.Damage));
                Assert.Null(o.Audience);
                Assert.Contains(view.Log, entry => entry.Text.Contains($"{o.Label}{(o.FigureId is null ? " " : "")}受到 2 点爆炸伤害"));
                if (o.FigureId is null)
                    Assert.DoesNotContain("figureId", JsonSerializer.Serialize(o, Database.Json));
            });
        }
        await using var restarted = new TactableApp(app.DataPath);
        await using var restored = new TableSession(restarted, enemy.PlayerId);
        var resumed = await restored.Connect(roomId, "运输队", token);
        Assert.Equal(otherSeat.Rolls.Single().Steps!.Others, resumed.Rolls.Single().Steps!.Others);
        var undone = await player.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Rolls);
        Assert.Equal(0, undone.Tokens.Single(t => t.Id == barrier.Id).Damage);
    }

    [Fact]
    public async Task CleaveAndAfterAttackDamageToAnObjectHaveSeparateEntries()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, accuracy: 8, rerolls: 0, blastObjects: true, customize: package =>
        {
            var unit = package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p1-unit-1")!;
            unit["surges"] = JsonNode.Parse("""[{"cost":1,"cleave":2}]""");
            package["effects"] = JsonNode.Parse("""
                [{"id":"after-wave","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["attack.after"],
                  "operations":[{"type":"damageAroundAttackTarget","radius":1,"amount":1}]}]
                """);
        });
        await using var player = new TableSession(app);
        await using var enemy = new TableSession(app);
        await player.Join(room, "指挥官方", "p1", token);
        await enemy.Join(room, "英雄方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var defender = await Deploy(enemy, "p2-unit-1", "p2", 3, 1, token);
        var placed = await player.Apply(new { type = "token.place", defId = "beacon", x = 3, y = 2 }, token);
        var beacon = placed.Tokens.Single(t => t.DefId == "beacon");
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var spending = await player.Apply(Attack(attacker.Id, defender.Id), token);
        var choosing = await player.Apply(Choose(spending, "0"), token);
        var option = choosing.Action.Choice!.Options!.Single(o => o.Target?.Id == beacon.Id);
        var settled = await player.Apply(Choose(choosing, option.Id), token);
        Assert.Equal(3, settled.Tokens.Single(t => t.Id == beacon.Id).Damage);
        Assert.Equal(new[] { "cleave", "ability" }, settled.Log.SelectMany(row => row.Changes ?? [])
            .Where(c => c.Kind == "damage" && c.TokenId == beacon.Id).Select(c => c.Reason));
        Assert.Equal(new[] { new StepOther(null, beacon.Label, 2, "cleave"), new StepOther(null, beacon.Label, 1, "effect") },
            Assert.Single(settled.Rolls).Steps!.Others);
    }

    [Theory]
    [InlineData(false, "1", 1, 2, false)]
    [InlineData(false, "3", 3, 0, false)]
    [InlineData(true, null, 0, 0, false)]
    [InlineData(false, "3", 3, 0, true)]
    public async Task AttackDamageCanDivertPartOfTheAccumulatedBlast(bool miss, string? choice,
        int diverted, int remaining, bool omitAmount)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var roomId = await CreateRoom(app, token, accuracy: 8, dodge: miss ? 1 : 0, rerolls: 0,
            blastObjects: true, customize: package =>
            {
                package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!["health"] = 10;
                var effects = JsonNode.Parse("""
                [{"id":"fixed-blast","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["attack.declare"],"operations":[{"type":"addBlast","amount":1}]},
                 {"id":"divert-blast","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["attack.damage"],
                  "operations":[{"type":"damage","amount":{"ref":"attack.blast"},"target":{"kind":"attacker"}},
                    {"type":"reduceBlast","amount":5,"prompt":"选择改向的爆炸值","storeAs":"diverted"},
                    {"type":"if","condition":{"type":"compare","ref":"diverted","operator":"gt","value":0},
                     "then":[{"type":"damage","amount":{"ref":"diverted"},"target":{"kind":"attacker"}}]}]},
                 {"id":"observe-blast","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["attack.after"],
                  "operations":[{"type":"damage","amount":{"ref":"attack.blast"},"target":{"kind":"attacker"}}]}]
                """).AsArray();
                if (omitAmount)
                    effects[1]!["operations"]![1]!.AsObject().Remove("amount");
                package["effects"] = effects;
            });
        await using var player = new TableSession(app);
        await using var enemy = new TableSession(app);
        await player.Join(roomId, "巡逻队", "p1", token);
        await enemy.Join(roomId, "运输队", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 4, 4, token);
        var defender = await Deploy(enemy, "p2-unit-1", "p2", 5, 4, token);
        var placed = await player.Apply(new { type = "token.place", defId = "beacon", x = 5, y = 5 }, token);
        var beacon = placed.Tokens.Single(item => item.DefId == "beacon");
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var spending = await player.Apply(Attack(attacker.Id, defender.Id), token);
        Assert.Equal("surge", spending.Action.Choice!.Kind);
        var settled = await player.Apply(Choose(spending, "0"), token);
        if (choice is not null)
        {
            Assert.Equal("effect", settled.Action.Choice!.Kind);
            Assert.Equal(3, settled.Action.Choice.OptionCount);
            settled = await player.Apply(Choose(settled, choice), token);
        }

        Assert.Null(settled.Action.Choice);
        Assert.Equal(miss ? 0 : 1, settled.Figures.Single(item => item.Id == defender.Id).Damage);
        var expectedAttackerDamage = miss ? 0 : 3 + diverted + remaining * 2;
        Assert.True(settled.Figures.Single(item => item.Id == attacker.Id).Damage == expectedAttackerDamage,
            JsonSerializer.Serialize(new { settled.Figures, settled.Rolls, settled.Tokens }));
        Assert.Equal(remaining, settled.Tokens.Single(item => item.Id == beacon.Id).Damage);
    }

    [Fact]
    public async Task SurgeConditionWaitsForDefeatChoiceAndSurvivesRestart()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var playerId = Guid.NewGuid().ToString();
        string roomId;
        string defenderId;
        TableView paused;
        const string choiceKind = "test.spare-guard";

        await using (var app = new TactableApp(storage.DataPath))
        {
            roomId = await CreateRoom(app, token, rerolls: 0);
            await using var player = new TableSession(app, playerId);
            await using var opponent = new TableSession(app);
            await player.Join(roomId, "巡逻队", "p1", token);
            await opponent.Join(roomId, "运输队", "p2", token);
            var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
            var defender = await Deploy(opponent, "p2-unit-1", "p2", 3, 1, token);
            defenderId = defender.Id;
            var hooks = app.Services.GetRequiredService<RuleHooks>();
            RegisterRecovery(hooks);
            hooks.Register(RuleTiming.FigureBeforeDefeat, RuleHookScope.Mission, 0, choiceKind, (rules, _) =>
            {
                var target = FigureDamage.RequireFigure(rules.Board, defenderId);
                Assert.Equal(3, target.Damage);
                Assert.DoesNotContain("stun", target.Conditions);
                rules.Ask("p1", choiceKind, "急救受伤棋子", [new("recover", "急救")], choiceKind);
            });
            await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
            var selecting = await player.Apply(Attack(attacker.Id, defenderId), token);
            Assert.Equal("attack.cell", selecting.Action.Choice!.Kind);
            var surge = await player.Apply(Choose(selecting, "1"), token);
            Assert.Equal("surge", surge.Action.Choice!.Kind);
            surge = await player.Apply(Choose(surge, "0"), token);
            Assert.Equal("surge", surge.Action.Choice!.Kind);
            paused = await player.Apply(Choose(surge, "finish"), token);
            Assert.Equal(choiceKind, paused.Action.Choice!.Kind);
            Assert.DoesNotContain("stun", paused.Figures.Single(figure => figure.Id == defenderId).Conditions);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        var restartedHooks = restarted.Services.GetRequiredService<RuleHooks>();
        RegisterRecovery(restartedHooks);
        var observed = false;
        restartedHooks.Register(RuleTiming.AttackAfter, RuleHookScope.Mission, 0, "test.observe-condition", (rules, trigger) =>
        {
            var target = FigureDamage.RequireFigure(rules.Board, defenderId);
            Assert.Equal(2, target.Damage);
            Assert.Contains("stun", target.Conditions);
            Assert.Equal(3, EffectRuntime.ReadWindow(rules, trigger).Values!["attack.damageSuffered"].GetInt32());
            observed = true;
        });
        await using var restored = new TableSession(restarted, playerId);
        var resumed = await restored.Connect(roomId, "巡逻队", token);
        Assert.Equal(paused.Action.Choice!.Id, resumed.Action.Choice!.Id);
        var settled = await restored.Apply(Choose(resumed, "recover"), token);
        Assert.True(observed);
        Assert.True(Assert.Single(settled.Rolls).Applied);
        Assert.Null(settled.Action.Choice);

        void RegisterRecovery(RuleHooks hooks) => hooks.RegisterChoice(choiceKind, (rules, _, _) =>
            FigureDamage.RecoverDamage(rules, defenderId, 1));
    }

    [Theory]
    [InlineData("pierce", 2, 3)]
    [InlineData("blast", 4, 1)]
    [InlineData("cleave", 4, 2)]
    [InlineData("stun", 4, 3)]
    public async Task DefenseCanSuppressOneKeywordWithoutUndoingSurgePurchase(string keyword, int damage, int splash)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, accuracy: 8, customize: package =>
        {
            var units = package["units"]!.AsArray();
            units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!["surges"] = JsonNode.Parse("""
                [{"cost":1,"damage":1,"pierce":1,"blast":2,"cleave":1,"condition":"stun"}]
                """);
            var defender = units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            defender["health"] = 10;
            defender["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            var argument = keyword == "stun" ? "conditionId" : "keyword";
            package["effects"] = JsonNode.Parse($$"""
                [{"id":"practice-pierce","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["attack.roll"],"operations":[{"type":"pierce","roll":"current","amount":1}]},
                 {"id":"practice-suppress","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["defense.resolve"],
                  "operations":[{"type":"suppressAttackKeyword","{{argument}}":"{{keyword}}"}]}]
                """);
        });
        await using var attacker = new TableSession(app);
        await using var defender = new TableSession(app);
        await attacker.Join(room, "红方", "p1", token);
        await defender.Join(room, "蓝方", "p2", token);
        var source = await Deploy(attacker, "p1-unit-1", "p1", 1, 1, token);
        var primary = await Deploy(defender, "p2-unit-1", "p2", 3, 1, token);
        var adjacent = await Deploy(defender, "p2-unit-1", "p2", 3, 0, token);
        await attacker.Apply(new { type = "activation.start", groupId = source.GroupId }, token);

        var window = await attacker.Apply(Attack(source.Id, primary.Id), token);
        Assert.Equal("surge", window.Action.Choice?.Kind);
        var settled = await attacker.Apply(Choose(window, "0"), token);
        if (keyword != "cleave")
        {
            Assert.Equal("attack.cleave", settled.Action.Choice?.Kind);
            settled = await attacker.Apply(Choose(settled, "0"), token);
        }

        Assert.Null(settled.Action.Choice);
        Assert.Equal(1, Assert.Single(settled.Rolls).Modifiers.SurgeSpent);
        var target = settled.Figures.Single(figure => figure.Id == primary.Id);
        Assert.Equal(damage, target.Damage);
        Assert.Equal(keyword != "stun", target.Conditions.Contains("stun"));
        Assert.Equal(splash, settled.Figures.Single(figure => figure.Id == adjacent.Id).Damage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AttackConditionChecksDefendersCurrentFace(bool wounded)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, accuracy: 8, rerolls: 0, customize: package =>
        {
            var units = package["units"]!.AsArray();
            units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!["surges"] =
                JsonNode.Parse("""[{"cost":1,"condition":"stun"}]""");
            var defender = units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            defender["health"] = 10;
            defender["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            package["conditions"]!.AsArray().Single(condition => (string?)condition!["id"] == "stun")!["category"] = "harmful";
            package["effects"] = JsonNode.Parse("""
                [{"id":"defender-ward","schemaVersion":1,
                  "source":{"kind":"unit","ref":"p2-unit-1","face":"healthy"},"mode":"passive",
                  "timing":["condition.applyCheck"],"operations":[{"type":"blockCondition","category":"harmful"}]}]
                """);
        });
        await using var attacker = new TableSession(app);
        await using var defender = new TableSession(app);
        await attacker.Join(room, "红方", "p1", token);
        await defender.Join(room, "蓝方", "p2", token);
        var source = await Deploy(attacker, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(defender, "p2-unit-1", "p2", 3, 1, token);
        if (wounded)
            await defender.Apply(new { type = "figure.adjust", figureId = target.Id, flags = new { wounded = true } }, token);
        await attacker.Apply(new { type = "activation.start", groupId = source.GroupId }, token);

        var window = await attacker.Apply(Attack(source.Id, target.Id), token);
        Assert.Equal("surge", window.Action.Choice?.Kind);
        var settled = await attacker.Apply(Choose(window, "0"), token);

        Assert.Null(settled.Action.Choice);
        Assert.Equal(1, Assert.Single(settled.Rolls).DamageSuffered);
        Assert.Equal(wounded, settled.Figures.Single(figure => figure.Id == target.Id).Conditions.Contains("stun"));
    }

    [Theory]
    [InlineData("power.block", false, false)]
    [InlineData("power.damage", false, true)]
    [InlineData("power.surge", true, true)]
    public async Task DeclarationUsesOnlyMarkedOpenDeploymentGroupsForBaseDice(
        string markerId, bool sourceChoosesDice, bool canReplace)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, chooseDice: true, mode: "campaign", customize: package =>
        {
            var units = package["units"]!.AsArray();
            var replacement = units.Single(unit => (string?)unit!["id"] == "p1-unit-2")!;
            replacement["attack"] = JsonNode.Parse("""{"type":"melee","dice":["aim","green"]}""");
            if (sourceChoosesDice)
                replacement["attack"]!["diceChoice"] = JsonNode.Parse("""{"count":1,"limits":{"aim":1,"green":1}}""");
            var defender = units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            defender["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            defender["health"] = 30;
            package["effects"] = JsonNode.Parse($$"""
                [
                  {"id":"stock","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
                   "mode":"triggered","timing":["round.status"],"operations":[
                     {"type":"changeMarker","markerId":"{{markerId}}","delta":1,
                      "target":{"kind":"playerChoice","objectKind":"deploymentGroup","deploymentState":"open"} }
                   ]},
                  {"id":"use-stock","schemaVersion":1,"source":{"kind":"card","ref":"p1-card-01"},
                   "mode":"activated","timing":["attack.declare"],"cost":{"exhaust":true},"operations":[
                     {"type":"replaceAttackDiceFromOpenGroup"}
                   ]},
                  {"id":"add-die","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                   "mode":"triggered","timing":["attack.dicePool"],"operations":[
                     {"type":"addDie","pool":"attack","die":"strike","count":1}
                   ]}
                ]
                """);
        });

        await using var commander = new TableSession(app);
        await using var heroes = new TableSession(app);
        await commander.Join(room, "红方", "p1", token);
        await heroes.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(commander, "p1-unit-1", "p1", 1, 1, token);
        var defender = await Deploy(heroes, "p2-unit-1", "p2", 2, 1, token);
        var createGroup = new { type = "group.create", unitDefId = "p1-unit-2", owner = "p1" };
        var marked = (await commander.Apply(createGroup, token)).Groups[^1];
        await commander.Apply(createGroup, token);
        var stock = await commander.Apply(new { type = "round.end" }, token);
        await commander.Apply(Choose(stock, marked.Id), token);
        await commander.Apply(new { type = "round.statusDone" }, token);
        await commander.Apply(new { type = "card.add", zoneId = "p1-play", defId = "p1-card-01" }, token);
        await heroes.Apply(new { type = "activation.start", groupId = defender.GroupId }, token);
        await heroes.Apply(new { type = "activation.end" }, token);
        await commander.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);

        var declaration = Attack(attacker.Id, defender.Id);
        var view = await commander.Apply(declaration, token);
        Assert.False(SourceCard(view).Exhausted);
        if (!canReplace)
        {
            Assert.Equal("attack.dice", view.Action.Choice!.Kind);
            return;
        }

        Assert.Equal(["pay", "@skip"], view.Action.Choice!.Options!.Select(option => option.Id));
        var choosing = await commander.Apply(Choose(view, "pay"), token);
        Assert.True(SourceCard(choosing).Exhausted);
        Assert.Equal(marked.Id, Assert.Single(choosing.Action.Choice!.Options!).Id);
        var waiting = await heroes.View(item => item.Seq == choosing.Seq, token);
        Assert.Equal("p1", waiting.Action.WaitingFor);
        Assert.Null(waiting.Action.Choice?.Options);

        await using var restarted = new TactableApp(app.DataPath);
        await using var restored = new TableSession(restarted, commander.PlayerId);
        var resumed = await restored.Connect(room, "红方", token);
        Assert.Equal(choosing.Action.Choice.Id, resumed.Action.Choice!.Id);
        var result = await restored.Apply(Choose(resumed, marked.Id), token);
        if (sourceChoosesDice)
        {
            Assert.Equal("attack.dice", result.Action.Choice!.Kind);
            Assert.Equal(["aim", "green"], result.Action.Choice.Options!.Select(option => option.Id));
            var replacement = await restored.Invoke<AttackPreview>("QueryAttackPreview", [declaration], token);
            var rule = Assert.IsType<DiceSelection>(replacement.NeedsDiceChoice);
            Assert.Equal(1, rule.Count);
            Assert.Equal(1, rule.Limits["aim"]);
            Assert.Equal(rule.Options, result.Action.Choice.Options!.Select(option => option.Id));
            result = await restored.Apply(Choose(result, "aim"), token);
        }
        if (result.Action.Choice is { Kind: "surge" })
            result = await restored.Apply(Choose(result, "finish"), token);

        var roll = Assert.Single(result.Rolls);
        Assert.True(roll.Applied);
        string[] expectedAttackDice = sourceChoosesDice ? ["aim", "strike"] : ["aim", "green", "strike"];
        Assert.Equal(expectedAttackDice, roll.Dice.Where(die => die.Pool == "attack").Select(die => die.DieId));
        Assert.Equal("guard", Assert.Single(roll.Dice, die => die.Pool == "defense").DieId);
        Assert.Equal(markerId, Assert.Single(result.Groups.Single(group => group.Id == marked.Id).Markers!).Id);

        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Rolls);
        Assert.False(SourceCard(undone).Exhausted);
        var retried = await restored.Apply(declaration, token);
        var originalDice = await restored.Apply(Choose(retried, "@skip"), token);
        Assert.Equal("attack.dice", originalDice.Action.Choice!.Kind);
        Assert.Equal(["strike", "green"], originalDice.Action.Choice.Options!.Select(option => option.Id));
        Assert.False(SourceCard(originalDice).Exhausted);

        static CardView SourceCard(TableView table) =>
            Assert.Single(table.Zones.Single(zone => zone.Id == "p1-play").Cards);
    }

    [Theory]
    [InlineData("reserve")]
    [InlineData("open")]
    [InlineData("none")]
    public async Task DeclarationRevealsOnlyChosenGroupAndComparesItsTags(string selection)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"},
             {"ref":"reserve","unitDefId":"p1-unit-2","seat":"p1","reserve":true}]
            """);
        foreach (var unit in package["units"]!.AsArray().Where(item => (string?)item!["side"] == "p1"))
        {
            unit!["figures"] = 1;
            unit["health"] = 30;
            unit["notes"] = null;
            unit["tags"] = new JsonArray((string?)unit["id"] == "p1-unit-3" ? "支援" : "巡逻");
        }
        package["effects"] = JsonNode.Parse("""
            [{"id":"opening","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"script","visibility":"owner","timing":["mission.start"],"operations":[
               {"type":"selectOpenDeploymentGroups","unitDefIds":["p1-unit-3"],"count":1,"prompt":"选自选组"}]},
             {"id":"show","schemaVersion":1,"source":{"kind":"card","ref":"p1-card-01"},
              "mode":"activated","timing":["attack.declare"],"cost":{"exhaust":true},"operations":[
               {"type":"revealDeploymentGroup","unitDefIds":["p1-unit-1","p1-unit-2","p1-unit-3"]},
               {"type":"if","condition":{"type":"sharedTag","ref":"attack.target","otherRef":"revealedGroup"},
                "then":[{"type":"changeMarker","markerId":"charge","delta":1,
                         "target":{"kind":"context","selector":"attack.target","objectKind":"figure"}}]}]}]
            """);
        if (selection == "none")
            package["effects"]![1]!["operations"]![0]!["unitDefIds"] = new JsonArray("p1-unit-4");
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        var opening = await officer.Join(room, "守卫", "p1", token);
        var ready = await officer.Apply(Choose(opening, "unit:p1-unit-3"), token);
        var open = ready.Groups.Single(group => group.UnitDefId == "p1-unit-3");
        var attacker = initial.Figures.Last(figure => figure.Owner == "p2");
        var defender = Assert.Single(initial.Figures, figure => figure.Owner == "p1");
        await officer.Apply(new { type = "card.add", zoneId = "p1-play", defId = "p1-card-01" }, token);
        await hero.Apply(new { type = "figure.move", figureId = attacker.Id, x = 2, y = 1, reason = "布置棋子" }, token);
        await hero.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var declared = await hero.Apply(Attack(attacker.Id, defender.Id), token);
        var offer = await officer.View(view => view.Seq == declared.Seq, token);
        if (selection == "none")
        {
            Assert.NotEqual("p1", declared.Action.WaitingFor);
            Assert.False(Assert.Single(offer.Zones.Single(zone => zone.Id == "p1-play").Cards).Exhausted);
            return;
        }
        var choosing = await officer.Apply(Choose(offer, "pay"), token);
        var options = choosing.Action.Choice!.Options!;
        Assert.Equal(new[] { defender.GroupId, open.Id, "reserve" }.Order(), options.Select(item => item.Id).Order());
        var waiting = await hero.View(view => view.Seq == choosing.Seq, token);
        Assert.Null(waiting.Action.Choice?.Options);
        var selected = options.Single(item => item.Id == (selection == "reserve" ? "reserve" : open.Id));
        var done = await officer.Apply(Choose(choosing, selected.Id), token);
        var seen = await hero.View(view => view.Seq == done.Seq, token);
        var log = Assert.Single(seen.Log, item => item.Text.Contains("展示部署牌"));
        Assert.Contains(selected.Label, log.Text);
        var reveal = Assert.Single(log.Changes!, c => c.Kind == "reveal");
        Assert.Equal("stay", reveal.Destination);
        Assert.Equal(selection == "reserve" ? "p1-unit-2" : "p1-unit-3", Assert.Single(reveal.Revealed!));
        Assert.DoesNotContain(seen.Groups, group => group.UnitDefId is "p1-unit-2" or "p1-unit-3");
        var target = seen.Figures.Single(figure => figure.Id == defender.Id);
        Assert.Equal(selection == "reserve", target.Markers?.Any(marker => marker.Id == "charge") == true);
    }

    [Theory]
    [InlineData("attack.declare", 2)]
    [InlineData("attack.roll", 2)]
    [InlineData("attack.roll", 4)]
    [InlineData("attack.resolve", 4)]
    [InlineData("attack.damage", 4)]
    [InlineData("attack.damage", 2)]
    public async Task MovingDefenderOffersNewCellsWithoutAnotherAttack(string timing, int x)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, accuracy: 3, rerolls: 0, customize: package =>
        {
            package["effects"] = JsonNode.Parse($$$"""
                [{"id":"sidestep","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["{{{timing}}}"],
                  "operations":[{"type":"move","points":2,"target":{"kind":"target"},"destination":{"x":{{{x}}},"y":1}}]}]
                """);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "巡逻队", "p1", token);
        await opponent.Join(room, "运输队", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 3, 1, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var first = await player.Apply(Attack(attacker.Id, target.Id), token);
        var pending = await player.Apply(Choose(first, "0"), token);
        if (timing is "attack.resolve" or "attack.damage")
            pending = await player.Apply(Choose(pending, "finish"), token);
        Assert.Equal("attack.cell", pending.Action.Choice?.Kind);
        Assert.Equal(2, pending.Action.Choice.OptionCount);
        Assert.Equal(1, pending.Action.ActionsLeft);
        if (timing != "attack.declare")
            Assert.Single(pending.Rolls);
        else
            Assert.Empty(pending.Rolls);

        var result = await player.Apply(Choose(pending, "1"), token);
        if (result.Action.Choice is { Kind: "surge" })
            result = await player.Apply(Choose(result, "finish"), token);
        var roll = Assert.Single(result.Rolls);
        Assert.Equal(new Cell(x + 1, 1), roll.TargetCell);
        Assert.Equal(x, roll.Measure!.Distance);
        Assert.Equal(x <= 3, roll.Tally!.Hit);
        Assert.Equal(x <= 3 ? 1 : 0, result.Figures.Single(f => f.Id == target.Id).Damage);
        Assert.Equal(1, result.Action.ActionsLeft);
        if (timing != "attack.declare")
            Assert.Equal(pending.Rolls[0].Dice, roll.Dice);
    }

    [Theory]
    [InlineData("controller", "0", 1)]
    [InlineData("controller", "1", 0)]
    [InlineData("activePlayer", "1", 0)]
    public async Task EffectOrderSurvivesRestartAndRechecksRemainingConditions(string orderBy, string option, int block)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var chooserId = Guid.NewGuid().ToString();
        var active = orderBy == "activePlayer";
        string room;
        string? choiceId;
        await using (var app = new TactableApp(storage.DataPath))
        {
            room = await CreateRoom(app, token, rerolls: 0, customize: package =>
            {
                var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p2-unit-1")!;
                unit["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
                package["effects"] = JsonNode.Parse($$"""
                    [{"id":"bonus","nameZh":"防护","schemaVersion":1,
                      "source":{"kind":"unit","ref":"{{(active ? "p1-unit-1" : "p2-unit-1")}}"},
                      "mode":"triggered","timing":["attack.beforeSurges"],"orderBy":"{{orderBy}}",
                      "conditions":{"type":"compare","ref":"attack.result.evade","operator":"eq","value":0},
                      "operations":[{"type":"modifyRoll","roll":"current","field":"block","delta":1}]},
                     {"id":"cancel","nameZh":"抵消","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                      "mode":"triggered","timing":["attack.beforeSurges"],"orderBy":"{{orderBy}}",
                      "operations":[{"type":"modifyRoll","roll":"current","field":"evade","delta":2}]},
                     {"id":"unavailable","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                      "mode":"triggered","timing":["attack.beforeSurges"],"orderBy":"{{orderBy}}",
                      "conditions":{"type":"compare","ref":"attack.result.evade","operator":"gt","value":5},
                      "operations":[{"type":"modifyRoll","roll":"current","field":"block","delta":4}]}]
                    """);
            });
            await using var red = new TableSession(app, active ? chooserId : null);
            await using var blue = new TableSession(app, active ? null : chooserId);
            await red.Join(room, "红方", "p1", token);
            await blue.Join(room, "蓝方", "p2", token);
            var attacker = await Deploy(red, "p1-unit-1", "p1", 1, 1, token);
            var target = await Deploy(blue, "p2-unit-1", "p2", 2, 1, token);
            await red.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
            var sent = await red.Apply(Attack(attacker.Id, target.Id), token);
            var received = await blue.View(view => view.Seq == sent.Seq, token);
            var choice = Assert.IsType<ChoiceView>((active ? sent : received).Action.Choice);
            Assert.Equal("effect", choice.Kind);
            Assert.Collection(choice.Options!, item => Assert.Contains("防护", item.Label),
                item => Assert.Contains("抵消", item.Label));
            Assert.All(choice.Options!, item => Assert.Equal("unit", item.Source?.Kind));
            Assert.Equal([active ? "p1-unit-1" : "p2-unit-1", "p2-unit-1"], choice.Options!.Select(item => item.Source!.Id));
            choiceId = choice.Id;
            Assert.Equal(new ChoiceView(2) { RollId = choice.RollId }, (active ? received : sent).Action.Choice);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var chooser = new TableSession(restarted, chooserId);
        var pending = await chooser.Connect(room, "选择方", token);
        Assert.Equal(choiceId, pending.Action.Choice?.Id);
        var result = await chooser.Apply(Choose(pending, option), token);
        var roll = Assert.Single(result.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(block, roll.Modifiers.Block);
        Assert.Equal(2, roll.Modifiers.Evade);
        Assert.Null(result.Action.Choice);
        Assert.Equal(1, result.Action.ActionsLeft);
        var undone = await chooser.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Rolls);
        Assert.Equal(2, undone.Action.ActionsLeft);
    }

    [Fact]
    public async Task EffectOrderFinishesTheSelectedResponseBeforeAskingAgainAndOmitsPrivateEffects()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, customize: package =>
        {
            package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p2-unit-1")!["size"]
                = JsonNode.Parse("""{"w":1,"h":1}""");
            package["effects"] = JsonNode.Parse("""
                [{"id":"first","nameZh":"瞄准","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["attack.beforeSurges"],"orderBy":"activePlayer",
                  "operations":[{"type":"modifyRoll","roll":"current","field":"accuracy","delta":1}]},
                 {"id":"second","nameZh":"蓄力","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["attack.beforeSurges"],"orderBy":"activePlayer",
                  "operations":[{"type":"modifyRoll","roll":"current","field":"damage","delta":1}]},
                 {"id":"response","nameZh":"应对","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["attack.beforeSurges"],"orderBy":"activePlayer",
                  "operations":[{"type":"choose","choiceId":"points","source":["1","2"],"required":true,"prompt":"选择抵消数量"},
                    {"type":"modifyRoll","roll":"current","field":"evade","delta":{"ref":"choice.points"}}]},
                 {"id":"private","nameZh":"预备","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["attack.beforeSurges"],"orderBy":"activePlayer","visibility":"owner",
                  "operations":[{"type":"modifyRoll","roll":"current","field":"block","delta":1}]}]
                """);
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(red, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(blue, "p2-unit-1", "p2", 2, 1, token);
        await red.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var order = await red.Apply(Attack(attacker.Id, target.Id), token);
        var options = order.Action.Choice!.Options!;
        Assert.Equal(3, options.Length);
        Assert.DoesNotContain(options, item => item.Label.Contains("预备"));
        var selected = Assert.Single(options, item => item.Label.Contains("应对"));
        var waiting = await red.Apply(Choose(order, selected.Id), token);
        Assert.Equal("p2", waiting.Action.WaitingFor);
        var response = await blue.View(item => item.Action.Choice?.Prompt == "选择抵消数量", token);
        await blue.Apply(Choose(response, "2"), token);
        var next = await red.View(item => item.Action.Choice is { OptionCount: 2, Options: not null }, token);
        Assert.All(next.Action.Choice!.Options!, item => Assert.DoesNotContain("应对", item.Label));
        Assert.Equal(2, Assert.Single(next.Rolls).Modifiers.Evade);
        var result = await red.Apply(Choose(next, "0"), token);
        var roll = Assert.Single(result.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(1, roll.Modifiers.Accuracy);
        Assert.Equal(1, roll.Modifiers.Damage);
        Assert.Equal(1, roll.Modifiers.Block);
    }

    [Theory]
    [InlineData(3, false, 0, true, false)]
    [InlineData(3, false, 0, true)]
    [InlineData(4, false, 0, false)]
    [InlineData(1, true, 0, true)]
    [InlineData(3, false, 1, false)]
    public async Task KeepingAttackAndDefenseDiceIncludesPlayedAndAutomaticModifiers(
        int distance, bool melee, int dodge, bool hit, bool defendAgain = true)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, melee: melee, customize: package =>
        {
            var card = package["cards"]!.AsArray().Single(c => (string?)c!["id"] == "p2-card-01")!;
            card["commandUser"] = JsonNode.Parse("""{"anyFigure":true}""");
            var units = package["units"]!.AsArray();
            var attacker = units.Single(u => (string?)u!["id"] == "p1-unit-1")!;
            attacker["attack"]!["dice"] = new JsonArray("green", "strike", "strike");
            var guard = units.Single(u => (string?)u!["id"] == "p2-unit-1")!;
            guard["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            guard["health"] = 10;
            var dice = package["dice"]!.AsArray();
            SetFaces(dice.Single(d => (string?)d!["id"] == "green")!, accuracy: 2, surge: 1);
            SetFaces(dice.Single(d => (string?)d!["id"] == "strike")!, damage: 3);
            SetFaces(dice.Single(d => (string?)d!["id"] == "guard")!, block: defendAgain ? 0 : 1, evade: 1, dodge: dodge);
            package["effects"] = JsonNode.Parse("""
                [{"id":"interference","schemaVersion":1,"source":{"kind":"card","ref":"p2-card-01","commandResponse":"defender"},
                  "mode":"triggered","timing":["attack.declare"],
                  "operations":[{"type":"modifyRoll","roll":"attack","field":"accuracy","delta":-2}]},
                 {"id":"take-aim","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["attack.roll"],
                  "operations":[{"type":"rerollDie","pool":"attack","count":1,"choose":"optional"}]},
                 {"id":"guard-again","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["attack.roll"],
                  "operations":[{"type":"rerollDie","pool":"defense","count":1,"choose":"optional"}]},
                 {"id":"sight","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"triggered","timing":["attack.beforeSurges"],"nameZh":"校准",
                  "operations":[{"type":"modifyRoll","roll":"attack","field":"accuracy","delta":3}]},
                 {"id":"cover","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["attack.beforeSurges"],"visibility":"owner","nameZh":"掩护",
                  "operations":[{"type":"markOnce","key":"cover","scope":"attack","per":"shared","limit":1},
                    {"type":"modifyRoll","roll":"attack","field":"block","delta":1}]},
                 {"id":"more-cover","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["attack.beforeSurges"],
                  "operations":[{"type":"markOnce","key":"cover","scope":"attack","per":"shared","limit":1},
                    {"type":"modifyRoll","roll":"attack","field":"block","delta":1}]}]
                """);
            if (!defendAgain)
            {
                var effects = package["effects"]!.AsArray();
                foreach (var effect in effects.Where(e => (string?)e!["source"]!["ref"] == "p2-unit-1").ToArray())
                    effects.Remove(effect);
            }
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 1 + distance, 1, token);
        await opponent.Apply(new { type = "figure.adjust", figureId = target.Id, damage = 2 }, token);
        await opponent.Apply(new { type = "card.add", zoneId = "p2-hand", defId = "p2-card-01" }, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var declared = await player.Apply(Attack(attacker.Id, target.Id), token);
        var response = await opponent.View(v => v.Seq == declared.Seq && v.Action.Choice?.Options is not null, token);
        var watching = await opponent.Apply(Choose(response, "play"), token);
        var aiming = await player.View(v => v.Action.Choice?.Purpose == "reroll", token);
        var expected = Check(aiming);
        // 在已保存的真实待选副本上检查旧骰卡缺字段时的投影边界。
        if (!defendAgain)
        {
            var saved = Assert.Single(app.Services.GetRequiredService<RoomStore>().LoadActive(), r => r.RoomId == room);
            var original = Assert.Single(saved.Board.Rolls);
            foreach (var incomplete in new[] { original with { Target = null }, original with { Measure = null },
                         original with { Measure = original.Measure! with { Distance = null } } })
                Assert.Same(incomplete, BoardActions.ProjectRoll(saved, saved.PendingBatch!, incomplete, "p1"));
        }
        Assert.Equal(aiming.Seq, watching.Seq);
        Assert.Equal(expected, Assert.Single(watching.Rolls).Estimate);
        var final = await player.Apply(Choose(aiming, "finish"), token);
        if (defendAgain)
        {
            var guarding = await opponent.View(v => v.Seq == final.Seq && v.Action.Choice?.Options is not null, token);
            Assert.Equal(expected, Check(guarding));
            final = await opponent.Apply(Choose(guarding, "finish"), token);
        }
        var settled = Assert.Single(final.Rolls);
        Assert.Null(settled.Estimate);
        Assert.Equal(expected, settled.Tally);
        Assert.Equal(hit ? 3 : 8, 10 - final.Figures.Single(f => f.Id == target.Id).Damage);

        AttackTally Check(TableView view)
        {
            var roll = Assert.Single(view.Rolls);
            Assert.Null(roll.Tally);
            var estimate = Assert.IsType<AttackTally>(roll.Estimate);
            Assert.Equal(hit, estimate.Hit);
            Assert.Equal((3, 6, 1, 1, 0, dodge, hit ? 5 : 0), (estimate.Accuracy, estimate.Damage,
                estimate.Block, estimate.Surge, estimate.NetSurge, estimate.Dodge, estimate.NetDamage));
            Assert.Equal(melee ? null : (int?)distance, roll.Steps!.Accuracy.Need);
            Assert.Equal(2, roll.Steps.Accuracy.Dice);
            Assert.Equal(defendAgain ? 0 : 1, roll.Steps.BlockDice);
            if (defendAgain)
                Assert.Contains(roll.Steps.Modifiers, m => m.Field == "block" && m.Amount == 1 && m.Source is null);
            Assert.Contains(roll.Steps.Modifiers, m => m.Field == "accuracy" && m.Amount == -2);
            Assert.Contains(roll.Steps.Modifiers, m => m.Source == "校准" && m.Amount == 3);
            Assert.Equal(estimate.NetDamage, view.Action.Choice!.Options![0].MaxDamage);
            return estimate;
        }
    }

    [Theory]
    [InlineData("door", "range", false, "doorClosed")]
    [InlineData("door", "adjacent", true, "doorClosed")]
    [InlineData("wall", "range", true, "distance")]
    [InlineData("twoDoors", "range", false, "distance")]
    [InlineData("detour", "range", true, "sight")]
    [InlineData("minimum", "range", false, "distance")]
    [InlineData("healthy", "range", false, "ineligible")]
    public async Task AbilityExplainsBlockedTargetsBeforePaymentAndAfterReconnect(
        string layout, string kind, bool needsSight, string expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, customize: package =>
        {
            var map = package["maps"]![0]!;
            var edges = map["edges"]!.AsArray();
            // 相邻两格能从墙端看到对方。隔一格再把墙贴在目标近侧，才能绕行但不能直视。
            if (layout == "detour")
                edges.Add(new JsonObject { ["id"] = "v:4,1", ["kind"] = "wall" });
            else if (layout != "minimum")
            {
                for (var x = 3; x <= (layout == "twoDoors" ? 4 : 3); x++)
                for (var y = 0; y < map["height"]!.GetValue<int>(); y++)
                {
                    var door = y == 1 && layout != "wall";
                    edges.Add(new JsonObject { ["id"] = $"v:{x},{y}", ["kind"] = door ? "door" : "wall" });
                }
            }
            var effects = JsonNode.Parse("""
                [{"id":"repair","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"activated","timing":["effect.activate"],"cost":{"type":"action","amount":1},
                  "operations":[{"type":"choose","choiceId":"recipient","required":true,"prompt":"修复谁？",
                     "source":{"relation":"ally","includeSelf":true,"objectKind":"figure"}},
                    {"type":"recover","resource":"damage","amount":1,"target":{"kind":"context","selector":"choice.recipient"}}]}]
                """)!;
            var source = effects[0]!["operations"]![0]!["source"]!;
            source["kind"] = kind;
            if (kind == "range")
                source["range"] = 4;
            if (layout == "minimum")
                source["minRange"] = 2;
            if (needsSight)
            {
                source["lineOfSight"] = true;
                source["ignoreFigures"] = true;
            }
            package["effects"] = effects;
        });
        await using var player = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        var actor = await Deploy(player, "p1-unit-1", "p1", 2, 1, token);
        var ally = await Deploy(player, "p1-unit-2", "p1", layout == "minimum" ? 0 : 1, 1, token);
        var target = await Deploy(player, "p1-unit-3", "p1", layout is "twoDoors" or "detour" ? 4 : 3, 1, token);
        await player.Apply(new { type = "figure.adjust", figureId = ally.Id, damage = 1 }, token);
        if (layout != "healthy")
            await player.Apply(new { type = "figure.adjust", figureId = target.Id, damage = 1 }, token);
        var active = await player.Apply(new { type = "activation.start", groupId = actor.GroupId }, token);
        var button = Assert.Single(active.Action.Available, o => o.Type == "effect.activate");
        Assert.Equal([ally.Id], button.TargetIds);
        async Task Check(TableSession session, string? effectId, string? choiceId)
        {
            var result = await session.Invoke<TargetReasonView>("QueryTargetReason", [new
            {
                figureId = actor.Id, action = "effect.activate", effectId, choiceId,
                target = new { kind = "figure", id = target.Id }
            }], token);
            Assert.False(result.Ok);
            var reason = Assert.IsType<TargetReason>(result.Reason);
            Assert.Equal(expected, reason.Code);
            if (layout == "minimum")
            {
                Assert.Equal(1, reason.Current);
                Assert.Equal(2, reason.Limit);
            }
            else
                Assert.Null(reason.Current);
            Assert.Null(reason.Missing);
            if (expected == "doorClosed")
            {
                Assert.Equal("door", reason.Blocker?.Kind);
                Assert.Equal("v:3,1", reason.Blocker?.EdgeId);
            }
            else if (expected == "distance")
                Assert.Null(reason.Blocker);
        }
        await Check(player, button.Id, null);
        if (layout == "healthy")
            return; // 发动前不能把满血说成被门拦住。
        await player.Apply(new { type = "effect.activate", effectId = button.Id }, token);
        await using var refreshed = new TableSession(app, player.PlayerId);
        var view = await refreshed.Connect(room, "红方", token);
        var choice = view.Action.Choice!;
        Assert.Equal([ally.Id], choice.Options!.Select(o => o.Id));
        await Check(refreshed, null, choice.Id);
        var done = await refreshed.Apply(Choose(view, ally.Id), token);
        Assert.Equal(0, done.Figures.Single(f => f.Id == ally.Id).Damage);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false, true)]
    public async Task RepairTargetsAllowOneStepOrLegacyPayment(bool conditional, bool grantsFocus, bool legacy = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, customize: package =>
        {
            var effects = JsonNode.Parse("""
                [{"id":"repair","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"activated","timing":["effect.activate"],"cost":{"type":"action","amount":1},
                  "operations":[{"type":"choose","choiceId":"recipient","required":true,"prompt":"修复谁？",
                     "source":{"kind":"range","range":1,"relation":"ally","includeSelf":true,"objectKind":"figure"}},
                    {"type":"recover","resource":"damage","amount":1,"target":{"kind":"context","selector":"choice.recipient"}}]}]
                """);
            if (conditional)
            {
                var ops = effects![0]!["operations"]!;
                ops[1] = new JsonObject
                {
                    ["type"] = "if",
                    ["condition"] = JsonNode.Parse("""{"type":"compare","ref":"mission.id","operator":"eq","value":"other"}"""),
                    ["then"] = new JsonArray(ops[1]!.DeepClone()),
                    ["else"] = new JsonArray(ops[1]!.DeepClone())
                };
            }
            if (grantsFocus)
                effects![0]!["operations"]!.AsArray().Add(JsonNode.Parse("""
                    {"type":"applyCondition","conditionId":"focus","target":{"kind":"context","selector":"choice.recipient"}}
                    """));
            package["effects"] = effects;
        });
        await using var player = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        var actor = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var ally = await Deploy(player, "p1-unit-2", "p1", grantsFocus ? 5 : 2, 1, token);
        var start = new { type = "activation.start", groupId = actor.GroupId };
        if (!grantsFocus && !legacy)
        {
            var empty = await player.Apply(start, token);
            var disabled = Assert.Single(empty.Action.Available, o => o.Type == "effect.activate");
            Assert.False(disabled.Enabled);
            Assert.Empty(disabled.TargetIds!);
            Assert.Equal("没有能恢复伤害的目标", disabled.Reason);
            Assert.Equal(disabled.Reason, (await player.Do(new { type = "effect.activate", effectId = disabled.Id }, token)).Error);
            await player.Apply(new { type = "undo" }, token);
        }
        if (!grantsFocus)
            await player.Apply(new { type = "figure.adjust", figureId = ally.Id, damage = 1 }, token);
        var active = await player.Apply(start, token);
        var button = Assert.Single(active.Action.Available, o => o.Type == "effect.activate");
        var targetId = grantsFocus ? actor.Id : ally.Id;
        Assert.True(button.Enabled);
        Assert.Equal([targetId], button.TargetIds);
        Task<TargetReasonView> Reason(string id, string? choiceId = null) =>
            player.Invoke<TargetReasonView>("QueryTargetReason", [new
            {
                figureId = actor.Id, action = "effect.activate", effectId = button.Id, choiceId,
                target = new { kind = "figure", id }
            }], token);
        Assert.True((await Reason(targetId)).Ok);
        var blocked = await Reason(grantsFocus ? ally.Id : actor.Id);
        Assert.Equal(grantsFocus ? "distance" : "ineligible", blocked.Reason!.Code);
        if (grantsFocus)
            Assert.True(blocked.Reason.Nearest is { UsesMoveAction: true });
        TableView finished;
        if (legacy)
        {
            var pending = await player.Apply(new { type = "effect.activate", effectId = button.Id }, token);
            Assert.Equal(1, pending.Activation!.ActionsLeft);
            Assert.Equal([targetId], pending.Action.Choice!.Options!.Select(o => o.Id));
            Assert.True((await Reason(targetId, pending.Action.Choice.Id)).Ok);
            Assert.Equal("ineligible", (await Reason(actor.Id, pending.Action.Choice.Id)).Reason?.Code);
            finished = await player.Apply(Choose(pending, targetId), token);
            Assert.Equal(pending.Seq, finished.Seq);
        }
        else
        {
            // 读候选、在本地退回均不执行操作。提交无效目标也不得影响换人。
            Assert.False((await player.Do(new { type = "effect.activate", effectId = button.Id,
                targetId = grantsFocus ? ally.Id : actor.Id }, token)).Ok);
            Assert.Contains(active.Action.Available, o => o.Reselect && o.TargetIds!.Contains(ally.GroupId));
            var other = await player.Apply(new { type = "activation.start", groupId = ally.GroupId }, token);
            Assert.Equal(active.Seq + 1, other.Seq);
            Assert.Equal(ally.Id, other.Activation!.FigureId);
            active = await player.Apply(start, token);
            button = Assert.Single(active.Action.Available, o => o.Type == "effect.activate");
            finished = await player.Apply(new { type = "effect.activate", effectId = button.Id, targetId }, token);
        }
        Assert.Equal(active.Seq + 1, finished.Seq);
        Assert.Null(finished.Action.Choice);
        Assert.Equal(1, finished.Activation!.ActionsLeft);
        if (grantsFocus)
            Assert.Contains("focus", finished.Figures.Single(f => f.Id == actor.Id).Conditions);
        else
        {
            Assert.Equal(0, finished.Figures.Single(f => f.Id == ally.Id).Damage);
            Assert.DoesNotContain(finished.Action.Available, o => o.Type == "effect.activate" && o.Enabled);
        }
        var restored = await player.Apply(new { type = "undo" }, token);
        Assert.Equal(2, restored.Activation!.ActionsLeft);
        Assert.Equal(grantsFocus ? 0 : 1, restored.Figures.Single(f => f.Id == ally.Id).Damage);
    }

    [Fact]
    public async Task PrivateCheckEstimatesGuaranteedSuccessesBeforePassingReroll()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var group = package["scenarios"]![0]!["script"]!["setup"]!["groups"]![0]!;
        group["reserve"] = false;
        group["regionId"] = "depot";
        var unit = package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p1-unit-1")!;
        unit["figures"] = 1;
        unit["attributes"] = JsonNode.Parse("""{"insight":["strike","strike"]}""");
        package["effects"] = JsonNode.Parse("""
            [{"id":"inspect","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"activated","timing":["effect.activate"],"cost":{"type":"action","amount":1},
              "operations":[{"type":"test","target":{"kind":"self"},"attribute":"insight","difficulty":1}]},
             {"id":"retry","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"triggered","timing":["test.roll"],
              "operations":[{"type":"rerollDie","pool":"test","count":1,"choose":"optional"}]},
             {"id":"assist","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"triggered","timing":["test.resolve"],
              "operations":[{"type":"modifyRoll","roll":"current","field":"successes","delta":1}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var heroes = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, heroes.PlayerId, token);
        var initial = await heroes.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        await heroes.Apply(new { type = "activation.start", groupId = initial.Groups.First(g => g.Owner == "p2").Id }, token);
        await heroes.Apply(new { type = "activation.end" }, token);
        var active = await officer.Apply(new { type = "activation.start", groupId = initial.Groups.Single(g => g.Owner == "p1").Id }, token);
        var effect = Assert.Single(active.Action.Available, option => option.Type == "effect.activate");
        var pending = await officer.Apply(new { type = "effect.activate", effectId = effect.Id }, token);
        var estimate = Assert.Single(pending.Rolls).Test!;
        Assert.True(estimate.Passed);
        Assert.Equal(estimate.Rolled + 1, estimate.Total);
        Assert.Empty((await heroes.View(v => v.Seq == pending.Seq, token)).Rolls);
        var finished = await officer.Apply(Choose(pending, "@skip"), token);
        Assert.Equal(estimate, Assert.Single(finished.Rolls).Test);
    }

    private static object Attack(string attacker, string defender) =>
        new { type = "attack.declare", attackerFigureId = attacker, target = new { kind = "figure", id = defender } };

    private static object Choose(TableView view, string optionId) => new
    {
        type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId, seq = view.Seq,
        requestId = Guid.NewGuid().ToString()
    };

    private static async Task<FigureView> Deploy(TableSession player, string unitDefId, string owner,
        int x, int y, CancellationToken token)
    {
        var created = await player.Apply(new { type = "group.create", unitDefId, owner }, token);
        var figure = created.Figures.Single(figure => figure.Id == created.Groups[^1].FigureIds[0]);
        var placed = await player.Apply(new { type = "figure.move", figureId = figure.Id, x, y,
            reason = created.Story is not null && owner == "p1" ? "补记攻击演练站位" : null }, token);
        return placed.Figures.Single(item => item.Id == figure.Id);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(1, true)]
    public async Task IdenticalSurgesKeepTheirNumbersAndSeparateLimits(int first, bool stopEarly = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var room = await CreateRoom(app, token, rerolls: 0, melee: true, customize: package =>
        {
            var units = package["units"]!.AsArray();
            units.Single(u => (string?)u!["id"] == "p1-unit-1")!["surges"] =
                JsonNode.Parse("""[{"cost":1,"damage":1},{"cost":1,"damage":1}]""");
            units.Single(u => (string?)u!["id"] == "p2-unit-1")!["health"] = 10;
            SetFaces(package["dice"]!.AsArray().Single(d => (string?)d!["id"] == "strike")!, damage: 3, surge: 3);
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(opponent, "p2-unit-1", "p2", 2, 1, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var view = await player.Apply(Attack(attacker.Id, target.Id), token);
        var items = view.Action.Choice!.Options!.Where(o => o.Id != "finish").ToArray();
        Assert.Equal(2, items.Length);
        Assert.All(items, item => Assert.Equal(1, item.SurgeCost));
        Assert.All(items, item => Assert.Equal($"花 1 点：{item.SurgeLabel}", item.Label));
        Assert.Null(Assert.Single(view.Action.Choice.Options!, item => item.Id == "finish").SurgeCost);
        Assert.Contains("第 1 项", items[0].Label);
        Assert.Contains("第 2 项", items[1].Label);
        view = await player.Apply(Choose(view, items[first].Id), token);
        var other = Assert.Single(view.Action.Choice!.Options!, o => o.Id != "finish");
        Assert.Equal(items[1 - first].Id, other.Id);
        Assert.Equal(items[1 - first].Label, other.Label);
        if (stopEarly)
        {
            view = await player.Apply(Choose(view, "finish"), token);
            var roll = Assert.Single(view.Rolls);
            Assert.Equal(1, roll.Modifiers.SurgeSpent);
            var purchase = Assert.Single(roll.AttackDetails!, line => line.StartsWith("花 "));
            Assert.Equal("花 1 点电，使用「+1【伤害】（第 2 项）」。", purchase);
            return;
        }
        view = await player.Apply(Choose(view, other.Id), token);
        Assert.Null(view.Action.Choice);
        Assert.Equal(2, Assert.Single(view.Rolls).Modifiers.SurgeSpent);
        Assert.Equal(3, view.Figures.Single(f => f.Id == target.Id).Damage);
    }

    private static async Task<string> CreateRoom(TactableApp app, CancellationToken token, int accuracy = 3,
        int dodge = 0, int rerolls = 2, bool melee = false, bool area = false, string? testConditionId = null,
        bool chooseDice = false, bool scenarioAttack = false, int? testSurge = null, bool blockAdjacent = false,
        bool blastObjects = false, Action<JsonObject>? customize = null, string mode = "skirmish")
    {
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<JsonObject>("/api/packages/demo", token))!;
        package["id"] = "attack-test";
        var units = package["units"]!.AsArray();
        var attacker = units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
        attacker["attack"] = JsonNode.Parse($$"""
            {"type":"{{(melee ? "melee" : "ranged")}}","dice":["strike"],"rerolls":{{rerolls}},"focusDie":"green"}
            """);
        if (chooseDice)
            attacker["attack"]!["diceChoice"] = JsonNode.Parse("""{"count":3,"limits":{"strike":2,"green":2}}""");
        attacker["surges"] = JsonNode.Parse("""
            [{"cost":1,"pierce":2,"condition":"stun","textZh":"穿透并眩晕。 "},
             {"cost":1,"recoverDamage":1,"textZh":"恢复伤害"}]
            """);
        if (area)
            attacker["surges"] = JsonNode.Parse("""
                [{"cost":1,"blast":1,"cleave":2,"textZh":"第一道余波"},
                 {"cost":1,"blast":2,"cleave":1,"textZh":"第二道余波"}]
                """);
        var defender = units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
        defender["size"] = JsonNode.Parse("""{"w":2,"h":1}""");
        defender["health"] = area || testSurge is not null ? 10 : 3;
        defender["defense"] = JsonNode.Parse("""["guard"]""");
        if (blastObjects)
        {
            attacker["surges"] = JsonNode.Parse("""[{"cost":1,"blast":2}]""");
            defender["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            defender["health"] = 10;
            var tokens = package["tokens"]!.AsArray();
            tokens.Single(item => (string?)item!["id"] == "beacon")!["attackable"] = JsonNode.Parse("""{"health":8}""");
            var crate = tokens.Single(item => (string?)item!["id"] == "crate")!;
            crate["terrain"] = "#";
            crate["attackable"] = JsonNode.Parse("""{"health":8,"attackerSeats":[]}""");
            var door = package["maps"]![0]!["edges"]!.AsArray().Single(edge => (string?)edge!["id"] == "v:6,4")!;
            door["attackable"] = JsonNode.Parse("""{"health":8,"attackerSeats":[]}""");
        }
        var dice = package["dice"]!.AsArray();
        SetFaces(dice.Single(die => (string?)die!["id"] == "strike")!, damage: 3, surge: 2, accuracy);
        SetFaces(dice.Single(die => (string?)die!["id"] == "guard")!, block: 2, dodge: dodge);
        var green = new JsonObject { ["id"] = "green", ["name"] = "绿骰", ["color"] = "green", ["pool"] = "attack" };
        SetFaces(green, surge: testSurge ?? 0);
        dice.Add(green);
        var conditions = package["conditions"]!.AsArray();
        conditions.Add(new JsonObject { ["id"] = "focus", ["name"] = "专注", ["color"] = "green" });
        conditions.Add(new JsonObject { ["id"] = "stun", ["name"] = testConditionId == "stun" ? "测试状态" : "眩晕",
            ["color"] = "purple" });
        if (testConditionId is not null and not "stun")
            conditions.Add(new JsonObject { ["id"] = testConditionId, ["name"] = "测试状态", ["color"] = "purple" });

        if (scenarioAttack)
            foreach (var scenario in package["scenarios"]!.AsArray())
                scenario!["attackOverrides"] = JsonNode.Parse("""
                    [{"unitDefId":"p1-unit-1","seat":"p1","attack":{"type":"melee","dice":["green","strike"]},"surges":[]}]
                    """);
        if (testSurge is not null)
        {
            attacker["attributes"] = JsonNode.Parse("""{"strength":["green"]}""");
            var scenarioId = package["scenarios"]!.AsArray().First()!["id"]!.GetValue<string>();
            package["effects"] = JsonNode.Parse($$"""
                [{"id":"test-before-strike","schemaVersion":1,"source":{"kind":"scenario","ref":"{{scenarioId}}"},
                  "mode":"triggered","timing":["attack.declare"],"operations":[
                    {"type":"test","target":{"kind":"attacker"},"attribute":"strength","difficulty":1,"onSuccess":[
                      {"type":"addSurge","ability":{"cost":1,"damage":2,"textZh":"重击"} }]}]}]
                """);
        }
        if (blockAdjacent)
            package["effects"] = JsonNode.Parse("""
                [{"id":"short-range-blind-spot","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"passive","timing":["attack.targetCheck"],"conditions":{"type":"all","all":[
                    {"type":"compare","ref":"attack.targetKind","operator":"eq","value":"figure"},
                    {"type":"compare","ref":"attack.distance","operator":"eq","value":1}]},
                  "operations":[{"type":"blockAttackTarget"}]}]
                """);
        customize?.Invoke(package);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        return await TableSession.Create(http, token, mode: mode, packageId: "attack-test");
    }

    private static void SetFaces(JsonNode die, int damage = 0, int surge = 0, int accuracy = 0, int block = 0, int dodge = 0, int evade = 0)
    {
        var faces = Enumerable.Range(0, 6).Select(_ => new JsonObject
        {
            ["damage"] = damage, ["surge"] = surge, ["accuracy"] = accuracy, ["block"] = block, ["dodge"] = dodge, ["evade"] = evade
        }).ToArray();
        die["faces"] = new JsonArray(faces);
    }

    private static void ObserveStages(TactableApp app, List<string> stages)
    {
        var hooks = app.Services.GetRequiredService<RuleHooks>();
        foreach (var timing in new[] { RuleTiming.AttackDeclare, RuleTiming.AttackRoll, RuleTiming.FigureDefeated,
            RuleTiming.AttackAfter, RuleTiming.AfterAction })
            hooks.Register(timing, RuleHookScope.Mission, 0, $"observe-{timing}", (context, trigger) =>
            {
                if (trigger.Timing == RuleTiming.FigureDefeated)
                    Assert.Contains(context.Board.Figures, figure => figure.Defeated && figure.X is null);
                stages.Add(trigger.Timing);
            });
    }
}

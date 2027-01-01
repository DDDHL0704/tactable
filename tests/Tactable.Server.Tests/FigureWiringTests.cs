using System.Text.Json;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Tests;

public sealed class FigureWiringTests
{
    [Fact]
    public async Task GroupDisplayCountsOnlyVisibleNamesOnTheBoardAcrossBothSeats()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var single = package.Units.First(u => u.Figures == 1);
        var pair = package.Units.First(u => u.Figures == 2);
        var guard = new FigureView("a1", "a", "p2", single.Id, "警卫 1", 1, 2, 1, 1, 0, 0, [], [], false);
        var other = guard with { Id = "b1", GroupId = "b", Owner = "p1", X = 2 };
        var scout = guard with { Id = "c1", GroupId = "c", UnitDefId = pair.Id, Label = "巡逻队 1", X = 3 };
        var board = new BoardState(package.Maps[0], 1, "p2")
        {
            Story = new("training", "supplies", 1),
            Groups = [new("a", "p2", single.Id, "警卫", false, ["a1"]),
                new("b", "p1", single.Id, "警卫", false, ["b1"]),
                new("c", "p2", pair.Id, "巡逻队", false, ["c1", "c2"])],
            Figures = [guard, scout, scout with { Id = "c2", Label = "巡逻队 2", X = null, Y = null, Defeated = true }]
        };
        var room = new RoomState("room", "code", "训练场", "campaign", package, "supplies", DateTimeOffset.UtcNow, [], board);
        string Name(string? seat = null) => GroupDisplay.InSentence(room, board, guard, seat);

        Assert.Equal("巡逻队 1", GroupDisplay.InSentence(room, board, scout));
        Assert.Equal("警卫", Name());
        board.Story.UnrevealedReserveGroups.Add("b", ["b1"]);
        board.Figures.Add(other);
        Assert.Equal("警卫", Name());
        Assert.Equal("警卫", Name("p2"));
        Assert.Equal("警卫 1", Name("p1"));
        board.Story.UnrevealedReserveGroups.Clear();
        Assert.Equal("警卫 1", Name());
        Assert.Equal(Name(), Name("p1"));
        Assert.Equal(Name(), Name("p2"));
        board.Figures[^1] = other with { X = null, Y = null };
        Assert.Equal("警卫", Name());
        Assert.Equal("警卫 1", GroupDisplay.Figure(board, guard));
    }

    [Fact]
    public async Task DeferredPriorityOnlyRestrictsTheOwnersReadyGroupsUntilRecovery()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var unit = demo.Units.Single(item => item.Id == "p1-unit-1");
        var package = demo with
        {
            Effects = [new("hold", 1, new("unit", unit.Id), "passive", [RuleTiming.FigureDefeatCheck],
                [new("deferDefeatUntilActivation")])]
        };
        var guard = new FigureView("guard", "a", "p1", unit.Id, "警卫", 1, 2, 1, 1, 0, 0, [], [], false);
        var board = new BoardState(package.Maps[0], 1, "p2")
        {
            Figures = [guard, guard with { Id = "ally", GroupId = "b", X = 2 },
                guard with { Id = "enemy", Owner = "p2", GroupId = "c", X = 3 }]
        };
        foreach (var figure in board.Figures)
            board.Groups.Add(new GroupView(figure.GroupId, figure.Owner, unit.Id, "警卫组", false, [figure.Id]).WithActivations(1, 0));
        var room = new RoomState("room", "code", "货运站", "campaign", package, "supplies", DateTimeOffset.UtcNow, [], board);
        var rules = new RuleBatchContext(room, board, "p1", null, new RuleHooks(), new("伤害"));
        string[] Options() => BoardActions.AvailableActivationGroups(board).Select(group => group.Id).ToArray();

        Assert.False(FigureDamage.ApplyDamage(rules, guard.Id, unit.Health).Defeated);
        Assert.Equal(["a", "b", "c"], Options());
        ActionEngine.SetActivationLimits(board, guard, new(PriorityWhileDefeatDeferred: true));
        Assert.Equal(["a", "c"], Options());
        Assert.Equal("p2", BoardActions.ActivationTurn(board));
        var saved = JsonSerializer.Deserialize<BoardState>(JsonSerializer.Serialize(board, Database.Json), Database.Json)!;
        saved.Groups[0] = saved.Groups[0].WithActivations(1, 1);
        Assert.Equal(["b", "c"], BoardActions.AvailableActivationGroups(saved).Select(group => group.Id));
        FigureDamage.RecoverDamage(rules, guard.Id, 1);
        Assert.Equal(["a", "b", "c"], Options());
    }

    [Fact]
    public async Task LethalDamageWaitsForTheFiguresActivationEndAndKeepsItsSource()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var unit = demo.Units.Single(item => item.Id == "p1-unit-1");
        var source = new EffectSource("unit", unit.Id);
        var package = demo with
        {
            Id = "deferred-defeat",
            Effects =
            [
                new("stay-in-play", 1, source, "passive", [RuleTiming.FigureDefeatCheck], [new("deferDefeatUntilActivation")]),
                new("no-recovery", 1, source, "passive", [RuleTiming.DamageRecoverCheck], [new("blockDamageRecovery")])
            ]
        };
        using var imported = await http.PutAsJsonAsync("/api/packages/deferred-defeat", package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync());

        var figure = new FigureView("infantry", "patrol", "p1", unit.Id, "巡线员", 1, 2, 1, 1, 0, 0, [], [], false);
        var ally = figure with { Id = "ally", X = 3 };
        var board = new BoardState(package.Maps[0], 1, "p1")
        {
            Figures = [figure, ally],
            Groups = [new GroupView("patrol", "p1", unit.Id, "巡线组", false, [figure.Id, ally.Id]).WithActivations(1, 0)]
        };
        var room = new RoomState("room", "code", "货运站", "skirmish", package, "supplies", DateTimeOffset.UtcNow, [], board);
        var hooks = new RuleHooks();
        var defeats = new List<FigureDefeatEvent>();
        hooks.Register(RuleTiming.ActivationEnd, RuleHookScope.Mission, 0, "test.activationEnd", (rules, _) =>
        {
            var current = rules.Board.Figures.Single(item => item.Id == figure.Id);
            Assert.False(current.Defeated);
            Assert.True(EffectRuntime.DefeatDeferred(room, rules.Board, current));
        });
        hooks.Register(RuleTiming.FigureDefeated, RuleHookScope.Mission, 0, "test.defeat",
            (_, trigger) => defeats.Add(trigger.Data!.Value.Deserialize<FigureDefeatEvent>(Database.Json)!));
        var rules = new RuleBatchContext(room, board, "p1", null, hooks, new("伤害"));

        ActionEngine.StartFigure(board, new("patrol", "p1", null, 0, []), ally);
        var allyActivation = board.Activation!;
        Assert.False(FigureDamage.ApplyDamage(rules, figure.Id, unit.Health, sourceFigureId: ally.Id).Defeated);
        var changes = rules.TakeChanges(figure.Id)!;
        Assert.Contains(changes, c => c.Kind == "damage" && c.Amount == unit.Health);
        var deferred = Assert.Single(changes, c => c.Kind == "ruling");
        Assert.Equal("defeat", deferred.Subject);
        Assert.Equal("defer", deferred.Reason);
        Assert.Equal("activationEnd", deferred.Until);
        ActionEngine.EndActivation(rules, allyActivation);
        rules.Drain();
        Assert.Empty(defeats);

        var active = ActionEngine.StartFigure(board, board.Activation!, figure);
        Assert.False(FigureDamage.CanConfirmDefeat(room, board, board.Figures[0]));
        Assert.Equal(unit.Health, FigureDamage.RecoverDamage(rules, figure.Id, unit.Health).Damage);
        rules.Drain();
        Assert.Empty(defeats);

        board = JsonSerializer.Deserialize<BoardState>(JsonSerializer.Serialize(board, Database.Json), Database.Json)!;
        room = room with { Board = board };
        rules = new RuleBatchContext(room, board, "p1", null, hooks, new("激活结束"));
        ActionEngine.EndActivation(rules, active);
        Assert.False(board.Figures[0].Defeated);
        rules.Drain();

        Assert.True(board.Figures[0].Defeated);
        Assert.Equal(ally.Id, Assert.Single(defeats).SourceFigureId);
        Assert.Empty(board.Effects.DeferredDefeats);
        Assert.False(EffectRuntime.DefeatDeferred(room, board, ally));
        Assert.True(EffectRuntime.DefeatDeferred(room, board with { Round = 2 }, ally));
    }

    [Fact]
    public async Task EffectAttributeTestAddsAndConsumesFocusInItsBatch()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var gray = new DieDef("check-gray", "灰骰", "gray", "attack",
            Enumerable.Repeat(new DieFace(0, 0, 0, 0, 0, 0, null), 6).ToArray());
        var green = new DieDef("check-green", "绿骰", "green", "attack",
            Enumerable.Repeat(new DieFace(0, 1, 0, 0, 0, 0, null), 6).ToArray());
        var check = JsonSerializer.Deserialize<EffectDef>("""
            {
              "id":"scout-check", "schemaVersion":1, "source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"triggered", "timing":["activation.start"],
              "operations":[{"type":"test","attribute":"skill","difficulty":1,"target":{"kind":"self"},
                "onSuccess":[{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}]}]
            }
            """, Database.Json)!;
        var conditionResponse = JsonSerializer.Deserialize<EffectDef>("""
            {
              "id":"condition-response", "schemaVersion":1, "source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"triggered", "timing":["condition.applied"],
              "operations":[{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}]
            }
            """, Database.Json)!;
        const string packageId = "effect-check-focus";
        var package = demo with
        {
            Id = packageId,
            Dice = [.. demo.Dice, gray, green],
            Conditions = [.. demo.Conditions.Where(item => item.Id != "focus"), new("focus", "专注", "green")],
            Units = demo.Units.Select(unit => unit.Id == "p1-unit-1"
                ? unit with { Attributes = new() { ["skill"] = [gray.Id] } } : unit).ToArray(),
            Effects = [check, conditionResponse]
        };
        using var imported = await http.PutAsJsonAsync($"/api/packages/{packageId}", package, token);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        var roomId = await TableSession.Create(http, token, packageId: packageId);
        await using var player = new TableSession(app);
        await player.Join(roomId, "指挥官", "p1", token);
        var created = await player.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var figure = created.Figures[0];
        await player.Apply(new { type = "figure.move", figureId = figure.Id, x = 3, y = 1 }, token);
        await player.Apply(new { type = "figure.adjust", figureId = figure.Id, conditionsAdd = new[] { "focus" } }, token);
        var resolved = await player.Apply(new { type = "activation.start", groupId = figure.GroupId }, token);
        Assert.Equal(new[] { gray.Id, green.Id }, Assert.Single(resolved.Rolls).Dice.Select(die => die.DieId));
        Assert.Equal(2, resolved.Trackers.Single(tracker => tracker.Id == "vp-p1").Value);
        Assert.DoesNotContain("focus", resolved.Figures.Single(item => item.Id == figure.Id).Conditions);

        var undone = await player.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Rolls);
        Assert.Equal(1, undone.Trackers.Single(tracker => tracker.Id == "vp-p1").Value);
        Assert.Contains("focus", undone.Figures.Single(item => item.Id == figure.Id).Conditions);
    }

    [Fact]
    public async Task BleedingAfterAnActionContinuesAfterRestartAndCanBeUndoneWithDefeat()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var playerId = Guid.NewGuid().ToString();
        string roomId;
        string figureId;
        string choiceId;
        long seq;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            // 真实行动在本人的激活内支付。用行动中的待选暂停，重启后接着结算流血。
            var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
            var order = new EffectDef("order", 1, new("unit", "p1-unit-1"), "activated", [RuleTiming.EffectActivate],
                JsonSerializer.Deserialize<EffectOp[]>("""
                    [{"type":"choose","choiceId":"route","prompt":"选择路线","required":true,
                      "source":[{"id":"continue","label":"前进"},{"id":"hold","label":"留守"}]}]
                    """, Database.Json)!) { Cost = new("action", 1) };
            var package = demo with { Id = "resume-order", Effects = [order] };
            using var imported = await http.PutAsJsonAsync("/api/packages/resume-order", package, token);
            Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
            roomId = await TableSession.Create(http, token, "campaign", package.Id);
            await using var player = new TableSession(app, playerId);
            await player.Join(roomId, "指挥官", "p1", token);
            var created = await player.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
            figureId = created.Figures[^1].Id;
            await player.Apply(new { type = "figure.move", figureId, x = 3, y = 1 }, token);
            await player.Apply(new { type = "figure.adjust", figureId, damage = 2, strain = 1, conditionsAdd = new[] { "bleed" } }, token);
            var active = await player.Apply(new { type = "activation.start", groupId = created.Groups[^1].Id, figureId }, token);
            var action = Assert.Single(active.Action.Available, option => option.Type == "effect.activate");
            var paused = await player.Apply(new { type = "effect.activate", effectId = action.Id }, token);
            choiceId = paused.Action.Choice!.Id!;
            seq = paused.Seq;
            Assert.False(paused.Figures.Single(figure => figure.Id == figureId).Defeated);
            Assert.Null(paused.PendingDefeat);

            await using var reconnected = new TableSession(app, playerId);
            Assert.Equal(choiceId, (await reconnected.Connect(roomId, "指挥官", token)).Action.Choice!.Id);
            await using var spectator = new TableSession(app);
            var publicView = await spectator.Connect(roomId, "旁观者", token);
            Assert.Null(publicView.Action.Choice!.Id);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var restored = new TableSession(restarted, playerId);
        Assert.Equal(choiceId, (await restored.Connect(roomId, "指挥官", token)).Action.Choice!.Id);
        var finished = await restored.Apply(new { type = "choice.resolve", choiceId, optionId = "continue", seq, requestId = "继续行动" }, token);
        Assert.Equal(seq, finished.Seq);
        Assert.Null(finished.Action.Choice);
        var defeated = finished.Figures.Single(figure => figure.Id == figureId);
        Assert.True(defeated.Defeated);
        Assert.Null(defeated.X);
        Assert.Equal(0, defeated.Damage);
        Assert.Equal(0, defeated.Strain);
        Assert.Empty(defeated.Conditions);
        Assert.Null(finished.PendingDefeat);
        Assert.Contains(finished.Log, entry => entry.Seq == seq && entry.Text.Contains("流血"));

        var undone = await restored.Apply(new { type = "undo" }, token);
        var original = undone.Figures.Single(figure => figure.Id == figureId);
        Assert.False(original.Defeated);
        Assert.Equal(3, original.X);
        Assert.Equal(2, original.Damage);
        Assert.Equal(1, original.Strain);
        Assert.Equal("bleed", Assert.Single(original.Conditions));
        Assert.All(undone.Log.Where(entry => entry.Seq == seq), entry => Assert.True(entry.Undone));
    }

    [Theory]
    [InlineData("recover", false, true)]
    [InlineData("pass", true, true)]
    [InlineData("pass", true, false)]
    public async Task BeforeDefeatChoiceSurvivesRestartAndControlsRemoval(string option, bool defeated, bool hasSource)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var playerId = Guid.NewGuid().ToString();
        string roomId;
        string figureId;
        string choiceId;
        long seq;

        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
            var replace = JsonSerializer.Deserialize<EffectDef>("""
                {
                  "id":"replace-removal", "schemaVersion":1, "source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"replacement", "timing":["figure.beforeDefeat"],
                  "choices":[{"id":"decision","prompt":"使用救援吗？","optionIds":["recover","pass"]}],
                  "operations":[{"type":"if",
                    "condition":{"type":"compare","ref":"choice.decision","operator":"eq","value":"recover"},
                    "then":[{"type":"replaceDefeat","operations":[{"type":"recover","amount":3,"resource":"damage"}]}]
                  }]
                }
                """, Database.Json)!;
            using var imported = await http.PutAsJsonAsync("/api/packages/defeat-window",
                demo with { Id = "defeat-window", Effects = [replace] }, token);
            Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

            roomId = await TableSession.Create(http, token, "campaign", packageId: "defeat-window");
            await using var player = new TableSession(app, playerId);
            await player.Join(roomId, "指挥官", "p1", token);
            var created = await player.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
            figureId = created.Figures[0].Id;
            await player.Apply(new { type = "figure.move", figureId, x = 3, y = 1 }, token);
            app.Services.GetRequiredService<RuleHooks>().Register(RuleTiming.RoundStatus, RuleHookScope.Mission, 0,
                "test.lethalDamage", (rules, _) =>
                    FigureDamage.ApplyDamage(rules, figureId, 8, sourceFigureId: hasSource ? figureId : null));

            var paused = await player.Apply(new { type = "round.end" }, token);
            var figure = paused.Figures.Single(item => item.Id == figureId);
            Assert.False(figure.Defeated);
            Assert.Equal(3, figure.X);
            Assert.Equal(3, figure.Damage);
            Assert.Null(paused.PendingDefeat);
            choiceId = paused.Action.Choice!.Id!;
            seq = paused.Seq;
        }

        await using var restarted = new TactableApp(storage.DataPath);
        restarted.Services.GetRequiredService<RuleHooks>().Register(RuleTiming.FigureDefeated, RuleHookScope.Mission, 0,
            "test.defeatObserved", (rules, trigger) =>
            {
                var values = EffectRuntime.ReadWindow(rules, trigger).Values!;
                Assert.Equal(hasSource ? figureId : null, EffectRuntime.Text(values.GetValueOrDefault("defeat.source")));
                rules.Log("test.defeatObserved", "棋子已移除");
            });
        await using var playerAfterRestart = new TableSession(restarted, playerId);
        Assert.Equal(choiceId, (await playerAfterRestart.Connect(roomId, "指挥官", token)).Action.Choice!.Id);
        var finished = await playerAfterRestart.Apply(new { type = "choice.resolve", choiceId, optionId = option, seq,
            requestId = "defeat-choice" }, token);
        var resolved = finished.Figures.Single(item => item.Id == figureId);
        Assert.Equal(defeated, resolved.Defeated);
        Assert.Equal(defeated ? (int?)null : 3, resolved.X);
        Assert.Equal(0, resolved.Damage);
        Assert.Equal(defeated, finished.Log.Any(entry => entry.Seq == seq && entry.Text == "棋子已移除"));
        var replacements = finished.Log.Where(entry => entry.Seq == seq).SelectMany(entry => entry.Changes ?? [])
            .Where(change => change.Kind == "ruling" && change.Subject == "defeat" && change.Reason == "replace");
        if (defeated)
            Assert.Empty(replacements);
        else
            Assert.Equal(figureId, Assert.Single(replacements).FigureId);

        var undone = await playerAfterRestart.Apply(new { type = "undo" }, token);
        var original = undone.Figures.Single(item => item.Id == figureId);
        Assert.False(original.Defeated);
        Assert.Equal(0, original.Damage);
        Assert.Equal(3, original.X);
        Assert.Null(undone.Action.Choice);
    }

    [Theory]
    [InlineData(true, "recover", false)]
    [InlineData(true, "pass", true)]
    [InlineData(false, null, true)]
    public async Task FirstWoundCanBeReplacedOnlyByEffectsThatAskForIt(bool includesWound, string? option, bool wounded)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var playerId = Guid.NewGuid().ToString();
        string roomId;
        string figureId;
        TableView paused;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
            var timing = includesWound ? """["figure.beforeDefeat","figure.beforeWound"]""" : """["figure.beforeDefeat"]""";
            var rescue = JsonSerializer.Deserialize<EffectDef>($$$"""
                {
                  "id":"rescue", "schemaVersion":1, "source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"replacement", "timing":{{{timing}}},
                  "conditions":{"type":"hasTargets","target":{"kind":"context","selector":"defeat.figure","objectKind":"hero"}},
                  "choices":[{"id":"decision","prompt":"使用急救吗？","optionIds":["recover","pass"]}],
                  "operations":[{"type":"if",
                    "condition":{"type":"compare","ref":"choice.decision","operator":"eq","value":"recover"},
                    "then":[{"type":"replaceDefeat","operations":[{"type":"recover","amount":3,"resource":"damage"}]}]
                  }]
                }
                """, Database.Json)!;
            using var imported = await http.PutAsJsonAsync("/api/packages/wound-window",
                demo with
                {
                    Id = "wound-window", Effects = [rescue],
                    // 没有故事书时，有耐力值的英雄方单位才算英雄。
                    Units = [.. demo.Units.Select(unit => unit.Id == "p2-unit-1" ? unit with { Strain = 4 } : unit)]
                }, token);
            Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
            var health = demo.Units.Single(unit => unit.Id == "p2-unit-1").Health;

            roomId = await TableSession.Create(http, token, "campaign", packageId: "wound-window");
            await using var player = new TableSession(app, playerId);
            await player.Join(roomId, "英雄", "p2", token);
            var created = await player.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token);
            figureId = created.Figures[0].Id;
            await player.Apply(new { type = "figure.move", figureId, x = 3, y = 1 }, token);
            app.Services.GetRequiredService<RuleHooks>().Register(RuleTiming.RoundStatus, RuleHookScope.Mission, 0,
                "test.lethalDamage", (rules, _) => FigureDamage.ApplyDamage(rules, figureId, health));
            paused = await player.Apply(new { type = "round.end" }, token);
            Assert.Equal(includesWound, paused.Action.Choice is not null);
            Assert.Equal(!includesWound, Current(paused).IsWounded);
            if (!includesWound)
                return;
            Assert.Equal(health, Current(paused).Damage);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var restored = new TableSession(restarted, playerId);
        var choice = (await restored.Connect(roomId, "英雄", token)).Action.Choice!;
        Assert.Equal(paused.Action.Choice!.Id, choice.Id);
        var finished = await restored.Apply(new { type = "choice.resolve", choiceId = choice.Id, optionId = option,
            seq = paused.Seq, requestId = "wound-choice" }, token);
        Assert.Equal(wounded, Current(finished).IsWounded);
        Assert.Equal(wounded ? 0 : Current(paused).Damage - 3, Current(finished).Damage);
        Assert.Equal(3, Current(finished).X);
        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.False(Current(undone).IsWounded);
        Assert.Equal(0, Current(undone).Damage);

        FigureView Current(TableView view) => view.Figures.Single(item => item.Id == figureId);
    }

    [Theory]
    [InlineData("figure.rest", 0, true)]
    [InlineData("figure.conditionDiscard", 2, false)]
    public async Task FigureActionSpendsOneActionAndCanResumeAndUndo(
        string operation, int expectedDamage, bool expectedBleeding)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var playerId = Guid.NewGuid().ToString();
        string roomId;
        string figureId;
        string choiceId;
        long seq;
        int startingActions;
        await using (var app = new TactableApp(storage.DataPath))
        {
            RegisterActionChoice(app, operation);
            using var http = app.CreateClient();
            var package = await StoryDataTests.StoryPackage(http);
            var definition = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-3")!;
            definition["strain"] = 4;
            using var imported = await StoryDataTests.Import(http, package);
            imported.EnsureSuccessStatusCode();

            await using var player = new TableSession(app, playerId);
            roomId = await StoryEngineTests.Start(http, playerId, token);
            var table = await player.Connect(roomId, "巡线员", token);
            var figure = table.Figures.First(item => item.Owner == "p2");
            figureId = figure.Id;
            await player.Apply(new { type = "figure.move", figureId, x = 1, y = 1, reason = "布置测试棋子" }, token);
            await player.Apply(new { type = "figure.adjust", figureId, strain = 1, damage = 2, conditionsAdd = new[] { "bleed", "stun" } }, token);
            var attempt = new { type = operation, figureId, conditionId = "bleed" };
            var rejected = await player.Do(attempt, token);
            Assert.False(rejected.Ok);
            Assert.Equal("请先开始激活", rejected.Error);

            var begin = await player.Apply(new { type = "activation.start", groupId = figure.GroupId, figureId }, token);
            startingActions = begin.Action.ActionsLeft;
            if (operation == "figure.conditionDiscard")
            {
                var invalid = await player.Do(new { type = operation, figureId, conditionId = "focus" }, token);
                Assert.False(invalid.Ok);
                Assert.Equal("这个状态不能用特殊行动弃置", invalid.Error);
            }

            var paused = await player.Apply(attempt, token);
            choiceId = paused.Action.Choice!.Id!;
            seq = paused.Seq;
            Assert.Equal(startingActions - 1, paused.Action.ActionsLeft);
            await using var reconnected = new TableSession(app, playerId);
            Assert.Equal(choiceId, (await reconnected.Connect(roomId, "巡线员", token)).Action.Choice!.Id);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        RegisterActionChoice(restarted, operation);
        await using var restored = new TableSession(restarted, playerId);
        Assert.Equal(choiceId, (await restored.Connect(roomId, "巡线员", token)).Action.Choice!.Id);
        var finished = await restored.Apply(new { type = "choice.resolve", choiceId, optionId = "continue", seq, requestId = "继续行动" }, token);
        Assert.Equal(seq, finished.Seq);
        Assert.Null(finished.Action.Choice);
        Assert.Equal(startingActions - 1, finished.Action.ActionsLeft);
        var after = finished.Figures.Single(item => item.Id == figureId);
        Assert.Equal(expectedDamage, after.Damage);
        Assert.Equal(1, after.Strain);
        Assert.Contains("stun", after.Conditions);
        Assert.Equal(expectedBleeding, after.Conditions.Contains("bleed"));
        Assert.Equal(expectedBleeding, finished.Log.Any(entry => entry.Seq == seq && entry.Text.Contains("因流血承受 1 点疲劳")));

        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.Equal(startingActions, undone.Action.ActionsLeft);
        var before = undone.Figures.Single(item => item.Id == figureId);
        Assert.Equal(2, before.Damage);
        Assert.Equal(1, before.Strain);
        Assert.Contains("bleed", before.Conditions);
        Assert.All(undone.Log.Where(entry => entry.Seq == seq), entry => Assert.True(entry.Undone));
    }

    [Fact]
    public async Task RuleDamageWoundsAndWithdrawsWithTheOriginalCellAndAnActivationEvent()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await StoryDataTests.StoryPackage(http)).Deserialize<PackageDef>(Database.Json)!;
        var unit = package.Units.Single(item => item.Id == "p2-unit-3") with
        {
            Health = 8, Strain = 4, Wounded = new(6, 3, null, null, null, null, null, null, null)
        };
        package = package with { Units = [unit] };
        var figure = new FigureView("hero", "team", "p2", unit.Id, "巡线员", 1, 2, 1, 1, 0, 4, [], [], false)
            { Health = 9 };
        var board = new BoardState(package.Maps[0], 1, "p2")
        {
            Figures = [figure],
            Groups = [new GroupView("team", "p2", unit.Id, "巡线组", false, [figure.Id]).WithActivations(2, 0)],
            Activation = new("team", "p2", figure.Id, 2, [])
        };
        var room = new RoomState("room", "code", "货运站", "campaign", package, "supplies", DateTimeOffset.UtcNow, [], board);
        var hooks = new RuleHooks();
        var observed = new List<FigureDefeatEvent>();
        hooks.Register(RuleTiming.FigureDefeated, RuleHookScope.Mission, 0, "test.defeat",
            (_, trigger) => observed.Add(trigger.Data!.Value.Deserialize<FigureDefeatEvent>(Database.Json)!));
        var rules = new RuleBatchContext(room, board, "p1", null, hooks, new("伤害"));

        var wounded = FigureDamage.ChangeStrain(rules, figure.Id, StrainMode.Suffer, 9);
        Assert.Equal("overflow", Assert.Single(rules.Logs.SelectMany(l => l.Changes ?? [])
            .Concat(rules.TakeChanges() ?? []), change => change.Kind == "damage").Reason);
        Assert.True(wounded.IsWounded);
        Assert.Equal(7, wounded.Health);
        Assert.Equal(3, wounded.Strain);
        Assert.Equal(0, wounded.Damage);
        Assert.NotNull(board.Activation);
        Assert.Empty(observed);
        rules.Drain();
        var first = Assert.Single(observed);
        Assert.Equal(FigureDefeatKind.Wounded, first.Kind);
        Assert.True(first.EndActivation);
        Assert.Equal(new(1, 2), first.TokenDropOrigin);

        var withdrawn = FigureDamage.ApplyDamage(rules, figure.Id, 7);
        Assert.True(withdrawn.IsWithdrawn);
        Assert.True(withdrawn.Defeated);
        Assert.Null(withdrawn.X);
        Assert.Empty(withdrawn.Conditions);
        Assert.Equal(0, board.Groups[0].ActivationTokens);
        Assert.NotNull(board.Activation);
        rules.Drain();
        Assert.Equal(FigureDefeatKind.Withdrawn, observed[1].Kind);
        Assert.True(observed[1].EndActivation);
        Assert.Equal("英雄已退出任务",
            Assert.Throws<OperationError>(() => FigureDamage.ApplyDamage(rules, figure.Id, 1)).Message);
    }

    [Fact]
    public async Task StateQueriesAndRollConsumptionKeepLaterFocus()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await StoryDataTests.StoryPackage(http)).Deserialize<PackageDef>(Database.Json)!;
        package = package with
        {
            Conditions = [new("stun", "眩晕", ""), new("focus", "专注", ""),
                new("weak", "虚弱", ""), new("hidden", "隐匿", ""), new("bleed", "流血", "")],
            Dice = [new("green", "绿骰", "", "attack", [])]
        };
        var unit = package.Units[0];
        var figure = new FigureView("guard", "team", "p1", unit.Id, "守卫", 1, 2, 1, 1, 0, 0,
            ["stun", "focus", "weak", "hidden", "bleed"], [], false);
        var board = new BoardState(package.Maps[0], 1, "p1") { Figures = [figure] };
        var room = new RoomState("room", "code", "货运站", "skirmish", package, "supplies", DateTimeOffset.UtcNow, [], board);
        var hooks = new RuleHooks();
        FigureConditionHooks.Register(hooks);
        var rules = new RuleBatchContext(room, board, "p1", null, hooks, new("状态"));

        Assert.Equal("眩晕时不能攻击，先解除眩晕", FigureConditionHooks.AttackBlocked(package, board, figure));
        Assert.Equal("眩晕不能主动离格", FigureConditionHooks.MoveBlocked(package, board, figure, voluntary: true));
        Assert.Null(FigureConditionHooks.MoveBlocked(package, board, figure, voluntary: false));
        Assert.Equal(new[] { "stun", "bleed" }, FigureConditionHooks.Discardable(board, package, figure));
        Assert.Equal("这个状态不能用特殊行动弃置",
            Assert.Throws<OperationError>(() => FigureConditionHooks.Discard(board, package, figure, "focus")).Message);
        figure = FigureConditionHooks.Discard(board, package, figure, "stun");
        Assert.Null(FigureConditionHooks.AttackBlocked(package, board, figure));

        var roll = FigureConditionHooks.CaptureRoll(rules, figure.Id, ConditionRollRole.Attack);
        var saved = JsonSerializer.SerializeToElement(roll, Database.Json).Deserialize<ConditionRollSnapshot>(Database.Json)!;
        Assert.Equal("green", Assert.Single(saved.Modifier.AddedDice));
        Assert.Equal(0, roll.Modifier.Surge);
        var defense = FigureConditionHooks.ResultModifiers(rules, figure.Id, ConditionRollRole.Defense);
        Assert.Equal(-2, defense.Accuracy);
        Assert.Equal(-1, defense.Evade);
        FigureDamage.RemoveCondition(rules, figure.Id, "focus");
        FigureDamage.AddCondition(rules, figure.Id, "focus");
        FigureConditionHooks.ResolveRoll(rules, figure.Id, saved);
        Assert.Contains("focus", board.Figures[0].Conditions);
        Assert.DoesNotContain("hidden", board.Figures[0].Conditions);
        var test = FigureConditionHooks.CaptureRoll(rules, figure.Id, ConditionRollRole.Test);
        Assert.Equal("green", Assert.Single(test.Modifier.AddedDice));
        FigureConditionHooks.ResolveRoll(rules, figure.Id, test);
        Assert.DoesNotContain("focus", board.Figures[0].Conditions);

        var data = JsonSerializer.SerializeToElement(new { figureId = figure.Id, figure.GroupId, seat = figure.Owner }, Database.Json);
        FigureConditionHooks.Discard(board, package, board.Figures[0], "bleed");
        rules.Enqueue(RuleTiming.AfterAction, "解除状态", data);
        rules.Enqueue(RuleTiming.ActivationEnd, "激活结束", data);
        rules.Drain();
        Assert.Empty(board.Figures[0].Conditions);
        Assert.Equal(0, board.Figures[0].Damage);
    }

    [Fact]
    public async Task SwitchingFiguresDiscardsOnlyTheFinishedFiguresWeakness()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<JsonObject>("/api/packages/demo", token))!;
        package["id"] = "weaken-switch-test";
        package["conditions"]!.AsArray().Add(new JsonObject
        {
            ["id"] = "weakened", ["name"] = "虚弱", ["color"] = "purple"
        });
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        await using var player = new TableSession(app);
        var roomId = await TableSession.Create(http, token, packageId: "weaken-switch-test");
        await player.Join(roomId, "步兵", "p1", token);
        var created = await player.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var group = Assert.Single(created.Groups);
        var first = group.FigureIds[0];
        var second = group.FigureIds[1];
        await player.Apply(new { type = "figure.move", figureId = first, x = 1, y = 1 }, token);
        await player.Apply(new { type = "figure.move", figureId = second, x = 2, y = 1 }, token);
        await player.Apply(new { type = "figure.adjust", figureId = first, conditionsAdd = new[] { "weakened" } }, token);
        await player.Apply(new { type = "figure.adjust", figureId = second, conditionsAdd = new[] { "weakened" } }, token);
        await player.Apply(new { type = "activation.start", groupId = group.Id, figureId = first }, token);

        await player.Apply(new { type = "action.move" }, token);
        var invalid = await player.Do(new { type = "activation.figure", figureId = first }, token);
        Assert.Equal("这个棋子已在本次激活中行动", invalid.Error);
        var switched = await player.Apply(new { type = "activation.figure", figureId = second }, token);
        Assert.Equal(second, switched.Activation?.FigureId);
        Assert.Empty(switched.Figures.Single(item => item.Id == first).Conditions);
        Assert.Equal("weakened", Assert.Single(switched.Figures.Single(item => item.Id == second).Conditions));
        Assert.Contains(switched.Log, entry => entry.Seq == switched.Seq && entry.Text.Contains("弃置虚弱"));

        var undone = await player.Apply(new { type = "undo" }, token);
        Assert.Equal(first, undone.Activation?.FigureId);
        Assert.Equal("weakened", Assert.Single(undone.Figures.Single(item => item.Id == first).Conditions));
        await player.Apply(new { type = "activation.figure", figureId = second }, token);
        var ended = await player.Apply(new { type = "activation.end" }, token);
        Assert.Empty(ended.Figures.Single(item => item.Id == second).Conditions);
    }

    private static void RegisterActionChoice(TactableApp app, string operation)
    {
        const string key = "test.figureActionChoice";
        var hooks = app.Services.GetRequiredService<RuleHooks>();
        hooks.RegisterChoice(key, (_, _, _) => { });
        hooks.Register(RuleTiming.AfterAction, RuleHookScope.Mission, 1, key, (rules, trigger) =>
        {
            if (trigger.Data is { } data && data.TryGetProperty("operation", out var actual) && actual.GetString() == operation)
                rules.Ask(rules.Seat, key, "继续结算行动", [new("continue", "继续")], key);
        });
    }
}
